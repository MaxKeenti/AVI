using Convai.Domain.Types;
using Convai.Runtime.Conversation;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     Input for <c>Convai.ConfigureRoom</c>. Each inline setting is optional: omitting one keeps the
    ///     room's current value, and a room the tool adds starts from the <c>ConvaiRoomManager</c> defaults.
    ///     The tool never changes microphone processing, push-to-talk policy or interruption options.
    /// </summary>
    [ConvaiMcpTool("Convai.ConfigureRoom")]
    public sealed class ConvaiConfigureRoomRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long TargetInstanceId { get; set; }

        public ConversationInputMode? InputMode { get; set; }

        public bool? ConnectOnStart { get; set; }

        public ConvaiServerEndpoint? ServerEndpoint { get; set; }

        public ConvaiVisionContextMode? VisionMode { get; set; }

        public string PushToTalkKey { get; set; }

        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.ConfigurePlayer</c>.</summary>
    [ConvaiMcpTool("Convai.ConfigurePlayer")]
    public sealed class ConvaiConfigurePlayerRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long TargetInstanceId { get; set; }

        public long ManagerInstanceId { get; set; }

        public string PlayerName { get; set; } = "Player";

        public string PlayerId { get; set; } = string.Empty;

        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.ConfigureCharacter</c>.</summary>
    [ConvaiMcpTool("Convai.ConfigureCharacter")]
    public sealed class ConvaiConfigureCharacterRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long TargetInstanceId { get; set; }

        public long ManagerInstanceId { get; set; }

        public string CharacterId { get; set; } = string.Empty;

        public string CharacterName { get; set; } = string.Empty;

        public bool AddAudioOutput { get; set; } = true;

        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.SetupConversationScene</c>.</summary>
    [ConvaiMcpTool("Convai.SetupConversationScene")]
    public sealed class ConvaiSetupConversationSceneRequest
    {
        public long ManagerInstanceId { get; set; }

        public long PlayerInstanceId { get; set; }

        public long CharacterInstanceId { get; set; }

        public string CharacterId { get; set; } = string.Empty;

        public string CharacterName { get; set; } = "Convai Character";

        public string PlayerName { get; set; } = "Player";

        public string PlayerId { get; set; } = string.Empty;

        public ConversationInputMode InputMode { get; set; } = ConversationInputMode.HandsFree;

        public bool ConnectOnStart { get; set; } = true;

        public bool CreatePlaceholders { get; set; } = true;

        public bool DryRun { get; set; } = true;
    }

    /// <summary>
    ///     Input for <c>Convai.ConfigureConversationTargeting</c>. Every field is optional, and omitting one
    ///     leaves that setting exactly as the project authored it.
    /// </summary>
    [ConvaiMcpTool("Convai.ConfigureConversationTargeting")]
    public sealed class ConvaiConfigureConversationTargetingRequest
    {
        public long ManagerInstanceId { get; set; }

        public ConversationTargetingMode? TargetingMode { get; set; }

        public float? MaxDistance { get; set; }

        public float? MaxAngle { get; set; }

        public float? SwitchMargin { get; set; }

        public float? ProximityMargin { get; set; }

        public float? SwitchDelaySeconds { get; set; }

        public long? ViewCameraInstanceId { get; set; }

        public bool? ClearViewCamera { get; set; }

        public long? InitialCharacterInstanceId { get; set; }

        public bool? ClearInitialCharacter { get; set; }

        public long[] IncludedCharacterInstanceIds { get; set; }

        public bool? IncludeAllCharacters { get; set; }

        public bool DryRun { get; set; } = true;
    }

    /// <summary>
    ///     Input for <c>Convai.ConfigureGroupConversation</c>. Every field is optional, and omitting one leaves that
    ///     setting exactly as the project authored it. Topics and members are exact lists: sending one replaces the
    ///     authored list.
    /// </summary>
    [ConvaiMcpTool("Convai.ConfigureGroupConversation")]
    public sealed class ConvaiConfigureGroupConversationRequest
    {
        public long TargetInstanceId { get; set; }

        public string SceneBrief { get; set; }

        public string PlayerDisplayName { get; set; }

        public ConvaiGroupConversationTopicInput[] Topics { get; set; }

        public ConvaiGroupConversationMemberInput[] Members { get; set; }

        public long? AnchorInstanceId { get; set; }

        public bool? ClearAnchor { get; set; }

        public ConvaiGroupConversationOverrideInput[] Overrides { get; set; }

        public bool? DriveGaze { get; set; }

        public bool DryRun { get; set; } = true;
    }

    /// <summary>One topic for <c>Convai.ConfigureGroupConversation</c>.</summary>
    public sealed class ConvaiGroupConversationTopicInput
    {
        /// <summary>Unique, at most 64 characters. Empty uses t1, t2, ... by position at connect.</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>What the characters discuss. Required, at most 500 characters.</summary>
        [ConvaiMcpParameter(Required = true)]
        public string Text { get; set; } = string.Empty;

        /// <summary>The character GameObject that opens the topic. Zero falls back to the name, then to none.</summary>
        public long StarterCharacterInstanceId { get; set; }

        /// <summary>The opening character's name or GameObject name, used when no instance ID is given.</summary>
        public string StarterCharacterName { get; set; } = string.Empty;
    }

    /// <summary>One member's settings for <c>Convai.ConfigureGroupConversation</c>.</summary>
    public sealed class ConvaiGroupConversationMemberInput
    {
        /// <summary>The character GameObject. Required.</summary>
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }

        /// <summary>Other words the player may use for this character. At most 5, each at most 32 characters.</summary>
        public string[] Aliases { get; set; } = System.Array.Empty<string>();
    }

    /// <summary>One spatial or timing override for <c>Convai.ConfigureGroupConversation</c>.</summary>
    public sealed class ConvaiGroupConversationOverrideInput
    {
        /// <summary>The contract key, such as <c>hearing_range_m</c> or <c>lull_seconds</c>.</summary>
        [ConvaiMcpParameter(Required = true, Choices = new[] { "hearing_range_m", "pause_hysteresis_m", "address_radius_m", "group_radius_m", "gaze_dwell_threshold", "lull_seconds", "player_reply_wait_seconds", "reply_to_question_window_seconds", "empty_transcript_timeout_seconds", "greeting_reentry_seconds", "line_timeout_seconds" })]
        public string Key { get; set; } = string.Empty;

        /// <summary>
        ///     The value to send at connect. Greater than 0 (pause_hysteresis_m may be 0); distances at most 1000 m,
        ///     timings at most 3600 s; gaze_dwell_threshold above 0 and at most 1. Required unless
        ///     <see cref="UseServerDefault" /> is true, which ignores it.
        /// </summary>
        public float? Value { get; set; }

        /// <summary>Stop overriding the key, so the server's default applies again.</summary>
        public bool UseServerDefault { get; set; }
    }

    /// <summary>Input for <c>Convai.DiagnoseConversation</c>.</summary>
    [ConvaiMcpTool("Convai.DiagnoseConversation")]
    public sealed class ConvaiDiagnoseConversationRequest
    {
        public long CharacterInstanceId { get; set; }

        public bool IncludeInactive { get; set; } = true;

        public bool IncludeRecentMultiCharacterEvents { get; set; }
    }
}
