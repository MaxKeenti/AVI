using System;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Domain event raised after the general outbound RTVI send completes at the transport.
    ///     This does not confirm backend receipt or acknowledgement.
    ///     Correlated PTT controls use a separate send path and do not raise this event.
    /// </summary>
    public readonly struct OutboundRtviMessageSent
    {
        /// <summary>The RTVI message type discriminator.</summary>
        public string MessageType { get; }

        /// <summary>The RTVI message identifier.</summary>
        public string MessageId { get; }

        /// <summary>When transport completion was observed (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a new <see cref="OutboundRtviMessageSent" /> event.</summary>
        public OutboundRtviMessageSent(string messageType, string messageId, DateTime timestamp)
        {
            MessageType = messageType ?? string.Empty;
            MessageId = messageId ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>Creates a new event with the current UTC timestamp.</summary>
        public static OutboundRtviMessageSent Create(string messageType, string messageId) =>
            new(messageType, messageId, DateTime.UtcNow);
    }
}
