using System;

namespace Convai.Domain.DomainEvents.Session
{
    /// <summary>
    ///     Domain event raised when backend sends a user idle warning before inactivity disconnect.
    /// </summary>
    public readonly struct UserIdleWarningReceived
    {
        /// <summary>Seconds remaining before idle disconnection.</summary>
        public int RemainingSeconds { get; }

        /// <summary>Optional user-facing warning message.</summary>
        public string Message { get; }

        /// <summary>The character whose pipeline sent the warning.</summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of that character.</summary>
        public string ParticipantId { get; }

        /// <summary>When the warning was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a new UserIdleWarningReceived event.</summary>
        public UserIdleWarningReceived(int remainingSeconds, string message, DateTime timestamp,
            string characterId = null, string participantId = null)
        {
            RemainingSeconds = Math.Max(0, remainingSeconds);
            Message = message ?? string.Empty;
            Timestamp = timestamp;
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
        }

        /// <summary>Creates a UserIdleWarningReceived event with the current UTC timestamp.</summary>
        public static UserIdleWarningReceived Create(int remainingSeconds, string message, string characterId = null,
            string participantId = null) =>
            new(remainingSeconds, message, DateTime.UtcNow, characterId, participantId);
    }

    /// <summary>
    ///     Domain event raised when the client-side deadline from the latest
    ///     <see cref="UserIdleWarningReceived" /> countdown elapses without observed user activity.
    /// </summary>
    /// <remarks>
    ///     This is a local deadline signal for UI and recovery workflows and does not claim that transport
    ///     disconnection has completed. When the server ends an idle session it sends its own notice,
    ///     <see cref="SessionEndingReceived" />, before the room closes.
    /// </remarks>
    public readonly struct UserIdleTimeoutElapsed
    {
        public UserIdleTimeoutElapsed(DateTime warningReceivedAt, DateTime deadlineUtc, DateTime timestamp)
        {
            WarningReceivedAt = warningReceivedAt;
            DeadlineUtc = deadlineUtc;
            Timestamp = timestamp;
        }

        /// <summary>When the warning that established this deadline was received (UTC).</summary>
        public DateTime WarningReceivedAt { get; }

        /// <summary>The deadline calculated from the server-provided remaining seconds.</summary>
        public DateTime DeadlineUtc { get; }

        /// <summary>When the client observed that the deadline elapsed (UTC).</summary>
        public DateTime Timestamp { get; }

        public static UserIdleTimeoutElapsed Create(DateTime warningReceivedAt, DateTime deadlineUtc) =>
            new(warningReceivedAt, deadlineUtc, DateTime.UtcNow);
    }
}
