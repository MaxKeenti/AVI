using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Domain.Types;
using Convai.Runtime.Identity;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public sealed class RoomConnectRequestTests
    {
        [Test]
        public void CustomControllersCanReadTheFormerInitializationArguments()
        {
            // This test assembly has friend access; its compilation alone cannot check an external controller.
            foreach (string property in new[] { "ConnectionType", "CoreServerUrl", "CharacterId", "StoredSessionId",
                         "EnableSessionResume", "DynamicInfoText", "KeepDynamicInfoInContext", "JoinOptions", "IsJoinRequest" })
                Assert.That(typeof(RoomConnectRequest).GetProperty(property)?.GetGetMethod(), Is.Not.Null, property);
        }

        [Test]
        public void LaterInputAndTransportMutationsCannotChangeTheRequest()
        {
            var identity = ConnectionIdentity.Create("player", new Dictionary<string, object>
            {
                ["profile"] = new Dictionary<string, object> { ["level"] = 7 }
            });
            var action = new ConvaiActionConfig { Actions = new List<string> { "Move To" } };
            var roster = new List<RoomConnectionCharacterRequest>
            {
                new() { CharacterId = "first", ActionConfig = action, Aliases = new List<string> { "one" } },
                new() { CharacterId = "second" }
            };
            var vision = new RoomVisionInputConfig
            {
                SamplingWindows = new List<RoomVisionSamplingWindow> { new() { Count = 2, IntervalMs = 250 } }
            };
            var modes = new RoomRespondModesConfig { Vision = "silent" };
            var scene = new List<ConvaiActionObjectDefinition> { new() { Name = "Desk", Description = "Wooden" } };
            var group = new GroupConversationConnectRequest
            {
                Scene = new GroupConversationScene
                {
                    Brief = "A meeting", Topics = new List<GroupConversationTopic> { new() { Id = "topic", Text = "Plans" } }
                },
                Spatial = new GroupConversationSpatialOverrides { HearingRangeM = 4f },
                Timing = new GroupConversationTimingOverrides { LullSeconds = 3f }
            };
            ResolvedTurnTakingOptions turn = TurnTakingOptionsResolver.Resolve(TurnTakingOptions.CreateHandsFreeDefault(), null);
            var request = new RoomConnectRequest("audio", "https://example.invalid/connect", "first",
                identity: identity, turnTakingOptions: turn, characterRoster: roster, maxNumParticipants: 1,
                actionConfig: action, sceneDescription: scene, visionInputConfig: vision, respondModes: modes,
                groupConversation: group);
            string original = Serialize(request);

            ((JObject)identity.Metadata["profile"])["level"] = 99;
            action.Actions[0] = "Changed";
            roster[0].CharacterId = "changed";
            roster[0].Aliases.Clear();
            vision.SamplingWindows[0].Count = 9;
            modes.Vision = "auto";
            scene[0].Description = "Changed";
            group.Scene.Topics.Clear();
            group.Spatial.HearingRangeM = 8f;
            group.Timing.LullSeconds = 6f;
            turn.SmartTurnSettings.StopSecs = 8f;
            // Neither a read projection nor a mutable DTO handed to a transport reaches the snapshot.
            request.CharacterRoster[0].Aliases.Clear();
            request.GroupConversation.Scene.Brief = "Changed";
            RoomConnectionRequest transport = Project(request);
            transport.Characters[0].ActionConfig.Actions.Clear();
            transport.VisionInputConfig.SamplingWindows.Clear();
            transport.SceneDescription.Clear();
            transport.RespondModes.Vision = "auto";
            transport.GroupConversation.Scene.Topics.Clear();
            ((JObject)transport.EndUserMetadata["profile"])["level"] = 100;

            Assert.That(Serialize(request), Is.EqualTo(original));
        }

        [Test]
        public void RetryDropsOnlyTheStoredResumeSourceUntilResumeIdsAreExplicitlyRemoved()
        {
            var stored = new RoomConnectRequest("audio", null, "character", storedSessionId: "stored",
                identity: ConnectionIdentity.Create(null));
            var authored = new RoomConnectRequest("audio", null, "character", storedSessionId: "stored",
                joinOptions: RoomJoinOptions.CreateNew("authored"), identity: ConnectionIdentity.Create(null));

            Assert.That(Project(stored).CharacterSessionId, Is.EqualTo("stored"));
            Assert.That(Project(stored.WithStoredSessionId(null)).CharacterSessionId, Is.Null);
            Assert.That(Project(authored.WithStoredSessionId(null)).CharacterSessionId, Is.EqualTo("authored"));
            Assert.That(Project(authored.WithResumeIds(null, null)).CharacterSessionId, Is.Null);
            Assert.That(Project(authored).CharacterSessionId, Is.EqualTo("authored"));
        }

        [Test]
        public void CreateFallbackKeepsTheOriginalFeaturesAndUsesFreshSceneMetadata()
        {
            var original = new RoomConnectRequest("video", "https://example.invalid/connect", "character", "stored", true,
                "context", true, new RoomJoinOptions("room", "authored", false, 4), ConnectionIdentity.Create("player"),
                characterReference: "character-1.2", sharedSessionKey: "shared", resumeServiceScope: "scope",
                characterRoster: new[] { new RoomConnectionCharacterRequest { CharacterId = "first" } },
                actionConfig: new ConvaiActionConfig { Actions = new List<string> { "Move To" } },
                visionInputConfig: new RoomVisionInputConfig { FramesPerTurn = 7 },
                respondModes: new RoomRespondModesConfig { ContextUpdate = "silent" });
            string before = Serialize(original);
            var scene = new List<ConvaiActionObjectDefinition> { new() { Name = "Desk" } };
            RoomConnectRequest fallback = original.AsCreate(original.StoredSessionId, scene).WithStoredSessionId(null);
            scene.Clear();
            RoomConnectionRequest wire = Project(fallback);

            Assert.That(original.IsJoinRequest, Is.True);
            Assert.That(Project(original).Mode, Is.EqualTo("create"), "A roster create can retain join intent.");
            Assert.That(Serialize(original), Is.EqualTo(before));
            Assert.That(fallback.IsJoinRequest, Is.False);
            Assert.That(wire.Mode, Is.EqualTo("create"));
            Assert.That(wire.Characters, Is.Null);
            Assert.That(wire.RoomName, Is.Null);
            Assert.That(wire.CharacterId, Is.EqualTo("character-1.2"));
            Assert.That(wire.CharacterSessionId, Is.EqualTo("stored"));
            Assert.That(wire.SharedSessionKey, Is.EqualTo("shared"));
            Assert.That(wire.MaxNumParticipants, Is.EqualTo(4));
            Assert.That(wire.ActionConfig.Actions, Is.EqualTo(new[] { "Move To" }));
            Assert.That(wire.SceneDescription[0].Name, Is.EqualTo("Desk"));
            Assert.That(wire.VisionInputConfig.FramesPerTurn, Is.EqualTo(7));
            Assert.That(wire.RespondModes.ContextUpdate, Is.EqualTo("silent"));
            Assert.That(wire.DynamicInfo.Text, Is.EqualTo("context"));
            Assert.That(wire.EndUserId, Is.EqualTo("player"));
            Assert.That(fallback.ResumeServiceScope, Is.EqualTo("scope"));
        }

        [Test]
        public void AMultiCharacterJoinWithoutARoomNameIsAJoinRequest()
        {
            var request = new RoomConnectRequest("audio", null, null, roomSessionId: "room-1",
                joinExistingMultiCharacterRoom: true);

            Assert.That(request.IsJoinRequest, Is.True);
            Assert.That(request.AsCreate(null, null).IsJoinRequest, Is.False);
        }

        [Test]
        public void AResolvedParticipantLimitWinsOverTheAuthoredOneAcrossRetries()
        {
            var request = new RoomConnectRequest("audio", null, "character",
                joinOptions: new RoomJoinOptions("room", "authored", false, 4),
                identity: ConnectionIdentity.Create(null), maxNumParticipants: 1);

            Assert.That(Project(request).MaxNumParticipants, Is.EqualTo(1));
            Assert.That(Project(request.WithResumeIds(null, null)).MaxNumParticipants, Is.EqualTo(1));
            Assert.That(Project(request.AsCreate(null, null)).MaxNumParticipants, Is.EqualTo(1));
        }

        [Test]
        public void LaterVadAndEmotionMutationsCannotChangeTheRequest()
        {
            var vad = new UserVadSettings { UseServerDefault = false };
            var emotion = new RoomEmotionConfig { Provider = "llm" };
            var request = new RoomConnectRequest("audio", null, "character", identity: ConnectionIdentity.Create(null),
                userVadSettings: vad, emotionConfig: emotion);
            string original = Serialize(request);

            vad.UseServerDefault = true;
            emotion.Provider = "changed";

            Assert.That(Serialize(request), Is.EqualTo(original));
        }

        [Test]
        public void DroppingResumeIdsKeepsTheGroupSceneAndRoster()
        {
            var roster = new[] { new RoomConnectionCharacterRequest { CharacterId = "first" } };
            var request = new RoomConnectRequest("audio", null, "first", storedSessionId: "stored",
                identity: ConnectionIdentity.Create(null), characterRoster: roster,
                sceneDescription: new List<ConvaiActionObjectDefinition> { new() { Name = "Desk" } },
                groupConversation: new GroupConversationConnectRequest
                    { Scene = new GroupConversationScene { Brief = "A meeting" } });

            RoomConnectRequest retry = request.WithResumeIds(null, roster);

            Assert.That(retry.StoredSessionId, Is.Null);
            Assert.That(retry.GroupConversation.Scene.Brief, Is.EqualTo("A meeting"));
            Assert.That(retry.SceneDescription[0].Name, Is.EqualTo("Desk"));
            Assert.That(retry.CharacterRoster[0].CharacterId, Is.EqualTo("first"));
            Assert.That(request.StoredSessionId, Is.EqualTo("stored"));
        }

        private static RoomConnectionRequest Project(RoomConnectRequest request) =>
            RoomConnectionRequestFactory.Create(request, "camera", LipSyncTransportOptions.Disabled).Request;

        private static string Serialize(RoomConnectRequest request) =>
            RoomConnectionRequestTransportSerializer.SerializeForTransport(Project(request), "unity_sdk", "test");
    }
}
