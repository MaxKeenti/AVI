using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.GroupConversation.Simulation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>The rehearsal simulator stays out of the way of a live room's conversation.</summary>
    public class ConvaiGroupConversationSimulatorTests
    {
        private readonly List<GameObject> _spawned = new();
        private ConvaiSceneServices _services;
        private ConvaiGroupConversation _group;
        private ConvaiGroupConversationSimulator _simulator;
        private GroupConversationSession _roomSession;

        [SetUp]
        public void SetUp()
        {
            ConvaiGroupConversation.ResetStatics();
            _group = null;
            _simulator = null;
            _roomSession = null;
        }

        [TearDown]
        public void TearDown()
        {
            // Edit Mode runs no lifecycle callbacks, so the statics are released by hand.
            if (_simulator != null) Invoke(_simulator, "OnDisable");
            if (_group != null) Invoke(_group, "OnDisable");
            foreach (GameObject go in _spawned)
                if (go != null)
                    Object.DestroyImmediate(go);
            _spawned.Clear();
            _roomSession?.Dispose();
            ConvaiSceneComponents.Detach(_services);
            _services = null;
            ConvaiGroupConversation.ResetStatics();
        }

        [Test]
        public void SimulatedMembershipIdsDifferFromCharacterIds_AndAuthoredStarterUsesItsSeat()
        {
            ConvaiCharacter elena = NewCharacter("backend-elena", "Elena");
            ConvaiCharacter adrian = NewCharacter("backend-adrian", "Adrian");
            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            _group.DriveGaze = false;
            _group.SceneBrief = "Two coworkers discuss the shift.";
            _group.Topics = new[] { new GroupConversationTopicSettings
                { Id = "shift", Text = "The next shift", Starter = elena } };
            Invoke(_group, "OnEnable");
            _simulator = Spawn("SimulatorTests_Simulator").AddComponent<ConvaiGroupConversationSimulator>();
            MethodInfo start = typeof(ConvaiGroupConversationSimulator).GetMethod("TryStartSimulation",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsTrue((bool)start.Invoke(_simulator, null));
            GroupConversationSession session = _group.Session;
            Assert.That(session.Members, Has.Count.EqualTo(2));
            Assert.That(session.Members.Select(member => member.MembershipId), Is.Unique);
            foreach (GroupMember member in session.Members) Assert.AreNotEqual(member.CharacterId, member.MembershipId);
            Assert.IsTrue(session.TryGetMembershipId(elena, out string elenaSeat));
            Assert.IsTrue(session.TryGetMembershipId(adrian, out string adrianSeat));
            var lines = new List<ConversationLine>();
            session.LineStarted += lines.Add;
            _ = session.SendSpatialUpdateAsync(new SpatialSnapshot(null, new[]
            {
                new SpatialCharacter(elenaSeat, 4f, 1f, true),
                new SpatialCharacter(adrianSeat, 2f, 1f, true)
            }));
            var queue = GetField<Queue<RTVISendMessageBase>>(_simulator, "_outbound");
            var server = GetField<SimulatedGroupConversationServer>(_simulator, "_server");
            while (queue.Count > 0) server.Receive(queue.Dequeue());

            Assert.That(lines, Has.Count.EqualTo(1));
            Assert.AreEqual(elenaSeat, lines[0].SpeakerMembershipId,
                "the authored character maps to its synthetic seat, even though another member is closer");
        }

        [Test]
        public void StopSimulation_EndsEveryStartedLineBeforeDetaching()
        {
            NewCharacter("backend-elena", "Elena");
            NewCharacter("backend-adrian", "Adrian");
            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            _group.DriveGaze = false;
            _group.SceneBrief = "Two coworkers discuss the shift.";
            Invoke(_group, "OnEnable");
            _simulator = Spawn("SimulatorTests_Simulator").AddComponent<ConvaiGroupConversationSimulator>();
            MethodInfo start = typeof(ConvaiGroupConversationSimulator).GetMethod("TryStartSimulation",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsTrue((bool)start.Invoke(_simulator, null));
            var started = new List<GroupConversationLine>();
            var ended = new List<GroupConversationLine>();
            var order = new List<string>();
            _group.LineStarted += started.Add;
            _group.LineEnded += line => { ended.Add(line); order.Add("ended"); };
            _group.SessionChanged += session => { if (session == null) order.Add("detached"); };
            _ = _group.Session.SendSpatialUpdateAsync(new SpatialSnapshot(null,
                _group.Session.Members.Select(member => new SpatialCharacter(member.MembershipId, 2f, 1f, true)).ToArray()));
            var queue = GetField<Queue<RTVISendMessageBase>>(_simulator, "_outbound");
            var server = GetField<SimulatedGroupConversationServer>(_simulator, "_server");
            while (queue.Count > 0) server.Receive(queue.Dequeue());
            Assert.That(started, Has.Count.EqualTo(1));
            Assert.That(ended, Is.Empty);

            Invoke(_simulator, "OnDisable");
            Invoke(_simulator, "OnDisable");

            Assert.That(ended, Has.Count.EqualTo(1));
            Assert.AreEqual(started[0].LineId, ended[0].LineId);
            Assert.IsTrue(ended[0].HasEnded);
            Assert.That(order, Is.EqualTo(new[] { "ended", "detached" }));
            Assert.IsNull(_group.Session);
        }

        [Test]
        public void StaticReset_RemovesThePreviousSessionDriver()
        {
            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            _group.DriveGaze = false;
            Invoke(_group, "OnEnable");
            Assert.AreSame(_group, ConvaiGroupConversation.Active);
            ConvaiGroupConversation.ResetStatics();
            Assert.IsNull(ConvaiGroupConversation.Active);
            Invoke(_group, "OnEnable");
            Assert.AreSame(_group, ConvaiGroupConversation.Active,
                "a new enable can establish ownership after a domain-reload-disabled reset");
        }

        [Test]
        public void Update_WhileTheRoomReconnects_LeavesTheRoomsConversationAttached()
        {
            ConvaiCharacter elena = NewCharacter("char-elena", "Elena");
            ConvaiCharacter adrian = NewCharacter("char-adrian", "Adrian");

            // A reconnecting transport: not connected, but the room's conversation has not ended.
            ConvaiRoomManager room = Spawn("SimulatorTests_Room").AddComponent<ConvaiRoomManager>();
            ConvaiManager manager = Spawn("SimulatorTests_Manager").AddComponent<ConvaiManager>();
            SetField(manager, "_roomManager", room);
            _services = new ConvaiSceneServices(manager);
            ConvaiSceneComponents.Attach(_services);
            _roomSession = new GroupConversationSession("room-1", new[]
            {
                new GroupMember("m-elena", "char-elena", elena),
                new GroupMember("m-adrian", "char-adrian", adrian)
            }, new RecordingGroupSender(), new RecordingGroupAudio(), null);
            typeof(ConvaiRoomManager)
                .GetProperty(nameof(ConvaiRoomManager.GroupConversationSession),
                    BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(room, _roomSession);
            Assert.IsFalse(manager.IsConnected);

            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            SetField(_group, "_driveGaze", false);
            Invoke(_group, "OnEnable");
            Assert.AreSame(_roomSession, _group.Session, "the component follows the room's conversation");

            _simulator = Spawn("SimulatorTests_Simulator").AddComponent<ConvaiGroupConversationSimulator>();
            Invoke(_simulator, "OnEnable");
            Invoke(_simulator, "Update");

            Assert.IsFalse(_simulator.enabled, "a room with a live conversation counts as online");
            Assert.AreSame(_roomSession, _group.Session, "the simulator must not replace the room's conversation");
        }

        [Test]
        public void Start_WithAnOfflineRoom_MakesTheSimulatedSessionTheRooms_UntilTheRoomLetsGo()
        {
            NewCharacter("char-elena", "Elena");
            NewCharacter("char-adrian", "Adrian");
            ConvaiRoomManager room = Spawn("SimulatorTests_Room").AddComponent<ConvaiRoomManager>();
            ConvaiManager manager = Spawn("SimulatorTests_Manager").AddComponent<ConvaiManager>();
            SetField(manager, "_roomManager", room);
            _services = new ConvaiSceneServices(manager);
            ConvaiSceneComponents.Attach(_services);
            var roomSessions = new List<GroupConversationSession>();
            room.GroupConversationSessionChanged += roomSessions.Add;

            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            SetField(_group, "_driveGaze", false);
            _group.SceneBrief = "Two coworkers discuss the shift.";
            Invoke(_group, "OnEnable");
            _simulator = Spawn("SimulatorTests_Simulator").AddComponent<ConvaiGroupConversationSimulator>();
            Invoke(_simulator, "OnEnable");
            Assert.IsTrue((bool)typeof(ConvaiGroupConversationSimulator).GetMethod("TryStartSimulation",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_simulator, null));

            GroupConversationSession simulated = _group.Session;
            Assert.IsNotNull(simulated);
            Assert.AreSame(simulated, room.GroupConversationSession, "offline, the simulated session is the room's");
            Assert.That(roomSessions, Is.EqualTo(new[] { simulated }));

            // A connect or a disconnect ends the room's conversation, the simulated one included.
            room.EndGroupConversationSession();
            Assert.IsNull(room.GroupConversationSession);
            Assert.That(roomSessions, Is.EqualTo(new[] { simulated, null }));

            Invoke(_simulator, "Update");
            Assert.IsFalse(_simulator.enabled, "the simulation stops once the room lets go of its session");
            Invoke(_simulator, "OnDisable");
            Assert.IsNull(_group.Session);
        }

        [Test]
        public void PressMembership_IsTheManagersAddressedCharacter_ElseTheFirstMember()
        {
            NewCharacter("char-adrian", "Adrian");
            ConvaiCharacter elena = NewCharacter("char-elena", "Elena");
            _group = Spawn("SimulatorTests_Group").AddComponent<ConvaiGroupConversation>();
            SetField(_group, "_driveGaze", false);
            _group.SceneBrief = "Two coworkers discuss the shift.";
            Invoke(_group, "OnEnable");
            _simulator = Spawn("SimulatorTests_Simulator").AddComponent<ConvaiGroupConversationSimulator>();
            Assert.IsTrue((bool)typeof(ConvaiGroupConversationSimulator).GetMethod("TryStartSimulation",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_simulator, null));
            GroupConversationSession session = _group.Session;
            Assert.IsTrue(session.TryGetMembershipId(elena, out string elenaSeat));
            Assert.AreNotEqual(elenaSeat, session.Members[0].MembershipId, "the roster is in name order");

            ConvaiManager manager = Spawn("SimulatorTests_Manager").AddComponent<ConvaiManager>();
            SetField(manager, "_lookedAtCharacter", elena);
            Assert.AreSame(elena, manager.AddressedCharacter);
            Assert.AreEqual(elenaSeat, _simulator.ResolvePressMembership(manager));

            SetField(manager, "_lookedAtCharacter", null);
            Assert.AreEqual(session.Members[0].MembershipId, _simulator.ResolvePressMembership(manager));
            Assert.AreEqual(session.Members[0].MembershipId, _simulator.ResolvePressMembership(null));
        }

        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            _spawned.Add(go);
            return go;
        }

        private ConvaiCharacter NewCharacter(string characterId, string characterName)
        {
            var character = Spawn($"SimulatorTests_{characterName}").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", characterId);
            SetField(character, "_characterName", characterName);
            return character;
        }

        private static void Invoke(object target, string method)
        {
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(info, $"expected {method} on {target.GetType().Name}");
            info.Invoke(target, null);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            field.SetValue(target, value);
        }

        private static T GetField<T>(object target, string name) =>
            (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
    }
}
