using Convai.Runtime.Core.Async;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Room
{
    /// <summary>How a command sent to a character ended.</summary>
    public enum ServerCommandStatus
    {
        /// <summary>The server answered that it did what was asked.</summary>
        Succeeded = 0,

        /// <summary>The server refused it; <see cref="ServerCommandResult.Reason" /> holds its reason code.</summary>
        Failed,

        /// <summary>
        ///     Sent, but no answer came. The server drops a command without answering while its character is not the
        ///     conversation target, for example during a target change. In a group conversation
        ///     <see cref="ServerCommandResult.Reason" /> is <c>command_timeout</c>, or <c>session_closed</c> when the
        ///     session closed first.
        /// </summary>
        Unanswered,

        /// <summary>
        ///     Not sent: the room is not connected. In a group conversation <see cref="ServerCommandResult.Reason" />
        ///     can also be <c>no_session</c> (no group conversation is running), <c>session_closed</c> (it closed
        ///     first), <c>send_failed</c> (the transport threw) or <c>group_conversation_starting</c> (context is held
        ///     until the session starts, which then sends it). Send it again after a reconnect.
        /// </summary>
        NotConnected,

        /// <summary>
        ///     Not sent: in a multi-character room the character is not the conversation target, or the target is
        ///     changing. A character keeps such a command and sends it once it is the target.
        /// </summary>
        NotTarget,

        /// <summary>
        ///     Not sent, or withdrawn locally before it went out; <see cref="ServerCommandResult.Reason" /> says why:
        ///     <list type="bullet">
        ///         <item>
        ///             empty or <c>payload_too_large</c>: over LiveKit's 15,360-byte data limit, or it could not be
        ///             serialized. Sending it again will not help.
        ///         </item>
        ///         <item><c>superseded</c>: a newer pause or resume replaced it.</item>
        ///         <item><c>conversation_not_started</c>: send it again after the group conversation has started.</item>
        ///     </list>
        /// </summary>
        Refused
    }

    /// <summary>The outcome of one command sent to a character: the server's answer, or why it was not sent.</summary>
    /// <remarks>
    ///     An answer is matched by command and the id it repeats: the envelope id of a group conversation command, a
    ///     context update's <c>update_id</c>, a saved trigger's name, a stop's <c>stop_id</c>, a respond-mode update's
    ///     lane. An answer that repeats none completes the oldest command of its kind to the character that answered.
    ///     Every client in a room receives every answer, so with several players an answer without such an id can
    ///     complete another player's command of the same kind to the same character.
    ///     <see cref="Extras" /> can repeat what the player typed; do not log it.
    /// </remarks>
    public sealed class ServerCommandResult
    {
        public ServerCommandResult(string commandType, ServerCommandStatus status, string reason = null,
            string characterId = null, string participantId = null, JObject extras = null)
        {
            CommandType = commandType ?? string.Empty;
            Status = status;
            Reason = reason ?? string.Empty;
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Extras = extras ?? new JObject();
        }

        /// <summary>The command, for example <c>trigger-message</c> or <c>context-update</c>.</summary>
        public string CommandType { get; }

        /// <summary>How the command ended.</summary>
        public ServerCommandStatus Status { get; }

        /// <summary>Whether the command went out: the server answered it, or never did.</summary>
        public bool WasSent =>
            Status is ServerCommandStatus.Succeeded or ServerCommandStatus.Failed or ServerCommandStatus.Unanswered;

        /// <summary>
        ///     The server's reason code for a refusal (<c>extras.reason</c>, <c>outcome</c> or <c>code</c>), or a local
        ///     code for why the command was not sent or answered (see <see cref="ServerCommandStatus" />); empty
        ///     otherwise.
        /// </summary>
        public string Reason { get; }

        /// <summary>The character the command was for, or the one that answered it.</summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of the character that answered; empty when none did.</summary>
        public string ParticipantId { get; }

        /// <summary>The fields the server returned with its answer; empty when there was no answer.</summary>
        public JObject Extras { get; }

        // A command that could not go out completes before its send returns; null means it went out.
        internal static ServerCommandStatus? UnsentStatus(IConvaiOperation<ServerCommandResult> send)
        {
            if (send == null) return ServerCommandStatus.NotConnected;
            if (!send.IsSuccessful) return null;

            ServerCommandResult result = send.AsTask().Result;
            return result.WasSent ? null : result.Status;
        }
    }
}
