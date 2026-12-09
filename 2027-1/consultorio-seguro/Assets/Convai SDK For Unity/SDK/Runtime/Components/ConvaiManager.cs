using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Shared.Notifications;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Main Unity entrypoint for the active Convai runtime.
    /// </summary>
    [AddComponentMenu("Convai/Convai Manager")]
    [DefaultExecutionOrder(-1100)]
    [DisallowMultipleComponent]
    public partial class ConvaiManager : MonoBehaviour, IRoomOwnershipProvider
    {

        // Serialized configuration
        [Header("Manager Settings")]
        [SerializeField]
        [HideInInspector]
        [Tooltip("Use scene-specific manager instances instead of persisting across scene loads.")]
        private bool _sceneSpecificManager = true;

        [SerializeField]
        [HideInInspector]
        [Tooltip("On WebGL, use the next non-UI scene click after connection to start audio.")]
        private bool _enableVoiceOnFirstSceneClickAfterConnectInWebGL = true;

        [Header("Bootstrap Settings")]
        [SerializeField] [HideInInspector] [Tooltip("Register the default notification service.")]
        private bool _registerDefaultNotificationService = true;

        [Header("Injection Settings")]
        [SerializeField]
        [HideInInspector]
        [Tooltip("Throw if required runtime dependencies are missing during setup.")]
        private bool _strictMode;

        [SerializeField] [HideInInspector] [Tooltip("Automatically inject supported scene components after bootstrap.")]
        private bool _autoInject = true;

        // Managed components
        [Header("Managed Components")] [SerializeField] [HideInInspector]
        private ConvaiRoomManager _roomManager;

        [SerializeField] [HideInInspector] private ConvaiPushToTalkController _managedPushToTalkController;

        [SerializeField] [HideInInspector] private bool _managedPushToTalkControllerAutoCreated;

        [SerializeField]
        [HideInInspector]
        [Tooltip("Optional explicit player reference.")]
        private ConvaiPlayer _explicitPlayer;

        [SerializeField]
        [HideInInspector]
        [Tooltip("Use an explicit subset of owned characters for the next room connection.")]
        private bool _useCharacterConnectionSelection;

        [SerializeField]
        [HideInInspector]
        [Tooltip("Characters included when explicit room connection selection is enabled.")]
        private List<ConvaiCharacter> _includedCharacters = new();

        [SerializeField] [HideInInspector] [Tooltip("Character the room opens on.")]
        private ConvaiCharacter _explicitConversationTarget;

        // Host (composition root)
        private ConvaiRuntimeHost _host;
        private bool _lastManagedPushToTalkHeld;
        private ConvaiPushToTalkInputReader _pushToTalkInputReader;
        private int _pushToTalkInputOwners;
        private readonly List<ConvaiCharacter> _runtimeOwnedCharacters = new();
        private bool _lateCharacterRefreshPending;

        // Public Properties

        /// <summary>True when bootstrap and runtime EventHub are initialized.</summary>
        public bool IsInitialized => _host?.IsBootstrapped == true && TryGetEventHub(out _);

        /// <summary>True when currently connected to a Convai room.</summary>
        public bool IsConnected => _roomManager != null && _roomManager.IsConnected;

        /// <summary>
        ///     The end-user ID the service confirmed for the current room, or empty when not connected. Long-term
        ///     memories are stored under it; treat it as user data and don't log it.
        /// </summary>
        public string CurrentEndUserId => _roomManager != null ? _roomManager.CurrentEndUserId : string.Empty;

        /// <summary>
        ///     Whether long-term memory runs for the current room, as the service reported on connect.
        ///     <see cref="LongTermMemoryStatus.SkippedNoEndUser" /> means the character remembers nothing from this
        ///     connection because no end-user ID was sent.
        /// </summary>
        public LongTermMemoryStatus CurrentLongTermMemoryStatus =>
            _roomManager != null ? _roomManager.CurrentLongTermMemoryStatus : LongTermMemoryStatus.NotReported;

        /// <summary>Owned characters.</summary>
        public IReadOnlyList<ConvaiCharacter> Characters => _host?.Characters ?? Array.Empty<ConvaiCharacter>();

        /// <summary>Whether this manager uses an explicit subset for the next room connection.</summary>
        public bool UsesCharacterConnectionSelection => _useCharacterConnectionSelection;

        /// <summary>Owned player.</summary>
        public ConvaiPlayer Player => _host?.Player;

        /// <summary>Currently active manager singleton.</summary>
        public static ConvaiManager ActiveManager { get; private set; }

        /// <summary>
        ///     Raised with <see cref="ActiveManager" /> at the end of its <c>Start</c>, once its facades are ready,
        ///     and with <c>null</c> when the active manager is destroyed. A component that binds to the active
        ///     manager reads <see cref="ActiveManager" /> once when it is enabled and then follows this event.
        /// </summary>
        public static event Action<ConvaiManager> ActiveManagerChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetActiveManagerChanged() => ActiveManagerChanged = null;

        internal bool ShouldPersistAcrossScenes => !_sceneSpecificManager;
        internal ConvaiRoomManager RoomManager => _roomManager;

        public KeyCode PushToTalkKey => _roomManager != null ? _roomManager.PushToTalkKey : KeyCode.None;
        public ConversationInputMode ActiveConversationInputMode =>
            _roomManager?.ActiveConversationInputMode ?? ConversationInputMode.HandsFree;

        /// <summary>Canonical typed reactive event facade for code-driven integrations.</summary>
        public ConvaiEvents Events
        {
            get
            {
                _host?.EnsureFacades(_roomManager);
                ConvaiEvents events = _host?.Events;
                if (events == null)
                {
                    throw new InvalidOperationException(
                        "[ConvaiManager] Events not available. Ensure initialization is complete.");
                }

                return events;
            }
        }

        /// <summary>
        ///     The event facade if it already exists, or <c>null</c>. Unlike <see cref="Events" />
        ///     this neither builds the facades nor throws when initialization has not finished, so
        ///     it is safe to consult from diagnostic paths that must never affect delivery of the
        ///     very events they are reporting on (see
        ///     <c>ConvaiCharacter.ReportUnrunActionsOnce</c>).
        /// </summary>
        internal ConvaiEvents EventsOrNull => _host?.Events;

        /// <summary>High-level audio facade.</summary>
        public ConvaiAudio Audio
        {
            get
            {
                _host?.EnsureFacades(_roomManager);
                ConvaiAudio audio = _host?.Audio;
                if (audio == null)
                {
                    throw new InvalidOperationException(
                        "[ConvaiManager] Audio not available. Ensure initialization is complete.");
                }

                return audio;
            }
        }

        /// <summary>Canonical transcript state and history facade.</summary>
        public ConvaiTranscripts Transcripts
        {
            get
            {
                if (!TryGetTranscripts(out ConvaiTranscripts transcripts))
                {
                    throw new InvalidOperationException(
                        "[ConvaiManager] Transcripts not available. Ensure initialization is complete.");
                }

                return transcripts;
            }
        }

        /// <summary>Tries to resolve canonical transcript state without throwing during initialization or teardown.</summary>
        public bool TryGetTranscripts(out ConvaiTranscripts transcripts)
        {
            _host?.EnsureFacades(_roomManager);
            transcripts = _host?.Transcripts;
            return transcripts != null;
        }

        // IRoomOwnershipProvider

        RoomOwnershipSnapshot IRoomOwnershipProvider.CaptureOwnership() =>
            PreferLookedAtInitialCharacter(
                _host?.CaptureOwnership() ?? new RoomOwnershipSnapshot(null, null));

        // Public API — Room Operations

        public IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<RoomSession>.FromTask(ConnectAsyncCore(null, cancellationToken));

        public IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<RoomSession>.FromTask(ConnectAsyncCore(options, cancellationToken));

        private async Task<RoomSession> ConnectAsyncCore(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken)
        {
            if (_roomManager == null)
            {
                var exception = new ConvaiOperationException(
                    SessionErrorCodes.ConnectionFailed,
                    "ConvaiRoomManager not available.");
                InvokeError(exception.Message, exception);
                throw exception;
            }

            return await _roomManager.ConnectAsync(options, cancellationToken).AsTask();
        }

        public IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(DisconnectAsyncCore(cancellationToken));

        public IConvaiOperation<Unit> SetConversationInputModeAsync(
            ConversationInputMode mode,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(SetConversationInputModeAsyncCore(mode, cancellationToken));

        /// <summary>
        ///     Takes push-to-talk input away from the manager until the returned lease is disposed. While any
        ///     lease is held, the push-to-talk key and XR button no longer press or release the
        ///     <see cref="ConvaiPushToTalkController" />: a turn opens only when the owner calls its
        ///     <see cref="ConvaiPushToTalkController.Press" />.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Use it when your own UI decides when the player talks: a rebindable key, an on-screen button,
        ///         or a key that must not talk while a text field has focus. Press and release the controller on
        ///         this manager's GameObject. In a scene that starts hands-free the manager adds that controller
        ///         when the mode first becomes push-to-talk, so look it up when you press, not once at start.
        ///     </para>
        ///     <para>
        ///         The lease covers input only. The manager still enables the controller for push-to-talk mode
        ///         and turns off one it created outside it, and the SDK still ends a press on its own: when the
        ///         application loses focus (unless started with <c>Press(keepThroughFocusLoss: true)</c>) or pauses,
        ///         the controller is disabled, player speech is held, the
        ///         conversation target or input mode changes, the session disconnects, or push-to-talk reports
        ///         an error. Follow <see cref="ConvaiPushToTalkController.IsPressed" /> and
        ///         <see cref="ConvaiPushToTalkController.StateChanged" /> instead of assuming your press is
        ///         still held.
        ///     </para>
        ///     <para>
        ///         Taking the first lease releases a press the manager's key was holding. Leases are counted,
        ///         so several owners can hold one, and disposing a lease twice counts once. When the last is
        ///         disposed the manager reads its key again from the next key-down: a key already held at that
        ///         moment does not start a turn. Release a press of your own before you dispose. A lease belongs
        ///         to this manager; disposing it after the manager was destroyed does nothing, and another
        ///         manager (one loaded with a new scene) is not covered by it. Acquire and dispose on Unity's
        ///         main thread.
        ///     </para>
        /// </remarks>
        /// <returns>The lease. Dispose it to give input back to the manager.</returns>
        public IDisposable AcquirePushToTalkInput()
        {
            if (_lastManagedPushToTalkHeld)
                SetManagedPushToTalkHeld(false);

            _pushToTalkInputOwners++;
            return new PushToTalkInputLease(this);
        }

        private void ReturnPushToTalkInput()
        {
            _pushToTalkInputOwners--;
            if (_pushToTalkInputOwners > 0) return;

            // Seen as already held, a key that is down now presses nothing: the manager waits for its next
            // key-down. Letting go of it releases only a press the manager made, and it made none.
            _lastManagedPushToTalkHeld = ResolveEffectiveConversationInputMode() == ConversationInputMode.PushToTalk &&
                                         IsPushToTalkHeld();
        }

        private async Task<Unit> DisconnectAsyncCore(CancellationToken cancellationToken)
        {
            if (_roomManager == null) return Unit.Value;
            try { await _roomManager.DisconnectAsync(cancellationToken: cancellationToken); }
            catch (Exception ex) { InvokeError($"Disconnect failed: {ex.Message}", ex); }

            return Unit.Value;
        }

        private async Task<Unit> SetConversationInputModeAsyncCore(
            ConversationInputMode mode,
            CancellationToken cancellationToken)
        {
            if (_roomManager == null)
            {
                var exception = new ConvaiOperationException(
                    SessionErrorCodes.ConnectionFailed,
                    "ConvaiRoomManager not available.");
                InvokeError(exception.Message, exception);
                throw exception;
            }

            return await _roomManager.SetConversationInputModeAsync(mode, cancellationToken).AsTask();
        }

        // Public API — Ownership

        public void RefreshReferences() =>
            RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);

        internal ConvaiPlayer ExplicitPlayer => _explicitPlayer;

        public void SetExplicitPlayer(ConvaiPlayer player)
        {
            _explicitPlayer = player;
            RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
        }

        /// <summary>
        ///     Selects the owned characters included in the next room connection. Passing an empty
        ///     collection intentionally leaves the next connection without a valid character roster.
        /// </summary>
        /// <remarks>
        ///     Existing scenes remain in include-all mode until this method or the Inspector changes
        ///     the selection. This is the one way to change who is in the room. In a multi-character
        ///     room a change made while connected applies live: characters join or leave without a
        ///     reconnect. A single-character room takes the change on its next connection.
        /// </remarks>
        public void SetCharactersToConnect(IEnumerable<ConvaiCharacter> characters)
        {
            _useCharacterConnectionSelection = true;
            _includedCharacters.Clear();
            if (characters != null)
            {
                foreach (ConvaiCharacter character in characters)
                {
                    if (character != null && !_includedCharacters.Contains(character))
                        _includedCharacters.Add(character);
                }
            }

            RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
        }

        /// <summary>Restores the default behavior where every owned scene character is included.</summary>
        public void UseAllCharactersForConnection()
        {
            _useCharacterConnectionSelection = false;
            _includedCharacters.Clear();
            RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
        }

        /// <summary>
        ///     The explicit room selection, or empty while every active character is included.
        /// </summary>
        /// <remarks>
        ///     Read this before calling <see cref="SetCharactersToConnect" />: the selection is an
        ///     exact set rather than a list to append to, so a caller that means "and also this one"
        ///     has to start from what is already there. Empty is not the same as "nobody" — check
        ///     <see cref="UsesCharacterConnectionSelection" /> first.
        /// </remarks>
        public IReadOnlyList<ConvaiCharacter> CharactersToConnect => _includedCharacters;

        /// <summary>
        ///     The character the room opens on, or <c>null</c> when nothing has been chosen.
        /// </summary>
        /// <remarks>
        ///     The read half of <see cref="SetInitialCharacter" />. <c>null</c> is the ordinary case
        ///     and not a fault: the room then opens on the first connectable character in scene
        ///     order. Either way this chooses only who takes the <i>first</i> turn — under
        ///     <see cref="Convai.Runtime.Conversation.ConversationTargetingMode.LookAt" /> and
        ///     <see cref="Convai.Runtime.Conversation.ConversationTargetingMode.Proximity" /> the conversation is
        ///     re-evaluated from the moment the room is ready and moves off this character as soon
        ///     as another one scores better.
        /// </remarks>
        public ConvaiCharacter InitialCharacter => _explicitConversationTarget;

        /// <summary>Returns whether a character is selected for the next room connection.</summary>
        public bool IsCharacterSelectedForConnection(ConvaiCharacter character) =>
            ConvaiRuntimeHost.IsCharacterSelectedForConnection(
                character,
                _useCharacterConnectionSelection,
                _includedCharacters);

        /// <summary>
        ///     The characters the next room connection would hold, in scene order: discovered and
        ///     runtime-owned characters that are active, enabled and selected for connection. Works in
        ///     Edit Mode too, where no host exists yet.
        /// </summary>
        internal List<ConvaiCharacter> ResolveNextConnectionRoster()
        {
            var candidates = new List<ConvaiCharacter>(ConvaiRuntimeHost.ResolveOwnedCharacters(
                _explicitConversationTarget, ConvaiRuntimeHost.GetLiveSceneObjects<ConvaiCharacter>()));
            foreach (ConvaiCharacter character in _runtimeOwnedCharacters)
                if (character != null && !candidates.Contains(character))
                    candidates.Add(character);

            var roster = new List<ConvaiCharacter>(candidates.Count);
            foreach (ConvaiCharacter character in candidates)
                if (character != null && character.enabled && character.gameObject.activeInHierarchy &&
                    IsCharacterSelectedForConnection(character))
                    roster.Add(character);
            return roster;
        }

        /// <summary>
        ///     Chooses which character speaks first when the room connects.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         This is setup, not steering. It decides where a conversation <i>starts</i>; while a
        ///         room is connected, changing it queues an ownership reconnect rather than moving the
        ///         conversation. To move the conversation in a live room, use
        ///         <see cref="TalkTo" />.
        ///     </para>
        ///     <para>
        ///         Leaving it unset is normal: the first character in scene order takes the first turn.
        ///     </para>
        /// </remarks>
        public void SetInitialCharacter(ConvaiCharacter character)
        {
            _explicitConversationTarget = character;
            RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
        }

        // Component Registration (called by modules)

        public void RegisterModule(IConvaiModule module) =>
            _host?.RegisterModule(module, () =>
            {
                // A module can arrive as part of a character prefab instantiated after room startup.
                // Retain its owning character in addition to discovered/explicit ownership, then
                // inject before composing the room or starting the module.
                TrackRuntimeModuleOwner(module);
                RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
            });

        public void UnregisterModule(IConvaiModule module) => _host?.UnregisterModule(module);

        // Late character registration (called by ConvaiCharacter.OnEnable/OnDisable/OnDestroy)

        /// <summary>
        ///     Called by a character whose GameObject became enabled. A character spawned or enabled
        ///     while the runtime is live was never part of the startup composition, so ownership is
        ///     refreshed the way the late-module path does it; during scene startup this is a no-op
        ///     because the manager's own Start-time refresh observes the whole scene anyway
        ///     (see <see cref="LateCharacterPlanner" />).
        /// </summary>
        internal void NotifyCharacterEnabled(ConvaiCharacter character) =>
            HandleLateCharacterChange(character, characterBecameEnabled: true);

        /// <summary>
        ///     Called by a character whose GameObject became disabled, so a connected room can refresh
        ///     activity and targeting without waiting for a reconnect. Ownership and the room seat are
        ///     kept because the same character can be enabled again.
        /// </summary>
        internal void NotifyCharacterDisabled(ConvaiCharacter character) =>
            HandleLateCharacterChange(character, characterBecameEnabled: false);

        /// <summary>
        ///     Called after Unity's disable callback when a character is actually being destroyed.
        ///     Destruction removes ownership rather than retaining a temporary disabled seat.
        /// </summary>
        internal void NotifyCharacterDestroyed(ConvaiCharacter character) =>
            HandleLateCharacterChange(
                character,
                characterBecameEnabled: false,
                characterWasDestroyed: true);

        /// <summary>
        ///     True while a character that just appeared or disappeared is still waiting to be folded
        ///     into ownership.
        /// </summary>
        internal bool HasPendingLateCharacterRefresh => _lateCharacterRefreshPending;

        private void HandleLateCharacterChange(
            ConvaiCharacter character,
            bool characterBecameEnabled,
            bool characterWasDestroyed = false)
        {
            ConvaiRuntime runtime = ConvaiRuntime;
            LateCharacterAction action = LateCharacterPlanner.Plan(
                character != null,
                runtime != null,
                runtime?.State ?? RuntimeState.Created,
                character != null && character.IsInjected,
                characterBecameEnabled,
                characterWasDestroyed);

            if (action == LateCharacterAction.None) return;

            if (action == LateCharacterAction.AdoptAndRefresh &&
                !_runtimeOwnedCharacters.Contains(character))
                _runtimeOwnedCharacters.Add(character);

            // Every character enabled or disabled in the same frame is absorbed by one refresh.
            if (_lateCharacterRefreshPending) return;
            _lateCharacterRefreshPending = true;
            _ = RunLateCharacterRefreshAsync();
        }

        private async Task RunLateCharacterRefreshAsync()
        {
            try
            {
                // Deferred one frame for the same reason the late-module path defers: the
                // character's own Awake/OnEnable chain — and any sibling spawns this frame —
                // finish initializing before ownership is recomposed.
                await Task.Yield();
                _lateCharacterRefreshPending = false;

                if (this == null) return;

                ConvaiRuntime runtime = ConvaiRuntime;
                if (runtime == null || runtime.State is RuntimeState.Created or RuntimeState.Stopping
                    or RuntimeState.Stopped or RuntimeState.Disposed)
                    return;

                RefreshOwnedAgentState(injectOwnedAgentsBeforeNotification: _autoInject);
            }
            catch (Exception exception)
            {
                _lateCharacterRefreshPending = false;
                ConvaiLogger.Exception(
                    new InvalidOperationException(
                        "Failed to refresh ownership for a character enabled or disabled at runtime.",
                        exception),
                    LogCategory.SDK);
            }
        }

        // Typed Service Accessors (delegate to host)

        internal bool TryGetEventHub(out IEventHub eventHub) =>
            _host?.TryGetEventHub(out eventHub) ?? Out(out eventHub);

        internal bool TryGetRoomAudioService(out IConvaiRoomAudioService service) =>
            _host?.TryGetRoomAudioService(out service) ?? Out(out service);

        public bool TryGetAgentRegistry(out IAgentRegistry registry) =>
            _host?.TryGetAgentRegistry(out registry) ?? Out(out registry);

        public bool TryGetSettingsPanelController(out IConvaiSettingsPanelController controller) =>
            _host?.TryGetSettingsPanelController(out controller) ?? Out(out controller);

        public bool TryGetRuntimeSettingsService(out IConvaiRuntimeSettingsService service) =>
            _host?.TryGetRuntimeSettingsService(out service) ?? Out(out service);

        public bool TryGetMicrophoneDeviceService(out IMicrophoneDeviceService service) =>
            _host?.TryGetMicrophoneDeviceService(out service) ?? Out(out service);

        public bool TryGetPermissionService(out IConvaiPermissionService service) =>
            _host?.TryGetPermissionService(out service) ?? Out(out service);

        public bool TryGetNotificationService(out IConvaiNotificationService service) =>
            _host?.TryGetNotificationService(out service) ?? Out(out service);

        public bool TryGetTransportProvider(out ITransportProvider provider) =>
            _host?.TryGetTransportProvider(out provider) ?? Out(out provider);

        // Private Helpers

        private void RefreshOwnedAgentState(bool injectOwnedAgentsBeforeNotification = false)
        {
            RemoveDestroyedRuntimeOwners();
            _host?.RefreshOwnedAgentState(
                _explicitPlayer,
                _explicitConversationTarget, this,
                _useCharacterConnectionSelection,
                _includedCharacters,
                _runtimeOwnedCharacters,
                injectOwnedAgentsBeforeNotification);
        }

        private void TrackRuntimeModuleOwner(IConvaiModule module)
        {
            if (module is not Component component) return;

            ConvaiCharacter owner = component.GetComponentInParent<ConvaiCharacter>(true);
            if (owner != null && !_runtimeOwnedCharacters.Contains(owner))
                _runtimeOwnedCharacters.Add(owner);
        }

        private void RemoveDestroyedRuntimeOwners()
        {
            for (int i = _runtimeOwnedCharacters.Count - 1; i >= 0; i--)
            {
                if (_runtimeOwnedCharacters[i] == null)
                    _runtimeOwnedCharacters.RemoveAt(i);
            }
        }

        internal void EnsureConversationModeComponents()
        {
            if (ResolveEffectiveConversationInputMode() != ConversationInputMode.PushToTalk)
            {
                ReleaseManagedPushToTalkIfNeeded();
                return;
            }

            EnsureManagedPushToTalkController();
        }

        internal void HandleConversationModeInput()
        {
            if (_roomManager != null && _roomManager.IsConversationInputModeTransitionInProgress)
                return;

            if (ResolveEffectiveConversationInputMode() != ConversationInputMode.PushToTalk)
            {
                if (_lastManagedPushToTalkHeld)
                    SetManagedPushToTalkHeld(false);

                ReleaseManagedPushToTalkIfNeeded();
                return;
            }

            EnsureManagedPushToTalkController();
            if (_managedPushToTalkController == null || !_managedPushToTalkController.enabled)
                return;

            // The owner presses and releases the controller itself; reading the key here would fight it.
            if (_pushToTalkInputOwners > 0)
                return;

            bool isHeld = IsPushToTalkHeld();
            if (isHeld == _lastManagedPushToTalkHeld)
                return;

            SetManagedPushToTalkHeld(isHeld);
        }

        private ConversationInputMode ResolveEffectiveConversationInputMode()
        {
            if (_roomManager == null)
                return ConversationInputMode.HandsFree;

            return _roomManager.ActiveConversationInputMode;
        }

        private void EnsureManagedPushToTalkController()
        {
            if (_managedPushToTalkController == null)
            {
                _managedPushToTalkController = gameObject.GetComponent<ConvaiPushToTalkController>();
                if (_managedPushToTalkController == null)
                {
                    _managedPushToTalkController = gameObject.AddComponent<ConvaiPushToTalkController>();
                    _managedPushToTalkControllerAutoCreated = true;
                }
            }

            if (_managedPushToTalkController != null)
                _managedPushToTalkController.enabled = true;
        }

        private void ReleaseManagedPushToTalkIfNeeded()
        {
            if (_managedPushToTalkController == null)
                return;

            if (_lastManagedPushToTalkHeld)
                SetManagedPushToTalkHeld(false);

            if (_managedPushToTalkControllerAutoCreated)
                _managedPushToTalkController.enabled = false;
        }

        private void SetManagedPushToTalkHeld(bool isHeld)
        {
            _lastManagedPushToTalkHeld = isHeld;
            if (_managedPushToTalkController == null || !_managedPushToTalkController.enabled)
                return;

            if (_managedPushToTalkController.SetPressed(isHeld))
                return;

            if (isHeld)
            {
                string blockedReason = string.IsNullOrWhiteSpace(_managedPushToTalkController.BlockedReason)
                    ? "unknown"
                    : _managedPushToTalkController.BlockedReason;
                ConvaiLogger.Debug(
                    $"Push-to-talk press rejected: {blockedReason}",
                    LogCategory.SDK);
            }
        }

        private bool IsPushToTalkHeld()
        {
            _pushToTalkInputReader ??= new ConvaiPushToTalkInputReader(IsFallbackPushToTalkInputHeld);
            return _pushToTalkInputReader.IsHeld(PushToTalkKey);
        }

        /// <summary>
        ///     Keyboard, mouse or gamepad fallback for push-to-talk when no XR controller is driving
        ///     it. The shared helper caches its Input System lookups, so holding the key costs no
        ///     allocation per frame.
        /// </summary>
        private static bool IsFallbackPushToTalkInputHeld(KeyCode keyCode) =>
            ConvaiInputSystem.IsKeyHeld(keyCode);

        private sealed class PushToTalkInputLease : IDisposable
        {
            private ConvaiManager _manager;

            public PushToTalkInputLease(ConvaiManager manager) => _manager = manager;

            public void Dispose()
            {
                ConvaiManager manager = _manager;
                _manager = null;
                // Unity's null check: a destroyed manager has no input to take back.
                if (manager != null) manager.ReturnPushToTalkInput();
            }
        }

        private void InvokeError(string message, Exception ex = null)
        {
            if (!TryGetEventHub(out IEventHub hub))
            {
                ConvaiLogger.Error(message, LogCategory.SDK);
                return;
            }

            hub.Publish(SessionError.Create(
                SessionErrorCodes.ConnectionFailed,
                message,
                exception: ex,
                stage: SessionErrorStage.Runtime));
        }

        /// <summary>Helper to set out param to null and return false.</summary>
        private static bool Out<T>(out T value) where T : class
        {
            value = null;
            return false;
        }
    }
}
