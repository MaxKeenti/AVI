using System;
using System.Linq;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using Convai.Shared.Compatibility;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    [ConvaiMcpTool("Convai.SendTextMessage")]
    public sealed class ConvaiSendTextMessageRequest
    {
        public long PlayerInstanceId { get; set; }
        [ConvaiMcpParameter(Required = true)]
        public string Text { get; set; } = string.Empty;
        public bool DryRun { get; set; } = true;
    }

    internal static partial class ConvaiMcpTools
    {
        // A tool input bound, not a claim about the backend's message limit. Never truncate a message.
        internal const int MaxToolTextMessageLength = 4096;

        public static object SendTextMessage(ConvaiSendTextMessageRequest request)
        {
            request ??= new ConvaiSendTextMessageRequest();
            if (string.IsNullOrWhiteSpace(request.Text))
                return Failure("TEXT_REQUIRED", "text must contain a message.");
            if (request.Text.Length > MaxToolTextMessageLength)
                return Failure("TEXT_TOO_LONG", $"text must not exceed {MaxToolTextMessageLength} UTF-16 characters.");
            if (!IsValidMessageText(request.Text))
                return Failure("INVALID_TEXT", "text must contain valid Unicode without control characters other than tabs and line breaks.");

            if (!TryTextMessagePlayer(request.PlayerInstanceId, out ConvaiPlayer player))
                return Failure("INVALID_PLAYER", "Provide a ConvaiPlayer GameObject or component instance ID in the active scene, or omit it only when that scene has exactly one player. Run Convai.InspectScene for current IDs.");
            if (!player.isActiveAndEnabled)
                return Failure("PLAYER_INACTIVE", "The selected ConvaiPlayer must be active and enabled.");
            if (!UnityEngine.Application.isPlaying)
                return Failure("PLAY_MODE_REQUIRED", "Text message preview and submission require Play Mode. Play Mode was not changed.");

            ConvaiManager manager = ConvaiManager.ActiveManager;
            if (manager == null || !manager.isActiveAndEnabled || !manager.IsInitialized)
                return Failure("MANAGER_NOT_READY", "An active, initialized ConvaiManager is required. Run Convai.DiagnoseConversation.");
            if (manager.Player != player)
                return Failure("PLAYER_NOT_OWNED", "The selected player is not owned by the active ConvaiManager.");
            if (!manager.IsConnected)
                return Failure("ROOM_NOT_CONNECTED", "The Convai room must be connected before sending text.");
            if (manager.RoomManager != null && manager.RoomManager.IsGroupConversationRoom)
                return Failure("GROUP_TEXT_UNSUPPORTED", "Group conversations accept player input through push-to-talk, not typed messages.");

            ConvaiCharacter character = manager.AddressedCharacter;
            if (character == null || !character.isActiveAndEnabled || !manager.ConversationAvailability.CanAcceptPlayerInput())
                return Failure("CHARACTER_NOT_READY", "The addressed character must be active and ready to accept input. Run Convai.DiagnoseConversation or Convai.WaitForCharacterReady.");
            if (!player.HasTextMessageSubscriber)
                return Failure("PLAYER_INPUT_UNAVAILABLE", "The player has no text-message subscriber. Run Convai.DiagnoseConversation.");

            if (!request.DryRun)
            {
                try
                {
                    // Reuse the runtime's final readiness check and real player-input path.
                    if (!player.TrySendTextMessage(request.Text, out _))
                        return Failure("TEXT_SUBMISSION_REFUSED", "The runtime refused the message. Run Convai.DiagnoseConversation before trying again.");
                }
                catch (Exception)
                {
                    // A subscriber can include the input in an exception. Do not return or log that text.
                    return Failure("TEXT_SUBMISSION_FAILED", "A runtime subscriber failed during submission. Delivery is unknown; inspect transcript metadata before retrying.");
                }
            }

            return Success(request.DryRun ? "Text message is ready to submit; nothing was sent." :
                "The runtime accepted the text message. A backend response has not been verified.", new
                {
                    dryRun = request.DryRun,
                    submissionAccepted = !request.DryRun,
                    textLength = request.Text.Length,
                    playerInstanceId = ConvaiMcpEntityRef.ToToolId(player),
                    managerInstanceId = ConvaiMcpEntityRef.ToToolId(manager),
                    characterInstanceId = ConvaiMcpEntityRef.ToToolId(character)
                });
        }

        private static bool TryTextMessagePlayer(long id, out ConvaiPlayer player)
        {
            if (id != 0)
            {
                ConvaiMcpEntityRef.TryResolve(id, out player);
                return player != null && player.gameObject.scene == SceneManager.GetActiveScene();
            }

            ConvaiPlayer[] players = ConvaiObjectFind.All<ConvaiPlayer>(true)
                .Where(candidate => candidate.gameObject.scene == SceneManager.GetActiveScene()).ToArray();
            player = players.Length == 1 ? players[0] : null;
            return player != null;
        }

        private static bool IsValidMessageText(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char value = text[i];
                if (char.IsControl(value) && value != '\t' && value != '\r' && value != '\n') return false;
                if (char.IsHighSurrogate(value))
                {
                    if (++i >= text.Length || !char.IsLowSurrogate(text[i])) return false;
                }
                else if (char.IsLowSurrogate(value)) return false;
            }
            return true;
        }
    }
}
