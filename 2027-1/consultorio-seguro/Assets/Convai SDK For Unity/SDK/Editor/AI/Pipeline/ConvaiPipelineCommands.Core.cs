using System.Threading.Tasks;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "GetGuidance", "Names the Convai skill reference, tools and documentation for a topic. Call before configuring a Convai feature; do not use for generic Unity operations.")]
        private static Task<object> GetGuidance(
            [CliArg("topic", "Convai workflow topic to load. Default: Overview.")] ConvaiGuidanceTopic? topic = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.GetGuidance(ConvaiPipelineRequest.Create<ConvaiGuidanceRequest>(
                    new { topic })));

        [CliCommand("Convai", "GetProjectStatus", "Reads Convai SDK and Unity Pipeline versions and non-secret project configuration status. Never returns the Convai API key.")]
        private static Task<object> GetProjectStatus() =>
            ConvaiPipelineResult.Run(() => ConvaiMcpTools.GetProjectStatus());

        [CliCommand("Convai", "InspectScene", "Inspects open scenes for Convai managers, rooms, players, and characters. Use returned instance IDs for later mutations.")]
        private static Task<object> InspectScene(
            [CliArg("includeInactive", "Include disabled GameObjects and components in the inspection. Default: true.")] bool? includeInactive = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.InspectScene(ConvaiPipelineRequest.Create<ConvaiSceneInspectionRequest>(
                    new { includeInactive })));

        [CliCommand("Convai", "ValidateSetup", "Validates Convai project and scene readiness without changing assets or scenes. Call before and after Convai authoring operations.")]
        private static Task<object> ValidateSetup(
            [CliArg("scope", "Validation scope. Default: All.")] ConvaiValidationScope? scope = null) =>
            ConvaiPipelineResult.RunReport(() =>
                ConvaiMcpTools.ValidateSetup(ConvaiPipelineRequest.Create<ConvaiValidationRequest>(
                    new { scope })));

        [CliCommand("Convai", "DiagnoseConversation", "Diagnoses active-scene Convai conversation readiness and runtime state with ranked evidence and suggested fixes. Never mutates the project or returns API keys.")]
        private static Task<object> DiagnoseConversation(
            [CliArg("characterInstanceId", "Optional focused character instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeInactive", "Include inactive scene objects. Default: true.")] bool? includeInactive = null,
            [CliArg("includeRecentMultiCharacterEvents", "Include up to 20 recent sanitized target, roster, and availability events from an active trace. Default: false.")] bool? includeRecentMultiCharacterEvents = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.DiagnoseConversation(ConvaiPipelineRequest.Create<ConvaiDiagnoseConversationRequest>(
                    new { characterInstanceId, includeInactive, includeRecentMultiCharacterEvents })));

        [CliCommand("Convai", "TraceRuntimeEvents", "Starts, reads, clears, or stops a bounded editor-only Convai runtime event trace. Transcript capture is off by default.")]
        private static Task<object> TraceRuntimeEvents(
            [CliArg("operation", "Trace operation. Default: Read.")] ConvaiRuntimeTraceOperation? operation = null,
            [CliArg("managerInstanceId", "Optional active-scene manager instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("characterInstanceId", "Optional active-scene character instance ID filter. Default: 0.")] string characterInstanceId = null,
            [CliArg("eventFilters", "Optional event type or category filters.")] string[] eventFilters = null,
            [CliArg("limit", "Limit. Default: 100. Minimum: 1. Maximum: 256.")] int? limit = null,
            [CliArg("captureTranscripts", "Capture transcript entry changes with their text, and spoken lines (length only). Off by default.")] bool? captureTranscripts = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.TraceRuntimeEvents(ConvaiPipelineRequest.Create<ConvaiRuntimeTraceRequest>(
                    new { operation, managerInstanceId, characterInstanceId, eventFilters, limit,
                        captureTranscripts })));
    }
}
