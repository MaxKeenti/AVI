using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Shared.Actions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Pins the exact /connect body byte for byte, so moving or retyping the connect contract cannot change
    ///     what core-service receives.
    /// </summary>
    public sealed class RoomConnectGoldenJsonTests
    {
        private const string AudioGolden =
            "{\"character_id\":\"character-1\",\"transport\":\"livekit\",\"connection_type\":\"audio\",\"llm_provider\":\"dynamic\","
            + "\"character_session_id\":\"session-1\",\"invocation_metadata\":{\"source\":\"unity_sdk\"},\"end_user_id\":\"player-1\","
            + "\"end_user_metadata\":{\"name\":\"Ada\"},\"max_num_participants\":1,\"vision_prompt_mode\":\"disabled\","
            + "\"mode\":\"create\",\"spawn_agent\":true,\"turn_detection_config\":{\"type\":\"smart_turn\",\"params\":{\"stop_secs\":3.0,"
            + "\"pre_speech_ms\":0,\"max_duration_secs\":8.0}},\"default_stt_enabled\":true,\"vad_params\":{\"confidence\":0.7,"
            + "\"start_secs\":0.2,\"stop_secs\":0.2,\"min_volume\":0.6},\"blendshape_provider\":\"neurosync\","
            + "\"blendshape_config\":{\"output_fps\":60,\"format\":\"arkit\",\"frames_buffer_duration\":0.5,"
            + "\"deliver_chunks_ahead\":true},\"emotion_config\":{\"provider\":\"llm\"},\"debug\":true,\"dynamic_info\":{\"text\":\"It is raining.\","
            + "\"keep_in_context\":true},\"action_config\":{\"actions\":[\"Wave\",\"Pick Up\"],\"characters\":[{\"name\":\"Guard\","
            + "\"bio\":\"Keeps the gate\"}],\"objects\":[{\"name\":\"Lamp\",\"description\":\"A brass lamp\"}],"
            + "\"current_attention_object\":\"Lamp\"},\"scene_description\":[{\"name\":\"Table\",\"description\":\"Oak table\"}]}";

        private const string VideoGolden =
            "{\"character_id\":\"character-1\",\"transport\":\"livekit\",\"connection_type\":\"video\",\"llm_provider\":\"dynamic\","
            + "\"invocation_metadata\":{\"source\":\"unity_sdk\",\"client_version\":\"test\",\"extra_metadata\":{\"scene\":\"lobby\"}},"
            + "\"end_user_id\":\"player-1\",\"video_track_name\":\"camera\",\"vision_input_config\":{\"enabled\":true,"
            + "\"sample_interval_secs\":1.0,\"frames_per_turn\":5,\"sampling_windows\":[{\"count\":3,\"interval_ms\":250}],"
            + "\"staleness_seconds\":10.0,\"max_resolution\":512,\"replace_previous_vision_context\":true},"
            + "\"respond_modes\":{\"text\":\"always\",\"vision\":\"silent\"},\"mode\":\"create\",\"spawn_agent\":true,"
            + "\"vad_params\":{\"confidence\":0.5,\"start_secs\":0.25,\"stop_secs\":0.75,\"min_volume\":0.375},"
            + "\"dynamic_info\":{\"text\":\"\",\"keep_in_context\":false}}";

        private const string RosterGolden =
            "{\"characters\":[{\"character_id\":\"character-1\",\"character_session_id\":\"session-1\",\"action_config\":{\"actions\":[\"Salute\"],"
            + "\"characters\":[],\"objects\":[]},\"aliases\":[\"Captain\"]},{\"character_id\":\"character-2\"}],"
            + "\"transport\":\"livekit\",\"connection_type\":\"audio\",\"llm_provider\":\"dynamic\",\"invocation_metadata\":{\"source\":\"unity_sdk\","
            + "\"client_version\":\"test\"},\"end_user_id\":\"player-1\",\"max_num_participants\":4,\"shared_session_key\":\"shared-room\","
            + "\"vision_prompt_mode\":\"disabled\",\"mode\":\"create\",\"spawn_agent\":true}";

        private const string GroupGolden =
            "{\"characters\":[{\"character_id\":\"character-1\",\"aliases\":[\"Ana\"]},{\"character_id\":\"character-2\"},"
            + "{\"character_id\":\"character-3\"}],\"transport\":\"livekit\",\"connection_type\":\"audio\",\"llm_provider\":\"dynamic\","
            + "\"invocation_metadata\":{\"source\":\"unity_sdk\",\"client_version\":\"test\"},\"end_user_id\":\"player-1\","
            + "\"max_num_participants\":1,\"vision_prompt_mode\":\"disabled\",\"mode\":\"create\",\"spawn_agent\":true,"
            + "\"group_conversation\":{\"version\":\"0.1\",\"player\":{\"display_name\":\"the visitor\"},\"scene\":{\"brief\":\"Three friends at a cafe.\","
            + "\"topics\":[{\"id\":\"weather\",\"text\":\"The storm last night\",\"starter_character_id\":\"character-2\"},"
            + "{\"id\":\"plans\",\"text\":\"Weekend plans\"}]},\"timing\":{\"lull_seconds\":6.0}}}";

        [Test]
        public void AudioRequestSerializesToGoldenBody() =>
            Assert.That(Serialize(AudioRequest()), Is.EqualTo(AudioGolden));

        [Test]
        public void VideoRequestSerializesToGoldenBody() =>
            Assert.That(Serialize(VideoRequest()), Is.EqualTo(VideoGolden));

        [Test]
        public void RosterRequestSerializesToGoldenBody() =>
            Assert.That(Serialize(RosterRequest()), Is.EqualTo(RosterGolden));

        [Test]
        public void GroupRequestSerializesToGoldenBody() =>
            Assert.That(Serialize(GroupRequest()), Is.EqualTo(GroupGolden));

        private static string Serialize(RoomConnectionRequest request) =>
            RoomConnectionRequestTransportSerializer.SerializeForTransport(request, "unity_sdk", null);

        private static RoomConnectionRequest AudioRequest() => new()
        {
            CharacterId = " character-1 ",
            CharacterSessionId = "session-1",
            EndUserId = " player-1 ",
            EndUserMetadata = new Dictionary<string, object> { ["name"] = "Ada" },
            Mode = "create",
            SpawnAgent = true,
            MaxNumParticipants = 1,
            TurnDetectionConfig = TurnDetectionConfig.CreateDefault(),
            DefaultSttEnabled = true,
            VadParams = new VadParams(),
            BlendshapeProvider = "neurosync",
            BlendshapeConfig = new ConvaiBlendshapeConfig(60, "arkit", 0.5f),
            EmotionConfig = RoomEmotionConfig.Create("llm"),
            Debug = true,
            DynamicInfo = new RoomDynamicInfo { Text = "It is raining.", KeepInContext = true },
            ActionConfig = new ConvaiActionConfig
            {
                Actions = new List<string> { "Wave", " Pick Up ", "wave" },
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new() { Name = " Lamp ", Description = "A brass lamp" }
                },
                Characters = new List<ConvaiActionCharacterDefinition>
                {
                    new() { Name = "Guard", Bio = " Keeps the gate " }
                },
                CurrentAttentionObject = "Lamp"
            },
            SceneDescription = new List<ConvaiActionObjectDefinition>
            {
                new() { Name = "Table", Description = "Oak table" }
            },
            VisionPromptMode = "disabled"
        };

        private static RoomConnectionRequest VideoRequest() => new()
        {
            CharacterId = "character-1",
            ConnectionType = "video",
            EndUserId = "player-1",
            Mode = "create",
            SpawnAgent = true,
            VideoTrackName = "camera",
            VisionInputConfig = new RoomVisionInputConfig
            {
                SamplingWindows = new List<RoomVisionSamplingWindow> { new() { Count = 3, IntervalMs = 250 } },
                MaxResolution = 512
            },
            RespondModes = new RoomRespondModesConfig { Text = "always", Vision = "silent" },
            VadParams = new VadParams { Confidence = 0.5f, StartSecs = 0.25f, StopSecs = 0.75f, MinVolume = 0.375f },
            DynamicInfo = new RoomDynamicInfo(),
            InvocationMetadata = new RoomInvocationMetadata
            {
                Source = "unity_sdk",
                ClientVersion = "test",
                ExtraMetadata = new Dictionary<string, string> { ["scene"] = "lobby" }
            }
        };

        private static RoomConnectionRequest RosterRequest() => new()
        {
            Characters = new List<RoomConnectionCharacterRequest>
            {
                new()
                {
                    CharacterId = "character-1",
                    CharacterSessionId = "session-1",
                    Aliases = new List<string> { " Captain ", " " },
                    ActionConfig = new ConvaiActionConfig { Actions = new List<string> { "Salute" } }
                },
                new() { CharacterId = "character-2" }
            },
            EndUserId = "player-1",
            SharedSessionKey = "shared-room",
            Mode = "create",
            SpawnAgent = true,
            MaxNumParticipants = 4,
            VisionPromptMode = "disabled",
            InvocationMetadata = new RoomInvocationMetadata { Source = "unity_sdk", ClientVersion = "test" }
        };

        private static RoomConnectionRequest GroupRequest() => new()
        {
            Characters = new List<RoomConnectionCharacterRequest>
            {
                new() { CharacterId = "character-1", Aliases = new List<string> { "Ana" } },
                new() { CharacterId = "character-2" },
                new() { CharacterId = "character-3" }
            },
            EndUserId = "player-1",
            Mode = "create",
            SpawnAgent = true,
            MaxNumParticipants = 1,
            VisionPromptMode = "disabled",
            GroupConversation = new GroupConversationConnectRequest
            {
                Player = new GroupConversationPlayer { DisplayName = "the visitor" },
                Scene = new GroupConversationScene
                {
                    Brief = "Three friends at a cafe.",
                    Topics = new List<GroupConversationTopic>
                    {
                        new() { Id = "weather", Text = "The storm last night", StarterCharacterId = "character-2" },
                        new() { Id = "plans", Text = "Weekend plans" }
                    }
                },
                Timing = new GroupConversationTimingOverrides { LullSeconds = 6f }
            },
            InvocationMetadata = new RoomInvocationMetadata { Source = "unity_sdk", ClientVersion = "test" }
        };
    }
}
