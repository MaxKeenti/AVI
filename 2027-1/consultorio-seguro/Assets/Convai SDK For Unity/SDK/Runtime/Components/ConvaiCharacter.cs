using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.EventSystem;
using Convai.Runtime.Configuration;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Convai.Runtime.Utilities;
using Convai.Domain.Abstractions;
using Convai.Domain.Types;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Unity-facing character component for conversation control, transcript callbacks, and character-scoped runtime
    ///     state.
    /// </summary>
    /// <remarks>
    ///     Add this to each NPC or agent you want to connect to Convai.
    /// </remarks>
    [AddComponentMenu("Convai/Convai Character")]
    public partial class ConvaiCharacter : MonoBehaviour, IConvaiCharacterAgent, IConvaiActionIngress,
        IInjectable<IConvaiCharacterDependencies>, ICharacterIdentitySource, ICharacterVersionSource
    {
        #region Dependency Injection

        /// <inheritdoc cref="IInjectable{TDependencies}.InjectDependencies" />
        public void InjectDependencies(IConvaiCharacterDependencies dependencies)
        {
            _deps = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
            ListenForRemoteAudioChanges(AudioService);

            IsInjected = true;
            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{_characterName}] Dependencies injected (typed bundle)");

            PropagateCharacterDependencyConsumers();

            if (enabled && isActiveAndEnabled) InitializeAfterInjection();
        }

        private void PropagateCharacterDependencyConsumers()
        {
            MonoBehaviour[] behaviours = GetComponentsInChildren<MonoBehaviour>(true);
            var consumers = new List<IInjectable<IConvaiCharacterDependencies>>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                MonoBehaviour behaviour = behaviours[i];
                if (behaviour == null || ReferenceEquals(behaviour, this)) continue;
                if (behaviour.GetComponentInParent<ConvaiCharacter>(true) != this) continue;
                if (behaviour is IInjectable<IConvaiCharacterDependencies> consumer)
                    consumers.Add(consumer);
            }

            consumers.Sort((left, right) =>
            {
                int order = left.InjectionOrder.CompareTo(right.InjectionOrder);
                return order != 0
                    ? order
                    : string.Compare(left.GetType().FullName, right.GetType().FullName,
                        StringComparison.Ordinal);
            });

            for (int i = 0; i < consumers.Count; i++)
                consumers[i].InjectDependencies(_deps);
        }

        #endregion

        #region Serialized Fields

        [SerializeField]
        [Tooltip("The unique Character ID from your Convai dashboard (https://convai.com). " +
                 "This is required for connecting to the character.")]
        private string _characterId;

        [SerializeField] [Tooltip("Use the live character, or pin a released version returned by the API.")]
        private ConvaiCharacterVersionMode _characterVersionMode = ConvaiCharacterVersionMode.Live;

        [SerializeField] [Tooltip("Released version used in Specific mode, such as 1.0 or 1.0.2.")]
        private string _characterVersion = string.Empty;

        [SerializeField] [HideInInspector]
        private string _characterVersionReference = string.Empty;

        [SerializeField] [Tooltip("Display name used in transcripts and debug logs.")]
        private string _characterName;

        [SerializeField] private Color _nameTagColor = Color.white;

        [SerializeField]
        [Tooltip("Whether this character should start with remote audio playback enabled. Disable for text-only mode.")]
        private bool _enableRemoteAudio = true;

        [SerializeField] [Tooltip("If enabled, this character attempts to resume previous sessions when reconnecting.")]
        private bool _enableSessionResume = false;

        [SerializeField]
        [Tooltip("Sent to this character when the room connects. In a group conversation it goes to this character " +
                 "alone, after it joins; in an ordinary multi-character room only the active character's is sent, " +
                 "and every character receives it.")]
        private string _initialDynamicInfoText = string.Empty;

        [SerializeField] [Tooltip("When true, dynamic info is kept in context by the server.")]
        private bool _initialDynamicInfoKeepInContext;

        [SerializeField]
        [Tooltip("How long to wait for the character ready signal after connection. Set to 0 to wait indefinitely.")]
        [Range(0, 120)]
        private float _characterReadyTimeoutSeconds = 30f;

        #endregion

        #region Dependencies

        /// <summary>
        ///     Typed dependency bundle owned by the manager/runtime binding path.
        /// </summary>
        private IConvaiCharacterDependencies _deps;

        private IEventHub EventHub => _deps?.EventHub;
        private IConvaiRoomConnectionService ConnectionService => _deps?.ConnectionService;

        /// <summary>The room's session announcements, which only the SDK's own dependency bundle carries.</summary>
        internal IRoomSessionEvents SessionEvents => (_deps as ConvaiCharacterDependencies)?.SessionEvents;
        private IConvaiRoomAudioService AudioService => _deps?.AudioService;
        private IAgentRegistry AgentRegistry => _deps?.AgentRegistry;
        private ILogger Logger => _deps?.Logger;

        // A command send's outcome is read from its own call: null when it went out, otherwise why not. A command sent
        // while the room is not connected, or while in a multi-character room another character is the conversation
        // target, is kept for a later flush. One the connected room refused (over LiveKit's data limit, or not
        // serializable) is dropped: it can never be sent, and the transport has logged it.
        private static bool IsHeld(ServerCommandStatus? unsent) =>
            unsent is ServerCommandStatus.NotConnected or ServerCommandStatus.NotTarget;

        /// <summary>
        ///     The room's group conversation session, live or the offline simulator's, or null.
        /// </summary>
        internal static GroupConversationSession ActiveGroupConversation
        {
            get
            {
                ConvaiManager manager = ConvaiManager.ActiveManager;
                ConvaiRoomManager room = manager != null ? manager.RoomManager : null;
                return room != null ? room.GroupConversationSession : null;
            }
        }

        /// <summary>The room's session that carries <paramref name="command" /> while its policy broadcasts it, or null.</summary>
        internal static GroupConversationSession GroupConversationBroadcastFor(GroupConversationCommand command)
        {
            ConvaiManager manager = ConvaiManager.ActiveManager;
            ConvaiRoomManager room = manager != null ? manager.RoomManager : null;
            return room != null ? room.GroupConversationBroadcastFor(command) : null;
        }

        /// <summary>The running group conversation and this character's membership in it; false outside one.</summary>
        internal bool TryGetGroupConversationMembership(out GroupConversationSession session, out string membershipId)
        {
            session = ActiveGroupConversation;
            membershipId = null;
            return session != null && session.TryGetMembershipId(this, out membershipId);
        }

        private SubscriptionToken _spokenLineToken;
        private SubscriptionToken _speechStateToken;
        private SubscriptionToken _characterReadyToken;
        private SubscriptionToken _turnCompletedToken;
        private SubscriptionToken _actionReceivedToken;
        private SubscriptionToken _narrativeSectionChangedToken;
        private SubscriptionToken _conversationTargetToken;

        private volatile bool _isSpeaking;

        private string _characterSessionId = string.Empty;

        private bool _isCharacterReady;
        private readonly object _characterReadyLock = new();
        private ConvaiActionSession _actionSession;

        private CancellationTokenSource _enabledCts;

        private TaskCompletionSource<bool> _characterReadyTcs;
        private readonly object _characterReadyTcsLock = new();
        private bool _isInitializedAfterInjection;

        #endregion

        #region Public Properties

        /// <summary>Character ID configured in the Convai dashboard.</summary>
        /// <remarks>
        ///     Never null. A component added at runtime has not been through serialization, so its
        ///     backing field is still null where a scene-loaded one holds an empty string; the room
        ///     matches local characters to memberships by ordinal id, and null and empty must read
        ///     as the same absence.
        /// </remarks>
        public string CharacterId => _characterId ?? string.Empty;

        /// <summary>Whether the character runs live or pinned to a released version.</summary>
        public ConvaiCharacterVersionMode CharacterVersionMode => _characterVersionMode;

        /// <summary>The selected release's display label. It is ignored when Live is selected.</summary>
        public string CharacterVersion => _characterVersion ?? string.Empty;

        /// <summary>The exact API-provided version selection.</summary>
        public string SelectedCharacterReference => _characterVersionReference ?? string.Empty;

        /// <summary>The validated live or released-version request reference; <see cref="CharacterId"/> remains the stable UUID.</summary>
        public string CharacterReference =>
            ConvaiCharacterVersionReference.Create(CharacterId, CharacterVersionMode, CharacterVersion,
                SelectedCharacterReference);

        /// <summary>Display name for the character.</summary>
        public string CharacterName => _characterName;

        /// <summary>Name tag color for transcript display.</summary>
        public Color NameTagColor => _nameTagColor;

        /// <summary>
        ///     Current session state from the connection service.
        /// </summary>
        public SessionState SessionState => ConnectionService?.CurrentState ?? SessionState.Disconnected;

        /// <summary>
        ///     Whether the character has received the bot-ready signal from the server.
        ///     This is set only by the CharacterReady domain event, not by room connection.
        /// </summary>
        public bool IsCharacterReady
        {
            get
            {
                lock (_characterReadyLock) return _isCharacterReady;
            }
            private set
            {
                bool changed;
                lock (_characterReadyLock)
                {
                    changed = _isCharacterReady != value;
                    _isCharacterReady = value;
                }

                if (changed)
                {
                    if (value)
                    {
                        lock (_characterReadyTcsLock) _characterReadyTcs?.TrySetResult(true);
                        SafeEventInvoker.Invoke(
                            OnCharacterReady,
                            Logger,
                            "ConvaiCharacter.OnCharacterReady",
                            LogCategory.Character);
                    }
                }
            }
        }

        private bool IsSessionConnected => SessionState == SessionState.Connected;

        /// <summary>Whether the character is in an active conversation (connected and character ready).</summary>
        public bool IsInConversation => IsSessionConnected && IsCharacterReady;

        /// <summary>
        ///     Whether the player can talk to this character right now, and if not, what is in the
        ///     way. Bind a chat field, a microphone button or a prompt to this rather than to
        ///     <see cref="SessionState" />: a connected room says nothing about whether
        ///     <i>this</i> character has been announced by the service, and a message sent in that
        ///     gap reaches nobody.
        /// </summary>
        public ConvaiConversationAvailability ConversationAvailability
        {
            get
            {
                // Resolved once and asked two questions, because "is there a roster" and "is this
                // character in it" have to be answered from the same session. Asking twice would
                // let a roster cleared between the two calls read as a single-character room.
                MultiCharacterRoomSession session = CurrentRoomSession;
                return ConversationAvailabilityResolver.Resolve(
                    isActiveAndEnabled,
                    IsInjected,
                    SessionState,
                    session != null,
                    session?.FindByCharacter(this)?.Status,
                    IsCharacterReady,
                    IsSpeaking);
            }
        }

        /// <summary>
        ///     Whether a message sent to this character right now — typed or spoken — will reach it.
        /// </summary>
        public bool CanAcceptPlayerInput => ConversationAvailability.CanAcceptPlayerInput();

        /// <summary>
        ///     What the room says about this character, or <c>null</c> when it is not in a room that
        ///     keeps a roster — either a single-character room, or a roster this character is not in.
        /// </summary>
        /// <remarks>
        ///     <see cref="CharacterRoomStatus.Starting" /> is the answer worth acting on: the
        ///     character is in the room and the service has not announced it yet. It is what a
        ///     "joining…" indicator over the character should read, and the <c>null</c> is what
        ///     stops that indicator appearing over a character that is not in the room at all.
        /// </remarks>
        public CharacterRoomStatus? RoomMembershipStatus => ResolveRoomMembershipStatus();

        private CharacterRoomStatus? ResolveRoomMembershipStatus() =>
            CurrentRoomSession?.FindByCharacter(this)?.Status;

        /// <summary>
        ///     The roster this character's room keeps, or <c>null</c> when the room keeps none.
        /// </summary>
        /// <remarks>
        ///     The absence of a roster and the absence of a seat in one are different facts, and
        ///     anything that reasons about reachability needs both. This is the half that says
        ///     whether there is a roster to have a seat in.
        /// </remarks>
        private MultiCharacterRoomSession CurrentRoomSession =>
            ConnectionService is { } service ? service.CurrentMultiCharacterSession : null;

        /// <summary>Whether dependencies have been injected.</summary>
        public bool IsInjected { get; private set; }

        /// <summary>
        ///     Inspector-configured remote audio preference for this character.
        ///     This is applied after injection; default is true (audio enabled).
        /// </summary>
        public bool EnableRemoteAudioOnStart => _enableRemoteAudio;

        /// <summary>
        ///     Whether session resume should be attempted for this character.
        /// </summary>
        public bool EnableSessionResume => _enableSessionResume;

        /// <summary>
        ///     The character_session_id the SDK holds for this character at runtime. Successful connections write
        ///     the server-returned id here; it is not serialized. Pass app-supplied resume ids through
        ///     <see cref="Convai.Runtime.Room.RoomSessionConnectOptions" /> instead.
        /// </summary>
        public string CharacterSessionId => _characterSessionId;

        /// <summary>
        ///     Initial dynamic info text. In a group conversation it is sent to this character alone once it joins;
        ///     otherwise it goes in the room connection request.
        /// </summary>
        public string InitialDynamicInfoText => _initialDynamicInfoText;

        /// <summary>
        ///     Whether initial dynamic info should be kept in context by the server.
        /// </summary>
        public bool InitialDynamicInfoKeepInContext => _initialDynamicInfoKeepInContext;

        /// <summary>
        ///     Timeout in seconds to wait for the character ready signal after connection.
        ///     Set to 0 to disable timeout (wait indefinitely). Default: 30 seconds.
        /// </summary>
        public float CharacterReadyTimeoutSeconds
        {
            get => _characterReadyTimeoutSeconds;
            set => _characterReadyTimeoutSeconds = Mathf.Max(0f, value);
        }

        /// <summary>Whether the character is currently speaking.</summary>
        public bool IsSpeaking => _isSpeaking;

        #endregion

        internal void SetCurrentCharacterSessionId(string characterSessionId) =>
            _characterSessionId = string.IsNullOrWhiteSpace(characterSessionId)
                ? string.Empty
                : characterSessionId.Trim();

        internal void ClearCurrentCharacterSessionId() => _characterSessionId = string.Empty;

        #region Events

        /// <summary>
        ///     Raised once for each line of this character's reply as the character speaks it, with the line's text.
        /// </summary>
        /// <remarks>
        ///     Lines are normally one per sentence. Once the character's voice has reported word timings — from
        ///     its second reply on a connection, since the mode is fixed for a reply when it starts speaking — a
        ///     line is raised as the voice reaches the sentence. Otherwise, and for the voice's first reply, the
        ///     reply's sentences are raised when the character starts speaking, then each later one as the
        ///     server generates it, so a line can come ahead of its audio; a line already raised for an
        ///     interrupted reply may not have been spoken. Text the character does not speak raises nothing: a
        ///     reply with character speech off, or the rest of a reply after an interruption. Character-scoped.
        ///     For the room's whole conversation — every speaker, with entry ids, revisions and replay — use
        ///     <c>ConvaiManager.Transcripts</c> instead.
        /// </remarks>
        public event Action<string> OnSpokenLine;

        /// <summary>Raised when this character begins speaking.</summary>
        public event Action OnSpeechStarted;

        /// <summary>Raised when this character stops speaking.</summary>
        public event Action OnSpeechStopped;

        /// <summary>
        ///     Raised when this character completes its full turn. The argument is true when the reply was cut
        ///     short: interrupted by the player, or aborted because the server could not deliver its audio.
        /// </summary>
        public event Action<bool> OnTurnCompleted;

        /// <summary>Raised when this character is ready to interact.</summary>
        public event Action OnCharacterReady;

        /// <summary>
        ///     Raised when remote audio for this character's ID turns on or off, whether through
        ///     <see cref="SetRemoteAudioEnabled" /> or <c>ConvaiAudio.SetRemoteAudioEnabled</c>. Setting the
        ///     current value again does not raise it.
        /// </summary>
        public event Action<bool> OnRemoteAudioEnabledChanged;

        /// <summary>Raised when this character receives backend structured actions for the current turn.</summary>
        public event Action<IReadOnlyList<ConvaiActionCommand>> OnActionsReceived;

        #endregion

        #region IConvaiCharacterAgent Implementation

        string IConvaiCharacterAgent.CharacterId => CharacterId;
        string IConvaiCharacterAgent.CharacterName => CharacterName;
        bool IConvaiCharacterAgent.EnableSessionResume => EnableSessionResume;
        string IConvaiCharacterAgent.InitialDynamicInfoText => InitialDynamicInfoText;
        bool IConvaiCharacterAgent.InitialDynamicInfoKeepInContext => InitialDynamicInfoKeepInContext;
        IConvaiDynamicContext IConvaiCharacterAgent.DynamicContext => DynamicContext;

        /// <summary>
        ///     The mode requested on connect: the enabled Emotion controller's, or
        ///     <see cref="EmotionDetectionMode.Off" /> when none is registered on the embodiment context.
        /// </summary>
        public EmotionDetectionMode EmotionDetectionMode =>
            EmotionDetectionModeSource?.EmotionDetectionMode ?? EmotionDetectionMode.Off;

        /// <summary>
        ///     The detection-mode source registered on this character's embodiment context, pushed
        ///     by the context when it is provided or withdrawn, so the character never looks it up.
        /// </summary>
        internal Convai.Domain.Embodiment.Interfaces.IEmotionDetectionModeSource EmotionDetectionModeSource
        {
            get;
            set;
        }

        #endregion

        /// <summary>
        ///     Wire-facing action config for the current session — what the backend has been told
        ///     this character can do. Advanced only by the connect payload and by
        ///     <b>acknowledged</b> runtime action-config patches, so an unacknowledged local
        ///     mutation never appears here. Outside a session it is the config the authored
        ///     <see cref="ConvaiActionConfigSource" /> would send.
        /// </summary>
        public ConvaiActionConfig ActionConfig => GetServerSharedActionConfig()?.Clone();

        public IReadOnlyList<ConvaiActionDefinition> ActionDefinitions => GetRuntimeActionDefinitions();

        /// <summary>
        ///     Gets the authoring component that defines connect-time action affordances for this character.
        /// </summary>
        public ConvaiActionConfigSource GetActionConfigSource() => GetComponent<ConvaiActionConfigSource>();

        /// <summary>
        ///     Local name-to-scene-object resolution config: the session's local base (or the
        ///     authored source outside a session) plus this scene's local-only lookup aids
        ///     — explicitly registered runtime targets, enabled <see cref="ConvaiActionTarget" />
        ///     components, <see cref="ConvaiActionTargetGroup" /> groups, aliases, interaction
        ///     points and availability overrides. None of those aids are serialized to the backend;
        ///     they only translate a name the backend already used into a scene object, so keeping
        ///     them live cannot desynchronize this character from the backend's own view.
        /// </summary>
        internal ConvaiActionConfig GetRuntimeActionConfig() => BuildMergedRuntimeActionConfig();

        /// <summary>
        ///     Action state this character and the backend both agree on: the session's wire
        ///     config, advanced only by acknowledged runtime action-config patches.
        ///     Runtime patch prediction and ACK commit read this — never the locally merged
        ///     <see cref="GetRuntimeActionConfig" /> — so an unacknowledged local mutation can never
        ///     be folded into what we believe the backend knows.
        /// </summary>
        internal ConvaiActionConfig GetServerSharedActionConfig() =>
            _actionSession != null
                ? _actionSession.WireConfig
                : GetActionConfigSource()?.BuildActionConfig(_actions);

        internal IReadOnlyList<ConvaiActionDefinition> GetRuntimeActionDefinitions() =>
            _actionSession?.ActiveDefinitions ?? GetActionConfigSource()?.GetEffectiveDefinitions() ??
            Array.Empty<ConvaiActionDefinition>();

        internal IReadOnlyList<ConvaiActionDefinition> GetRuntimeActionDefinitionCatalog() =>
            _actionSession?.Catalog ?? GetAuthoredActionDefinitionCatalog();

        private IReadOnlyList<ConvaiActionDefinition> GetAuthoredActionDefinitionCatalog() =>
            GetActionConfigSource()?.GetEffectiveDefinitions(requireExecutable: true) ??
            Array.Empty<ConvaiActionDefinition>();

        /// <summary>Starts this character's action session; a connect calls it with what it sent.</summary>
        internal void BeginActionSession(ConvaiActionSession session)
        {
            Convai.Domain.Logging.RepeatedMessageThrottle.ConfigurationChanged();
            _actionSession = session;
            RetireProjectedTargetNames();
        }

        /// <summary>
        ///     Commits an acknowledged runtime action-config snapshot. Outside a session it starts one
        ///     on the authored catalog.
        /// </summary>
        internal void CommitAcknowledgedActionConfig(ConvaiActionConfig snapshot,
            ConvaiActionConfigPatch rawReplacement = null)
        {
            Convai.Domain.Logging.RepeatedMessageThrottle.ConfigurationChanged();
            if (_actionSession == null)
                _actionSession = new ConvaiActionSession(snapshot, null, GetAuthoredActionDefinitionCatalog());
            else
                _actionSession.CommitAcknowledged(snapshot);
            RetireProjectedTargetNames(rawReplacement);
        }

        internal void EndActionSession()
        {
            Convai.Domain.Logging.RepeatedMessageThrottle.ConfigurationChanged();
            _actionSession = null;
            _projectedObjectNames.Clear();
            _projectedCharacterNames.Clear();
        }

        #region Unity Lifecycle

        private void Awake() => ValidateSDKSetup();

        private void Start() => ValidateRuntimeBootstrapSetup();

        private void OnEnable()
        {
            _enabledCts?.Dispose();
            _enabledCts = new CancellationTokenSource();

            ConvaiManager.ActiveManager?.NotifyCharacterEnabled(this);

            if (IsInjected) InitializeAfterInjection();
        }

        /// <summary>
        ///     Called after dependency injection is complete. Handles registration and event subscription.
        ///     This is called from OnEnable or immediately after typed dependency injection when already enabled.
        /// </summary>
        private void InitializeAfterInjection()
        {
            if (_isInitializedAfterInjection) return;

            RegisterWithLocator();
            SubscribeToEvents();
            _isInitializedAfterInjection = true;
            HandleReadySignalMissedWhileDisabled();
            ResumeDynamicContextFlush();

            SetRemoteAudioEnabled(EnableRemoteAudioOnStart);
        }

        private void OnDisable()
        {
            CancelPendingOperations();
            ClearPendingRuntimeActionStateUpdates();
            // Deactivation kills the flush coroutine without telling us; component disable leaves it running.
            // Either way the pending batch waits for re-enable.
            StopScheduledDynamicContextFlush();
            ResetDynamicContextBatchTiming();

            UnsubscribeFromEvents();
            WatchSessionWhileDisabled();
            UnregisterFromLocator();
            _isInitializedAfterInjection = false;

            // A connected room refreshes activity and targeting without giving up this character's
            // seat; OnDestroy sends the distinct ownership-removal notification.
            ConvaiManager.ActiveManager?.NotifyCharacterDisabled(this);
        }

        private void OnDestroy()
        {
            CancelPendingOperations();
            ClearPendingRuntimeActionStateUpdates();
            ListenForRemoteAudioChanges(null);
            _enabledCts?.Dispose();
            _enabledCts = null;

            UnsubscribeFromEvents();
            UnregisterFromLocator();
            _isInitializedAfterInjection = false;

            // Unity invokes OnDisable before OnDestroy. Disabled characters deliberately retain
            // their room seat, so destruction must notify ownership again after that first refresh.
            ConvaiManager.ActiveManager?.NotifyCharacterDestroyed(this);
        }

        private void CancelPendingOperations()
        {
            if (_enabledCts != null && !_enabledCts.IsCancellationRequested)
            {
                try
                {
                    _enabledCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            lock (_characterReadyTcsLock)
            {
                _characterReadyTcs?.TrySetCanceled();
                _characterReadyTcs = null;
            }
        }

        private void OnValidate()
        {
            // A prefab asset is in no scene. Unity validates it on every import and index pass, often in a
            // worker process with no scene loaded, where this check would name a character nobody placed.
            if (!UnityEngine.Application.isPlaying && gameObject.scene.IsValid()) ValidateEditorSetup();
        }

        /// <summary>
        ///     Validates SDK setup in the editor and shows warnings for missing components.
        /// </summary>
        private void ValidateEditorSetup()
        {
            // During domain reloads, ActiveManager may be null even if a manager exists in the scene
            // because Awake() hasn't run yet. Use FindAnyObjectByType to check for component existence.
            if (ConvaiManager.ActiveManager == null && FindAnyObjectByType<ConvaiManager>() == null)
            {
                ConvaiLogger.Warning(
                    $"[Convai SDK] {gameObject.name}: ConvaiManager not found in scene.\n" +
                    "Add it via: GameObject > Convai > Add Required Components\n" +
                    "Or manually add the ConvaiManager component to a GameObject.",
                    LogCategory.Character);
            }
        }

        /// <summary>
        ///     Validates that the Convai SDK is properly set up at runtime.
        ///     Logs actionable error messages if required components are missing.
        /// </summary>
        private void ValidateSDKSetup()
        {
            List<string> errors = new();

            if (ConvaiManager.ActiveManager == null)
            {
                errors.Add(
                    "ConvaiManager not found in scene.\n" +
                    "   → Add ConvaiManager to your scene (GameObject > Convai > Add Required Components)\n" +
                    "   → It auto-creates required bootstrap and room components");
            }

            if (errors.Count > 0)
            {
                string fullError = $"[Convai SDK Setup Error] {gameObject.name} ({_characterName}):\n\n" +
                                   string.Join("\n\n", errors.Select((e, i) => $"{i + 1}. {e}")) +
                                   "\n\n📖 For setup instructions, see: https://docs.convai.com/api-docs/plugins-and-integrations/convai-unity-sdk/getting-started/installation" +
                                   "\n💡 Quick fix: Use 'GameObject > Convai > Add Required Components' menu";

                ConvaiLogger.Error(fullError, LogCategory.Character);
            }
        }

        private void ValidateRuntimeBootstrapSetup()
        {
            ConvaiManager manager = ConvaiManager.ActiveManager;
            if (manager == null) return;

            if (manager.IsInitialized) return;

            string fullError = $"[Convai SDK Setup Error] {gameObject.name} ({_characterName}):\n\n" +
                               "1. Convai runtime bootstrap is not initialized after startup.\n" +
                               "   → Ensure ConvaiManager is active and enabled in the scene\n" +
                               "   → Check console logs for bootstrap or room-session initialization errors\n\n" +
                               "📖 For setup instructions, see: https://docs.convai.com/api-docs/plugins-and-integrations/convai-unity-sdk/getting-started/installation" +
                               "\n💡 Quick fix: Use 'GameObject > Convai > Add Required Components' menu";

            ConvaiLogger.Error(fullError, LogCategory.Character);
        }

        #endregion

        #region Public Methods

        /// <summary>
        ///     Connects the room if it is not connected yet, then waits until this character is ready.
        ///     To end the conversation, call <c>ConvaiManager.DisconnectAsync</c>.
        /// </summary>
        /// <param name="cancellationToken">Token to cancel the operation. Combined with component lifetime token.</param>
        /// <returns>The completed lifecycle operation.</returns>
        public IConvaiOperation<Unit> StartConversationAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(StartConversationAsyncCore(cancellationToken));

        /// <summary>
        ///     Waits for the character to become ready. Returns immediately if already ready.
        /// </summary>
        /// <param name="timeoutSeconds">
        ///     Optional timeout in seconds. If null, uses the configured CharacterReadyTimeoutSeconds.
        ///     Use 0 or negative to wait indefinitely.
        /// </param>
        /// <param name="cancellationToken">Token to cancel the wait operation.</param>
        /// <returns>The completed lifecycle operation.</returns>
        public IConvaiOperation<Unit> WaitForCharacterReadyAsync(float? timeoutSeconds = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(WaitForCharacterReadyAsyncCore(timeoutSeconds, cancellationToken));

        /// <summary>
        ///     Resets the character from Error state and immediately attempts to reconnect.
        /// </summary>
        /// <param name="cancellationToken">Token to cancel the operation.</param>
        /// <returns>The completed lifecycle operation.</returns>
        public IConvaiOperation<Unit> ResetAndRetryAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(ResetAndRetryAsyncCore(cancellationToken));

        #endregion

        #region Private Helpers

        private void RegisterWithLocator()
        {
            AgentRegistry?.RegisterCharacter(this);
            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{_characterName}] Registered with agent registry");
        }

        private void UnregisterFromLocator() => AgentRegistry?.Unregister(this);

        #endregion
    }
}
