using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Facades;
using Convai.Runtime.Identity;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Notifications;
using Convai.Runtime.Permissions;
using Convai.Runtime.Persistence;
using Convai.Runtime.Room;
using Convai.Runtime.Settings;
using Convai.Runtime.Transcripts;
using Convai.Shared.Compatibility;
using Convai.Shared.Notifications;
using ILogger = Convai.Domain.Logging.ILogger;
using ISessionPersistence = Convai.Domain.Abstractions.ISessionPersistence;

namespace Convai.Runtime.Core.Composition
{
    /// <summary>
    ///     Plain C# composition root that owns all SDK service construction, the module runtime and teardown.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Created and owned by <see cref="ConvaiManager" />, which forwards Unity lifecycle callbacks to it.
    ///         All services are singletons constructed eagerly in topological dependency order.
    ///     </para>
    ///     <para>
    ///         <b>No service locator</b>: services are stored as typed fields and exposed via
    ///         typed <c>TryGet*</c> accessors.
    ///     </para>
    /// </remarks>
    internal sealed class ConvaiRuntimeHost : IDisposable
    {
        private readonly List<ConvaiCharacter> _characters = new();
        private readonly List<ConvaiCharacter> _includedCharacters = new();

        // The connectable roster as of the last ownership refresh — the room manager's last-known
        // view, so a character merely enabled or disabled still registers as a change.
        private readonly List<IConvaiCharacterAgent> _lastObservedConnectableCharacters = new();

        // Configuration
        private readonly IEndUserIdentityProvider _defaultIdentityProvider;

        private readonly IEventHub _eventHub;

        private readonly IKeyValueStore _keyValueStore;

        // Core services (no dependencies)
        private readonly ILogger _logger;
        private readonly IMicrophoneDeviceService _microphoneDeviceService;

        private readonly RuntimeSettingsNotificationApplier _notificationApplier;
        private readonly ConvaiNotificationEventBridge _notificationEventBridge;

        // Notification (optional)
        private readonly IConvaiNotificationService _notificationService;

        private readonly IConvaiPermissionService _permissionService;

        // Module lifecycle; cancelled on dispose so an in-flight start or pause stops waiting.
        private readonly ConvaiRuntime _runtime;
        private readonly CancellationTokenSource _lifetimeCts = new();

        // Session services
        private readonly ISessionPersistence _sessionPersistence;
        private readonly IUnityScheduler _scheduler;
        private readonly ISessionStateMachine _sessionStateMachine;
        private readonly IConvaiSettingsPanelController _settingsPanelController;
        private readonly IConvaiRuntimeSettingsService _settingsService;

        // Settings cluster
        private readonly IConvaiRuntimeSettingsStore _settingsStore;
        private readonly bool _strictMode;
        private readonly ConvaiManager _manager;

        // Settings appliers
        private readonly RuntimeSettingsIdentityApplier _identityApplier;
        private readonly RuntimeSettingsTranscriptApplier _transcriptApplier;
        private readonly IRoomTranscriptEngine _transcriptEngine;
        private bool _transcriptPresentationEnabled = true;
        private RuntimeSettingsAudioApplier _audioApplier;
        private ICredentialProvider _credentialProvider;

        private bool _disposed;
        private IEndUserMetadataProvider _endUserMetadataProvider;
        private IEndUserIdentityProvider _identityProvider;
        private ConvaiRoomManager _roomManager;
        private IRoomOwnershipProvider _roomOwnershipProvider;
        private SubscriptionToken _roomOwnershipRebindToken;

        private bool _useCharacterConnectionSelection;

        /// <summary>Name last announced by <see cref="ReportAutoSelectedConversationTarget" />.</summary>
        private string _reportedAutoConversationTargetName;

        private bool _reportedAmbiguousScenePlayers;

        /// <summary>
        ///     Creates the composition root and constructs all services in dependency order.
        /// </summary>
        /// <param name="strictMode">Throw on missing required services during injection.</param>
        /// <param name="registerDefaultNotificationService">Register the default notification service.</param>
        /// <param name="endUserIdentityProvider">End-user identity provider; the device id when null.</param>
        /// <param name="endUserMetadataProvider">Optional end-user metadata provider.</param>
        /// <param name="transportProvider">Platform transport provider, or null when its assembly is missing.</param>
        /// <param name="scheduler">Scheduler used by runtime services. Defaults to UnityScheduler.</param>
        /// <param name="manager">The manager that owns this host, handed to its characters in their bundle.</param>
        public ConvaiRuntimeHost(
            bool strictMode = false,
            bool registerDefaultNotificationService = true,
            IEndUserIdentityProvider endUserIdentityProvider = null,
            IEndUserMetadataProvider endUserMetadataProvider = null,
            ITransportProvider transportProvider = null,
            IUnityScheduler scheduler = null,
            ConvaiManager manager = null)
        {
            _strictMode = strictMode;
            _manager = manager;
            _scheduler = scheduler ?? UnityScheduler.Instance;

            // Layer 0: No-dependency services
            _logger = ConvaiLogger.Instance;
            IEventHub eventHub = new EventHub(UnityScheduler.Instance, _logger);
            _eventHub = eventHub;
            _runtime = new ConvaiRuntime(eventHub, new AgentRegistry(), logger: _logger, transport: transportProvider);
            _keyValueStore = new PlayerPrefsKeyValueStore();
            _defaultIdentityProvider = new DeviceEndUserIdProvider(_keyValueStore);
            _identityProvider = endUserIdentityProvider ?? _defaultIdentityProvider;
            _endUserMetadataProvider = endUserMetadataProvider;
            _credentialProvider = CredentialProviderFactory.Create();
            _runtime.Credentials = _credentialProvider;
            _microphoneDeviceService = new MicrophoneDeviceService(transportProvider?.CreateMicrophoneFactory());
            _settingsPanelController = new ConvaiSettingsPanelController();
            _permissionService = new ConvaiPermissionService();
            _transcriptEngine = new RoomTranscriptEngine(eventHub, _logger, ResolveRoomMembership);

            ConvaiLogger.Debug("Layer 0 services created", LogCategory.Bootstrap);

            // Layer 1: Single-dependency services
            _settingsStore = new ConvaiRuntimeSettingsStore(_keyValueStore);
            _settingsService = new ConvaiRuntimeSettingsService(
                ConvaiSettings.Instance, _settingsStore, _microphoneDeviceService);
            _sessionPersistence = new KeyValueStoreSessionPersistence(_keyValueStore);

            ConvaiLogger.Debug("Layer 1 services created", LogCategory.Bootstrap);

            // Layer 2: Multi-dependency services
            _sessionStateMachine = new SessionStateMachine(eventHub, _logger);

            _transcriptApplier = new RuntimeSettingsTranscriptApplier(
                _settingsService,
                SetTranscriptPresentationEnabled);
            _identityApplier = new RuntimeSettingsIdentityApplier(
                _settingsService,
                () => Player,
                name => _transcriptEngine?.UpdatePlayerDisplayName(name));

            ConvaiLogger.Debug("Layer 2 services created", LogCategory.Bootstrap);

            // Layer 3: Notification services (optional)
            if (registerDefaultNotificationService)
                _notificationService = new ConvaiNotificationService(_scheduler);

            _notificationEventBridge = new ConvaiNotificationEventBridge(
                () => _notificationService,
                eventHub,
                () => _settingsService.Current.NotificationsEnabled);

            if (_notificationService != null)
            {
                _notificationApplier = new RuntimeSettingsNotificationApplier(
                    _settingsService, _notificationService);
            }

            ConvaiLogger.Debug("Layer 3 notification services created", LogCategory.Bootstrap);

            IsBootstrapped = true;

            ConvaiLogger.Debug("All services constructed successfully", LogCategory.Bootstrap);
        }

        /// <summary>Whether the host has completed service construction.</summary>
        public bool IsBootstrapped { get; private set; }

        // Ownership State Management

        public IReadOnlyList<ConvaiCharacter> Characters => _characters;
        public ConvaiPlayer Player { get; private set; }

        public ConvaiCharacter ResolvedInitialCharacter { get; private set; }

        public ConvaiRuntime Runtime => _runtime;

        public IReadOnlyList<IConvaiModule> Modules => _runtime.Modules;

        // Event Subscriptions

        public ConvaiEvents Events { get; private set; }

        public ConvaiAudio Audio { get; private set; }

        public ConvaiTranscripts Transcripts { get; private set; }

        // Shutdown

        public void Dispose()
        {
            if (_disposed) return;

            Events?.Dispose();
            Events = null;

            Transcripts?.Dispose();
            Transcripts = null;

            _identityApplier?.Dispose();
            _transcriptApplier?.Dispose();
            _audioApplier?.Dispose();
            _transcriptEngine?.Dispose();
            if (_eventHub != null && _roomOwnershipRebindToken != default)
            {
                _eventHub.Unsubscribe(_roomOwnershipRebindToken);
                _roomOwnershipRebindToken = default;
            }

            // Dispose disposable services
            _notificationEventBridge?.Dispose();
            _notificationApplier?.Dispose();

            // Modules stop after the facades, as before. Quit and destroy must not block the main thread,
            // so the module dispose runs on.
            _lifetimeCts.Cancel();
            _ = DisposeRuntimeAsync();

            _disposed = true;

            ConvaiLogger.Debug("Disposed", LogCategory.Bootstrap);
        }

        // Room Manager Binding

        // Read at use: the transcript engine is built before the room manager binds, and the session is per connection.
        private (string CharacterId, string ParticipantId) ResolveRoomMembership(string membershipId)
        {
            CharacterRoomMembership membership =
                _roomManager?.CurrentMultiCharacterSession?.FindByMembershipId(membershipId);
            return membership == null ? default : (membership.CharacterId, membership.ParticipantId);
        }

        /// <summary>
        ///     Binds the room manager and creates room-dependent services.
        ///     Called after ConvaiRoomManager is added to the scene.
        /// </summary>
        public void BindRoomManager(ConvaiRoomManager roomManager)
        {
            _roomManager = roomManager;
            _runtime.RoomConnection = roomManager;
            _runtime.RoomAudio = roomManager;
            _audioApplier?.Dispose();
            _audioApplier = null;
            if (roomManager == null) return;

            _audioApplier = new RuntimeSettingsAudioApplier(
                _settingsService, _microphoneDeviceService,
                roomManager, roomManager, _scheduler);

            ConvaiLogger.Debug("Room manager bound, audio services created", LogCategory.Bootstrap);
        }

        // Runtime Component Injection

        /// <summary>
        ///     Injects dependencies into room manager, characters, and player.
        /// </summary>
        public void InjectRuntimeComponents()
        {
            if (_roomManager != null)
            {
                try
                {
                    _roomManager.InjectDependencies(CreateRoomManagerBundle());
                    ConvaiLogger.Debug("Injected ConvaiRoomManager", LogCategory.Bootstrap);
                }
                catch (Exception ex)
                {
                    ConvaiLogger.Error($"Failed to inject RoomManager: {ex.Message}",
                        LogCategory.Bootstrap);
                    if (_strictMode) throw;
                }
            }

            InjectOwnedAgents();
        }

        /// <summary>
        ///     Re-injects only the currently resolved owned agents without rebuilding room-manager runtime state.
        /// </summary>
        public void InjectOwnedAgents()
        {
            foreach (ConvaiCharacter character in _characters)
            {
                try
                {
                    character.InjectDependencies(CreateCharacterBundle());
                }
                catch (Exception ex)
                {
                    ConvaiLogger.Error($"Failed to inject character: {ex.Message}",
                        LogCategory.Bootstrap);
                    if (_strictMode) throw;
                }
            }

            if (Player != null)
            {
                try
                {
                    Player.InjectDependencies(CreatePlayerBundle());
                }
                catch (Exception ex)
                {
                    ConvaiLogger.Error($"Failed to inject player: {ex.Message}",
                        LogCategory.Bootstrap);
                    if (_strictMode) throw;
                }
            }
        }

        // Dependency Bundle Creation

        private IConvaiCharacterDependencies CreateCharacterBundle()
        {
            return new ConvaiCharacterDependencies(
                _eventHub,
                _roomManager,
                _roomManager,
                _runtime?.Agents,
                _logger,
                _manager);
        }

        private IConvaiPlayerDependencies CreatePlayerBundle()
        {
            return new ConvaiPlayerDependencies(
                _settingsService,
                _logger,
                SendPlayerText);
        }

        // Read at send time, so a room bound after the player was injected still receives its text.
        private bool SendPlayerText(string text, out string refusal)
        {
            if (_roomManager != null) return _roomManager.TrySendText(text, out refusal);

            refusal = "there is no Convai room to send it through. Is ConvaiManager in the scene and active?";
            return false;
        }

        public IConvaiSceneServices CreateSceneServices(ConvaiManager manager)
        {
            return new ConvaiSceneServices(
                manager,
                _eventHub,
                _runtime?.Agents,
                _roomManager,
                _settingsPanelController,
                _settingsService,
                _microphoneDeviceService,
                _permissionService,
                _notificationService,
                _roomManager);
        }

        private IConvaiRoomManagerDependencies CreateRoomManagerBundle()
        {
            return new ConvaiRoomManagerDependencies(
                _eventHub,
                _logger,
                _runtime?.Agents,
                _sessionPersistence,
                _credentialProvider,
                _sessionStateMachine,
                _identityProvider,
                _endUserMetadataProvider,
                _roomOwnershipProvider,
                _settingsService,
                _microphoneDeviceService,
                _runtime?.Transport);
        }

        // Typed Service Accessors

        public bool TryGetEventHub(out IEventHub eventHub)
        {
            eventHub = _eventHub;
            return eventHub != null;
        }

        internal bool TryGetRoomAudioService(out IConvaiRoomAudioService service)
        {
            if (_roomManager != null)
            {
                service = _roomManager;
                return true;
            }

            service = null;
            return false;
        }

        public bool TryGetAgentRegistry(out IAgentRegistry registry)
        {
            if (_runtime?.Agents != null)
            {
                registry = _runtime.Agents;
                return true;
            }

            registry = null;
            return false;
        }

        public bool TryGetSettingsPanelController(out IConvaiSettingsPanelController controller)
        {
            controller = _settingsPanelController;
            return controller != null;
        }

        public bool TryGetRuntimeSettingsService(out IConvaiRuntimeSettingsService service)
        {
            service = _settingsService;
            return service != null;
        }

        public bool TryGetMicrophoneDeviceService(out IMicrophoneDeviceService service)
        {
            service = _microphoneDeviceService;
            return service != null;
        }

        public bool TryGetPermissionService(out IConvaiPermissionService service)
        {
            service = _permissionService;
            return service != null;
        }

        public bool TryGetNotificationService(out IConvaiNotificationService service)
        {
            service = _notificationService;
            return service != null;
        }

        public bool TryGetTransportProvider(out ITransportProvider provider)
        {
            if (_runtime?.Transport != null)
            {
                provider = _runtime.Transport;
                return true;
            }

            provider = null;
            return false;
        }

        /// <summary>
        ///     Refreshes ownership from scene discovery and the provided explicit references.
        /// </summary>
        public void RefreshOwnedAgentState(
            ConvaiPlayer explicitPlayer,
            ConvaiCharacter explicitConversationTarget,
            IRoomOwnershipProvider ownershipProvider,
            bool useCharacterConnectionSelection,
            IReadOnlyList<ConvaiCharacter> includedCharacters,
            IReadOnlyList<ConvaiCharacter> additionalOwnedCharacters = null,
            bool injectOwnedAgentsBeforeNotification = false)
        {
            _roomOwnershipProvider = ownershipProvider;
            ConvaiPlayer previousPlayer = Player;
            ConvaiCharacter previousTarget = ResolvedInitialCharacter;
            ConvaiCharacter[] previousCharacters = _characters.ToArray();
            ConvaiCharacter[] previousIncludedCharacters = _includedCharacters.ToArray();
            bool previouslyUsedCharacterConnectionSelection = _useCharacterConnectionSelection;

            // Resolve player: explicit > scene-wide single player fallback.
            Player = ResolveOwnedPlayer(explicitPlayer);
            _identityApplier.ApplyCurrent();

            // Resolve characters. Every ConvaiCharacter in the loaded scenes participates so adding
            // a second character to an ordinary scene does not require editing hidden manager state.
            _characters.Clear();
            IReadOnlyList<ConvaiCharacter> sourceChars =
                ResolveOwnedCharacters(explicitConversationTarget);

            if (sourceChars != null)
            {
                foreach (ConvaiCharacter c in sourceChars)
                {
                    if (c != null && !_characters.Contains(c))
                        _characters.Add(c);
                }
            }

            // Runtime-created module owners are additive, so late-created characters are never hidden.
            if (additionalOwnedCharacters != null)
            {
                foreach (ConvaiCharacter c in additionalOwnedCharacters)
                {
                    if (c != null && !_characters.Contains(c))
                        _characters.Add(c);
                }
            }

            _useCharacterConnectionSelection = useCharacterConnectionSelection;
            _includedCharacters.Clear();
            AddUniqueCharacters(_includedCharacters, includedCharacters);

            // Resolve conversation target
            ResolvedInitialCharacter = ResolveConversationTarget(explicitConversationTarget);

            // Enabling or disabling an owned character changes who can be in the room without
            // changing ownership at all, so the connectable roster is compared against what the
            // room manager last observed — otherwise "enable a character during play" never
            // reaches the live roster.
            List<IConvaiCharacterAgent> connectableCharacters = CaptureConnectableCharacters(
                _characters, _useCharacterConnectionSelection, _includedCharacters);

            // Notify room manager if ownership changed
            bool changed = OwnershipChangeDetector.HasChanged(
                ReferenceEquals(previousPlayer, Player),
                ReferenceEquals(previousTarget, ResolvedInitialCharacter),
                previouslyUsedCharacterConnectionSelection == _useCharacterConnectionSelection,
                previousCharacters, _characters,
                previousIncludedCharacters, _includedCharacters,
                _lastObservedConnectableCharacters, connectableCharacters);

            _lastObservedConnectableCharacters.Clear();
            _lastObservedConnectableCharacters.AddRange(connectableCharacters);

            // Runtime-created character modules register after the initial room startup. Inject a
            // newly discovered owner before notifying the room manager so room composition observes
            // an initialized character that is already present in the agent registry.
            if (changed && injectOwnedAgentsBeforeNotification)
                InjectOwnedAgents();

            if (changed && _roomManager != null) _roomManager.HandleOwnedAgentStateChanged();
        }

        /// <summary>
        ///     Whether the last resolved conversation target was the project's assigned Initial
        ///     Character rather than the derived first-in-scene-order fallback.
        /// </summary>
        private bool _activeConversationTargetIsExplicit;

        private ConvaiCharacter ResolveConversationTarget(ConvaiCharacter explicitTarget)
        {
            _activeConversationTargetIsExplicit = false;

            if (explicitTarget != null && explicitTarget.isActiveAndEnabled && _characters.Contains(explicitTarget) &&
                IsCharacterSelectedForConnection(
                    explicitTarget,
                    _useCharacterConnectionSelection,
                    _includedCharacters))
            {
                _reportedAutoConversationTargetName = null;
                _activeConversationTargetIsExplicit = true;
                return explicitTarget;
            }

            List<IConvaiCharacterAgent> connectableCharacters = CaptureConnectableCharacters(
                _characters,
                _useCharacterConnectionSelection,
                _includedCharacters);
            if (connectableCharacters.Count == 0)
                return null;

            ConvaiCharacter resolved = PickFirstInSceneOrder(connectableCharacters);
            if (connectableCharacters.Count > 1)
                ReportAutoSelectedConversationTarget(resolved, connectableCharacters.Count);

            return resolved;
        }

        /// <summary>
        ///     Returns the character that starts the conversation when the scene assigns no explicit
        ///     Initial Character: the first connectable one in stable scene order.
        /// </summary>
        /// <remarks>
        ///     Both the runtime and the Convai Manager Inspector answer this question, and they must
        ///     answer it identically — an Inspector that names one character while the room starts on
        ///     another is worse than saying nothing. The ordering is applied here rather than assumed
        ///     from the caller's list, because Edit Mode discovery does not produce scene order.
        /// </remarks>
        internal static ConvaiCharacter ResolveDefaultInitialCharacter(
            IReadOnlyList<ConvaiCharacter> ownedCharacters,
            bool useCharacterConnectionSelection,
            IReadOnlyList<ConvaiCharacter> includedCharacters) =>
            PickFirstInSceneOrder(CaptureConnectableCharacters(
                ownedCharacters,
                useCharacterConnectionSelection,
                includedCharacters));

        private static ConvaiCharacter PickFirstInSceneOrder(IReadOnlyList<IConvaiCharacterAgent> connectable)
        {
            ConvaiCharacter best = null;
            string bestKey = null;
            for (int i = 0; i < connectable.Count; i++)
            {
                if (connectable[i] is not ConvaiCharacter candidate)
                    continue;

                string key = GetStableSceneObjectOrderKey(candidate);
                if (best != null && string.CompareOrdinal(key, bestKey) >= 0)
                    continue;

                best = candidate;
                bestKey = key;
            }

            return best;
        }

        /// <summary>
        ///     Announces the character the room will start on when the scene left the choice open.
        /// </summary>
        /// <remarks>
        ///     Ownership resolution deliberately admits every character in the loaded scenes so that
        ///     adding a second one needs no hidden manager state. Refusing to start the room because
        ///     the starting character was then ambiguous contradicted that: a scene that had just
        ///     gained its second character stopped connecting at all. The first character in stable
        ///     scene order starts the conversation instead, and this says which one, once per change,
        ///     so the choice is visible rather than silent. Assigning
        ///     <c>Convai Manager > Initial Character</c> overrides it and suppresses this message.
        /// </remarks>
        private void ReportAutoSelectedConversationTarget(ConvaiCharacter resolved, int connectableCount)
        {
            if (resolved == null)
                return;

            string resolvedName = resolved.gameObject.name;
            if (string.Equals(_reportedAutoConversationTargetName, resolvedName, StringComparison.Ordinal))
                return;

            _reportedAutoConversationTargetName = resolvedName;
            if (_logger?.IsEnabled(LogLevel.Info, LogCategory.Bootstrap) == true)
                _logger?.Info(
                $"[ConvaiManager] {connectableCount} characters can join this room, so '{resolvedName}' " +
                "takes the first turn. Set Convai Manager > Initial Character to start on a different " +
                "one; from there, Who The Player Talks To decides who is being addressed.",
                LogCategory.Bootstrap);
        }

        private ConvaiPlayer ResolveOwnedPlayer(ConvaiPlayer explicitPlayer)
        {
            if (explicitPlayer != null)
            {
                _reportedAmbiguousScenePlayers = false;
                return explicitPlayer;
            }

            ConvaiPlayer[] scenePlayers = GetLiveSceneObjects<ConvaiPlayer>();

            ConvaiPlayer resolvedPlayer = null;
            for (int i = 0; i < scenePlayers.Length; i++)
            {
                ConvaiPlayer candidate = scenePlayers[i];
                if (candidate == null)
                    continue;

                if (resolvedPlayer != null)
                {
                    if (!_reportedAmbiguousScenePlayers)
                    {
                        _reportedAmbiguousScenePlayers = true;
                        ConvaiLogger.Warning(
                            "[ConvaiManager] The loaded scenes contain more than one ConvaiPlayer, so none " +
                            "was selected. Assign Convai Manager > Player to choose one.",
                            LogCategory.Player);
                    }

                    return null;
                }

                resolvedPlayer = candidate;
            }

            _reportedAmbiguousScenePlayers = false;
            return resolvedPlayer;
        }

        private static IReadOnlyList<ConvaiCharacter> ResolveOwnedCharacters(
            ConvaiCharacter explicitConversationTarget)
        {
            ConvaiCharacter[] sceneCharacters = GetLiveSceneObjects<ConvaiCharacter>();
            return ResolveOwnedCharacters(explicitConversationTarget, sceneCharacters);
        }

        /// <summary>
        ///     Resolves the characters owned by this host: every discovered scene character, including
        ///     inactive ones, plus the explicit conversation target, so newly added characters work
        ///     without hidden setup.
        /// </summary>
        internal static IReadOnlyList<ConvaiCharacter> ResolveOwnedCharacters(
            ConvaiCharacter explicitConversationTarget,
            IReadOnlyList<ConvaiCharacter> sceneCharacters)
        {
            var resolved = new List<ConvaiCharacter>();
            AddUniqueCharacters(resolved, sceneCharacters);

            if (explicitConversationTarget != null && !resolved.Contains(explicitConversationTarget))
                resolved.Add(explicitConversationTarget);

            return resolved;
        }

        private static void AddUniqueCharacters(
            ICollection<ConvaiCharacter> destination,
            IReadOnlyList<ConvaiCharacter> candidates)
        {
            if (candidates == null) return;

            for (int i = 0; i < candidates.Count; i++)
            {
                ConvaiCharacter candidate = candidates[i];
                if (candidate != null && !destination.Contains(candidate))
                    destination.Add(candidate);
            }
        }

        /// <summary>
        ///     Every component of type <typeparamref name="T" /> ownership resolution can see, in
        ///     stable scene order.
        /// </summary>
        internal static T[] GetLiveSceneObjects<T>() where T : UnityEngine.Component
        {
            var candidates = new List<T>();
            var enumeratedSceneHandles = new HashSet<long>();

            int sceneCount = UnityEngine.SceneManagement.SceneManager.sceneCount;
            for (int sceneIndex = 0; sceneIndex < sceneCount; sceneIndex++)
            {
                UnityEngine.SceneManagement.Scene scene =
                    UnityEngine.SceneManagement.SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || !scene.isLoaded)
                    continue;

                enumeratedSceneHandles.Add(ConvaiSceneId.Of(scene));

                UnityEngine.GameObject[] roots = scene.GetRootGameObjects();
                for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
                {
                    UnityEngine.GameObject root = roots[rootIndex];
                    if (root == null)
                        continue;

                    T[] components = root.GetComponentsInChildren<T>(true);
                    for (int componentIndex = 0; componentIndex < components.Length; componentIndex++)
                    {
                        T candidate = components[componentIndex];
                        if (candidate != null)
                            candidates.Add(candidate);
                    }
                }
            }

            AppendPersistentObjects(candidates, enumeratedSceneHandles);

            if (candidates.Count == 0)
                return Array.Empty<T>();

            return candidates
                .OrderBy(GetStableSceneObjectOrderKey, StringComparer.Ordinal)
                .ToArray();
        }

        /// <summary>
        ///     Adds live objects that belong to no loaded scene — in practice, everything moved to
        ///     <c>DontDestroyOnLoad</c>.
        /// </summary>
        /// <remarks>
        ///     Persisting the player rig across scene loads is an ordinary Unity pattern; Unity's own
        ///     URP sample player does it from <c>Awake</c>. <c>SceneManager</c> never lists the
        ///     <c>DontDestroyOnLoad</c> scene, so without this pass a persistent
        ///     <see cref="ConvaiPlayer" /> or <see cref="ConvaiCharacter" /> is invisible to ownership
        ///     resolution and the room refuses to start, reporting an agent the scene plainly contains.
        ///     Only Play Mode can hold such objects, so Edit Mode discovery — and the prefab-stage
        ///     scenes it must keep out — is left exactly as it was.
        /// </remarks>
        private static void AppendPersistentObjects<T>(
            List<T> destination,
            HashSet<long> enumeratedSceneHandles)
            where T : UnityEngine.Component
        {
            if (!UnityEngine.Application.isPlaying)
                return;

            T[] live = ConvaiObjectFind.All<T>(true);
            for (int i = 0; i < live.Length; i++)
            {
                T candidate = live[i];
                if (candidate == null)
                    continue;

                UnityEngine.SceneManagement.Scene scene = candidate.gameObject.scene;
                if (!scene.IsValid() || enumeratedSceneHandles.Contains(ConvaiSceneId.Of(scene)))
                    continue;

                if (!destination.Contains(candidate))
                    destination.Add(candidate);
            }
        }

        private static string GetStableSceneObjectOrderKey(UnityEngine.Component candidate)
        {
            UnityEngine.Transform transform = candidate.transform;
            var segments = new List<string>();

            while (transform != null)
            {
                segments.Add(transform.GetSiblingIndex().ToString("D6"));
                transform = transform.parent;
            }

            segments.Reverse();
            return $"{ConvaiSceneId.Of(candidate.gameObject.scene):D6}:{string.Join("/", segments)}:{candidate.name}";
        }


        /// <summary>Builds the ownership snapshot for IRoomOwnershipProvider.</summary>
        public RoomOwnershipSnapshot CaptureOwnership()
        {
            List<IConvaiCharacterAgent> ownedCharacters = CaptureConnectableCharacters(
                _characters,
                _useCharacterConnectionSelection,
                _includedCharacters);

            ActiveConversationTarget target = ResolvedInitialCharacter != null
                ? new ActiveConversationTarget(
                    ResolvedInitialCharacter,
                    _activeConversationTargetIsExplicit)
                : null;

            var retainedCharacters = new List<IConvaiCharacterAgent>(_characters.Count);
            for (int i = 0; i < _characters.Count; i++)
            {
                ConvaiCharacter character = _characters[i];
                if (character == null) continue;
                if (!IsCharacterSelectedForConnection(
                        character,
                        _useCharacterConnectionSelection,
                        _includedCharacters))
                    continue;

                retainedCharacters.Add(character);
            }

            return new RoomOwnershipSnapshot(Player, ownedCharacters, target, retainedCharacters);
        }

        /// <summary>
        ///     Returns the characters that can participate in the initial room connection.
        ///     Inactive discovered characters remain owned and injected so callers can activate and
        ///     add them later, but they must not be sent in the startup roster before their runtime
        ///     component and audio output are active.
        /// </summary>
        internal static List<IConvaiCharacterAgent> CaptureConnectableCharacters(
            IReadOnlyList<ConvaiCharacter> characters,
            bool useCharacterConnectionSelection = false,
            IReadOnlyList<ConvaiCharacter> includedCharacters = null)
        {
            var connectable = new List<IConvaiCharacterAgent>();
            if (characters == null) return connectable;

            for (int i = 0; i < characters.Count; i++)
            {
                ConvaiCharacter character = characters[i];
                if (character != null && character.isActiveAndEnabled &&
                    IsCharacterSelectedForConnection(
                        character,
                        useCharacterConnectionSelection,
                        includedCharacters))
                    connectable.Add(character);
            }

            return connectable;
        }

        internal static bool IsCharacterSelectedForConnection(
            ConvaiCharacter character,
            bool useCharacterConnectionSelection,
            IReadOnlyList<ConvaiCharacter> includedCharacters)
        {
            if (character == null) return false;
            if (!useCharacterConnectionSelection) return true;
            if (includedCharacters == null) return false;

            for (int i = 0; i < includedCharacters.Count; i++)
                if (ReferenceEquals(includedCharacters[i], character))
                    return true;

            return false;
        }

        internal void SetEndUserIdentityProvider(IEndUserIdentityProvider provider)
        {
            _identityProvider = provider ?? _defaultIdentityProvider;
            _roomManager?.UpdateEndUserContextProviders(_identityProvider, _endUserMetadataProvider);
        }

        internal void SetEndUserMetadataProvider(IEndUserMetadataProvider provider)
        {
            _endUserMetadataProvider = provider;
            _roomManager?.UpdateEndUserContextProviders(_identityProvider, _endUserMetadataProvider);
        }

        // Module Registration and Lifecycle

        /// <summary>
        ///     Adds a module before startup, or starts it on the next frame when the runtime is already running.
        /// </summary>
        /// <param name="module">The module to register.</param>
        /// <param name="prepareLateModule">Runs before a late module starts, after the deferral.</param>
        public void RegisterModule(IConvaiModule module, Action prepareLateModule = null)
        {
            if (module == null) return;

            switch (_runtime.State)
            {
                case RuntimeState.Created:
                    _runtime.AddModule(module);
                    break;
                case RuntimeState.Running:
                    _ = StartLateModuleAsync(module, prepareLateModule);
                    break;
            }
        }

        public void UnregisterModule(IConvaiModule module)
        {
            if (module == null) return;

            switch (_runtime.State)
            {
                case RuntimeState.Created:
                    _runtime.RemoveModule(module);
                    break;
                case RuntimeState.Running or RuntimeState.Paused:
                    _ = StopModuleAsync(module);
                    break;
            }
        }

        private async Task StartLateModuleAsync(IConvaiModule module, Action prepareLateModule)
        {
            try
            {
                // Registration commonly happens from a component's Awake callback.
                // Defer lifecycle startup so Awake can finish initializing that component.
                await Task.Yield();
                if (_runtime.State != RuntimeState.Running) return;

                prepareLateModule?.Invoke();
                await _runtime.AddAndStartModuleAsync(module);
            }
            catch (Exception exception)
            {
                ConvaiLogger.Exception(
                    new InvalidOperationException(
                        $"Failed to start runtime module '{module.ModuleId}'.",
                        exception),
                    LogCategory.Bootstrap);
            }
        }

        private async Task StopModuleAsync(IConvaiModule module)
        {
            try
            {
                await _runtime.StopAndRemoveModuleAsync(module);
            }
            catch (Exception exception)
            {
                ConvaiLogger.Warning(
                    $"Failed to stop runtime module '{module.ModuleId}': {exception.Message}",
                    LogCategory.Bootstrap);
            }
        }

        /// <summary>Starts the registered modules.</summary>
        public Task StartRuntimeAsync() => _runtime.StartAsync(_lifetimeCts.Token).AsTask();

        /// <summary>Pauses running modules while the room manager keeps the connection.</summary>
        public async Task PauseRuntimeAsync(RuntimePauseReason reason)
        {
            if (_runtime.State != RuntimeState.Running) return;

            try
            {
                await _runtime.PauseAsync(reason, _lifetimeCts.Token);
            }
            catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ConvaiLogger.Error($"Error pausing runtime: {ex.Message}", LogCategory.Bootstrap);
            }
        }

        /// <summary>Resumes paused modules.</summary>
        public async Task ResumeRuntimeAsync()
        {
            if (_runtime.State != RuntimeState.Paused) return;

            try
            {
                await _runtime.ResumeAsync(_lifetimeCts.Token);
            }
            catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ConvaiLogger.Error($"Error resuming runtime: {ex.Message}", LogCategory.Bootstrap);
            }
        }

        private async Task DisposeRuntimeAsync()
        {
            try
            {
                await _runtime.DisposeAsync();
            }
            catch (Exception ex)
            {
                ConvaiLogger.Error($"Error disposing runtime: {ex.Message}", LogCategory.Bootstrap);
            }
        }

        /// <summary>Creates facades and subscribes to SDK events.</summary>
        public void EnsureFacades(ConvaiRoomManager roomManager)
        {
            if (Audio == null && roomManager != null)
                Audio = new ConvaiAudio(roomManager);

            if (Transcripts == null && _transcriptEngine != null)
            {
                Transcripts = new ConvaiTranscripts(_transcriptEngine, _scheduler);
                Transcripts.SetPresentationEnabled(_transcriptPresentationEnabled);
            }

            if (Events == null && _eventHub != null)
                Events = new ConvaiEvents(_eventHub);

            if (roomManager != null)
                Events?.BindRoom(roomManager);
        }

        private void SetTranscriptPresentationEnabled(bool enabled)
        {
            _transcriptPresentationEnabled = enabled;
            Transcripts?.SetPresentationEnabled(enabled);
        }
    }
}
