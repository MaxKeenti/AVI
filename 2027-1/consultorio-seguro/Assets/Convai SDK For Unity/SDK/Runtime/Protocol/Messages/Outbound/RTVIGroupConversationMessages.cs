using System;
using System.Collections.Generic;
using Convai.Runtime;
using Convai.Runtime.GroupConversation;
using Convai.Shared.Actions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>The RTVI message types the server sends, as the inbound registry matches them.</summary>
    internal static class RtviMessageTypes
    {
        /// <summary>Wraps a Convai server message in its <c>data</c>; the gateway unwraps it.</summary>
        public const string ServerMessage = "server-message";

        public const string UserStartedSpeaking = "user-started-speaking";
        public const string UserStoppedSpeaking = "user-stopped-speaking";
        public const string UserTranscription = "user-transcription";
        public const string FinalUserTranscription = "final-user-transcription";
        public const string BotReady = "bot-ready";
        public const string BotLlmStarted = "bot-llm-started";
        public const string BotLlmStopped = "bot-llm-stopped";
        public const string BotLlmText = "bot-llm-text";
        public const string BotOutput = "bot-output";
        public const string BotTranscription = "bot-transcription";
        public const string BotStartedSpeaking = "bot-started-speaking";
        public const string BotStoppedSpeaking = "bot-stopped-speaking";
        public const string BotTurnCompleted = "bot-turn-completed";
        public const string BotEmotion = "bot-emotion";
        public const string LlmFunctionCallStarted = "llm-function-call-started";
        public const string LlmFunctionCallInProgress = "llm-function-call-in-progress";
        public const string LlmFunctionCallStopped = "llm-function-call-stopped";
        public const string McpToolHeartbeat = "mcp-tool-heartbeat";
        public const string LlmNoResponse = "llm-no-response";
        public const string CharacterStatus = "character-status";
        public const string CharacterRemoved = "character-removed";
        public const string ActionResponse = "action-response";
        public const string ServerResponse = "server-response";
        public const string Error = "error";
        public const string Metrics = "metrics";
        public const string BehaviorTreeResponse = "behavior-tree-response";
        public const string UsageLimitReached = "usage-limit-reached";
        public const string UserIdleWarning = "user-idle-warning";
        public const string SessionEnding = "session-ending";
        public const string InteractionCreated = "interaction-created";
        public const string VadSttStarted = "vad-stt-started";
        public const string VadSttStopped = "vad-stt-stopped";
        public const string ModerationResponse = "moderation-response";
        public const string TurnTrace = "turn-trace";
        public const string ServerLog = "server-log";
        public const string UsageUpdate = "usage-update";
        public const string BlendshapeTurnStats = "blendshape-turn-stats";
        public const string NeurosyncBlendshapesCancel = "neurosync-blendshapes-cancel";
    }

    /// <summary>The message types of a group voice conversation (contract v0.1).</summary>
    internal static class GroupConversationMessageTypes
    {
        public const string ClientReady = "client-ready";
        public const string SpatialUpdate = "spatial-update";
        public const string PlayerSpeechStart = "player-speech-start";
        public const string PlayerSpeechEnd = "player-speech-end";
        public const string CharacterEvent = "character-event";
        public const string CharacterContextUpdate = "character-context-update";
        public const string SceneEvent = "scene-event";
        public const string ConversationControl = "conversation-control";
        public const string ConversationState = "conversation-state";
        public const string ConversationLineStarted = "conversation-line-started";
        public const string ConversationLineAddressee = "conversation-line-addressee";
        public const string ConversationLineEnded = "conversation-line-ended";
        public const string PlayerUtterance = "player-utterance";

        /// <summary>Sent only in rooms connected with <c>debug</c> on; it shares the room's <c>seq</c>.</summary>
        public const string ConversationDebug = "conversation-debug";

        // Created once: ToObject without a serializer creates a new one for every event.
        private static readonly JsonSerializer RoomEventSerializer = JsonSerializer.CreateDefault();

        /// <summary>
        ///     The events the server sends about the room's conversation, each with the parser for its fields. Each
        ///     carries the room's <c>seq</c>, so one this client does not model is still parsed, as
        ///     <see cref="UnmodeledRoomEventPayload" />, and missed-event accounting sees it.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, Func<JObject, GroupConversationEventPayload>> RoomEvents =
            new Dictionary<string, Func<JObject, GroupConversationEventPayload>>(StringComparer.Ordinal)
            {
                [ConversationState] = fields => fields.ToObject<ConversationStatePayload>(RoomEventSerializer),
                [ConversationLineStarted] = fields =>
                    fields.ToObject<ConversationLineStartedPayload>(RoomEventSerializer),
                [ConversationLineAddressee] = fields =>
                    fields.ToObject<ConversationLineAddresseePayload>(RoomEventSerializer),
                [ConversationLineEnded] = fields => fields.ToObject<ConversationLineEndedPayload>(RoomEventSerializer),
                [PlayerUtterance] = fields => fields.ToObject<PlayerUtterancePayload>(RoomEventSerializer),
                [ConversationDebug] = fields => fields.ToObject<UnmodeledRoomEventPayload>(RoomEventSerializer)
            };

        /// <summary>Whether a type is one of the events the server sends about the room's conversation.</summary>
        public static bool IsRoomEvent(string type) => type != null && RoomEvents.ContainsKey(type);

        /// <summary>Whether a type is one of the commands this client sends in group mode, <c>client-ready</c> aside.</summary>
        public static bool IsGroupCommand(string type) => type is SpatialUpdate or PlayerSpeechStart
            or PlayerSpeechEnd or CharacterEvent or CharacterContextUpdate or SceneEvent or ConversationControl;
    }

    // Every group conversation command is broadcast to the room with data.room_session_id, client-ready aside. The
    // server processes an id once: client-ready is retried by resending the same instance, and a resent
    // character-context-update and activity feedback retain the first send's id for retries.

    /// <summary>Tells the server this client is ready; the group conversation never starts before it.</summary>
    internal sealed class RTVIClientReady : RTVISendMessageBase
    {
        public RTVIClientReady()
        {
            Type = GroupConversationMessageTypes.ClientReady;
            Data = new ClientReadyData
            {
                Version = RtviProtocol.Version,
                About = new ClientAbout { Library = "convai-unity", LibraryVersion = ConvaiSDK.Version.ToString() }
            };
        }

        private sealed class ClientReadyData
        {
            [JsonProperty("version")] public string Version { get; set; }
            [JsonProperty("about")] public ClientAbout About { get; set; }
        }

        private sealed class ClientAbout
        {
            [JsonProperty("library")] public string Library { get; set; }
            [JsonProperty("library_version")] public string LibraryVersion { get; set; }
        }
    }

    /// <summary>A full spatial snapshot (contract §2.2). The server ignores a <c>seq</c> older than one it has.</summary>
    internal sealed class RTVISpatialUpdate : RTVISendMessageBase
    {
        public RTVISpatialUpdate(string roomSessionId, SpatialSnapshot snapshot, long seq)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            Type = GroupConversationMessageTypes.SpatialUpdate;
            var characters = new List<SpatialCharacterData>(snapshot.Characters.Count);
            foreach (SpatialCharacter character in snapshot.Characters)
                characters.Add(new SpatialCharacterData
                {
                    MembershipId = character.MembershipId,
                    DistanceToPlayerM = character.DistanceToPlayerM,
                    DistanceToGroupM = character.DistanceToGroupM,
                    InView = character.InView
                });
            Data = new SpatialUpdateData
            {
                RoomSessionId = roomSessionId,
                Seq = seq,
                GazeMembershipId = snapshot.GazeMembershipId,
                Characters = characters
            };
        }

        private sealed class SpatialUpdateData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("seq")] public long Seq { get; set; }

            // An explicit null: nobody is looked at.
            [JsonProperty("gaze_membership_id", NullValueHandling = NullValueHandling.Include)]
            public string GazeMembershipId { get; set; }

            [JsonProperty("characters")] public List<SpatialCharacterData> Characters { get; set; }
        }

        private sealed class SpatialCharacterData
        {
            [JsonProperty("membership_id")] public string MembershipId { get; set; }
            [JsonProperty("distance_to_player_m")] public float DistanceToPlayerM { get; set; }
            [JsonProperty("distance_to_group_m")] public float DistanceToGroupM { get; set; }
            [JsonProperty("in_view")] public bool InView { get; set; }
        }
    }

    /// <summary>Push-to-talk pressed (contract §2.3).</summary>
    internal sealed class RTVIPlayerSpeechStart : RTVISendMessageBase
    {
        public RTVIPlayerSpeechStart(string roomSessionId, string pressId, string inputMembershipId)
        {
            Type = GroupConversationMessageTypes.PlayerSpeechStart;
            Data = new PlayerSpeechStartData
            {
                RoomSessionId = roomSessionId,
                PressId = pressId,
                InputMembershipId = inputMembershipId
            };
        }

        private sealed class PlayerSpeechStartData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("press_id")] public string PressId { get; set; }
            [JsonProperty("input_membership_id")] public string InputMembershipId { get; set; }
        }
    }

    /// <summary>
    ///     Push-to-talk released (contract §2.4). The caller leaves members at zero dwell out of
    ///     <c>gazeDwell</c>; it is sent as given.
    /// </summary>
    internal sealed class RTVIPlayerSpeechEnd : RTVISendMessageBase
    {
        public RTVIPlayerSpeechEnd(string roomSessionId, string pressId, int heldMs,
            IReadOnlyList<GazeDwell> gazeDwell)
        {
            Type = GroupConversationMessageTypes.PlayerSpeechEnd;
            var dwell = new List<GazeDwellData>(gazeDwell?.Count ?? 0);
            if (gazeDwell != null)
                foreach (GazeDwell entry in gazeDwell)
                    dwell.Add(new GazeDwellData { MembershipId = entry.MembershipId, Ratio = entry.Ratio });
            Data = new PlayerSpeechEndData
            {
                RoomSessionId = roomSessionId,
                PressId = pressId,
                HeldMs = heldMs,
                GazeDwell = dwell
            };
        }

        private sealed class PlayerSpeechEndData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("press_id")] public string PressId { get; set; }
            [JsonProperty("held_ms")] public int HeldMs { get; set; }
            [JsonProperty("gaze_dwell")] public List<GazeDwellData> GazeDwell { get; set; }
        }

        private sealed class GazeDwellData
        {
            [JsonProperty("membership_id")] public string MembershipId { get; set; }
            [JsonProperty("ratio")] public float Ratio { get; set; }
        }
    }

    /// <summary>An activity a member started or finished (contract §2.6).</summary>
    internal sealed class RTVICharacterEvent : RTVISendMessageBase
    {
        public RTVICharacterEvent(string roomSessionId, CharacterEventPayload payload, string id = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (!string.IsNullOrWhiteSpace(id)) Id = id;
            Type = GroupConversationMessageTypes.CharacterEvent;
            Data = new CharacterEventData
            {
                RoomSessionId = roomSessionId,
                MembershipId = payload.MembershipId,
                Kind = payload.Kind,
                ActivityId = payload.ActivityId,
                Description = payload.Description,
                Status = payload.Status,
                Fact = payload.Fact,
                Answer = payload.Answer,
                Delivery = payload.Delivery
            };
        }

        // Fields a kind does not use, and a finished event's missing answer, are left out.
        private sealed class CharacterEventData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("membership_id")] public string MembershipId { get; set; }
            [JsonProperty("kind")] public string Kind { get; set; }
            [JsonProperty("activity_id")] public string ActivityId { get; set; }

            [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
            public string Description { get; set; }

            [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
            public string Status { get; set; }

            [JsonProperty("fact", NullValueHandling = NullValueHandling.Ignore)]
            public string Fact { get; set; }

            [JsonProperty("answer", NullValueHandling = NullValueHandling.Ignore)]
            public string Answer { get; set; }

            [JsonProperty("delivery", NullValueHandling = NullValueHandling.Ignore)]
            public string Delivery { get; set; }
        }
    }

    /// <summary>
    ///     Silent context for one member (contract §2.7): the <c>context-update</c> payload without <c>run_llm</c>,
    ///     because this message never makes a character speak. Its answer repeats the envelope id as
    ///     <c>extras.command_id</c>.
    /// </summary>
    internal sealed class RTVICharacterContextUpdate : RTVISendMessageBase
    {
        public RTVICharacterContextUpdate(string roomSessionId, string membershipId, DynamicContext payload,
            string id = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            Type = GroupConversationMessageTypes.CharacterContextUpdate;
            if (!string.IsNullOrWhiteSpace(id)) Id = id;
            Data = new CharacterContextUpdateData
            {
                // The contract needs text or action_config. A bare reset or an attention-only append has neither, so
                // it carries an empty text, which changes nothing.
                Text = payload.Text == null && payload.ActionConfig == null ? "" : payload.Text,
                Mode = payload.Mode,
                RemoveStatic = payload.RemoveStatic,
                CurrentAttentionObject = payload.CurrentAttentionObject,
                UpdateId = payload.UpdateId,
                ActionConfig = payload.ActionConfig,
                RoomSessionId = roomSessionId,
                MembershipId = membershipId
            };
        }

        private sealed class CharacterContextUpdateData
        {
            [JsonProperty("text", NullValueHandling = NullValueHandling.Ignore)]
            public string Text { get; set; }

            [JsonProperty("mode", NullValueHandling = NullValueHandling.Ignore)]
            public string Mode { get; set; }

            [JsonProperty("remove_static", DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool RemoveStatic { get; set; }

            [JsonProperty("current_attention_object", NullValueHandling = NullValueHandling.Ignore)]
            public object CurrentAttentionObject { get; set; }

            [JsonProperty("update_id", NullValueHandling = NullValueHandling.Ignore)]
            public string UpdateId { get; set; }

            [JsonProperty("action_config", NullValueHandling = NullValueHandling.Ignore)]
            public ConvaiActionConfigPatch ActionConfig { get; set; }

            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("membership_id")] public string MembershipId { get; set; }
        }
    }

    /// <summary>Something happened in the world (contract §2.8).</summary>
    internal sealed class RTVISceneEvent : RTVISendMessageBase
    {
        /// <param name="audienceMembershipIds">Who learns of it; null or empty means everyone.</param>
        /// <param name="volunteer">Whether characters may react at the next free moment, rather than just know it.</param>
        public RTVISceneEvent(string roomSessionId, string text, IReadOnlyList<string> audienceMembershipIds,
            bool volunteer)
        {
            Type = GroupConversationMessageTypes.SceneEvent;
            Data = new SceneEventData
            {
                RoomSessionId = roomSessionId,
                Text = text,
                Audience = audienceMembershipIds == null || audienceMembershipIds.Count == 0
                    ? "all"
                    : new List<string>(audienceMembershipIds),
                Reaction = volunteer ? "volunteer" : "none"
            };
        }

        private sealed class SceneEventData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("text")] public string Text { get; set; }

            // "all", or an array of membership ids.
            [JsonProperty("audience")] public object Audience { get; set; }

            [JsonProperty("reaction")] public string Reaction { get; set; }
        }
    }

    /// <summary>Pauses, resumes or changes the topic of the conversation (contract §2.9).</summary>
    internal sealed class RTVIConversationControl : RTVISendMessageBase
    {
        /// <param name="action"><c>pause</c>, <c>resume</c>, <c>set-topic</c> or <c>next-topic</c>.</param>
        /// <param name="topicId">The topic for <c>set-topic</c>; the other actions send none.</param>
        /// <param name="starterMembershipId">The member who opens the topic; null lets the server choose.</param>
        public RTVIConversationControl(string roomSessionId, string action, string topicId = null,
            string topicText = null, string starterMembershipId = null)
        {
            Type = GroupConversationMessageTypes.ConversationControl;
            Data = new ConversationControlData
            {
                RoomSessionId = roomSessionId,
                Action = action,
                Topic = action == "set-topic"
                    ? new TopicData { Id = topicId, Text = topicText, StarterCharacterId = starterMembershipId }
                    : null
            };
        }

        private sealed class ConversationControlData
        {
            [JsonProperty("room_session_id")] public string RoomSessionId { get; set; }
            [JsonProperty("action")] public string Action { get; set; }

            [JsonProperty("topic", NullValueHandling = NullValueHandling.Ignore)]
            public TopicData Topic { get; set; }
        }

        private sealed class TopicData
        {
            [JsonProperty("id")] public string Id { get; set; }
            [JsonProperty("text")] public string Text { get; set; }

            // The contract's field name; at runtime the server reads a membership id here.
            [JsonProperty("starter_character_id", NullValueHandling = NullValueHandling.Ignore)]
            public string StarterCharacterId { get; set; }
        }
    }
}
