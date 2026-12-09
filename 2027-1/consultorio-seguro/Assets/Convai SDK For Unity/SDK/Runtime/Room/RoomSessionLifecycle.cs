using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Room
{
    internal sealed class RoomSessionLifecycle
    {
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly Action<SessionState> _onConnectionStateChanged;
        private readonly Func<string> _sessionIdProvider;
        private readonly ISessionStateMachine _sessionStateMachine;

        public RoomSessionLifecycle(
            ISessionStateMachine sessionStateMachine,
            IEventHub eventHub,
            ILogger logger,
            Func<string> sessionIdProvider,
            Action<SessionState> onConnectionStateChanged = null)
        {
            _sessionStateMachine = sessionStateMachine;
            _eventHub = eventHub;
            _logger = logger.WithSource("ConvaiRoomManager", LogCategory.Transport);
            _sessionIdProvider = sessionIdProvider ?? throw new ArgumentNullException(nameof(sessionIdProvider));
            _onConnectionStateChanged = onConnectionStateChanged;
        }

        public void UpdateSessionState(SessionState newState, SessionError? error = null)
        {
            if (_sessionStateMachine == null)
            {
                _logger?.Warning("Session state machine not initialized; skipping state update.");
                return;
            }

            string sessionId = _sessionIdProvider();
            if (_sessionStateMachine.TryTransition(newState, sessionId, error))
                return;

            if (_logger?.IsEnabled(LogLevel.Warning) == true)
                _logger?.Warning($"Invalid transition to {newState}; forcing transition.");
            _sessionStateMachine.ForceTransition(newState, sessionId, error);
        }

        public SessionError RecordConnectionFailure(ConnectionFailure failure)
        {
            var sessionError = failure.ToSessionError(_sessionIdProvider());
            UpdateSessionState(SessionState.Error, sessionError);
            _eventHub?.Publish(sessionError);
            return sessionError;
        }

        public RoomOwnershipRebindStateChanged PublishOwnershipRebindState(
            RoomOwnershipRebindStatus outcome,
            bool hasPendingReconnect,
            SessionState sessionState,
            string activeCharacterId,
            string requestedCharacterId)
        {
            var stateChanged = RoomOwnershipRebindStateChanged.Create(
                outcome,
                hasPendingReconnect,
                sessionState,
                activeCharacterId,
                requestedCharacterId);
            _eventHub?.Publish(stateChanged);
            return stateChanged;
        }

        /// <summary>
        ///     Publishes a live roster edit so a game can react to it without polling the room.
        /// </summary>
        /// <remarks>
        ///     Refusals go out on the same event as successes. A character that silently never joins
        ///     is indistinguishable from a scene fault, and the Console line saying why is not
        ///     something a build can act on.
        /// </remarks>
        public RoomRosterChanged PublishRosterChanged(
            RoomRosterChange change,
            string membershipId,
            string characterId,
            string characterName,
            int rosterSize,
            string reason = null)
        {
            var rosterChanged = RoomRosterChanged.Create(
                change,
                membershipId,
                characterId,
                characterName,
                rosterSize,
                reason);
            _eventHub?.Publish(rosterChanged);
            return rosterChanged;
        }

        /// <summary>
        ///     Settles the connection context for a session that has ended. A client-initiated
        ///     disconnect, a room the server closed after <c>session-ending</c>, and a room the server
        ///     deleted drop the room so the next connect starts fresh; the character session id stays, so
        ///     the conversation still resumes. Any other reason keeps the room for a rejoin within the
        ///     TTL; drops the SDK cannot explain arrive here as <see cref="DisconnectReason.TransportError" />.
        /// </summary>
        public ConnectionContext CompleteDisconnectionTracking(
            ConnectionContext connectionContext,
            DisconnectReason reason,
            bool updateSessionState,
            string completionMessage)
        {
            if (updateSessionState)
                UpdateSessionState(SessionState.Disconnected);

            ConnectionContext updatedContext = connectionContext ?? ConnectionContext.Empty;
            if (updatedContext.HasValidRoom)
            {
                updatedContext = reason is DisconnectReason.ClientInitiated or DisconnectReason.ServerSessionEnded
                    or DisconnectReason.RoomDeleted
                    ? updatedContext.WithoutRoom()
                    : updatedContext.WithDisconnection(DateTime.UtcNow);
            }

            if (_logger?.IsEnabled(LogLevel.Info) == true)
                _logger?.Info($"{completionMessage}");
            return updatedContext;
        }

        public void HandleStateChanged(SessionStateChanged stateChanged) =>
            _onConnectionStateChanged?.Invoke(stateChanged.NewState);
    }
}
