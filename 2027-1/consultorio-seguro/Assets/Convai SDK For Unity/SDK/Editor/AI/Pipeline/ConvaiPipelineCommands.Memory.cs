using System.Threading.Tasks;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "GetCharacterMemorySettings", "Reads whether a Convai character has long-term memory on and whether a connect must send an end-user ID. Read-only; contacts the Convai service with the project's API key. Never returns memories or end-user IDs.")]
        private static Task<object> GetCharacterMemorySettings(
            [CliArg("characterInstanceId", "ConvaiCharacter GameObject instance ID. 0 uses the only character in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("characterId", "Convai character ID for a character that is not in the scene. Overrides characterInstanceId.")] string characterId = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.GetCharacterMemorySettings(ConvaiPipelineRequest.Create<ConvaiGetCharacterMemorySettingsRequest>(
                    new { characterId, characterInstanceId })));

        [CliCommand("Convai", "SetCharacterMemorySettings", "Previews or changes a Convai character's long-term memory on/off and whether a connect must send an end-user ID. Use only when the user asked to change memory: the change is made on the Convai service and applies to every app that uses the character. Previews by default; dryRun=false applies. Never returns memories or end-user IDs.")]
        private static Task<object> SetCharacterMemorySettings(
            [CliArg("characterInstanceId", "ConvaiCharacter GameObject instance ID. 0 uses the only character in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("characterId", "Convai character ID for a character that is not in the scene. Overrides characterInstanceId.")] string characterId = null,
            [CliArg("enabled", "true turns long-term memory on, false turns it off. Omit to keep it.")] bool? enabled = null,
            [CliArg("endUserIdRequirement", "required refuses a connect without an end-user ID while memory is on; optional serves it but remembers nothing from it. Omit to keep it.")] EndUserIdRequirement? endUserIdRequirement = null,
            [CliArg("dryRun", "Preview without changing the character. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.SetCharacterMemorySettings(ConvaiPipelineRequest.Create<ConvaiSetCharacterMemorySettingsRequest>(
                    new { characterId, enabled, endUserIdRequirement, characterInstanceId, dryRun })));
    }
}
