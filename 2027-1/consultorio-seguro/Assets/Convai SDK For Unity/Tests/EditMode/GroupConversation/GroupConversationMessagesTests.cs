using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Runtime;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Shared.Actions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>The outbound group conversation messages against the wire contract v0.1, §2.</summary>
    public class GroupConversationMessagesTests
    {
        [Test]
        public void ClientReady_NamesTheLibraryAndCarriesNoRoomSession()
        {
            AssertEnvelope(new RTVIClientReady(), "client-ready", new JObject
            {
                ["version"] = "2.0.0",
                ["about"] = new JObject
                {
                    ["library"] = "convai-unity",
                    ["library_version"] = ConvaiSDK.Version.ToString()
                }
            });
        }

        [Test]
        public void SpatialUpdate_SendsTheFullSnapshot()
        {
            var snapshot = new SpatialSnapshot("m-adrian", new[]
            {
                new SpatialCharacter("m-elena", 3.4f, 0.6f, true),
                new SpatialCharacter("m-ryan", 14.2f, 12f, false)
            });

            AssertEnvelope(new RTVISpatialUpdate("room-1", snapshot, 118), "spatial-update", new JObject
            {
                ["room_session_id"] = "room-1",
                ["seq"] = 118,
                ["gaze_membership_id"] = "m-adrian",
                ["characters"] = new JArray(
                    new JObject
                    {
                        ["membership_id"] = "m-elena", ["distance_to_player_m"] = 3.4,
                        ["distance_to_group_m"] = 0.6, ["in_view"] = true
                    },
                    new JObject
                    {
                        ["membership_id"] = "m-ryan", ["distance_to_player_m"] = 14.2,
                        ["distance_to_group_m"] = 12.0, ["in_view"] = false
                    })
            });
        }

        [Test]
        public void SpatialUpdate_WithNobodyLookedAt_SendsAnExplicitNullGaze()
        {
            JObject data = DataOf(new RTVISpatialUpdate("room-1",
                new SpatialSnapshot(null, new[] { new SpatialCharacter("m-elena", 1f, 1f, true) }), 1));

            Assert.That(data.Property("gaze_membership_id")?.Value.Type, Is.EqualTo(JTokenType.Null));
        }

        [Test]
        public void PlayerSpeech_StartAndEnd_MatchTheContract()
        {
            AssertEnvelope(new RTVIPlayerSpeechStart("room-1", "press-1", "m-adrian"), "player-speech-start",
                new JObject
                {
                    ["room_session_id"] = "room-1", ["press_id"] = "press-1", ["input_membership_id"] = "m-adrian"
                });

            AssertEnvelope(new RTVIPlayerSpeechEnd("room-1", "press-1", 2350, new[]
                {
                    new GazeDwell("m-adrian", 0.82f),
                    new GazeDwell("m-elena", 0.1f)
                }), "player-speech-end",
                new JObject
                {
                    ["room_session_id"] = "room-1",
                    ["press_id"] = "press-1",
                    ["held_ms"] = 2350,
                    ["gaze_dwell"] = new JArray(
                        new JObject { ["membership_id"] = "m-adrian", ["ratio"] = 0.82 },
                        new JObject { ["membership_id"] = "m-elena", ["ratio"] = 0.1 })
                });

            AssertJson(DataOf(new RTVIPlayerSpeechEnd("room-1", "press-1", 0, null))["gaze_dwell"], new JArray(),
                "an aborted press sends an empty dwell list");
        }

        [Test]
        public void CharacterEvent_SendsOnlyTheFieldsOfItsKind()
        {
            AssertEnvelope(new RTVICharacterEvent("room-1",
                    CharacterEventPayload.Started("m-ryan", "act-1", "walking to pressure valve 2")),
                "character-event", new JObject
                {
                    ["room_session_id"] = "room-1", ["membership_id"] = "m-ryan", ["kind"] = "activity-started",
                    ["activity_id"] = "act-1", ["description"] = "walking to pressure valve 2"
                });

            AssertEnvelope(new RTVICharacterEvent("room-1", CharacterEventPayload.Finished("m-ryan", "act-1",
                    "succeeded", "You completed: Walk To (Pressure Valve 2).", "140 psi", "tell")),
                "character-event", new JObject
                {
                    ["room_session_id"] = "room-1", ["membership_id"] = "m-ryan", ["kind"] = "activity-finished",
                    ["activity_id"] = "act-1", ["status"] = "succeeded",
                    ["fact"] = "You completed: Walk To (Pressure Valve 2).", ["answer"] = "140 psi",
                    ["delivery"] = "tell"
                });

            JObject noAnswer = DataOf(new RTVICharacterEvent("room-1",
                CharacterEventPayload.Finished("m-ryan", "act-1", "failed", "fact", null, "remember")));
            Assert.That(noAnswer.Property("answer"), Is.Null);
        }

        [Test]
        public void CharacterContextUpdate_IsTheContextPayloadWithoutRunLlm()
        {
            var update = new ConvaiDynamicContextUpdate(
                "The motor housing is warm.",
                ConvaiContextUpdateMode.Append,
                ConvaiRespondMode.MustRespond,
                currentAttentionObject: "Valve 2",
                updateId: "update-1",
                actionConfig: new ConvaiActionConfigPatch { Actions = new List<string> { "Walk To" } });

            AssertEnvelope(new RTVICharacterContextUpdate("room-1", "m-adrian", new DynamicContext(update)),
                "character-context-update", new JObject
                {
                    ["text"] = "The motor housing is warm.",
                    ["mode"] = "append",
                    ["current_attention_object"] = "Valve 2",
                    ["update_id"] = "update-1",
                    ["action_config"] = new JObject { ["actions"] = new JArray("Walk To") },
                    ["room_session_id"] = "room-1",
                    ["membership_id"] = "m-adrian"
                });
        }

        [Test]
        public void CharacterContextUpdate_BareReset_SendsAnEmptyText()
        {
            var reset = new DynamicContext(new ConvaiDynamicContextUpdate(null, ConvaiContextUpdateMode.Reset));

            JObject data = DataOf(new RTVICharacterContextUpdate("room-1", "m-adrian", reset));

            Assert.That(data.Value<string>("mode"), Is.EqualTo("reset"));
            Assert.That(data.Value<string>("text"), Is.EqualTo(string.Empty));
            Assert.That(data.Property("run_llm"), Is.Null);
        }

        [Test]
        public void CharacterContextUpdate_AttentionOnly_SendsAnEmptyText()
        {
            var attention = new DynamicContext(new ConvaiDynamicContextUpdate(
                null, ConvaiContextUpdateMode.Append, currentAttentionObject: "Valve 2"));

            JObject data = DataOf(new RTVICharacterContextUpdate("room-1", "m-adrian", attention));

            Assert.That(data.Value<string>("mode"), Is.EqualTo("append"));
            Assert.That(data.Value<string>("text"), Is.EqualTo(string.Empty));
            Assert.That(data.Value<string>("current_attention_object"), Is.EqualTo("Valve 2"));
            Assert.That(data.Property("action_config"), Is.Null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SceneEvent_WithNoAudience_IsForEveryone(bool emptyList)
        {
            string[] audience = emptyList ? Array.Empty<string>() : null;

            AssertEnvelope(new RTVISceneEvent("room-1", "A loud alarm starts ringing near line 2.", audience, true),
                "scene-event", new JObject
                {
                    ["room_session_id"] = "room-1",
                    ["text"] = "A loud alarm starts ringing near line 2.",
                    ["audience"] = "all",
                    ["reaction"] = "volunteer"
                });
        }

        [Test]
        public void SceneEvent_WithAnAudience_ListsItsMemberships()
        {
            JObject data = DataOf(new RTVISceneEvent("room-1", "A fact.", new[] { "m-elena", "m-ryan" }, false));

            AssertJson(data["audience"], new JArray("m-elena", "m-ryan"));
            Assert.That(data.Value<string>("reaction"), Is.EqualTo("none"));
        }

        [Test]
        public void ConversationControl_SendsATopicOnlyForSetTopic()
        {
            AssertEnvelope(new RTVIConversationControl("room-1", "set-topic", "alarm", "The alarm near line 2",
                    "m-adrian"), "conversation-control",
                new JObject
                {
                    ["room_session_id"] = "room-1",
                    ["action"] = "set-topic",
                    ["topic"] = new JObject
                    {
                        ["id"] = "alarm", ["text"] = "The alarm near line 2", ["starter_character_id"] = "m-adrian"
                    }
                });

            AssertJson(DataOf(new RTVIConversationControl("room-1", "set-topic", "alarm", "The alarm"))["topic"],
                new JObject { ["id"] = "alarm", ["text"] = "The alarm" }, "no starter, no starter key");

            foreach (string action in new[] { "pause", "resume", "next-topic" })
                AssertEnvelope(new RTVIConversationControl("room-1", action, "ignored", "ignored"),
                    "conversation-control", new JObject { ["room_session_id"] = "room-1", ["action"] = action });
        }

        [Test]
        public void EveryMessage_HasAFreshId()
        {
            RTVISendMessageBase[] first = AllMessages();
            RTVISendMessageBase[] second = AllMessages();

            for (int i = 0; i < first.Length; i++)
            {
                Assert.That(Guid.TryParse(first[i].Id, out _), Is.True, first[i].Type);
                Assert.That(second[i].Id, Is.Not.EqualTo(first[i].Id), first[i].Type);
            }
        }

        // The server processes an id once. A character-context-update is the one command resent as a new message.
        [Test]
        public void CharacterContextUpdate_ResentWithItsFirstId_KeepsIt()
        {
            var resent = new RTVICharacterContextUpdate("room-1", "m-elena",
                new DynamicContext(new ConvaiDynamicContextUpdate("A fact.")), "command-1");

            Assert.That(resent.Id, Is.EqualTo("command-1"));
            Assert.That(JObject.Parse(JsonConvert.SerializeObject(resent)).Value<string>("id"), Is.EqualTo("command-1"));
        }

        [Test]
        public void MessageTypes_ClassifyRoomEventsAndGroupCommands()
        {
            string[] types = AllMessages().Select(message => message.Type).ToArray();

            Assert.That(types.Where(GroupConversationMessageTypes.IsGroupCommand),
                Is.EquivalentTo(types.Where(type => type != "client-ready")));
            Assert.That(types.Where(GroupConversationMessageTypes.IsRoomEvent), Is.Empty);
            Assert.That(new[]
                {
                    "conversation-state", "conversation-line-started", "conversation-line-addressee",
                    "conversation-line-ended", "player-utterance", "conversation-debug"
                }.All(GroupConversationMessageTypes.IsRoomEvent), Is.True);
            Assert.That(GroupConversationMessageTypes.IsRoomEvent("server-response"), Is.False);
            Assert.That(GroupConversationMessageTypes.IsRoomEvent(null), Is.False);
            Assert.That(GroupConversationMessageTypes.IsGroupCommand("context-update"), Is.False);
        }

        [Test]
        public void ConversationStates_ParseTheirWireValues()
        {
            Assert.That(new[] { "idle", "running", "player_turn", "waiting_for_player", "lull", "paused" }
                    .Select(GroupConversationStates.Parse),
                Is.EqualTo(new[]
                {
                    GroupConversationState.Idle, GroupConversationState.Running, GroupConversationState.PlayerTurn,
                    GroupConversationState.WaitingForPlayer, GroupConversationState.Lull, GroupConversationState.Paused
                }));
            Assert.That(GroupConversationStates.Parse("something_new"), Is.EqualTo(GroupConversationState.Unknown));
            Assert.That(GroupConversationStates.Parse(null), Is.EqualTo(GroupConversationState.Unknown));
        }

        /// <summary>One of each outbound group conversation message, in a fixed order.</summary>
        internal static RTVISendMessageBase[] AllMessages() => new RTVISendMessageBase[]
        {
            new RTVIClientReady(),
            new RTVISpatialUpdate("room-1",
                new SpatialSnapshot(null, new[] { new SpatialCharacter("m-elena", 1f, 1f, true) }), 1),
            new RTVIPlayerSpeechStart("room-1", "press-1", "m-elena"),
            new RTVIPlayerSpeechEnd("room-1", "press-1", 500, null),
            new RTVICharacterEvent("room-1", CharacterEventPayload.Started("m-elena", "act-1", "waving")),
            new RTVICharacterContextUpdate("room-1", "m-elena",
                new DynamicContext(new ConvaiDynamicContextUpdate("A fact."))),
            new RTVISceneEvent("room-1", "A fact.", null, false),
            new RTVIConversationControl("room-1", "pause")
        };

        private static void AssertEnvelope(RTVISendMessageBase message, string type, JObject data)
        {
            JObject envelope = JObject.Parse(JsonConvert.SerializeObject(message));

            Assert.That(envelope.Value<string>("label"), Is.EqualTo("rtvi-ai"));
            Assert.That(envelope.Value<string>("type"), Is.EqualTo(type));
            Assert.That(envelope.Value<string>("id"), Is.Not.Empty);
            AssertJson(envelope["data"], data, type);
        }

        private static void AssertJson(JToken actual, JToken expected, string because = null) =>
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"{because} was {actual?.ToString(Formatting.None)}, expected {expected.ToString(Formatting.None)}");

        private static JObject DataOf(RTVISendMessageBase message) =>
            (JObject)JObject.Parse(JsonConvert.SerializeObject(message))["data"];
    }
}
