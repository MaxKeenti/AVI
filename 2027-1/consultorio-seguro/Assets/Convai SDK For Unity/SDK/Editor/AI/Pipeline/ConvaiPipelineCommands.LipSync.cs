using System.Threading.Tasks;
using Convai.Modules.LipSync;
using Convai.Modules.LipSync.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureLipSync", "Previews or configures Convai lip sync using existing meshes, shipped profiles, and optional existing maps. Never creates or mutates assets.")]
        private static Task<object> ConfigureLipSync(
            [CliArg("characterInstanceId", "Character instance ID.", Required = true)] string characterInstanceId,
            [CliArg("meshInstanceIds", "Mesh instance IDs.")] string[] meshInstanceIds = null,
            [CliArg("profile", "Profile. Default: Auto.")] string profile = null,
            [CliArg("mappingAssetPath", "Mapping asset path.")] string mappingAssetPath = null,
            [CliArg("latencyMode", "Latency mode. Default: Balanced.")] LipSyncLatencyMode? latencyMode = null,
            [CliArg("dryRun", "Dry run. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiLipSyncMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureLipSyncRequest>(
                    new { characterInstanceId, meshInstanceIds, profile, mappingAssetPath, latencyMode, dryRun })));

        [CliCommand("Convai", "DiagnoseLipSync", "Diagnoses Convai lip-sync component, meshes, blendshape compatibility, mapping, profile, and sanitized runtime buffer state.")]
        private static Task<object> DiagnoseLipSync(
            [CliArg("characterInstanceId", "Character instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeRuntimeMetrics", "Include runtime metrics. Default: true.")] bool? includeRuntimeMetrics = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiLipSyncMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseLipSyncRequest>(
                    new { characterInstanceId, includeRuntimeMetrics })));
    }
}
