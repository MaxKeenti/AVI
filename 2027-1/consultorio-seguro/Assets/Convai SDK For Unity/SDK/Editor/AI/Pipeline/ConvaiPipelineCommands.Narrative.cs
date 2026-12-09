using System.Threading.Tasks;
using Convai.Modules.Narrative.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureNarrative", "Previews or configures Unity-side Convai narrative section mappings, template keys, and triggers. Preserves unrelated entries and UnityEvents; never contacts the backend.")]
        private static Task<object> ConfigureNarrative(
            [CliArg("characterInstanceId", "Character instance ID.", Required = true)] string characterInstanceId,
            [CliArg("managerHostInstanceId", "Manager host instance ID. Default: 0.")] string managerHostInstanceId = null,
            [CliArg("sections", "Sections.")] ConfigureNarrativeSectionInput[] sections = null,
            [CliArg("templateKeys", "Template keys.")] ConfigureNarrativeTemplateKeyInput[] templateKeys = null,
            [CliArg("triggers", "Triggers.")] ConfigureNarrativeTriggerInput[] triggers = null,
            [CliArg("dryRun", "Dry run. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiNarrativeMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureNarrativeRequest>(
                    new { characterInstanceId, managerHostInstanceId, sections, templateKeys, triggers, dryRun })));

        [CliCommand("Convai", "DiagnoseNarrative", "Diagnoses Unity-side Convai narrative character bindings, duplicate/orphaned sections, template keys, triggers, player filters, cached sync errors, and runtime trigger state. Content stays hidden by default.")]
        private static Task<object> DiagnoseNarrative(
            [CliArg("characterInstanceId", "Character instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeInactive", "Include inactive. Default: true.")] bool? includeInactive = null,
            [CliArg("includeContent", "Include content. Default: false.")] bool? includeContent = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiNarrativeMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseNarrativeRequest>(
                    new { characterInstanceId, includeInactive, includeContent })));

    }
}
