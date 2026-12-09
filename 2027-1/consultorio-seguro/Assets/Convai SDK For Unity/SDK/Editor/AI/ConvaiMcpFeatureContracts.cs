using Convai.Editor.Actions;
using System.Collections.Generic;
using Convai.Runtime.Events;

namespace Convai.Editor.AI
{
    public enum ConvaiTranscriptToolMode { EventRelay = 1, ChatUI = 2, WorldSpaceChatUI = 3 }

    public sealed class ConvaiActionTargetInput
    {
        [ConvaiMcpParameter(Required = true)]
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        [ConvaiMcpParameter(Required = true)]
        public long GameObjectInstanceId { get; set; }
    }

    [ConvaiMcpTool("Convai.ConfigureActions")]
    internal sealed class ConvaiConfigureActionsRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public ConvaiActionDefinitionDto[] Definitions { get; set; } = System.Array.Empty<ConvaiActionDefinitionDto>();
        public ConvaiActionTargetInput[] Objects { get; set; } = System.Array.Empty<ConvaiActionTargetInput>();
        public ConvaiActionTargetInput[] Characters { get; set; } = System.Array.Empty<ConvaiActionTargetInput>();
        public string InitialAttentionObject { get; set; } = string.Empty;
        public bool DryRun { get; set; } = true;
    }

    [ConvaiMcpTool("Convai.DiagnoseActions")]
    public sealed class ConvaiDiagnoseActionsRequest
    {
        public long CharacterInstanceId { get; set; }
        public bool IncludeInactive { get; set; } = true;
    }

    [ConvaiMcpTool("Convai.SimulateAction", ClientTimeoutSeconds = 75)]
    public sealed class ConvaiSimulateActionRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        [ConvaiMcpParameter(Required = true)]
        public string ActionName { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public Dictionary<string, string> Parameters { get; set; } = new();
        [ConvaiMcpParameter(Minimum = 0.1, Maximum = 60)]
        public float TimeoutSeconds { get; set; } = 10f;
    }

    [ConvaiMcpTool("Convai.ConfigureTranscripts")]
    public sealed class ConvaiConfigureTranscriptsRequest
    {
        public long ManagerInstanceId { get; set; }
        public long HostInstanceId { get; set; }
        public ConvaiTranscriptToolMode Mode { get; set; } = ConvaiTranscriptToolMode.EventRelay;
        public ConvaiTranscriptEventRelay.SpeakerFilter SpeakerFilter { get; set; }
        public string CharacterIdFilter { get; set; } = string.Empty;
        public bool DryRun { get; set; } = true;
    }

    [ConvaiMcpTool("Convai.DiagnoseTranscripts")]
    public sealed class ConvaiDiagnoseTranscriptsRequest
    {
        public long ManagerInstanceId { get; set; }
        public bool IncludeText { get; set; }
    }
}
