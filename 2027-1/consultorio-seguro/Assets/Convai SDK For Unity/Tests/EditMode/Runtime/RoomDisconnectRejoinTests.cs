using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A client disconnect ends the session and drops the rejoin room; only an unexpected drop
    ///     keeps it. Exercised through the real manager, coordinator and disconnect adapter.
    /// </summary>
    public class RoomDisconnectRejoinTests
    {
        private const string RoomName = "room-a";
        private readonly List<Object> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object value in _objects)
                if (value != null)
                    Object.DestroyImmediate(value);
            _objects.Clear();
        }

        [Test]
        public async Task RoomManagerDisconnectAsync_ClearsRejoinRoom()
        {
            ConvaiRoomManager manager = CreateConnectedManager();

            await manager.DisconnectAsync().AsTask();

            AssertRoomCleared(manager);
        }

        [Test]
        public async Task ConnectionCoordinatorDisconnectAsync_ClearsRejoinRoom()
        {
            ConvaiRoomManager manager = CreateConnectedManager();

            await manager.ConnectionCoordinator.DisconnectAsync().AsTask();

            AssertRoomCleared(manager);
        }

        [Test]
        public void UnexpectedDisconnect_KeepsRejoinRoom()
        {
            ConvaiRoomManager manager = CreateConnectedManager();

            RaiseUnexpectedDisconnect(manager);

            AssertRoomKept(manager);
        }

        [Test]
        public void UnexpectedDisconnect_AfterSessionEnding_DropsRejoinRoomKeepsResumeId()
        {
            ConvaiRoomManager manager = CreateManager();
            EventHub eventHub = Inject(manager);
            eventHub.Publish(SessionEndingReceived.Create("character-a", "participant-1", "idle_timeout", true,
                "Session ending after 600 seconds of inactivity."));

            RaiseUnexpectedDisconnect(manager);

            AssertRoomCleared(manager);
        }

        [Test]
        public void UnexpectedDisconnect_LongAfterSessionEnding_KeepsRejoinRoom()
        {
            ConvaiRoomManager manager = CreateManager();
            EventHub eventHub = Inject(manager);
            eventHub.Publish(new SessionEndingReceived("character-a", "participant-1", "idle_timeout", true,
                string.Empty, DateTime.UtcNow.AddSeconds(-11)));

            RaiseUnexpectedDisconnect(manager);

            AssertRoomKept(manager);
        }

        [Test]
        public void UnexpectedDisconnect_AfterSessionEndingInRosterRoom_KeepsRejoinRoom()
        {
            ConvaiRoomManager manager = CreateManager();
            var registry = new AgentRegistry();
            EventHub eventHub = Inject(manager, registry);
            registry.Configure(
                new RoomDetails("token", RoomName, "session-1", "wss://room", roomSessionId: "room-session-1"),
                null);
            // In a multi-character room the notice ends one character's session, not the room.
            eventHub.Publish(SessionEndingReceived.Create("character-a", "participant-1", "idle_timeout", true,
                "Session ending after 600 seconds of inactivity."));

            RaiseUnexpectedDisconnect(manager);

            AssertRoomKept(manager);
        }

        [Test]
        public void RoomDeletedByTheServer_DropsRejoinRoomKeepsResumeId()
        {
            ConvaiRoomManager manager = CreateConnectedManager();

            RaiseUnexpectedDisconnect(manager, DisconnectReason.RoomDeleted);

            AssertRoomCleared(manager);
        }

        [Test]
        public void SessionEndThatCannotBeResumed_ForgetsTheResumeId()
        {
            ConvaiRoomManager manager = CreateManager();
            EventHub eventHub = Inject(manager);
            eventHub.Publish(SessionEndingReceived.Create("character-a", "participant-1", "idle_timeout", false,
                "Session ending after 600 seconds of inactivity."));

            RaiseUnexpectedDisconnect(manager);

            ConnectionContext context = GetConnectionContext(manager);
            Assert.IsFalse(context.HasValidRoom);
            Assert.IsFalse(context.CanResumeSession, "the server said this conversation cannot be resumed");
        }

        [Test]
        public void RoomDeletedAfterASessionEndThatCannotBeResumed_ForgetsTheResumeId()
        {
            ConvaiRoomManager manager = CreateManager();
            EventHub eventHub = Inject(manager);
            eventHub.Publish(SessionEndingReceived.Create("character-a", "participant-1", "idle_timeout", false,
                "Session ending after 600 seconds of inactivity."));

            RaiseUnexpectedDisconnect(manager, DisconnectReason.RoomDeleted);

            ConnectionContext context = GetConnectionContext(manager);
            Assert.IsFalse(context.HasValidRoom);
            Assert.IsFalse(context.CanResumeSession, "the notice before the deletion said it cannot be resumed");
        }

        [Test]
        public async Task EarlyReturningClientDisconnect_DoesNotAffectLaterUnexpectedDisconnect()
        {
            ConvaiRoomManager manager = CreateManager();
            await manager.DisconnectAsync().AsTask();
            Assert.IsNull(manager.ConnectionCoordinator, "the disconnect must take the early-return path");

            Inject(manager);
            RaiseUnexpectedDisconnect(manager);

            AssertRoomKept(manager);
        }

        private ConvaiRoomManager CreateConnectedManager()
        {
            ConvaiRoomManager manager = CreateManager();
            Inject(manager);
            return manager;
        }

        private ConvaiRoomManager CreateManager()
        {
            var go = new GameObject("RoomManager");
            _objects.Add(go);
            var manager = go.AddComponent<ConvaiRoomManager>();
            return manager;
        }

        private static EventHub Inject(ConvaiRoomManager manager, AgentRegistry agentRegistry = null)
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var stateMachine = new SessionStateMachine(eventHub, new TestLogger());
            manager.InjectDependencies(TestRoomManagerDependencies.Create(
                eventHub,
                new TestLogger(),
                agentRegistry,
                stateMachine));
            var controller = new TestRoomController(null) { IsConnectedToRoom = false };
            manager.BindConnection(controller);
            Controllers.Add(manager, controller);
            stateMachine.TryTransition(SessionState.Connecting);
            stateMachine.TryTransition(SessionState.Connected);
            SetConnectionContext(manager, new ConnectionContext(
                RoomName, "character-session", "session-1", "character-a", DateTime.UtcNow.AddMinutes(-1), null, null,
                null));
            return eventHub;
        }

        private static void AssertRoomCleared(ConvaiRoomManager manager)
        {
            ConnectionContext context = GetConnectionContext(manager);
            Assert.IsFalse(context.HasValidRoom, "the room must not be kept for a rejoin");
            Assert.AreEqual("character-session", context.CharacterSessionId);
        }

        private static void AssertRoomKept(ConvaiRoomManager manager)
        {
            ConnectionContext context = GetConnectionContext(manager);
            Assert.AreEqual(RoomName, context.RoomName, "an unexpected drop keeps the room for a rejoin");
            Assert.IsTrue(context.IsRoomValidForRejoin(60));
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConvaiRoomManager, TestRoomController>
            Controllers = new();

        private static void RaiseUnexpectedDisconnect(ConvaiRoomManager manager,
            DisconnectReason reason = DisconnectReason.TransportError) =>
            Controllers.GetValue(manager, _ => throw new InvalidOperationException("The manager has no bound controller."))
                .RaiseUnexpectedDisconnect(reason);

        private static ConnectionContext GetConnectionContext(ConvaiRoomManager manager) =>
            manager.ConnectionRuntime.ConnectionContext;

        private static void SetConnectionContext(ConvaiRoomManager manager, ConnectionContext context) =>
            manager.ConnectionRuntime.RecordConnectionSuccess(context);
    }
}
