using System;

namespace Convai.Domain.DomainEvents.Session
{
    /// <summary>
    ///     Raised when the server says it is about to end a character's session, for example after the
    ///     player was idle too long. In a single-character room the room closes right after; in a
    ///     multi-character room only this character's session ends.
    /// </summary>
    public readonly struct SessionEndingReceived
    {
        public SessionEndingReceived(
            string characterId,
            string participantId,
            string reason,
            bool reconnectable,
            string message,
            DateTime timestamp)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Reason = reason ?? string.Empty;
            Reconnectable = reconnectable;
            Message = message ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>The character whose session is ending.</summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of that character.</summary>
        public string ParticipantId { get; }

        /// <summary>Why the session ends, for example <c>idle_timeout</c>.</summary>
        public string Reason { get; }

        /// <summary>Whether a new connect can resume the character's conversation.</summary>
        public bool Reconnectable { get; }

        /// <summary>The server's user-facing explanation.</summary>
        public string Message { get; }

        /// <summary>When the notice was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a notice with the current UTC timestamp.</summary>
        public static SessionEndingReceived Create(
            string characterId,
            string participantId,
            string reason,
            bool reconnectable,
            string message) =>
            new(characterId, participantId, reason, reconnectable, message, DateTime.UtcNow);
    }
}
