using System;
using Convai.Runtime.Core.Coordinators;
using System.Threading;
using Convai.Runtime.Core.Async;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Turns the player's talk control into presses and releases of the room's push-to-talk. The room owns the
    ///     capture, the release and the wait for the answer; this component chooses the target and reports the
    ///     room's state.
    /// </summary>
    [AddComponentMenu("Convai/Convai Push To Talk Controller")]
    public sealed class ConvaiPushToTalkController : MonoBehaviour, IInjectable<IConvaiSceneServices>, IRoomPttController
    {
        [SerializeField] [Tooltip("Optional explicit manager reference. If omitted, the active ConvaiManager is used.")]
        private ConvaiManager _manager;

        private ConvaiManager _activeManager;

        // Retain Unity lifetime/identity checks; all press commands and observations use the module.
        private ConvaiRoomManager _boundRoom;
        private RoomPushToTalk _ptt;
        public PttState State => _ptt?.PttState ?? PttState.Idle;
        public string ReleaseId => _ptt?.PttReleaseId ?? string.Empty;

        /// <summary>Whether the current error blocks presses until the room reconnects.</summary>
        internal bool ErrorRequiresReconnect => _ptt?.LastPttCommitResult?.ReconnectRequired != false;

        /// <summary>
        ///     Raised on the main thread when the room's <see cref="State" /> changes. When a wait for the answer ends
        ///     without one, the new state is <see cref="PttState.Idle" /> (or <see cref="PttState.Error" />) and
        ///     <see cref="BlockedReason" /> says why, for example <c>bot_turn_timeout</c>.
        /// </summary>
        public event Action<PttState> StateChanged;
        public event Action<PttCommitResult> CommitCompleted;
        public IConvaiOperation<RoomSession> RetryAsync(CancellationToken cancellationToken = default) =>
            _boundRoom != null ? _boundRoom.RetryPttAsync(cancellationToken) :
                ConvaiOperation<RoomSession>.Failed(new InvalidOperationException("The conversation room is unavailable for Push To Talk."));

        private string _activeTargetCharacterId;

        private IEventHub _eventHub;
        private Func<bool> _playerSpeechHeldProviderOverride;
        private Func<ResolvedTurnTakingOptions> _resolvedPolicyProviderOverride;
        private string _resolvedTargetCharacterIdOverride;
        private SubscriptionToken _sessionStateToken;

        // Whether the press now held was made with Press(true). Every accepted press sets it and it is read only
        // while a press is held, so the choice never reaches the next press.
        private bool _keepPressThroughFocusLoss;

        public bool IsPressed { get; private set; }

        /// <summary>Whether a release is being committed or its answer awaited.</summary>
        public bool IsAwaitingTurnCompletion =>
            State is PttState.Draining or PttState.AwaitingCommit or PttState.AwaitingBotTurn;
        public string ActiveTargetCharacterId => _activeTargetCharacterId ?? string.Empty;
        public string BlockedReason { get; private set; } = string.Empty;

        private void OnEnable()
        {
            ConvaiSceneComponents.Register(this);
            TryResolveDependencies();
            SubscribeToEvents();
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            // The room finishes the release, so a disabled controller does not cut off what was said.
            if (IsPressed) Release();
            UnsubscribeFromEvents();
        }

        private void OnDestroy()
        {
            if (_boundRoom != null)
            {
                _ptt.PttStateChanged -= HandlePttStateChanged;
                _ptt.PttCommitCompleted -= HandlePttCommitCompleted;
                _ptt.UnregisterController(this);
            }
        }

        private void OnApplicationFocus(bool focused)
        {
            // A press made with Press(true) is the caller's to end: it sees its control let go without focus.
            if (!focused && IsPressed && !_keepPressThroughFocusLoss) Release();
        }

        private void OnApplicationPause(bool paused) { if (paused && IsPressed) Release(); }

        private void BindPttRoom(ConvaiManager manager)
        {
            if (!manager.TryGetRoomManager(out ConvaiRoomManager room) || room == _boundRoom) return;
            if (_boundRoom != null)
            {
                _ptt.PttStateChanged -= HandlePttStateChanged;
                _ptt.PttCommitCompleted -= HandlePttCommitCompleted;
                _ptt.UnregisterController(this);
            }
            _boundRoom = room;
            _ptt = room.PushToTalk;
            _ptt.PttStateChanged += HandlePttStateChanged;
            _ptt.PttCommitCompleted += HandlePttCommitCompleted;
            _ptt.RegisterController(this);
        }

        private void HandlePttStateChanged(PttState state)
        {
            if (state == PttState.Error)
            {
                BlockedReason = _ptt.PttError;
                if (IsPressed) PublishLocalActivity(false);
                IsPressed = false;
            }
            // The wait for the answer ended; the room names the reason when no answer came. A reset's
            // synthetic Idle (fired after the coordinator is already cleared) carries no reason and must
            // not wipe one already set, for example by an earlier Error or an input-mode change.
            else if (state == PttState.Idle && !string.IsNullOrEmpty(_ptt.PttError))
                BlockedReason = _ptt.PttError;
            StateChanged?.Invoke(state);
        }

        private void HandlePttCommitCompleted(PttCommitResult result) => CommitCompleted?.Invoke(result);

        public bool SetPressed(bool pressed) => pressed ? Press() : Release();

        /// <summary>
        ///     Tells the rest of the SDK, without waiting for the service, that the player is or is
        ///     no longer holding the talk control.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Deliberately not <c>PlayerSpeakingStateChanged</c>: holding the control is not
        ///         speech, and anything that commits a turn, bills, or measures latency must keep
        ///         reading the service's own verdict. This is the hint that lets a character react
        ///         to being addressed at the moment it happens — see
        ///         <see cref="LocalPlayerActivityChanged" />.
        ///     </para>
        /// </remarks>
        private void PublishLocalActivity(bool isActive) =>
            _eventHub?.Publish(LocalPlayerActivityChanged.Create(
                isActive, LocalPlayerActivitySource.PushToTalk));

        internal bool PrepareForConversationInputModeTransition(
            ResolvedTurnTakingOptions nextPolicy,
            string reason)
        {
            if (!EndPressForTransition()) return false;
            ClearActiveTurn(reason);
            _ptt?.ClearCompletedPttTurn();
            return true;
        }

        /// <summary>
        ///     Ends a held press before the route moves. A route change is not an input-mode or connection
        ///     boundary, so a wait for the answer may be kept.
        /// </summary>
        internal bool PrepareForConversationTargetRouting(
            string reason,
            bool preservesCurrentTurnBoundary = false)
        {
            if (!EndPressForTransition()) return false;
            if (!preservesCurrentTurnBoundary) ClearActiveTurn(reason);
            return true;
        }

        /// <summary>
        ///     The room forbade the microphone for the session, or allowed it again. A held press ends the
        ///     way it does under a player-speech hold.
        /// </summary>
        internal bool PrepareForMicrophoneAllowedChange(ResolvedTurnTakingOptions policy, string reason) =>
            PrepareForConversationTargetRouting(reason, preservesCurrentTurnBoundary: true);

        /// <summary>
        ///     Clears the previous character's turn guard only after the authoritative room state
        ///     actually moves. A pre-wire failure therefore leaves the old target's busy state intact.
        /// </summary>
        internal void CommitConversationTargetChange(string reason)
        {
            _ptt?.ClearCompletedPttTurn();
            ClearActiveTurn(reason);
        }

        // A release the room is still committing must finish before the change; a held press is released into it.
        private bool EndPressForTransition()
        {
            if (IsPressed) Release();
            return _ptt?.HasPendingPttRelease != true ||
                   Reject("Push-to-talk is finishing its capture; retry the change after commit.");
        }

        private void ClearActiveTurn(string reason)
        {
            _activeTargetCharacterId = string.Empty;
            BlockedReason = reason ?? string.Empty;
        }

        /// <summary>
        ///     Presses the talk control. The press is released when the application loses focus; the same as
        ///     <see cref="Press(bool)" /> with <c>false</c>.
        /// </summary>
        /// <returns>
        ///     True when the press was accepted; otherwise false, and <see cref="BlockedReason" /> says why.
        /// </returns>
        public bool Press() => Press(false);

        /// <summary>
        ///     Presses the talk control, and says whether this press stays held when the application loses
        ///     focus.
        /// </summary>
        /// <param name="keepThroughFocusLoss">
        ///     False, as <see cref="Press()" />: the press is released when the focus goes, because a key let
        ///     go while another window has the focus is never seen. True only when the caller sees the control
        ///     let go without focus, for example a global hotkey: the caller then ends the press with
        ///     <see cref="Release" />, and nothing else will when the key is let go.
        /// </param>
        /// <remarks>
        ///     <para>
        ///         The choice lasts for this press only and ends with it, however it ends. A press that is
        ///         refused changes nothing, so a second press cannot change the choice of the one that is held.
        ///     </para>
        ///     <para>
        ///         A pause still releases the press, because a paused application captures nothing, and so
        ///         does every other path that ends one: disabling the controller, a player-speech hold, a
        ///         target or input-mode change, a disconnect, or a push-to-talk error. Keeping the press helps
        ///         only while the application keeps running without focus
        ///         (<c>Application.runInBackground</c>); a desktop player that does not run in the background
        ///         pauses when it loses focus, and the press ends there.
        ///     </para>
        ///     <para>
        ///         What the session does without focus is the manager's background policy, not this press.
        ///         The default, <see cref="Convai.Runtime.Core.RuntimeBackgroundPolicy.PauseTimeline" />, does
        ///         not ask for background execution and pauses the characters' audio until the focus returns,
        ///         so an application that talks without focus also sets
        ///         <see cref="Convai.Runtime.Core.RuntimeBackgroundPolicy.ContinueAudibly" /> with
        ///         <see cref="ConvaiManager.SetBackgroundPolicyAsync" />.
        ///     </para>
        /// </remarks>
        /// <returns>
        ///     True when the press was accepted; otherwise false, and <see cref="BlockedReason" /> says why.
        /// </returns>
        public bool Press(bool keepThroughFocusLoss)
        {
            if (!BeginPress()) return false;

            _keepPressThroughFocusLoss = keepThroughFocusLoss;
            return true;
        }

        private bool BeginPress()
        {
            if (!TryResolveDependencies())
                return Reject("Convai runtime services are not available.");

            if (_boundRoom == null)
                return Reject("Push-to-talk needs a ConvaiRoomManager on the ConvaiManager's GameObject.");

            ResolvedTurnTakingOptions policy = ResolveCurrentPolicy();
            if (policy.Mode != ConversationInputMode.PushToTalk)
                return Reject("Push-to-talk is not enabled for the current session.");

            if (!_boundRoom.IsConnected)
                return Reject("Push-to-talk requires an active room connection.");

            if (IsPressed || _ptt.HasPendingPttRelease)
                return Reject("Push-to-talk is finishing the previous capture.");

            // Refused before anything is sent: a press that toggled backend speech recognition on
            // and then found the microphone held would leave the service listening to silence.
            if (IsPlayerSpeechHeld())
                return Reject("Push-to-talk is unavailable while the application is holding the player's speech.");

            // A text-only session has no microphone to open: the press would turn backend speech
            // recognition on and show a held control over nothing captured.
            if (!policy.MicrophoneAllowed)
                return Reject("Push-to-talk is unavailable in a text-only session: the microphone is not allowed.");

            string targetCharacterId = ResolveTargetCharacterId();
            if (string.IsNullOrWhiteSpace(targetCharacterId))
                return Reject("Push-to-talk could not resolve a target character.");

            // A resolvable character id is not readiness. The room can be connected while the
            // character it routes to has not been announced by the service, and speech captured in
            // that window is heard by nobody — the spoken twin of the message the chat field used to
            // swallow.
            ConvaiManager manager = _activeManager;
            if (manager != null && !manager.ConversationAvailability.CanAcceptPlayerInput())
            {
                return Reject(
                    $"'{manager.AddressedCharacter?.CharacterName ?? targetCharacterId}' cannot hear " +
                    $"the player yet ({manager.ConversationAvailability}).");
            }

            _activeTargetCharacterId = targetCharacterId;
            // A room refusal is this press's own reason; PttError may still hold an earlier turn's outcome.
            if (!_ptt.BeginPttCapture(targetCharacterId))
                return Reject(_ptt.PttRefusalReason.Length > 0 ? _ptt.PttRefusalReason :
                    _ptt.PttError.Length > 0 ? _ptt.PttError : "Push-to-talk is waiting for its current turn.");
            IsPressed = true;
            BlockedReason = string.Empty;

            // Earlier and surer than any detector: the player reaching for the talk control is a
            // decision, not a sound to be inferred, and it lands before they have said anything.
            // The character turns to them as they raise the microphone rather than a round trip
            // after they finish the first word.
            PublishLocalActivity(true);
            return true;
        }

        public bool Release()
        {
            if (!TryResolveDependencies() || _boundRoom == null)
                return false;

            if (!IsPressed) return _ptt.HasPendingPttRelease;
            IsPressed = false;
            PublishLocalActivity(false);
            _ptt.ReleasePttCaptureAsync().Forget("Push-to-talk release");
            return true;
        }

        private bool TryResolveDependencies()
        {
            ConvaiManager manager = ResolveManager();
            if (manager == null) return false;

            if (_eventHub == null)
                manager.TryGetEventHub(out _eventHub);

            SubscribeToEvents();
            if (_boundRoom == null) BindPttRoom(manager);

            return _eventHub != null;
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _activeManager = services.Manager;
            if (isActiveAndEnabled) TryResolveDependencies();
        }

        private ConvaiManager ResolveManager() => _manager != null ? _manager : _activeManager;

        private bool IsPlayerSpeechHeld()
        {
            if (_playerSpeechHeldProviderOverride != null)
                return _playerSpeechHeldProviderOverride();

            ConvaiManager manager = ResolveManager();
            return manager != null &&
                   manager.TryGetRoomManager(out ConvaiRoomManager roomManager) &&
                   roomManager.IsPlayerSpeechHeld;
        }

        private ResolvedTurnTakingOptions ResolveCurrentPolicy()
        {
            if (_resolvedPolicyProviderOverride != null)
                return _resolvedPolicyProviderOverride();

            ConvaiManager manager = ResolveManager();
            if (manager != null && manager.TryGetRoomManager(out ConvaiRoomManager roomManager))
                return roomManager.CurrentResolvedTurnTakingOptions;

            return ResolvedTurnTakingOptions.DefaultHandsFree;
        }

        private ConvaiCharacter ResolveTargetCharacter()
        {
            ConvaiManager manager = ResolveManager();
            if (manager == null)
                return null;

            if (manager.AddressedCharacter != null)
                return manager.AddressedCharacter;

            return manager.Characters.Count == 1 ? manager.Characters[0] : null;
        }

        private string ResolveTargetCharacterId()
        {
            if (!string.IsNullOrWhiteSpace(_resolvedTargetCharacterIdOverride))
                return _resolvedTargetCharacterIdOverride;

            return ResolveTargetCharacter()?.CharacterId ?? string.Empty;
        }

        private void SubscribeToEvents()
        {
            if (_eventHub != null && _sessionStateToken == default)
                _sessionStateToken = _eventHub.Subscribe<SessionStateChanged>(HandleSessionStateChanged);
        }

        private void UnsubscribeFromEvents()
        {
            if (_eventHub != null && _sessionStateToken != default) _eventHub.Unsubscribe(_sessionStateToken);
            _sessionStateToken = default;
        }

        // The room ends the release on a disconnect; the held control only has to say it is no longer held.
        // Release() refuses to run once IsPressed is false, so a press cleared quietly here would never be
        // followed by a falling edge.
        private void HandleSessionStateChanged(SessionStateChanged e)
        {
            if (e.NewState is not (SessionState.Disconnected or SessionState.Error)) return;
            if (IsPressed) PublishLocalActivity(false);
            IsPressed = false;
            _activeTargetCharacterId = string.Empty;
        }

        private bool Reject(string reason)
        {
            BlockedReason = reason ?? string.Empty;
            return false;
        }

        internal void InjectForTests(
            ConvaiManager manager,
            IEventHub eventHub,
            Func<ResolvedTurnTakingOptions> resolvedPolicyProvider)
        {
            _manager = manager;
            _eventHub = eventHub;
            _resolvedPolicyProviderOverride = resolvedPolicyProvider;
            SubscribeToEvents();
            BindPttRoom(manager);
        }

        internal void SetTargetCharacterIdForTests(string characterId) =>
            _resolvedTargetCharacterIdOverride = characterId;

        internal void SetPlayerSpeechHeldProviderForTests(Func<bool> playerSpeechHeldProvider) =>
            _playerSpeechHeldProviderOverride = playerSpeechHeldProvider;

        internal bool IsCapturingOrFinalizing => IsPressed || State is PttState.Draining or PttState.AwaitingCommit;
        bool IRoomPttController.IsCapturingOrFinalizing => IsCapturingOrFinalizing;
        bool IRoomPttController.PrepareForConversationInputModeTransition(ResolvedTurnTakingOptions policy, string reason) =>
            PrepareForConversationInputModeTransition(policy, reason);
        bool IRoomPttController.PrepareForConversationTargetRouting(string reason, bool preservesCurrentTurnBoundary) =>
            PrepareForConversationTargetRouting(reason, preservesCurrentTurnBoundary);
        bool IRoomPttController.PrepareForMicrophoneAllowedChange(ResolvedTurnTakingOptions policy, string reason) =>
            PrepareForMicrophoneAllowedChange(policy, reason);
        void IRoomPttController.CommitConversationTargetChange(string reason) => CommitConversationTargetChange(reason);
    }
}
