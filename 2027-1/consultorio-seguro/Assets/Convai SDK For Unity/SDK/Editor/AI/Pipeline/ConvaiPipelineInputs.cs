using Convai.Domain.Types;
using Convai.Modules.Narrative;
using Convai.Runtime.Actions;
using Newtonsoft.Json;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal enum EndUserIdRequirement
    {
        required,
        optional
    }

    internal enum OverrideKey
    {
        hearing_range_m,
        pause_hysteresis_m,
        address_radius_m,
        group_radius_m,
        gaze_dwell_threshold,
        lull_seconds,
        player_reply_wait_seconds,
        reply_to_question_window_seconds,
        empty_transcript_timeout_seconds,
        greeting_reentry_seconds,
        line_timeout_seconds
    }

    internal sealed class AimOffsetInput : IStructuredCommandInput
    {
        [JsonProperty("x")]
        [CliArg("x", "X. Default: 0.")]
        public double? X { get; set; }

        [JsonProperty("y")]
        [CliArg("y", "Y. Default: 0.")]
        public double? Y { get; set; }

        [JsonProperty("z")]
        [CliArg("z", "Z. Default: 0.")]
        public double? Z { get; set; }
    }

    internal sealed class ApplySceneTagsObjectInput : IStructuredCommandInput
    {
        [JsonProperty("instanceId")]
        [CliArg("instanceId", "GameObject instance ID from the run's results.", Required = true)]
        public string InstanceId { get; set; }

        [JsonProperty("name")]
        [CliArg("name", "Replacement name. Omit to keep the proposed one.")]
        public string Name { get; set; }

        [JsonProperty("description")]
        [CliArg("description", "Replacement description. Omit to keep the proposed one.")]
        public string Description { get; set; }
    }

    internal sealed class ConfigureActionsCharacterInput : IStructuredCommandInput
    {
        [JsonProperty("name")]
        [CliArg("name", "Canonical target name.", Required = true)]
        public string Name { get; set; }

        [JsonProperty("description")]
        [CliArg("description", "Character bio.")]
        public string Description { get; set; }

        [JsonProperty("gameObjectInstanceId")]
        [CliArg("gameObjectInstanceId", "Active-scene GameObject instance ID.", Required = true)]
        public string GameObjectInstanceId { get; set; }
    }

    internal sealed class ConfigureActionsDefinitionInput : IStructuredCommandInput
    {
        [JsonProperty("name")]
        [CliArg("name", "Canonical backend action name.", Required = true)]
        public string Name { get; set; }

        [JsonProperty("description")]
        [CliArg("description", "Grounding description.")]
        public string Description { get; set; }

        [JsonProperty("parameters")]
        [CliArg("parameters", "Ordered typed parameters.")]
        public ConfigureActionsDefinitionParameterInput[] Parameters { get; set; }

        [JsonProperty("targetRequirement")]
        [CliArg("targetRequirement", "Required target kind. Default: None.")]
        public ConvaiActionTargetRequirement? TargetRequirement { get; set; }

        [JsonProperty("executorInstanceId")]
        [CliArg("executorInstanceId", "Existing IConvaiActionExecutor component instance ID; zero creates an unwired UnityEvent placeholder. Default: 0.")]
        public string ExecutorInstanceId { get; set; }

        [JsonProperty("timeoutSeconds")]
        [CliArg("timeoutSeconds", "Per-step timeout; zero disables it. Default: 0. Minimum: 0.")]
        public double? TimeoutSeconds { get; set; }

        [JsonProperty("waitForBotSpeech")]
        [CliArg("waitForBotSpeech", "Wait for bot speech before the first action. Default: false.")]
        public bool? WaitForBotSpeech { get; set; }

        [JsonProperty("delayAfterBotSpeechSeconds")]
        [CliArg("delayAfterBotSpeechSeconds", "Delay after speech gate release. Default: 0. Minimum: 0.")]
        public double? DelayAfterBotSpeechSeconds { get; set; }

        [JsonProperty("enabled")]
        [CliArg("enabled", "Whether the character knows about and offers this action; omit to leave the authored value unchanged. Default: null. New actions are enabled.")]
        public bool? Enabled { get; set; }

        [JsonProperty("category")]
        [CliArg("category", "Actions Editor category, organization only; empty files it as uncategorized. Omit to leave the authored value unchanged.")]
        public string Category { get; set; }

        [JsonProperty("failurePolicy")]
        [CliArg("failurePolicy", "What a failure of this action does to the rest of its batch. Omit to leave the authored value unchanged. Default: null. New actions use UseDispatcherDefault.")]
        public ConvaiActionFailurePolicyOverride? FailurePolicy { get; set; }

        [JsonProperty("answerDelivery")]
        [CliArg("answerDelivery", "What the character does with an answer this action returns. Omit to leave the authored value unchanged. Default: null. New actions use UseCharacterSetting.")]
        public ConvaiActionAnswerDelivery? AnswerDelivery { get; set; }
    }

    internal sealed class ConfigureActionsDefinitionParameterInput : IStructuredCommandInput
    {
        [JsonProperty("name")]
        [CliArg("name", "Wire parameter name.", Required = true)]
        public string Name { get; set; }

        [JsonProperty("description")]
        [CliArg("description", "Grounding description.")]
        public string Description { get; set; }

        [JsonProperty("type")]
        [CliArg("type", "Parameter coercion type. Default: Auto.")]
        public ConvaiActionParameterType? Type { get; set; }

        [JsonProperty("connector")]
        [CliArg("connector", "Optional connector word; first parameter must leave this empty.")]
        public string Connector { get; set; }

        [JsonProperty("choices")]
        [CliArg("choices", "Allowed values for Choice parameters.")]
        public string[] Choices { get; set; }
    }

    internal sealed class ConfigureActionsObjectInput : IStructuredCommandInput
    {
        [JsonProperty("name")]
        [CliArg("name", "Canonical target name.", Required = true)]
        public string Name { get; set; }

        [JsonProperty("description")]
        [CliArg("description", "Object grounding description.")]
        public string Description { get; set; }

        [JsonProperty("gameObjectInstanceId")]
        [CliArg("gameObjectInstanceId", "Active-scene GameObject instance ID.", Required = true)]
        public string GameObjectInstanceId { get; set; }
    }

    internal sealed class ConfigureGroupConversationMemberInput : IStructuredCommandInput
    {
        [JsonProperty("characterInstanceId")]
        [CliArg("characterInstanceId", "Character GameObject instance ID.", Required = true)]
        public string CharacterInstanceId { get; set; }

        [JsonProperty("aliases")]
        [CliArg("aliases", "Other words the player may use for this character, such as \"boss\". At most 5, each at most 32 characters.")]
        public string[] Aliases { get; set; }
    }

    internal sealed class ConfigureGroupConversationOverrideInput : IStructuredCommandInput
    {
        [JsonProperty("key")]
        [CliArg("key", "Contract key. Distances are meters, timings seconds, gaze_dwell_threshold a share of the press, above 0 and at most 1.", Required = true)]
        public OverrideKey? Key { get; set; }

        [JsonProperty("value")]
        [CliArg("value", "Greater than 0 (pause_hysteresis_m may be 0); distances at most 1000 m, timings at most 3600 s; gaze_dwell_threshold above 0 and at most 1. Required unless useServerDefault is true.")]
        public double? Value { get; set; }

        [JsonProperty("useServerDefault")]
        [CliArg("useServerDefault", "Stop overriding this key, so the server's default applies.")]
        public bool? UseServerDefault { get; set; }
    }

    internal sealed class ConfigureGroupConversationTopicInput : IStructuredCommandInput
    {
        [JsonProperty("id")]
        [CliArg("id", "Unique, at most 64 characters. Empty uses t1, t2, ... by position.")]
        public string Id { get; set; }

        [JsonProperty("text")]
        [CliArg("text", "What the characters discuss. At most 500 characters.", Required = true)]
        public string Text { get; set; }

        [JsonProperty("starterCharacterInstanceId")]
        [CliArg("starterCharacterInstanceId", "Character GameObject that opens this topic.")]
        public string StarterCharacterInstanceId { get; set; }

        [JsonProperty("starterCharacterName")]
        [CliArg("starterCharacterName", "Character or GameObject name of the opener, used when no instance ID is sent.")]
        public string StarterCharacterName { get; set; }
    }

    internal sealed class ConfigureNarrativeSectionInput : IStructuredCommandInput
    {
        [JsonProperty("sectionId")]
        [CliArg("sectionId", "Section id.", Required = true)]
        public string SectionId { get; set; }

        [JsonProperty("sectionName")]
        [CliArg("sectionName", "Section name.")]
        public string SectionName { get; set; }
    }

    internal sealed class ConfigureNarrativeTemplateKeyInput : IStructuredCommandInput
    {
        [JsonProperty("key")]
        [CliArg("key", "Key.", Required = true)]
        public string Key { get; set; }

        [JsonProperty("value")]
        [CliArg("value", "Value.")]
        public string Value { get; set; }
    }

    internal sealed class ConfigureNarrativeTriggerInput : IStructuredCommandInput
    {
        [JsonProperty("hostInstanceId")]
        [CliArg("hostInstanceId", "Host instance ID. Default: 0.")]
        public string HostInstanceId { get; set; }

        [JsonProperty("triggerId")]
        [CliArg("triggerId", "Trigger id.", Required = true)]
        public string TriggerId { get; set; }

        [JsonProperty("triggerName")]
        [CliArg("triggerName", "Trigger name.")]
        public string TriggerName { get; set; }

        [JsonProperty("activationMode")]
        [CliArg("activationMode", "Activation mode.")]
        public TriggerActivationMode? ActivationMode { get; set; }

        [JsonProperty("proximityRadius")]
        [CliArg("proximityRadius", "Proximity radius. Default: 3.")]
        public double? ProximityRadius { get; set; }

        [JsonProperty("timeDelay")]
        [CliArg("timeDelay", "Time delay. Default: 0.")]
        public double? TimeDelay { get; set; }

        [JsonProperty("triggerOnce")]
        [CliArg("triggerOnce", "Trigger once. Default: true.")]
        public bool? TriggerOnce { get; set; }

        [JsonProperty("playerLayerMask")]
        [CliArg("playerLayerMask", "Player layer mask. Default: -1.")]
        public int? PlayerLayerMask { get; set; }

        [JsonProperty("playerTag")]
        [CliArg("playerTag", "Player tag. Default: Player.")]
        public string PlayerTag { get; set; }
    }

    internal sealed class TagSceneObjectsTargetInput : IStructuredCommandInput
    {
        [JsonProperty("instanceId")]
        [CliArg("instanceId", "GameObject instance ID, for example from Convai.FindSceneTagCandidates.", Required = true)]
        public string InstanceId { get; set; }

        [JsonProperty("note")]
        [CliArg("note", "Optional correction for this object, up to 300 characters, for example \"This is a reading lamp, not a microphone.\".")]
        public string Note { get; set; }
    }
}
