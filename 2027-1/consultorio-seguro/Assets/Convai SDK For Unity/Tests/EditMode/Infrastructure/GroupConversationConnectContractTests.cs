using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Api.Transport;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     The connect body of a group voice conversation (contract v0.1 section 1), built the way the
    ///     room builds it: the runtime adapter resolves the join options, the shared factory turns them
    ///     into a request, and the transport serializer writes the wire JSON.
    /// </summary>
    public sealed class GroupConversationConnectContractTests
    {
        private const string ElenaId = "10000000-0000-4000-8000-000000000001";
        private const string AdrianId = "10000000-0000-4000-8000-000000000002";
        private const string RyanId = "10000000-0000-4000-8000-000000000003";
        private const string CoreUrl = "https://core.convai.com/connect";
        private const string Brief =
            "Factory floor, line 2. The conveyor stopped ten minutes ago. Elena supervises the shift, " +
            "Adrian runs maintenance, Ryan operates line 2.";

        private readonly List<GameObject> _gameObjects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in _gameObjects)
                if (gameObject != null)
                    Object.DestroyImmediate(gameObject);
            _gameObjects.Clear();
        }

        // (a) The body matches contract section 1 key for key.

        [Test]
        public async Task GroupCreate_SerializesContractBody()
        {
            Scene scene = CreateScene();
            scene.Request.Spatial = new GroupConversationSpatialOverrides
            {
                HearingRangeM = 10f,
                AddressRadiusM = 5f,
                GroupRadiusM = 4f
            };
            scene.Request.Timing = new GroupConversationTimingOverrides
            {
                LullSeconds = 30f,
                PlayerReplyWaitSeconds = 8f
            };
            scene.Source.Aliases[scene.Elena] = new List<string> { "boss", " supervisor ", "  " };

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            Assert.That(json["mode"]?.Value<string>(), Is.EqualTo("create"));
            Assert.That(json["transport"]?.Value<string>(), Is.EqualTo("livekit"));
            Assert.That(json["connection_type"]?.Value<string>(), Is.EqualTo("audio"));
            Assert.That(json["vision_prompt_mode"]?.Value<string>(), Is.EqualTo("disabled"));
            Assert.That(json["max_num_participants"]?.Value<int>(), Is.EqualTo(1));
            Assert.That(json["end_user_id"]?.Value<string>(), Is.EqualTo("player-1"));
            Assert.That(json["action_config"], Is.Null, "A group conversation never sends the top-level action_config.");

            var characters = (JArray)json["characters"];
            Assert.That(characters.Select(c => c["character_id"]?.Value<string>()),
                Is.EqualTo(new[] { ElenaId, AdrianId, RyanId }));
            Assert.That(KeysOf(characters[0]), Is.EqualTo(new[] { "character_id", "action_config", "aliases" }));
            Assert.That(characters[0]["aliases"]?.ToObject<string[]>(), Is.EqualTo(new[] { "boss", "supervisor" }));
            Assert.That(KeysOf(characters[1]), Is.EqualTo(new[] { "character_id", "action_config" }));
            Assert.That(KeysOf(characters[2]), Is.EqualTo(new[] { "character_id" }));

            JToken expected = JToken.Parse(
                "{" +
                "\"version\":\"0.1\"," +
                "\"player\":{\"display_name\":\"the visitor\"}," +
                "\"scene\":{\"brief\":\"" + Brief + "\",\"topics\":[" +
                "{\"id\":\"t1\",\"text\":\"Why did line 2 stop?\",\"starter_character_id\":\"" + ElenaId + "\"}," +
                "{\"id\":\"t2\",\"text\":\"Is it safe to restart the line?\"}," +
                "{\"id\":\"t3\",\"text\":\"Who should check the pressure valves?\"}]}," +
                "\"spatial\":{\"hearing_range_m\":10.0,\"address_radius_m\":5.0,\"group_radius_m\":4.0}," +
                "\"timing\":{\"lull_seconds\":30.0,\"player_reply_wait_seconds\":8.0}" +
                "}");
            Assert.That(JToken.DeepEquals(json["group_conversation"], expected), Is.True,
                json["group_conversation"]?.ToString(Formatting.None));
            Assert.That(scene.Adapter.ConnectedGroupConversation, Is.SameAs(scene.Request));
        }

        [Test]
        public async Task GroupCreate_OmitsSpatialAndTimingWhenNothingIsOverridden()
        {
            Scene scene = CreateScene();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            JObject group = (JObject)JObject.Parse(SerializeConnectBody(scene.Controller))["group_conversation"];
            Assert.That(group?.Properties().Select(p => p.Name), Is.EqualTo(new[] { "version", "player", "scene" }));
        }

        [Test]
        public async Task GroupCreate_DowngradesVideoToAudio()
        {
            Scene scene = CreateScene();
            // Dynamic vision is what turns a room to video; its config comes along with it.
            scene.ConnectionType = ConvaiConnectionType.Video;
            scene.VisionInputConfig = new RoomVisionInputConfig();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(scene.Controller.LastConnectionType, Is.EqualTo("audio"));
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            Assert.That(json["connection_type"]?.Value<string>(), Is.EqualTo("audio"));
            Assert.That(json.ContainsKey("vision_input_config"), Is.False);
            Assert.That(scene.Logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("audio only")),
                Is.EqualTo(1));
        }

        [Test]
        public async Task GroupCreate_AcceptsEveryValueAtItsLimit()
        {
            Scene scene = CreateScene();
            ConvaiCharacter mira = scene.CreateCharacter("10000000-0000-4000-8000-000000000004", "Mira");
            scene.Roster.Add(mira);
            scene.Request.Scene.Brief = new string('b', 4000);
            scene.Request.Scene.Topics = Enumerable.Range(1, 20)
                .Select(i => new GroupConversationTopic { Id = $"t{i:D2}".PadRight(64, 'i'), Text = new string('x', 500) })
                .ToList();
            scene.Source.Aliases[mira] = Enumerable.Range(1, 5).Select(i => $"{i}".PadRight(32, 'a')).ToList();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            Assert.That(((JArray)json["characters"]).Count, Is.EqualTo(4));
            Assert.That(((JArray)json["characters"][3]["aliases"]).Count, Is.EqualTo(5));
            Assert.That(((JArray)json["group_conversation"]["scene"]["topics"]).Count, Is.EqualTo(20));
        }

        [Test]
        public async Task GroupCreate_SendsTheStarterItChecked()
        {
            Scene scene = CreateScene();
            scene.Request.Scene.Topics[0].StarterCharacterId = $" {ElenaId} ";

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(JObject.Parse(SerializeConnectBody(scene.Controller))
                    ["group_conversation"]["scene"]["topics"][0]["starter_character_id"]?.Value<string>(),
                Is.EqualTo(ElenaId));
        }

        [Test]
        public async Task GroupCreate_RetriedInsideTheRejoinWindow_StaysAGroupCreate()
        {
            Scene scene = CreateScene();
            // A transport drop keeps the room for a rejoin, so this create reads as a join.
            scene.Context = new ConnectionContext("previous-room", null, "previous-session", ElenaId,
                DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, scene.Elena.CharacterReference, null);
            scene.Controller.FailFirstAttempt = true;
            scene.Adapter.RetryDelay = ImmediateRetryDelay;

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(scene.Controller.Attempts.Count, Is.EqualTo(2));
            Assert.That(scene.Controller.Attempts[0].IsJoinRequest, Is.True);
            RoomConnectRequest retried = scene.Controller.Attempts[1];
            Assert.That(retried.CharacterRoster?.Count, Is.EqualTo(3));
            Assert.That(JToken.DeepEquals(JToken.FromObject(retried.GroupConversation),
                JToken.FromObject(scene.Request)), Is.True);
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            Assert.That(json["mode"]?.Value<string>(), Is.EqualTo("create"));
            Assert.That(((JArray)json["characters"]).Count, Is.EqualTo(3));
            Assert.That(json["group_conversation"], Is.Not.Null);
            Assert.That(scene.Adapter.ConnectedGroupConversation, Is.SameAs(scene.Request));
        }

        // (b) Per-character action_config, without self, as each member's baseline.

        [Test]
        public async Task GroupCreate_SendsEachMembersOwnActionsWithoutItself()
        {
            Scene scene = CreateScene();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            JToken elenaConfig = json["characters"]?[0]?["action_config"];
            JToken adrianConfig = json["characters"]?[1]?["action_config"];

            Assert.That(elenaConfig?["actions"]?.ToObject<string[]>(), Is.EqualTo(new[] { "Wave" }));
            // Excluded by scene reference.
            Assert.That(NamesOf(elenaConfig), Is.EqualTo(new[] { "Adrian", "Ryan" }));
            Assert.That(adrianConfig?["actions"]?.ToObject<string[]>(), Is.EqualTo(new[] { "Fix Motor" }));
            // Adrian's own entry has no scene reference, so it is excluded by name.
            Assert.That(NamesOf(adrianConfig), Is.EqualTo(new[] { "Elena", "Ryan" }));
            Assert.That(json["characters"]?[2]?["action_config"], Is.Null, "Ryan has no action source.");
            Assert.That(json["action_config"], Is.Null);
        }

        [Test]
        public async Task GroupCreate_StoresEachSentEntryAsThatMembersBaseline()
        {
            Scene scene = CreateScene();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            JObject json = JObject.Parse(SerializeConnectBody(scene.Controller));
            var serializer = JsonSerializer.Create(new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore
            });
            ConvaiCharacter[] members = { scene.Elena, scene.Adrian };
            for (int i = 0; i < members.Length; i++)
            {
                JToken baseline = JToken.FromObject(members[i].ActionConfig, serializer);
                Assert.That(JToken.DeepEquals(baseline, json["characters"]?[i]?["action_config"]), Is.True,
                    $"{members[i].CharacterName}: baseline {baseline.ToString(Formatting.None)}");
                Assert.That(members[i].ExcludeSelfFromActionCharacters, Is.True);
            }

            Assert.That(scene.Ryan.ActionConfig, Is.Null);
        }

        [Test]
        public async Task GroupCreate_RuntimeActionSyncKeepsSelfOut()
        {
            Scene scene = CreateScene();

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            ConvaiActionConfigPatch elenaPatch = scene.Elena.BuildActionConfigWirePatch();
            ConvaiActionConfigPatch adrianPatch = scene.Adrian.BuildActionConfigWirePatch();
            Assert.That(elenaPatch.Characters.Select(c => c.Name), Is.EqualTo(new[] { "Adrian", "Ryan" }));
            Assert.That(adrianPatch.Characters.Select(c => c.Name), Is.EqualTo(new[] { "Elena", "Ryan" }));
        }

        [Test]
        public async Task CreateAfterGroupCreate_DropsTheGroupBaselines()
        {
            Scene scene = CreateScene();
            Assert.That((await scene.ConnectAsync()).Succeeded, Is.True);

            scene.HasSource = false;
            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(scene.Adapter.ConnectedGroupConversation, Is.Null);
            Assert.That(scene.Controller.LastJoinOptions.GroupConversation, Is.Null);
            Assert.That(scene.Elena.ExcludeSelfFromActionCharacters, Is.False);
            Assert.That(scene.Adrian.ExcludeSelfFromActionCharacters, Is.False);
            Assert.That(scene.Adrian.ActionConfig?.Characters.Select(c => c.Name),
                Is.EqualTo(new[] { "Elena", "Adrian", "Ryan" }),
                "Outside group mode Adrian is back on his authored source.");
            Assert.That(scene.Elena.BuildActionConfigWirePatch().Characters.Select(c => c.Name),
                Is.EqualTo(new[] { "Elena", "Adrian", "Ryan" }));
        }

        // (c) Client-side refusals name the field and send nothing.

        [Test]
        public Task Refuses_OneCharacter() => AssertRefusedAsync(scene => scene.Roster.RemoveRange(1, 2), "characters");

        [Test]
        public Task Refuses_FiveCharacters() => AssertRefusedAsync(scene =>
        {
            scene.Roster.Add(scene.CreateCharacter("10000000-0000-4000-8000-000000000004", "Mira"));
            scene.Roster.Add(scene.CreateCharacter("10000000-0000-4000-8000-000000000005", "Omar"));
        }, "characters");

        [Test]
        public Task Refuses_JoiningAnExistingRoom() => AssertRefusedAsync(scene =>
            scene.InvocationOptions = new RoomSessionConnectOptions
            {
                JoinExistingMultiCharacterRoom = true,
                RoomSessionId = "room-session-1"
            }, "mode");

        [Test]
        public Task Refuses_HandsFreeInput() => AssertRefusedAsync(scene =>
            scene.TurnTaking = TurnTakingOptions.CreateHandsFreeDefault, "conversation input mode");

        [Test]
        public Task Refuses_EmptyBrief() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Brief = "  ", "group_conversation.scene.brief");

        [Test]
        public Task Refuses_LongBrief() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Brief = new string('b', 4001), "group_conversation.scene.brief");

        [Test]
        public Task Refuses_TooManyTopics() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics = Enumerable.Range(1, 21)
                .Select(i => new GroupConversationTopic { Id = $"t{i}", Text = "topic" })
                .ToList(), "group_conversation.scene.topics");

        [Test]
        public Task Refuses_EmptyTopicId() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics[0].Id = "", "group_conversation.scene.topics[0].id");

        [Test]
        public Task Refuses_DuplicateTopicId() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics[1].Id = "t1", "group_conversation.scene.topics[1].id");

        [Test]
        public Task Refuses_TopicIdReservedForFreeTopics() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics[0].Id = "free-1", "group_conversation.scene.topics[0].id");

        [Test]
        public Task Refuses_LongTopicId() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics[0].Id = new string('i', 65), "group_conversation.scene.topics[0].id");

        [Test]
        public Task Refuses_LongTopicText() => AssertRefusedAsync(scene =>
            scene.Request.Scene.Topics[0].Text = new string('x', 501), "group_conversation.scene.topics[0].text");

        [Test]
        public Task Refuses_StarterOutsideTheRoster() => AssertRefusedAsync(scene =>
                scene.Request.Scene.Topics[0].StarterCharacterId = "10000000-0000-4000-8000-0000000000ff",
            "group_conversation.scene.topics[0].starter_character_id");

        [Test]
        public Task Refuses_TooManyAliases() => AssertRefusedAsync(scene =>
            scene.Source.Aliases[scene.Adrian] = new List<string> { "a", "b", "c", "d", "e", "f" },
            "characters[1].aliases");

        [Test]
        public Task Refuses_LongAlias() => AssertRefusedAsync(scene =>
            scene.Source.Aliases[scene.Elena] = new List<string> { new('a', 33) }, "characters[0].aliases");

        [Test]
        public Task Refuses_LongPlayerDisplayName() => AssertRefusedAsync(scene =>
            scene.Request.Player.DisplayName = new string('p', 65), "Player Display Name");

        [Test]
        public Task Refuses_GazeDwellThresholdAboveOne() => AssertRefusedAsync(scene =>
                scene.Request.Spatial = new GroupConversationSpatialOverrides { GazeDwellThreshold = 60f },
            "Spatial Overrides > Gaze Dwell Threshold (group_conversation.spatial.gaze_dwell_threshold) is 60; " +
            "it must be more than 0 and at most 1.");

        [Test]
        public Task Refuses_NegativeLull() => AssertRefusedAsync(scene =>
                scene.Request.Timing = new GroupConversationTimingOverrides { LullSeconds = -5f },
            "Timing Overrides > Lull Seconds");

        [Test]
        public Task Refuses_ZeroHearingRange() => AssertRefusedAsync(scene =>
                scene.Request.Spatial = new GroupConversationSpatialOverrides { HearingRangeM = 0f },
            "Spatial Overrides > Hearing Range M");

        [Test]
        public Task Refuses_NaNLineTimeout() => AssertRefusedAsync(scene =>
                scene.Request.Timing = new GroupConversationTimingOverrides { LineTimeoutSeconds = float.NaN },
            "Timing Overrides > Line Timeout Seconds");

        [Test]
        public async Task GroupCreate_AcceptsEveryOverrideAtItsLimit()
        {
            Scene scene = CreateScene();
            scene.Request.Player.DisplayName = new string('p', 64);
            scene.Request.Spatial = new GroupConversationSpatialOverrides
            {
                HearingRangeM = 1000f,
                PauseHysteresisM = 0f,
                GazeDwellThreshold = 1f
            };
            scene.Request.Timing = new GroupConversationTimingOverrides { LineTimeoutSeconds = 3600f };

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
        }

        [TestCase("gaze_dwell_threshold", 0.6f, ExpectedResult = null)]
        [TestCase("gaze_dwell_threshold", 1.5f, ExpectedResult = "must be more than 0 and at most 1")]
        [TestCase("gaze_dwell_threshold", 0f, ExpectedResult = "must be more than 0 and at most 1")]
        [TestCase("pause_hysteresis_m", 0f, ExpectedResult = null)]
        [TestCase("pause_hysteresis_m", -0.1f, ExpectedResult = "must be 0 or more and at most 1000")]
        [TestCase("group_radius_m", 1001f, ExpectedResult = "must be more than 0 and at most 1000")]
        [TestCase("lull_seconds", 3600f, ExpectedResult = null)]
        [TestCase("lull_seconds", float.PositiveInfinity, ExpectedResult = "must be more than 0 and at most 3600")]
        [TestCase("lull_seconds", float.NaN, ExpectedResult = "must be more than 0 and at most 3600")]
        public string DescribeInvalidOverride_MatchesTheServiceRanges(string key, float value) =>
            GroupConversationLimits.DescribeInvalidOverride(key, value);

        // The service copies top-level dynamic info to every member: Elena's private note would reach Adrian and Ryan.
        [Test]
        public async Task GroupCreate_SendsNoTopLevelInitialDynamicInfo()
        {
            Scene scene = CreateScene();
            SetPrivateField(scene.Elena, "_initialDynamicInfoText", "Elena knows the valve was closed on purpose.");
            SetPrivateField(scene.Elena, "_initialDynamicInfoKeepInContext", true);

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(scene.Controller.LastDynamicInfoText, Is.Empty);
            Assert.That(scene.Controller.LastKeepDynamicInfoInContext, Is.False);
            Assert.That(scene.Logger.Entries.Any(e => e.Message.Contains("Initial Dynamic Info")), Is.False,
                "the group conversation sends each member its own");
        }

        [Test]
        public async Task CreateWithoutGroupSource_SendsTheActiveCharactersInitialInfo_AndWarnsOnceOfTheOthers()
        {
            Scene scene = CreateScene();
            scene.HasSource = false;
            scene.TurnTaking = TurnTakingOptions.CreateHandsFreeDefault;
            SetPrivateField(scene.Elena, "_initialDynamicInfoText", "Elena supervises the shift.");
            SetPrivateField(scene.Elena, "_initialDynamicInfoKeepInContext", true);
            SetPrivateField(scene.Adrian, "_initialDynamicInfoText", "Adrian fixed the motor yesterday.");

            Assert.That((await scene.ConnectAsync()).Succeeded, Is.True);
            Assert.That((await scene.ConnectAsync()).Succeeded, Is.True);

            Assert.That(scene.Controller.LastDynamicInfoText, Is.EqualTo("Elena supervises the shift."));
            Assert.That(scene.Controller.LastKeepDynamicInfoInContext, Is.True);
            LogEntry[] warnings = scene.Logger.Entries
                .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("Initial Dynamic Info")).ToArray();
            Assert.That(warnings.Length, Is.EqualTo(1), "once per character, not per connect");
            Assert.That(warnings[0].Message, Does.Contain("Adrian").And.Contain("every character"));
        }

        [Test]
        public Task Refuses_WhatTheSourceReportsInvalid() => AssertRefusedAsync(scene =>
        {
            scene.Source.Request = null;
            scene.Source.Error = "Topic 2 names a starter that is not in the room.";
        }, "Topic 2 names a starter that is not in the room.");

        [Test]
        public void Serializer_RefusesGroupConversationOutsideItsRoomShape()
        {
            RoomConnectionRequest request = new()
            {
                Characters = new List<RoomConnectionCharacterRequest>
                {
                    new() { CharacterId = ElenaId },
                    new() { CharacterId = AdrianId }
                },
                Mode = "create",
                SpawnAgent = true,
                EndUserId = "player-1",
                ConnectionType = "audio",
                MaxNumParticipants = 2,
                GroupConversation = new GroupConversationConnectRequest
                {
                    Scene = new GroupConversationScene { Brief = Brief }
                }
            };

            var exception = Assert.Throws<ConvaiApiException>(() =>
                RoomConnectionRequestTransportSerializer.SerializeForTransport(
                    request,
                    "unity_sdk", null));
            Assert.That(exception.Message, Does.Contain("max_num_participants"));
        }

        // (d) Without a group source, the multi-character body is byte-identical to before group
        // conversation existed.

        [Test]
        public async Task CreateWithoutGroupSource_SerializesTodaysBodyByteForByte()
        {
            // Captured from the serializer before group conversation was added (2026-10-09), plus vision_prompt_mode
            // (2026-10-10), which every audio room sends.
            const string todaysBody =
                "{\"characters\":[{\"character_id\":\"10000000-0000-4000-8000-000000000001\"}," +
                "{\"character_id\":\"10000000-0000-4000-8000-000000000002\"}," +
                "{\"character_id\":\"10000000-0000-4000-8000-000000000003\"}]," +
                "\"transport\":\"livekit\",\"connection_type\":\"audio\",\"llm_provider\":\"dynamic\"," +
                "\"invocation_metadata\":{\"source\":\"unity_sdk\",\"client_version\":\"test\"}," +
                "\"end_user_id\":\"player-1\",\"vision_prompt_mode\":\"disabled\",\"mode\":\"create\",\"spawn_agent\":true," +
                "\"dynamic_info\":{\"text\":\"\",\"keep_in_context\":false}," +
                "\"action_config\":{\"actions\":[\"Wave\"],\"characters\":[" +
                "{\"name\":\"Elena\",\"bio\":\"Shift supervisor.\"}," +
                "{\"name\":\"Adrian\",\"bio\":\"Maintenance lead.\"}],\"objects\":[]}}";
            Scene scene = CreateScene();
            scene.Elena.GetActionConfigSource().SetCharacters(new List<ConvaiActionCharacterDefinition>
            {
                Entry("Elena", "Shift supervisor.", scene.Elena),
                Entry("Adrian", "Maintenance lead.", scene.Adrian)
            });
            scene.HasSource = false;
            scene.TurnTaking = TurnTakingOptions.CreateHandsFreeDefault;

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(SerializeConnectBody(scene.Controller), Is.EqualTo(todaysBody));
            Assert.That(scene.Adapter.ConnectedGroupConversation, Is.Null);
        }

        // (e) The service's group conversation refusals reach LastSessionErrorCode unchanged.

        [TestCase("{\"code\":\"group_conversation_roster_size\",\"message\":\"Group conversation needs 2-4 characters.\"}")]
        [TestCase("{\"detail\":{\"code\":\"group_conversation_roster_size\",\"message\":\"Group conversation needs 2-4 characters.\"}}")]
        public void ServiceRefusal_MapsItsCodeAndMessage(string body)
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Bad Request (Code: 400).",
                responseCode: 400,
                sessionErrorMessage: null,
                responseBody: body);

            Assert.That(outcome.SessionErrorCode, Is.EqualTo("group_conversation_roster_size"));
            Assert.That(outcome.SessionErrorMessage, Is.EqualTo("Group conversation needs 2-4 characters."));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void ServiceRefusal_WithAnotherCodeStaysABadRequest()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Bad Request (Code: 400).",
                responseCode: 400,
                sessionErrorMessage: null,
                responseBody: "{\"code\":\"something_else\",\"message\":\"Nope.\"}");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
        }

        // A server whose kill switch is on refuses every group connect with this 403, and its body is the
        // FastAPI detail shape (core-service connect_errors.py, multi_character_room_orchestrator.py).
        [TestCase("{\"detail\":{\"code\":\"group_conversation_disabled\",\"message\":\"group_conversation is not enabled in this environment\"}}")]
        [TestCase("{\"code\":\"group_conversation_disabled\",\"message\":\"group_conversation is not enabled in this environment\"}")]
        public void ServiceRefusal_GroupConversationDisabled_HasItsOwnCodeAndSaysWhatToChange(string body)
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Forbidden (Code: 403).",
                responseCode: 403,
                sessionErrorMessage: null,
                responseBody: body);

            Assert.That(outcome.SessionErrorCode, Is.EqualTo("group_conversation_disabled"));
            Assert.That(outcome.SessionErrorMessage,
                Does.StartWith("Group conversation is not enabled for this account or server."));
            Assert.That(outcome.SessionErrorMessage,
                Does.Contain("Contact Convai").And.Contain("disable the Group Conversation component"));
            Assert.That(outcome.SessionErrorMessage, Does.Not.Contain("dev slot").And.Not.Contain("Realtime Server URL"),
                "Customers cannot reach Convai's internal servers.");
            Assert.That(outcome.SessionErrorMessage, Does.Not.Contain("{"), "The raw JSON body must not be the message.");
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
            Assert.That(outcome.ResponseCode, Is.EqualTo(403));
        }

        // Reading group codes at any status must not swallow the 403s that mean something else.
        [TestCase("{\"detail\":\"REALTIME_DISABLED\"}")]
        [TestCase("{\"detail\":{\"code\":\"something_else\",\"message\":\"Nope.\"}}")]
        public void ServiceRefusal_UnrelatedForbiddenStillReportsRealtimeNotAllowed(string body)
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Forbidden (Code: 403).",
                responseCode: 403,
                sessionErrorMessage: null,
                responseBody: body);

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectRealtimeNotAllowed));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────

        private async Task AssertRefusedAsync(Action<Scene> arrange, string expectedInMessage)
        {
            Scene scene = CreateScene();
            arrange(scene);

            RoomConnectionAttemptResult result = await scene.ConnectAsync();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Message, Does.Contain(expectedInMessage));
            Assert.That((result.Failure.Exception as ConvaiOperationException)?.Code,
                Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
            Assert.That(result.Failure.IsRecoverable, Is.False, "A refused scene is a setup fault, not a transient one.");
            Assert.That(scene.Controller.LastJoinOptions, Is.Null, "Nothing may be sent for a refused scene.");
        }

        /// <summary>
        ///     Elena (active, acts, knows all three by reference), Adrian (acts, knows himself by name
        ///     only) and Ryan (no actions), with a valid group request and push-to-talk input.
        /// </summary>
        private Scene CreateScene()
        {
            var scene = new Scene(_gameObjects);
            scene.Elena = scene.CreateCharacter(ElenaId, "Elena");
            scene.Adrian = scene.CreateCharacter(AdrianId, "Adrian");
            scene.Ryan = scene.CreateCharacter(RyanId, "Ryan");
            scene.Roster.AddRange(new[] { scene.Elena, scene.Adrian, scene.Ryan });

            AddActions(scene.Elena, "Wave",
                Entry("Elena", "Shift supervisor.", scene.Elena),
                Entry("Adrian", "Maintenance lead.", scene.Adrian),
                Entry("Ryan", "Line 2 operator.", scene.Ryan));
            AddActions(scene.Adrian, "Fix Motor",
                Entry("Elena", "Shift supervisor.", scene.Elena),
                Entry("Adrian", "Maintenance lead."),
                Entry("Ryan", "Line 2 operator.", scene.Ryan));

            scene.Request = new GroupConversationConnectRequest
            {
                Player = new GroupConversationPlayer { DisplayName = "the visitor" },
                Scene = new GroupConversationScene
                {
                    Brief = Brief,
                    Topics = new List<GroupConversationTopic>
                    {
                        new() { Id = "t1", Text = "Why did line 2 stop?", StarterCharacterId = ElenaId },
                        new() { Id = "t2", Text = "Is it safe to restart the line?" },
                        new() { Id = "t3", Text = "Who should check the pressure valves?" }
                    }
                }
            };
            scene.Source.Request = scene.Request;
            return scene;
        }

        private static void AddActions(
            ConvaiCharacter character,
            string actionName,
            params ConvaiActionCharacterDefinition[] knownCharacters)
        {
            ConvaiActionConfigSource source = character.gameObject.AddComponent<ConvaiActionConfigSource>();
            NoopActionExecutor executor = character.gameObject.AddComponent<NoopActionExecutor>();
            source.SetDefinitions(new List<ConvaiActionDefinition>
            {
                new() { ActionName = actionName, Executor = executor }
            });
            source.SetCharacters(new List<ConvaiActionCharacterDefinition>(knownCharacters));
        }

        private static ConvaiActionCharacterDefinition Entry(string name, string bio, ConvaiCharacter reference = null) =>
            new()
            {
                Name = name,
                Bio = bio,
                GameObjectReference = reference != null ? reference.gameObject : null,
                TextOnly = reference == null
            };

        private static string SerializeConnectBody(CapturingRoomController controller)
        {
            RoomConnectionRequest request = RoomConnectionRequestFactory.Create(
                controller.LastJoinOptions, null, LipSyncTransportOptions.Disabled).Request;
            // This body fixture previously passed an explicit null turn-taking value to the factory.
            request.TurnDetectionConfig = null;
            request.DefaultSttEnabled = null;
            // Pinned so the body does not change with the package version.
            request.InvocationMetadata = new RoomInvocationMetadata { Source = "unity_sdk", ClientVersion = "test" };
            return RoomConnectionRequestTransportSerializer.SerializeForTransport(
                request,
                "unity_sdk", null);
        }

        private static IEnumerable<string> KeysOf(JToken token) =>
            ((JObject)token).Properties().Select(p => p.Name);

        private static IEnumerable<string> NamesOf(JToken actionConfig) =>
            actionConfig?["characters"]?.Select(c => c["name"]?.Value<string>()) ?? Enumerable.Empty<string>();

        private static void SetPrivateField(object instance, string fieldName, object value)
        {
            FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
                throw new MissingFieldException(instance.GetType().FullName, fieldName);
            field.SetValue(instance, value);
        }

        // ── Test types ───────────────────────────────────────────────────────────────────

        private sealed class Scene
        {
            private readonly List<GameObject> _gameObjects;
            private RoomConnectionRuntimeAdapter _adapter;

            public Scene(List<GameObject> gameObjects) => _gameObjects = gameObjects;

            public ConvaiCharacter Elena;
            public ConvaiCharacter Adrian;
            public ConvaiCharacter Ryan;
            public readonly List<ConvaiCharacter> Roster = new();
            public readonly FakeGroupSource Source = new();
            public bool HasSource = true;
            public readonly CapturingRoomController Controller = new();
            public GroupConversationConnectRequest Request;
            public Func<TurnTakingOptions> TurnTaking = TurnTakingOptions.CreatePushToTalkDefault;
            public ConvaiConnectionType ConnectionType = ConvaiConnectionType.Audio;
            public RoomVisionInputConfig VisionInputConfig;
            public ConnectionContext Context = ConnectionContext.Empty;
            public RoomSessionConnectOptions InvocationOptions;
            public readonly TestLogger Logger = new();

            /// <summary>One adapter per scene, created on first connect, as the room keeps one.</summary>
            public RoomConnectionRuntimeAdapter Adapter => _adapter ??= CreateAdapter();

            public ConvaiCharacter CreateCharacter(string characterId, string characterName)
            {
                var gameObject = new GameObject($"GroupConnect_{characterName}");
                _gameObjects.Add(gameObject);
                ConvaiCharacter character = gameObject.AddComponent<ConvaiCharacter>();
                SetPrivateField(character, "_characterId", characterId);
                SetPrivateField(character, "_characterName", characterName);
                return character;
            }

            public Task<RoomConnectionAttemptResult> ConnectAsync()
            {
                Adapter.Bind(Controller, Roster.Count > 0 ? Roster[0] : null, Roster);
                Adapter.GroupConversationSource = HasSource ? Source : null;
                Adapter.RecordConnectionSuccess(Context);
                return Adapter.ConnectAsync(InvocationOptions, CancellationToken.None);
            }

            private RoomConnectionRuntimeAdapter CreateAdapter()
            {
                return new RoomConnectionRuntimeAdapter(settings: new SceneSettings(this),
                    dependencies: RoomConnectionTestServices.Create(logger: Logger, identity: new TestEndUserContext { Id = "player-1" }));
            }

            private sealed class SceneSettings : RoomConnectionSettings
            {
                private readonly Scene _scene;
                internal SceneSettings(Scene scene) => _scene = scene;
                public override string CoreServerUrl => CoreUrl;
                public override ConvaiConnectionType ConnectionType => _scene.ConnectionType;
                public override TurnTakingOptions TurnTakingOptions => _scene.TurnTaking();
                public override RoomVisionInputConfig VisionInputConfig => _scene.VisionInputConfig;
            }

        }

        /// <summary>The production retry decisions without the real backoff wait.</summary>
        private static TimeSpan? ImmediateRetryDelay(int attempt, Exception exception) =>
            RoomConnectRetry.NextDelay(attempt, exception) is null ? (TimeSpan?)null : TimeSpan.Zero;

        private sealed class FakeGroupSource : IGroupConversationConnectSource
        {
            public GroupConversationConnectRequest Request;
            public string Error;
            public readonly Dictionary<ConvaiCharacter, List<string>> Aliases = new();

            public GroupConversationConnectRequest BuildConnectRequest(
                IReadOnlyList<ConvaiCharacter> roster,
                out string error)
            {
                error = Error;
                return Request;
            }

            public IReadOnlyList<string> GetAliases(ConvaiCharacter character) =>
                Aliases.TryGetValue(character, out List<string> aliases) ? aliases : Array.Empty<string>();
        }

        private sealed class NoopActionExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation,
                CancellationToken cancellationToken) =>
                Task.FromResult(ConvaiActionExecutionResult.Succeeded());
        }

        private sealed class CapturingRoomController : IConvaiRoomController
        {
            public RoomConnectRequest LastJoinOptions { get; private set; }
            public string LastConnectionType { get; private set; }
            public string LastDynamicInfoText { get; private set; }
            public bool LastKeepDynamicInfoInContext { get; private set; }
            public readonly List<RoomConnectRequest> Attempts = new();
            public bool FailFirstAttempt;
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom => true;
            public string SessionID => "session-id";
            public string CharacterSessionID => null;
            public string RoomName => "room-name";
            public string RoomURL => "wss://room-url";
            public string Token => "token";
            public string ResolvedSpeakerId => string.Empty;
            public string RequestTraceId => string.Empty;
            public string ResolvedEndUserId => string.Empty;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public Convai.Runtime.Networking.Transport.IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom => null;
            public event Action<Convai.Runtime.Networking.Transport.DisconnectReason>
                OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }

            public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions,
                CancellationToken cancellationToken = default)
            {
                LastConnectionType = joinOptions.ConnectionType;
                LastJoinOptions = joinOptions;
                LastDynamicInfoText = joinOptions.DynamicInfoText;
                LastKeepDynamicInfoInContext = joinOptions.KeepDynamicInfoInContext;
                Attempts.Add(joinOptions);
                if (FailFirstAttempt && Attempts.Count == 1)
                    return Task.FromResult(RoomConnectionAttemptResult.Fail(ConnectionFailure.FromException(
                        new TimeoutException("test timeout"), SessionErrorCodes.ConnectionFailed,
                        "test timeout", SessionErrorStage.Runtime, true)));
                return Task.FromResult(RoomConnectionAttemptResult.Success());
            }

            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }
    }
}
