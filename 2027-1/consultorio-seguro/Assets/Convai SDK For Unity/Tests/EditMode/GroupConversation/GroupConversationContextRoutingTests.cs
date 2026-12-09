using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Convai.Runtime.SceneMetadata;
using Convai.Shared.Actions;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     A member's side of silent context in a group conversation (contract §2.7, §2.8, U-5, U-6): answers to its
    ///     runtime action changes and world state that makes characters react. The room's side, including the
    ///     speaking triggers group mode refuses, is in <c>RTVIHandlerTests.GroupConversationContext</c>.
    /// </summary>
    public class GroupConversationContextRoutingTests
    {
        private const string RoomId = "room-1";

        private readonly List<GameObject> _spawned = new();
        private EventHub _hub;
        private MockRoomConnectionService _connection;
        private MockAgentRegistry _registry;
        private TestLogger _logger;
        private RecordingGroupSender _sender;
        private GroupConversationSession _session;
        private ActiveRoomScope _room;
        private ConvaiCharacter _elena, _adrian;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _connection = new MockRoomConnectionService();
            _registry = new MockAgentRegistry();
            _logger = new TestLogger();
            _elena = NewCharacter("char-elena", "Elena");
            _adrian = NewCharacter("char-adrian", "Adrian");

            _sender = new RecordingGroupSender();
            _session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", _elena),
                new GroupMember("m-adrian", "char-adrian", _adrian)
            }, _sender, new RecordingGroupAudio(), _hub);
            _room = new ActiveRoomScope();
            _room.SetGroupConversationSession(_session);
        }

        [TearDown]
        public void TearDown()
        {
            _room.Dispose();
            _session.Dispose();
            foreach (GameObject go in _spawned)
                if (go != null) Object.DestroyImmediate(go);
            _spawned.Clear();
        }

        [Test]
        public void AnswerWithoutTheCounts_CommitsTheMembersActionChange_WithOneWarning()
        {
            ConfigureActionObjects(_adrian, "Cube");
            MakeReady(_adrian);
            ConvaiDynamicContextUpdate sent = SendObjectPatch(_adrian, "Lever", "group-ack-1");

            // The character-context-update answer carries no count fields.
            Answer(sent.UpdateId);
            Answer(SendObjectPatch(_adrian, "Valve", "group-ack-2").UpdateId);

            Assert.AreEqual("Valve", _adrian.ActionConfig.Objects[0].Name);
            Assert.That(_adrian.GetPendingRuntimeActionUpdateDebugInfo(), Is.Empty);
            Assert.AreEqual(1, Warnings("unverified").Count, "the unverified commit is reported once");
        }

        [Test]
        public void WorldStateThatAsksForAReaction_ReachesMembersSilently_PlusOneSceneEvent()
        {
            MakeReady(_elena, _adrian);
            ClearSent();
            ConvaiWorldObject alarm = NewWorldObject("Alarm");

            alarm.SetTrackedPropertyValue("state", "ringing", ConvaiRespondMode.MustRespond, _registry);
            alarm.SetTrackedPropertyValue("temperature", "warm", ConvaiRespondMode.Silent, _registry);
            _elena.DynamicContext.Flush();
            _adrian.DynamicContext.Flush();

            Assert.That(_connection.CommandCharacters, Is.EquivalentTo(new[] { _elena, _adrian }));
            Assert.That(_connection.SentDynamicContextUpdates.Select(update => update.Reaction),
                Has.All.EqualTo(ConvaiRespondMode.Silent), "the server decides who speaks");
            Assert.That(_sender.Types, Is.EqualTo(new[] { "scene-event" }), "a silent change adds no scene-event");
            JObject data = (JObject)JObject.Parse(JsonConvert.SerializeObject(_sender.Messages[0]))["data"];
            Assert.That(JToken.DeepEquals(data, new JObject
            {
                ["room_session_id"] = RoomId, ["text"] = "Alarm.state is now ringing.", ["audience"] = "all",
                ["reaction"] = "volunteer"
            }), Is.True, data.ToString(Formatting.None));
        }

        private ConvaiCharacter NewCharacter(string characterId, string characterName)
        {
            var go = new GameObject($"GroupContextTests_{characterName}");
            _spawned.Add(go);
            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(_hub, _connection, new MockRoomAudioService(),
                _registry, _logger));
            _registry.RegisterCharacter(character);
            return character;
        }

        private void MakeReady(params ConvaiCharacter[] characters)
        {
            _connection.RaiseConnected();
            foreach (ConvaiCharacter character in characters)
            {
                _hub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
                // The room reports a ready member to the session; there is no room here.
                if (_session.TryGetMembershipId(character, out string membershipId))
                    _session.NotifyMemberReady(membershipId);
            }
        }

        // Readiness also brings the session's client-ready.
        private void ClearSent()
        {
            _sender.Messages.Clear();
            _connection.SentDynamicContextUpdates.Clear();
            _connection.CommandCharacters.Clear();
            _connection.SentCommandTypes.Clear();
        }

        private static void ConfigureActionObjects(ConvaiCharacter character, params string[] objectNames)
        {
            ConvaiActionConfigSource source = character.gameObject.AddComponent<ConvaiActionConfigSource>();
            ConvaiUnityEventActionExecutor executor = character.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            SetField(source, "_definitions", new List<ConvaiActionDefinition>
            {
                new() { ActionName = "Move To", Executor = executor }
            });
            SetField(source, "_objects",
                objectNames.Select(name => new ConvaiActionObjectDefinition { Name = name }).ToList());
        }

        private ConvaiDynamicContextUpdate SendObjectPatch(ConvaiCharacter character, string objectName, string updateId)
        {
            Assert.IsTrue(character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                updateId: updateId,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition> { new() { Name = objectName } }
                })));
            return _connection.SentDynamicContextUpdates[^1];
        }

        // core-service's character-context-update answer, which the room's own tests match to its send.
        private void Answer(string updateId) =>
            Assert.IsTrue(_connection.AnswerDynamicContext(updateId, ServerCommandStatus.Succeeded,
                new JObject { ["command_id"] = "envelope-" + updateId, ["ok"] = true, ["membership_id"] = "m-adrian" }));

        private ConvaiWorldObject NewWorldObject(string objectName)
        {
            var go = new GameObject($"GroupContextTests_{objectName}");
            _spawned.Add(go);
            ConvaiWorldObject metadata = go.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = objectName;
            return metadata;
        }

        private List<LogEntry> Warnings(string containing) =>
            _logger.Entries.Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains(containing))
                .ToList();

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            field.SetValue(target, value);
        }
    }
}
