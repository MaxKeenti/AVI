using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     The MCP surface for a group voice conversation: the scene component that turns a multi-character room
    ///     into one where the characters talk among themselves and the player joins with push-to-talk.
    /// </summary>
    internal static partial class ConvaiMcpTools
    {
        public static object ConfigureGroupConversation(ConvaiConfigureGroupConversationRequest request)
        {
            ConvaiAuthoringResult result =
                ConvaiGroupConversationAuthoringService.Configure(request, out long hostInstanceId);
            if (!result.Success)
                return Failure(result.FailureCode, result.FailureMessage, new { result.DryRun });
            return Success(
                result.DryRun
                    ? "Previewed Convai group conversation configuration."
                    : "Configured Convai group conversation.",
                new
                {
                    dryRun = result.DryRun,
                    complete = result.Complete,
                    changes = result.Changes,
                    requiredInputs = result.RequiredInputs,
                    warnings = result.Warnings,
                    groupConversationInstanceId = hostInstanceId,
                    sceneDirty = SceneManager.GetActiveScene().isDirty,
                    sceneSaved = false
                });
        }

    }
}
