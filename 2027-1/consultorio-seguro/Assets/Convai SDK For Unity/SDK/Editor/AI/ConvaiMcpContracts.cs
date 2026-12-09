
namespace Convai.Editor.AI
{
    /// <summary>Guidance topics available to AI clients.</summary>
    public enum ConvaiGuidanceTopic
    {
        Overview,
        Setup,
        Actions,
        DynamicContext,
        Vision,
        Narrative,
        Embodiment,
        Events,
        Runtime,
        Gaze,
        BodyAnimation,
        BodyLanguage,
        Emotion,
        MultiCharacter,
        SceneTagging
    }

    /// <summary>Validation scopes supported by the foundation MCP tools.</summary>
    public enum ConvaiValidationScope
    {
        All,
        Project,
        Scene
    }

    /// <summary>Live roster mutation supported by <c>Convai.UpdateCharacterRoster</c>.</summary>
    public enum ConvaiCharacterRosterOperation
    {
        Add,
        Remove
    }

    /// <summary>Input for <c>Convai.SetConversationTarget</c>.</summary>
    [ConvaiMcpTool("Convai.SetConversationTarget", ClientTimeoutSeconds = 75)]
    public sealed class ConvaiSetConversationTargetRequest
    {
        public long ManagerInstanceId { get; set; }

        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }

        public bool DryRun { get; set; } = true;

        [ConvaiMcpParameter(Minimum = 0.1, Maximum = 60)]
        public float TimeoutSeconds { get; set; } = 10f;
    }

    /// <summary>Input for <c>Convai.GetCharacterMemorySettings</c>.</summary>
    [ConvaiMcpTool("Convai.GetCharacterMemorySettings")]
    public sealed class ConvaiGetCharacterMemorySettingsRequest
    {
        public long CharacterInstanceId { get; set; }

        public string CharacterId { get; set; }
    }

    /// <summary>Input for <c>Convai.SetCharacterMemorySettings</c>.</summary>
    [ConvaiMcpTool("Convai.SetCharacterMemorySettings")]
    public sealed class ConvaiSetCharacterMemorySettingsRequest
    {
        public long CharacterInstanceId { get; set; }

        public string CharacterId { get; set; }

        public bool? Enabled { get; set; }

        [ConvaiMcpParameter(Choices = new[] { "required", "optional" })]
        public string EndUserIdRequirement { get; set; }

        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.UpdateCharacterRoster</c>.</summary>
    [ConvaiMcpTool("Convai.UpdateCharacterRoster")]
    public sealed class ConvaiUpdateCharacterRosterRequest
    {
        public ConvaiCharacterRosterOperation Operation { get; set; } = ConvaiCharacterRosterOperation.Add;

        public long RoomManagerInstanceId { get; set; }

        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }

        public long ReplacementTargetCharacterInstanceId { get; set; }

        public bool DryRun { get; set; } = true;

        [ConvaiMcpParameter(Minimum = 0.1, Maximum = 15)]
        public float TimeoutSeconds { get; set; } = 15f;
    }

    /// <summary>Input for <c>Convai.WaitForCharacterReady</c>.</summary>
    [ConvaiMcpTool("Convai.WaitForCharacterReady", ClientTimeoutSeconds = 75)]
    public sealed class ConvaiWaitForCharacterReadyRequest
    {
        public long RoomManagerInstanceId { get; set; }

        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }

        [ConvaiMcpParameter(Minimum = 0.1, Maximum = 60)]
        public float TimeoutSeconds { get; set; } = 30f;
    }

    /// <summary>Input for <c>Convai.SimulateConversationTargeting</c>.</summary>
    [ConvaiMcpTool("Convai.SimulateConversationTargeting")]
    public sealed class ConvaiSimulateConversationTargetingRequest
    {
        public long ManagerInstanceId { get; set; }

        public long ViewCameraInstanceId { get; set; }

        public bool IncludeInactive { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.SetupMultiCharacterRoster</c>.</summary>
    [ConvaiMcpTool("Convai.SetupMultiCharacterRoster")]
    public sealed class ConvaiSetupMultiCharacterRosterRequest
    {
        public long ManagerInstanceId { get; set; }

        [ConvaiMcpParameter(Required = true)]
        public long[] CharacterInstanceIds { get; set; }

        public long InitialCharacterInstanceId { get; set; }

        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.WaitForMultiCharacterState</c>.</summary>
    [ConvaiMcpTool("Convai.WaitForMultiCharacterState", ClientTimeoutSeconds = 75)]
    public sealed class ConvaiWaitForMultiCharacterStateRequest
    {
        public long ManagerInstanceId { get; set; }

        public long ExpectedActiveCharacterInstanceId { get; set; }

        [ConvaiMcpParameter(Minimum = -1)]
        public int ExpectedRosterSize { get; set; } = -1;

        [ConvaiMcpParameter(Minimum = -1)]
        public int MinimumRosterEpoch { get; set; } = -1;

        [ConvaiMcpParameter(Minimum = -1)]
        public int MinimumRouteEpoch { get; set; } = -1;

        public bool RequireAllCharactersReady { get; set; }

        public bool RequireConversationAvailable { get; set; }

        [ConvaiMcpParameter(Minimum = 0.1, Maximum = 60)]
        public float TimeoutSeconds { get; set; } = 30f;
    }

    /// <summary>Input for <c>Convai.GetGuidance</c>.</summary>
    [ConvaiMcpTool("Convai.GetGuidance")]
    public sealed class ConvaiGuidanceRequest
    {
        public ConvaiGuidanceTopic Topic { get; set; } = ConvaiGuidanceTopic.Overview;
    }

    /// <summary>Input for <c>Convai.InspectScene</c>.</summary>
    [ConvaiMcpTool("Convai.InspectScene")]
    public sealed class ConvaiSceneInspectionRequest
    {
        public bool IncludeInactive { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.ValidateSetup</c>.</summary>
    [ConvaiMcpTool("Convai.ValidateSetup")]
    public sealed class ConvaiValidationRequest
    {
        public ConvaiValidationScope Scope { get; set; } = ConvaiValidationScope.All;
    }
}
