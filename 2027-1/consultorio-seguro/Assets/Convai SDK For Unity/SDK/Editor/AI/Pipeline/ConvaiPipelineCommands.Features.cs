using System.Threading.Tasks;
using Convai.Runtime.Events;
using Newtonsoft.Json.Linq;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureActions", "Previews or safely upserts typed actions and explicit targets on a Convai character. Uses Undo and never saves.")]
        private static Task<object> ConfigureActions(
            [CliArg("characterInstanceId", "Character GameObject or component instance ID.", Required = true)] string characterInstanceId,
            [CliArg("definitions", "Typed action definitions to upsert by name.")] ConfigureActionsDefinitionInput[] definitions = null,
            [CliArg("objects", "Explicit actionable GameObjects to upsert by name.")] ConfigureActionsObjectInput[] objects = null,
            [CliArg("characters", "Explicit actionable characters to upsert by name.")] ConfigureActionsCharacterInput[] characters = null,
            [CliArg("initialAttentionObject", "Optional authored object name used as initial attention.")] string initialAttentionObject = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureActions(ConvaiPipelineRequest.Create<ConvaiConfigureActionsRequest>(
                    new { characterInstanceId, definitions, objects, characters, initialAttentionObject, dryRun })));

        [CliCommand("Convai", "DiagnoseActions", "Diagnoses action definitions, executors, targets, attention, dispatcher presence, and runtime availability without mutation.")]
        private static Task<object> DiagnoseActions(
            [CliArg("characterInstanceId", "Optional character instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeInactive", "Include inactive objects. Default: true.")] bool? includeInactive = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.DiagnoseActions(ConvaiPipelineRequest.Create<ConvaiDiagnoseActionsRequest>(
                    new { characterInstanceId, includeInactive })));

        [CliCommand("Convai", "SimulateAction", "Validates an action in Edit Mode or dispatches it through the real runtime dispatcher in Play Mode. Never changes Play Mode.")]
        private static Task<object> SimulateAction(
            [CliArg("characterInstanceId", "Character instance ID.", Required = true)] string characterInstanceId,
            [CliArg("actionName", "Configured action name.", Required = true)] string actionName,
            [CliArg("target", "Optional target name.")] string target = null,
            [CliArg("parameters", "Optional action parameter values keyed by authored parameter name.")] JObject parameters = null,
            [CliArg("timeoutSeconds", "Completion timeout. Default: 10. Minimum: 0.1. Maximum: 60.")] double? timeoutSeconds = null,
            [CliArg("timeout", "Seconds the client waits for this command. Keep it above timeoutSeconds so Convai reports its own timeout.")] double timeout = 75d) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.SimulateAction(ConvaiPipelineRequest.Create<ConvaiSimulateActionRequest>(
                    new { characterInstanceId, actionName, target, parameters, timeoutSeconds })));

        [CliCommand("Convai", "ConfigureTranscripts", "Previews or configures the canonical transcript facade, event relay, or shipped chat UI. Never changes ConvaiSettings or exposes text.")]
        private static Task<object> ConfigureTranscripts(
            [CliArg("managerInstanceId", "Optional manager instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("hostInstanceId", "Optional host GameObject instance ID. Default: 0.")] string hostInstanceId = null,
            [CliArg("mode", "Transcript mode. Default: EventRelay.")] ConvaiTranscriptToolMode? mode = null,
            [CliArg("speakerFilter", "Relay only this kind of speaker's entries. Default: Any.")] ConvaiTranscriptEventRelay.SpeakerFilter? speakerFilter = null,
            [CliArg("characterIdFilter", "Optional character ID filter.")] string characterIdFilter = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureTranscripts(ConvaiPipelineRequest.Create<ConvaiConfigureTranscriptsRequest>(
                    new { managerInstanceId, hostInstanceId, mode, speakerFilter, characterIdFilter, dryRun })));

        [CliCommand("Convai", "DiagnoseTranscripts", "Diagnoses transcript enablement, facade readiness, relays, UIs, and sanitized runtime timeline metadata.")]
        private static Task<object> DiagnoseTranscripts(
            [CliArg("managerInstanceId", "Optional manager instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("includeText", "Include transcript text only when explicitly requested. Default: false.")] bool? includeText = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.DiagnoseTranscripts(ConvaiPipelineRequest.Create<ConvaiDiagnoseTranscriptsRequest>(
                    new { managerInstanceId, includeText })));

    }
}
