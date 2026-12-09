using System.Threading.Tasks;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "SendTextMessage", "Previews or submits a typed message through the active player's real runtime path. Requires Play Mode and a ready character. Never returns message or reply text.")]
        private static Task<object> SendTextMessage(
            [CliArg("text", "Message to submit, at most 4096 UTF-16 characters. Do not include credentials.", Required = true)] string text,
            [CliArg("playerInstanceId", "Optional ConvaiPlayer GameObject or component instance ID. Omit only when the active scene has exactly one player.")] string playerInstanceId = null,
            [CliArg("dryRun", "Preview without sending. Default: true. Set false only for a requested conversation test or message.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.SendTextMessage(ConvaiPipelineRequest.Create<ConvaiSendTextMessageRequest>(
                    new { text, playerInstanceId, dryRun })));
    }
}
