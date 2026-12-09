using System;
using Newtonsoft.Json.Linq;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     The server's answer to a command this client sent: one event for every <c>server-response</c>,
    ///     whatever the command, including <c>parse-error</c> and <c>validation-error</c> for messages the
    ///     server could not read.
    /// </summary>
    /// <remarks>
    ///     The server echoes no request id, and this event is raised for every answer, other players' included:
    ///     every client in the room receives every answer. Match it on <see cref="CommandType" /> and
    ///     <see cref="ParticipantId" />, or use the ServerCommandResult the room's per-character senders return,
    ///     which is matched to its own send. In a multi-character room only the conversation target's character
    ///     answers.
    ///     The server sends no fixed extras schema, so each typed field is null when the answer left its key out.
    ///     <see cref="Message" /> and <see cref="TriggerName" /> can repeat what the player typed, so do not log them.
    /// </remarks>
    public readonly struct ServerCommandResultReceived
    {
        public ServerCommandResultReceived(
            string commandType,
            string status,
            string message,
            JObject extras,
            string characterId,
            string participantId,
            DateTime timestamp)
        {
            JObject safeExtras = extras ?? new JObject();
            CommandType = commandType ?? string.Empty;
            Status = status ?? string.Empty;
            Message = message ?? string.Empty;
            RawExtras = safeExtras;
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Timestamp = timestamp;
            Reason = FirstNonEmpty(
                ExtrasReader.ReadString(safeExtras, "reason"),
                ExtrasReader.ReadString(safeExtras, "outcome"),
                ExtrasReader.ReadString(safeExtras, "code"));
            UpdateId = ExtrasReader.ReadOptionalString(safeExtras, "update_id");
            CommandId = ExtrasReader.ReadOptionalString(safeExtras, "command_id");
            MembershipId = ExtrasReader.ReadOptionalString(safeExtras, "membership_id");
            Code = ExtrasReader.ReadOptionalString(safeExtras, "code");
            StopId = ExtrasReader.ReadOptionalString(safeExtras, "stop_id");
            Generation = ExtrasReader.ReadNullableInt(safeExtras, "generation");
            Muted = ExtrasReader.ReadNullableBool(safeExtras, "muted");
            TriggerName = ExtrasReader.ReadOptionalString(safeExtras, "trigger_name");
            Downgraded = ExtrasReader.ReadNullableBool(safeExtras, "downgraded");
            DowngradeReason = ExtrasReader.ReadOptionalString(safeExtras, "downgrade_reason");
            RequestedRunLlm = ExtrasReader.ReadOptionalString(safeExtras, "requested_run_llm");
        }

        /// <summary>The command answered, lower-case: for example <c>trigger-message</c> or <c>interrupt-bot</c>.</summary>
        public string CommandType { get; }

        /// <summary>The server's status. Core sends <c>success</c> or <c>error</c>.</summary>
        public string Status { get; }

        /// <summary>Whether the server reports the command as done.</summary>
        public bool Succeeded => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        ///     The server's reason code: <c>extras.reason</c>, else <c>extras.outcome</c>, else
        ///     <c>extras.code</c>; empty when it sent none. For example <c>no_target</c> or
        ///     <c>stt_reset_failed</c>.
        /// </summary>
        public string Reason { get; }

        /// <summary>The server's human-readable message. It can repeat player input.</summary>
        public string Message { get; }

        /// <summary>
        ///     The id the answer repeats from a <c>context-update</c>, <c>vision-status</c> or <c>vision-trigger</c>;
        ///     in a group conversation's <c>character-context-update</c> answer it is the envelope id.
        /// </summary>
        public string UpdateId { get; }

        /// <summary>The envelope id a group conversation, <c>interaction-target</c> or roster command answer repeats.</summary>
        public string CommandId { get; }

        /// <summary>The group conversation membership a <c>character-context-update</c> answer is for.</summary>
        public string MembershipId { get; }

        /// <summary>The server's <c>code</c> field, as sent on group conversation refusals.</summary>
        public string Code { get; }

        /// <summary>The release id a <c>force-user-stopped-speaking</c> answer repeats.</summary>
        public string StopId { get; }

        /// <summary>The conversation generation a successful group conversation press start opened.</summary>
        public int? Generation { get; }

        /// <summary>Whether speech-to-text is now muted, from a successful <c>stt-toggle</c> answer.</summary>
        public bool? Muted { get; }

        /// <summary>The trigger a <c>trigger-message</c> answer is for. It can repeat developer input.</summary>
        public string TriggerName { get; }

        /// <summary>Whether the server accepted a trigger but lowered its respond mode, so it was not answered.</summary>
        public bool? Downgraded { get; }

        /// <summary>Why a trigger was downgraded, for example <c>bot_busy</c>.</summary>
        public string DowngradeReason { get; }

        /// <summary>
        ///     The LLM policy a trigger asked for (<c>true</c>, <c>auto</c> or <c>false</c>). A successful
        ///     <c>trigger-message</c> answer without it produced no context.
        /// </summary>
        public string RequestedRunLlm { get; }

        /// <summary>
        ///     The extras object as received, for diagnostics and the typed views. It can repeat what the player
        ///     typed, so do not log it.
        /// </summary>
        internal JObject RawExtras { get; }

        /// <summary>
        ///     The character that answered, resolved from the sending participant. In a multi-character room it is
        ///     empty when the answer names no character in this scene; outside one, an unresolved sender falls back to
        ///     the scene's only character, then to the participant id.
        /// </summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of the character that answered.</summary>
        public string ParticipantId { get; }

        /// <summary>When the result was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a result with the current UTC timestamp.</summary>
        public static ServerCommandResultReceived Create(
            string commandType,
            string status,
            string message,
            JObject extras,
            string characterId,
            string participantId) =>
            new(commandType, status, message, extras, characterId, participantId, DateTime.UtcNow);

        private static string FirstNonEmpty(string first, string second, string third) =>
            first.Length > 0 ? first : second.Length > 0 ? second : third;
    }
}
