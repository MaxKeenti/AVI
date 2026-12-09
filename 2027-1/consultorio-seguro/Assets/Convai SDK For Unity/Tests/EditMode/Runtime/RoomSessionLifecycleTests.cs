using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public class RoomSessionLifecycleTests
    {
        [Test]
        public void UpdateSessionState_ForcesInvalidTransition_WhenNeeded()
        {
            var logger = new TestLogger();
            var stateMachine = new SessionStateMachine(new EventHub(new ImmediateUnityScheduler()), logger);
            var lifecycle = new RoomSessionLifecycle(stateMachine, null, logger, () => "session-1");

            lifecycle.UpdateSessionState(SessionState.Connected);

            Assert.AreEqual(SessionState.Connected, stateMachine.CurrentState);
            Assert.IsTrue(logger.WarningMessages.Exists(message => message.Contains("forcing transition")));
        }

        [Test]
        public void RecordConnectionFailure_PublishesSessionError_AndTransitionsState()
        {
            var logger = new TestLogger();
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var stateMachine = new SessionStateMachine(eventHub, logger);
            SessionError? published = null;
            eventHub.Subscribe<SessionError>(evt => published = evt, EventDeliveryPolicy.Immediate);
            var lifecycle = new RoomSessionLifecycle(stateMachine, eventHub, logger, () => "session-42");

            lifecycle.RecordConnectionFailure(ConnectionFailure.Create(
                "connection.failed",
                "boom",
                SessionErrorStage.ConnectApi));

            Assert.AreEqual(SessionState.Error, stateMachine.CurrentState);
            Assert.IsTrue(published.HasValue);
            Assert.AreEqual("connection.failed", published.Value.ErrorCode);
            Assert.AreEqual("boom", published.Value.Message);
            Assert.AreEqual("session-42", published.Value.SessionId);
        }

        /// <summary>
        ///     A session taken away keeps its room, so the next connect can rejoin it.
        /// </summary>
        [Test]
        public void CompleteDisconnectionTracking_KeepsTheRoomForRejoin_WhenTheSessionWasTakenAway()
        {
            var logger = new TestLogger();
            var stateMachine = new SessionStateMachine(new EventHub(new ImmediateUnityScheduler()), logger);
            var lifecycle = new RoomSessionLifecycle(stateMachine, null, logger, () => "session-1");
            lifecycle.UpdateSessionState(SessionState.Connecting);
            lifecycle.UpdateSessionState(SessionState.Connected);
            lifecycle.UpdateSessionState(SessionState.Disconnecting);
            var context = new ConnectionContext("room-a", "character-session", "session-1", "character-a", DateTime.UtcNow.AddMinutes(-1), null, null, null);

            ConnectionContext updated = lifecycle.CompleteDisconnectionTracking(
                context, DisconnectReason.TransportError, true, "Disconnected from room");

            Assert.AreEqual(SessionState.Disconnected, stateMachine.CurrentState);
            Assert.AreEqual("room-a", updated.RoomName, "a dropped session is the one worth rejoining");
            Assert.IsTrue(updated.IsRoomValidForRejoin(60), "and it must still be inside the rejoin window");
            Assert.IsTrue(updated.DisconnectedAtUtc.HasValue);
            Assert.IsTrue(logger.InfoMessages.Exists(message => message.Contains("Disconnected from room")));
        }

        /// <summary>
        ///     A session the client ended lets go of its room, so the next connect gets one of
        ///     its own rather than walking back into the previous character's.
        /// </summary>
        [Test]
        public void CompleteDisconnectionTracking_LetsGoOfTheRoom_WhenTheClientEndedTheSession()
        {
            var logger = new TestLogger();
            var stateMachine = new SessionStateMachine(new EventHub(new ImmediateUnityScheduler()), logger);
            var lifecycle = new RoomSessionLifecycle(stateMachine, null, logger, () => "session-1");
            lifecycle.UpdateSessionState(SessionState.Connecting);
            lifecycle.UpdateSessionState(SessionState.Connected);
            lifecycle.UpdateSessionState(SessionState.Disconnecting);
            var context = new ConnectionContext("room-a", "character-session", "session-1", "character-a", DateTime.UtcNow.AddMinutes(-1), null, null, null);

            ConnectionContext updated = lifecycle.CompleteDisconnectionTracking(
                context, DisconnectReason.ClientInitiated, true, "Disconnected from room");

            Assert.AreEqual(SessionState.Disconnected, stateMachine.CurrentState);
            Assert.IsFalse(updated.HasValidRoom, "the room the client walked out of must not be rejoined");
            Assert.IsFalse(updated.IsRoomValidForRejoin(60));
            Assert.AreEqual(
                "character-session",
                updated.CharacterSessionId,
                "conversation continuity is per character and survives the room being let go");
        }

        /// <summary>
        ///     The server closed the room after session-ending; rejoining it would target a deleted room,
        ///     but the conversation still resumes in a fresh one.
        /// </summary>
        [Test]
        public void CompleteDisconnectionTracking_ServerSessionEnded_DropsRoomKeepsResumeId()
        {
            var logger = new TestLogger();
            var stateMachine = new SessionStateMachine(new EventHub(new ImmediateUnityScheduler()), logger);
            var lifecycle = new RoomSessionLifecycle(stateMachine, null, logger, () => "session-1");
            lifecycle.UpdateSessionState(SessionState.Connecting);
            lifecycle.UpdateSessionState(SessionState.Connected);
            var context = new ConnectionContext("room-a", "character-session", "session-1", "character-a", DateTime.UtcNow.AddMinutes(-1), null, null, null);

            ConnectionContext updated = lifecycle.CompleteDisconnectionTracking(
                context, DisconnectReason.ServerSessionEnded, true, "Server ended the session");

            Assert.AreEqual(SessionState.Disconnected, stateMachine.CurrentState);
            Assert.IsFalse(updated.HasValidRoom);
            Assert.AreEqual("character-session", updated.CharacterSessionId);
        }

        [Test]
        public void HandleStateChanged_ForwardsTheNewState()
        {
            SessionState? forwardedState = null;
            var lifecycle = new RoomSessionLifecycle(null, null, null, () => null,
                state => forwardedState = state);
            SessionStateChanged change = SessionStateChanged.Create(SessionState.Connecting, SessionState.Connected, "session-1");

            lifecycle.HandleStateChanged(change);

            Assert.AreEqual(SessionState.Connected, forwardedState);
        }

        [Test]
        public void PublishOwnershipRebindState_PublishesEvent()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            RoomOwnershipRebindStateChanged? published = null;
            eventHub.Subscribe<RoomOwnershipRebindStateChanged>(evt => published = evt, EventDeliveryPolicy.Immediate);
            var lifecycle = new RoomSessionLifecycle(null, eventHub, null, () => "session-1");

            lifecycle.PublishOwnershipRebindState(
                RoomOwnershipRebindStatus.PendingReconnect,
                true,
                SessionState.Connected,
                "char-a",
                "char-b");

            Assert.IsTrue(published.HasValue);
            Assert.AreEqual(RoomOwnershipRebindStatus.PendingReconnect, published.Value.Outcome);
            Assert.IsTrue(published.Value.HasPendingReconnect);
            Assert.AreEqual("char-a", published.Value.ActiveCharacterId);
            Assert.AreEqual("char-b", published.Value.RequestedCharacterId);
        }
    }
}
