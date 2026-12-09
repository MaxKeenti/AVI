using System;

namespace Convai.Domain.DomainEvents.GroupConversation
{
    /// <summary>
    ///     A room event of a group voice conversation: <c>conversation-state</c>, <c>conversation-line-started</c>,
    ///     <c>conversation-line-addressee</c>, <c>conversation-line-ended</c> or <c>player-utterance</c>.
    /// </summary>
    /// <remarks>
    ///     Raised once per received message, duplicates included: the group conversation session drops a
    ///     <see cref="Seq" /> it has already seen. Any character's participant may send one, so
    ///     <see cref="ParticipantId" /> says who relayed it, not who it is about. The payloads of
    ///     <c>conversation-line-ended</c> and <c>player-utterance</c> carry spoken text; do not log them.
    /// </remarks>
    internal readonly struct GroupConversationEventReceived
    {
        public GroupConversationEventReceived(string type, long seq, string roomSessionId, string participantId,
            object payload, DateTime timestamp)
        {
            Type = type ?? string.Empty;
            Seq = seq;
            RoomSessionId = roomSessionId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Payload = payload;
            Timestamp = timestamp;
        }

        /// <summary>The event's message type.</summary>
        public string Type { get; }

        /// <summary>The room's event sequence number; higher is newer.</summary>
        public long Seq { get; }

        /// <summary>The room session the event belongs to.</summary>
        public string RoomSessionId { get; }

        /// <summary>The transport participant that relayed the event.</summary>
        public string ParticipantId { get; }

        /// <summary>The typed payload for <see cref="Type" />, from the runtime's group conversation payloads.</summary>
        public object Payload { get; }

        /// <summary>When it was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates an event with the current UTC timestamp.</summary>
        public static GroupConversationEventReceived Create(string type, long seq, string roomSessionId,
            string participantId, object payload) =>
            new(type, seq, roomSessionId, participantId, payload, DateTime.UtcNow);
    }
}
