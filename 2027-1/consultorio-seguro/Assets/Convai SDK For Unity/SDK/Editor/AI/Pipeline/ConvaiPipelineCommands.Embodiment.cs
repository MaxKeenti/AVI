using System.Threading.Tasks;
using Convai.Editor.Embodiment.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureEmbodiment", "Sets a Convai character up so it can come alive: works out its rig now instead of at runtime, adds the expressive features you name — whichever of Gaze, Emotion, Body Animation, Body Language and Conversation Flow this project has installed — and assigns an Embodiment Preset the project already has. Previews by default. Never creates or edits an asset, and never tunes a feature; each feature has its own Configure tool for that.")]
        private static Task<object> ConfigureEmbodiment(
            [CliArg("characterInstanceId", "The Convai Character to set up. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("setUpRig", "Add the Character Rig component and work out the character's bones and face meshes now. Convai does this automatically at runtime either way; doing it now is how the result becomes visible and correctable. Default: true.")] bool? setUpRig = null,
            [CliArg("capabilities", "Which expressive features to add, by the name a user sees — 'Gaze', 'Emotion', 'Body Animation', 'Body Language', 'Conversation Flow'. Only features this project has installed can be named; call this tool with an unknown one and the error lists what is available. Features already on the character are left alone. Adds the component only; use the feature's own Configure tool to tune it.")] string[] capabilities = null,
            [CliArg("presetAssetPath", "Project path of an existing Embodiment Preset to assign, which hands one settings asset to each feature at once. Never creates one. Presets are optional.")] string presetAssetPath = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmbodimentMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureEmbodimentRequest>(
                    new { characterInstanceId, setUpRig, capabilities, presetAssetPath, dryRun })));

        [CliCommand("Convai", "DiagnoseEmbodiment", "Surveys one Convai character end to end: whether its rig is understood, which expressive features it has, which of them will actually do something and which are blocked or inert and why, which settings assets they run on, its Embodiment Preset, and — in Play Mode — what it is doing right now. Call this before any other Convai embodiment tool; it names the per-feature tool to call next. Read-only.")]
        private static Task<object> DiagnoseEmbodiment(
            [CliArg("characterInstanceId", "Character instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeCapabilities", "Include capabilities. Default: true.")] bool? includeCapabilities = null,
            [CliArg("includeRuntimeState", "Include runtime state. Default: true.")] bool? includeRuntimeState = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmbodimentMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseEmbodimentRequest>(
                    new { characterInstanceId, includeCapabilities, includeRuntimeState })));

        [CliCommand("Convai", "InspectEmbodimentPresets", "Lists the Embodiment Presets this project has and whether each one is valid, so a preset can be assigned to a character without guessing which assets exist. Also lists every expressive feature a preset can carry and the menu path that creates its settings asset. Read-only, and never creates or edits an asset.")]
        private static Task<object> InspectEmbodimentPresets(
            [CliArg("folderPaths", "Project folders to search, e.g. 'Assets/Characters'. Omit to search the whole project.")] string[] folderPaths = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmbodimentMcpTools.InspectPresets(ConvaiPipelineRequest.Create<InspectEmbodimentPresetsRequest>(
                    new { folderPaths })));
    }
}
