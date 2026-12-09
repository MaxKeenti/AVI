#nullable enable
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Convai.CoreApi
{
    /// <summary>
    /// The <c>group_conversation</c> object of a room-connect request. Its presence turns the room into a
    /// group voice conversation, where the service decides which character speaks next.
    /// </summary>
    /// <remarks>
    /// The service owns every default, so <see cref="Spatial" /> and <see cref="Timing" /> stay null, and
    /// off the wire, unless the author overrides something.
    /// </remarks>
    public sealed class GroupConversationConnectRequest
    {
        [JsonProperty("version")]
        public string Version { get; set; } = "0.1";

        [JsonProperty("player", NullValueHandling = NullValueHandling.Ignore)]
        public GroupConversationPlayer? Player { get; set; }

        [JsonProperty("scene", NullValueHandling = NullValueHandling.Ignore)]
        public GroupConversationScene? Scene { get; set; }

        [JsonProperty("spatial", NullValueHandling = NullValueHandling.Ignore)]
        public GroupConversationSpatialOverrides? Spatial { get; set; }

        [JsonProperty("timing", NullValueHandling = NullValueHandling.Ignore)]
        public GroupConversationTimingOverrides? Timing { get; set; }
    }

    public sealed class GroupConversationPlayer
    {
        /// <summary>How the characters refer to the player. The service defaults it to "the visitor".</summary>
        [JsonProperty("display_name", NullValueHandling = NullValueHandling.Ignore)]
        public string? DisplayName { get; set; }
    }

    public sealed class GroupConversationScene
    {
        /// <summary>The situation every character knows. Required, at most 4000 characters.</summary>
        [JsonProperty("brief")]
        public string Brief { get; set; } = string.Empty;

        /// <summary>Ordered topics, at most 20.</summary>
        [JsonProperty("topics", NullValueHandling = NullValueHandling.Ignore)]
        public List<GroupConversationTopic>? Topics { get; set; }
    }

    public sealed class GroupConversationTopic
    {
        /// <summary>Unique within the scene, at most 64 characters.</summary>
        [JsonProperty("id")]
        public string Id { get; set; } = string.Empty;

        /// <summary>At most 500 characters.</summary>
        [JsonProperty("text")]
        public string Text { get; set; } = string.Empty;

        /// <summary>The roster <c>character_id</c> that opens this topic, or null to let the service choose.</summary>
        [JsonProperty("starter_character_id", NullValueHandling = NullValueHandling.Ignore)]
        public string? StarterCharacterId { get; set; }
    }

    public sealed class GroupConversationSpatialOverrides
    {
        [JsonProperty("hearing_range_m", NullValueHandling = NullValueHandling.Ignore)]
        public float? HearingRangeM { get; set; }

        [JsonProperty("pause_hysteresis_m", NullValueHandling = NullValueHandling.Ignore)]
        public float? PauseHysteresisM { get; set; }

        [JsonProperty("address_radius_m", NullValueHandling = NullValueHandling.Ignore)]
        public float? AddressRadiusM { get; set; }

        [JsonProperty("group_radius_m", NullValueHandling = NullValueHandling.Ignore)]
        public float? GroupRadiusM { get; set; }

        [JsonProperty("gaze_dwell_threshold", NullValueHandling = NullValueHandling.Ignore)]
        public float? GazeDwellThreshold { get; set; }
    }

    public sealed class GroupConversationTimingOverrides
    {
        [JsonProperty("lull_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? LullSeconds { get; set; }

        [JsonProperty("player_reply_wait_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? PlayerReplyWaitSeconds { get; set; }

        [JsonProperty("reply_to_question_window_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? ReplyToQuestionWindowSeconds { get; set; }

        [JsonProperty("empty_transcript_timeout_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? EmptyTranscriptTimeoutSeconds { get; set; }

        [JsonProperty("greeting_reentry_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? GreetingReentrySeconds { get; set; }

        [JsonProperty("line_timeout_seconds", NullValueHandling = NullValueHandling.Ignore)]
        public float? LineTimeoutSeconds { get; set; }
    }
}
