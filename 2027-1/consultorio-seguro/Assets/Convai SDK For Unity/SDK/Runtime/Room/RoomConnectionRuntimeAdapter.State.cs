using System;
using System.Collections.Generic;
using Convai.Runtime.Components;
using Convai.CoreApi;
using Convai.Runtime.Configuration;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using ISessionPersistence = Convai.Domain.Abstractions.ISessionPersistence;

namespace Convai.Runtime.Room
{
    internal sealed partial class RoomConnectionRuntimeAdapter
    {
        private readonly RoomConnectionSettings _settings;
        private readonly RoomConnectionHost _host;
        private ISessionStateMachine _sessionStateMachine;
        private IEventHub _eventHub;
        private SubscriptionToken _stateSubscription;
        private ISessionPersistence _sessionPersistence;
        private ICredentialProvider _credentialProvider;
        private IEndUserIdentityProvider _endUserIdentityProvider;
        private IEndUserMetadataProvider _endUserMetadataProvider;
        private RoomDisconnectRuntimeAdapter _disconnectRuntimeAdapter;
        private IConvaiRoomController _controller;
        private IConvaiCharacterAgent _activeCharacter;
        private IReadOnlyList<IConvaiCharacterAgent> _characters;
        private PlayerSessionAdapter _playerSession;
        private AudioTrackManager _audioTracks;
        private TurnTakingOptions _sessionTurnTakingSourceOptions;
        private ResolvedTurnTakingOptions _currentResolvedTurnTakingOptions = ResolvedTurnTakingOptions.DefaultHandsFree;
        private bool _hasConnectedSessionTurnTakingState;
        private bool _connectedRequestedBeforeRoomConnected;
        private bool _roomConnectionRecorded;
        private bool? _microphoneAllowedChoice;
        private bool _disposed;

        public RoomConnectionRuntimeAdapter(RoomConnectionSettings settings,
            IConvaiRoomManagerDependencies dependencies = null, RoomConnectionHost host = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _host = host ?? new RoomConnectionHost();
            Initialize(dependencies);
        }

        internal void Initialize(IConvaiRoomManagerDependencies dependencies)
        {
            if (_stateSubscription != default) _eventHub.Unsubscribe(_stateSubscription);
            _stateSubscription = default;
            ConnectionContext = ConnectionContext.Empty;
            ConnectAttemptCount = 0;
            ReconnectCount = 0;
            LastSessionErrorCode = null;
            LastSessionErrorMessage = null;
            LastSuccessfulConnectionUtc = null;
            HasStarted = false;
            _startCompletedTcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            _connectionStateTcs = null;
            _lastSuccessfulIdentityScope = null;
            _characterIdentityScopes.Clear();
            _characterSessionReferences.Clear();
            _sessionIdentityScopes.Clear();
            _sessionCharacterReferences.Clear();
            _savedSessionKeys.Clear();
            _undeliveredInitialDynamicInfoWarnings.Clear();
            ConnectedGroupConversation = null;
            ConnectingGroupConversation = null;
            _agentRegistry = dependencies?.AgentRegistry ?? new AgentRegistry();
            _eventHub = dependencies?.EventHub;
            _sessionStateMachine = dependencies?.SessionStateMachine;
            _sessionPersistence = dependencies?.SessionPersistence;
            _credentialProvider = dependencies?.CredentialProvider;
            _endUserIdentityProvider = dependencies?.EndUserIdentityProvider;
            _endUserMetadataProvider = dependencies?.EndUserMetadataProvider;
            _logger = dependencies?.Logger.WithSource(nameof(RoomConnectionRuntimeAdapter), LogCategory.Transport);
            ReconnectPolicy = _settings.ReconnectPolicy ?? ReconnectPolicy.Default;
            SessionLifecycle = dependencies == null ? null :
                new RoomSessionLifecycle(_sessionStateMachine, _eventHub, dependencies.Logger,
                    () => _controller?.SessionID);
            _disconnectRuntimeAdapter = new RoomDisconnectRuntimeAdapter(
                () => _audioTracks, () => _controller, UpdateSessionState, CompleteDisconnectionTracking,
                _host.ResetBargeIn, dependencies?.Logger);
            if (_eventHub != null)
                _stateSubscription = _eventHub.Subscribe<SessionStateChanged>(NotifyStateChanged);
        }

        internal RoomSessionLifecycle SessionLifecycle { get; private set; }
        internal RoomDisconnectRuntimeAdapter DisconnectRuntime => _disconnectRuntimeAdapter;
        internal ConnectionContext ConnectionContext { get; private set; } = ConnectionContext.Empty;
        internal ReconnectPolicy ReconnectPolicy { get; private set; } = ReconnectPolicy.Default;
        internal int ConnectAttemptCount { get; private set; }
        internal int ReconnectCount { get; private set; }
        internal string LastSessionErrorCode { get; private set; }
        internal string LastSessionErrorMessage { get; private set; }
        internal DateTime? LastSuccessfulConnectionUtc { get; private set; }
        internal IGroupConversationConnectSource GroupConversationSource { get; set; }
        internal ResolvedTurnTakingOptions CurrentResolvedTurnTakingOptions =>
            _currentResolvedTurnTakingOptions ?? ResolvedTurnTakingOptions.DefaultHandsFree;
        internal TurnTakingOptions SessionTurnTakingSourceOptions => _sessionTurnTakingSourceOptions?.Clone();
        internal bool HasConnectedSessionTurnTakingState => _hasConnectedSessionTurnTakingState;
        internal ConversationInputMode ActiveConversationInputMode => _hasConnectedSessionTurnTakingState
            ? CurrentResolvedTurnTakingOptions.Mode : _settings.TurnTakingOptions.Mode;
        internal bool IsMicrophoneAllowed => _microphoneAllowedChoice ??
            (_sessionTurnTakingSourceOptions != null ? CurrentResolvedTurnTakingOptions.MicrophoneAllowed
                : _settings.ConfiguredMicrophoneAllowed);

        internal void Bind(IConvaiRoomController controller, IConvaiCharacterAgent activeCharacter,
            IReadOnlyList<IConvaiCharacterAgent> characters, PlayerSessionAdapter playerSession = null,
            AudioTrackManager audioTracks = null)
        {
            _controller = controller;
            _activeCharacter = activeCharacter;
            _characters = characters;
            _playerSession = playerSession;
            _audioTracks = audioTracks;
        }

        internal void SetEndUserContextProviders(IEndUserIdentityProvider identity, IEndUserMetadataProvider metadata)
        {
            _endUserIdentityProvider = identity;
            _endUserMetadataProvider = metadata;
        }

        internal void SetReconnectPolicy(ReconnectPolicy policy) => ReconnectPolicy = policy ?? ReconnectPolicy.Default;
        internal void ResetConnectionContext() => ConnectionContext = ConnectionContext.Empty;
        internal void ClearActiveGroupConversation() => ActiveGroupConversationRequest = null;

        internal void ForgetResumableSession(string characterId)
        {
            ConnectionContext = (ConnectionContext ?? ConnectionContext.Empty).WithoutResume();
            ForgetSavedSession(characterId);
            if (_characters == null) return;
            foreach (IConvaiCharacterAgent character in _characters)
                if (character is Components.ConvaiCharacter concrete &&
                    string.Equals(concrete.CharacterId, characterId, StringComparison.Ordinal))
                    concrete.ClearCurrentCharacterSessionId();
        }

        internal void SetMicrophoneAllowed(bool allowed)
        {
            _microphoneAllowedChoice = allowed;
            _currentResolvedTurnTakingOptions = ApplyMicrophoneAllowedChoice(_currentResolvedTurnTakingOptions);
        }

        private ResolvedTurnTakingOptions ApplyMicrophoneAllowedChoice(ResolvedTurnTakingOptions options)
        {
            options ??= ResolvedTurnTakingOptions.DefaultHandsFree;
            return _microphoneAllowedChoice is bool allowed ? options.WithMicrophoneAllowed(allowed) : options;
        }

        private void RaiseMicrophoneAllowedChangedIfNeeded(bool previous)
        {
            bool current = IsMicrophoneAllowed;
            if (previous != current) _host.MicrophoneAllowedChanged(current);
        }

        // Exposes whether this caller is inside the waiter's critical section, without exposing the lock.
        internal bool IsConnectionStateLockHeld => System.Threading.Monitor.IsEntered(_connectionStateLock);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_stateSubscription != default) _eventHub.Unsubscribe(_stateSubscription);
        }

        internal void UpdateSessionState(SessionState newState, SessionError? error = null)
        {
            // A connect takes the room back from the offline simulator before anything routes through its session.
            if (newState == SessionState.Connecting) _host.Connecting();

            // Recovery marks the room unavailable synchronously before the disconnect adapter gets
            // past microphone teardown. The adapter then asks for the same state; do not force and
            // republish an invalid Disconnecting -> Disconnecting transition.
            if (CurrentState == newState && error == null) return;

            if (newState != SessionState.Connected)
            {
                SessionLifecycle?.UpdateSessionState(newState, error);
                return;
            }

            // The character can be ready before the room is: a WebGL player can take bot-ready off
            // the data channel before its connect coroutine has seen the room connected. Connected
            // listeners read IsConnected and CurrentRoom (the vision publisher schedules its publish
            // on this notification), so the transition waits for RecordConnectionSuccess, which a
            // connection attempt that succeeds reaches once its room is connected. Only until then:
            // a transport that reconnects after its room was recorded reports IsConnected false for
            // a moment, and nothing here listens for its return to apply a held request from, so a
            // request made in that moment is announced at once.
            if (!IsConnected && !_roomConnectionRecorded)
            {
                _connectedRequestedBeforeRoomConnected = true;
                ConvaiLogger.Debug(
                    "The character is ready before the room is connected; Connected is announced once it is.",
                    LogCategory.SDK);
                return;
            }

            _connectedRequestedBeforeRoomConnected = false;

            // Every Connected notification fans out from the transition below: event hub
            // subscribers in subscription order, and through the coordinator OnSessionStateChanged
            // and Connected. Any of them may answer with SetConversationInputModeAsync, which is
            // refused until the prepared turn-taking state is live, so promote it before anyone is
            // told. This is the only place a Connected transition is requested.
            ConversationInputMode previousMode = ActiveConversationInputMode;
            _hasConnectedSessionTurnTakingState = _sessionTurnTakingSourceOptions != null;
            ConversationInputMode sessionMode = ActiveConversationInputMode;
            SessionLifecycle?.UpdateSessionState(newState, error);

            // Announce the session's mode only after the transition, so its handlers can switch it
            // too. A Connected listener that already switched the mode has announced the new one.
            if (ActiveConversationInputMode == sessionMode)
                RaiseConversationInputModeChangedIfNeeded(previousMode, sessionMode);
        }

        /// <summary>
        ///     The group conversation this room was created for: set when a group-mode connect succeeds,
        ///     null outside group mode and after the room disconnects.
        /// </summary>
        internal GroupConversationConnectRequest ActiveGroupConversationRequest { get; set; }

        internal void RecordConnectionSuccess(ConnectionContext connectionContext)
        {
            _host.ResetConnectionEffects();
            ActiveGroupConversationRequest = ConnectedGroupConversation;
            _host.ObserveConnectedRoom();
            LastSessionErrorCode = null;
            LastSessionErrorMessage = null;
            LastSuccessfulConnectionUtc = DateTime.UtcNow;
            ConnectionContext = connectionContext ?? ConnectionContext.Empty;
            _host.RequestMicrophoneStart();

            _roomConnectionRecorded = true;
            if (_connectedRequestedBeforeRoomConnected)
            {
                // The character was ready first (see UpdateSessionState); the room now is too.
                try
                {
                    UpdateSessionState(SessionState.Connected);
                }
                catch (Exception exception)
                {
                    // The event hub keeps what listeners of the transition itself throw away from this
                    // call; what reaches here is a ConversationInputModeChanged handler. The room is
                    // connected, and the caller would otherwise record this connection as failed.
                    ConvaiLogger.Error(
                        $"Announcing the connected session threw ({exception.GetType().Name}).",
                        LogCategory.SDK);
                }
            }
            // Last, once the connection is fully recorded: it sends client-ready and notifies listeners.
            _host.StartGroupConversation();
        }

        internal void RecordConnectionFailure(ConnectionFailure failure)
        {
            ActiveGroupConversationRequest = null;
            _host.ConnectionFailed(failure);
            ClearActiveSessionTurnTakingState();
            LastSessionErrorCode = failure.Code;
            LastSessionErrorMessage = failure.Message;
            SessionLifecycle?.RecordConnectionFailure(failure);
        }

        internal void CompleteDisconnectionTracking(
            DisconnectReason reason,
            bool updateSessionState,
            string completionMessage)
        {
            _host.Disconnected();
            _host.ResetConnectionEffects();
            ClearActiveSessionTurnTakingState();
            ConnectionContext = SessionLifecycle?.CompleteDisconnectionTracking(
                ConnectionContext,
                reason,
                updateSessionState,
                completionMessage) ?? ConnectionContext.Empty;
        }

        // Every assignment of the resolved options goes through ApplyMicrophoneAllowedChoice, so a choice made
        // with SetMicrophoneAllowed holds for the whole session, across input mode switches too, and every
        // reader of the options (publishing, automatic start, push-to-talk, voice processing) sees one answer.
        internal void SetCurrentResolvedTurnTakingOptions(ResolvedTurnTakingOptions options)
        {
            bool previousAllowed = IsMicrophoneAllowed;
            _currentResolvedTurnTakingOptions = ApplyMicrophoneAllowedChoice(options);
            RaiseMicrophoneAllowedChangedIfNeeded(previousAllowed);
        }

        internal void PrepareSessionTurnTakingState(
            TurnTakingOptions sourceOptions,
            ResolvedTurnTakingOptions resolvedOptions)
        {
            bool previousAllowed = IsMicrophoneAllowed;
            _sessionTurnTakingSourceOptions = sourceOptions?.Clone();
            _currentResolvedTurnTakingOptions = ApplyMicrophoneAllowedChoice(resolvedOptions);

            // The connection starts with these options now: begin the voice-processing switch the automatic
            // microphone start will need, so it overlaps the connection instead of following it.
            _host.PrepareVoiceProcessing(_currentResolvedTurnTakingOptions);
            RaiseMicrophoneAllowedChangedIfNeeded(previousAllowed);
        }

        internal void UpdateConnectedSessionTurnTakingState(
            TurnTakingOptions sourceOptions,
            ResolvedTurnTakingOptions resolvedOptions)
        {
            ConversationInputMode previousMode = ActiveConversationInputMode;
            bool previousAllowed = IsMicrophoneAllowed;
            _sessionTurnTakingSourceOptions = sourceOptions?.Clone();
            _currentResolvedTurnTakingOptions = ApplyMicrophoneAllowedChoice(resolvedOptions);
            _hasConnectedSessionTurnTakingState = _sessionTurnTakingSourceOptions != null;
            RaiseConversationInputModeChangedIfNeeded(previousMode, ActiveConversationInputMode);
            RaiseMicrophoneAllowedChangedIfNeeded(previousAllowed);
        }

        internal void ClearActiveSessionTurnTakingState()
        {
            // Failure, cancellation, disconnect and error all end here; the session no longer needs the switch.
            _host.ReleaseVoiceProcessing();
            ConversationInputMode previousMode = ActiveConversationInputMode;
            bool previousAllowed = IsMicrophoneAllowed;
            // A runtime choice about the microphone belongs to the session it was made for; the next one
            // starts from its own policy. A choice made while no session exists is still waiting for its
            // session: clearing a failed room before the next connect must not drop it.
            if (_sessionTurnTakingSourceOptions != null)
                _microphoneAllowedChoice = null;
            _sessionTurnTakingSourceOptions = null;
            _hasConnectedSessionTurnTakingState = false;
            _currentResolvedTurnTakingOptions =
                ApplyMicrophoneAllowedChoice(ResolvedTurnTakingOptions.DefaultHandsFree);
            RaiseConversationInputModeChangedIfNeeded(previousMode, ActiveConversationInputMode);
            RaiseMicrophoneAllowedChangedIfNeeded(previousAllowed);
        }

        private void RaiseConversationInputModeChangedIfNeeded(
            ConversationInputMode previousMode,
            ConversationInputMode nextMode)
        {
            if (previousMode == nextMode)
                return;

            _host.ConversationInputModeChanged(nextMode);
        }

        public void NotifyStateChanged(SessionStateChanged stateChanged)
        {
            SignalConnectionStateWaiters(stateChanged.NewState);
            ConvaiLogger.Debug(
                $"Session lifecycle transition: {DescribeSessionState(stateChanged.OldState)} -> {DescribeSessionState(stateChanged.NewState)}",
                LogCategory.SDK);
            if (stateChanged.NewState != SessionState.Connected)
            {
                _roomConnectionRecorded = false;
                _connectedRequestedBeforeRoomConnected = false;
            }
            _host.StateChanged(stateChanged);
            if (stateChanged.NewState is SessionState.Disconnected or SessionState.Error)
                ClearActiveSessionTurnTakingState();
            StateChanged?.Invoke(stateChanged);
        }

        private static string DescribeSessionState(SessionState state) => state switch
        {
            SessionState.Connecting => "transport connecting",
            SessionState.Connected => "character ready",
            SessionState.Reconnecting => "transport reconnecting",
            SessionState.Disconnecting => "disconnecting",
            SessionState.Disconnected => "disconnected",
            SessionState.Error => "error",
            _ => state.ToString()
        };

    }
}
