using System.Threading.Tasks;
using Convai.Modules.BodyLanguage.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureBodyLanguage", "Adds Convai Body Language to a character so it breathes, shifts its weight, sways and gestures as it talks, and gives it a personality by assigning a Body Language Profile the project already has. Previews by default. Never creates or edits an asset, and refuses a character whose rig cannot drive the module rather than adding something inert.")]
        private static Task<object> ConfigureBodyLanguage(
            [CliArg("characterInstanceId", "The Convai Character to configure. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("personalityAssetPath", "Project path of an existing Body Language Profile to give this character a personality. Never creates one — if the project has none, the response lists what it does have and names the menu path that makes a new one. Omit to leave the personality unchanged.")] string personalityAssetPath = null,
            [CliArg("assignDefaultPersonality", "Give a character with no personality the shipped one, or the first the project has. Leaves an existing personality alone. Default: false.")] bool? assignDefaultPersonality = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyLanguageMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureBodyLanguageRequest>(
                    new { personalityAssetPath, characterInstanceId, assignDefaultPersonality, dryRun })));

        [CliCommand("Convai", "DiagnoseBodyLanguage", "Explains what a character's body is doing and why: what its rig offers, which personality tunes it and which behaviors that personality switches off, which other Convai modules share its body and what each one changes, and — in Play Mode — its live posture, breathing, weight shifts and gesture suppression. Answers \"why isn't this character moving?\". Read-only.")]
        private static Task<object> DiagnoseBodyLanguage(
            [CliArg("characterInstanceId", "The Convai Character to diagnose. 0 uses the only one in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeRuntimeState", "Include what the character's body is doing right now. Play Mode only. Default: true.")] bool? includeRuntimeState = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyLanguageMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseBodyLanguageRequest>(
                    new { characterInstanceId, includeRuntimeState })));

        [CliCommand("Convai", "InspectBodyLanguagePersonalities", "Lists the Body Language Profiles in this project — what each one's expressiveness is, which behaviors it switches off, and which characters in the open scenes already use it. Read this before giving a character a personality, since these tools assign a personality but never author one. Read-only.")]
        private static Task<object> InspectBodyLanguagePersonalities(
            [CliArg("folderPaths", "Project folders to search, e.g. \"Assets/Characters\". Omit to search the whole project.")] string[] folderPaths = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyLanguageMcpTools.InspectPersonalities(ConvaiPipelineRequest.Create<InspectBodyLanguagePersonalitiesRequest>(
                    new { folderPaths })));
    }
}
