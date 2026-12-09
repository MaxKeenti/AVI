using System;
using Newtonsoft.Json.Linq;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     An RTVI <c>metrics</c> message, sent when the connect request enables debug. Each message carries at most
    ///     one of <see cref="Ttfb" />, <see cref="Processing" /> or <see cref="Custom" />.
    /// </summary>
    public readonly struct RtviMetricsReceived
    {
        public RtviMetricsReceived(JToken ttfb, JToken processing, JToken custom, string characterId,
            string participantId, DateTime timestamp)
        {
            Ttfb = ttfb;
            Processing = processing;
            Custom = custom;
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>Time to first byte per processor, in seconds; null when absent.</summary>
        public JToken Ttfb { get; }

        /// <summary>Processing time per processor for the turn, in seconds; null when absent.</summary>
        public JToken Processing { get; }

        /// <summary>Custom metrics, such as NeuroSync frame counts; null when absent.</summary>
        public JToken Custom { get; }

        /// <summary>The character whose pipeline sent it.</summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of that character.</summary>
        public string ParticipantId { get; }

        /// <summary>When it was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a metrics event with the current UTC timestamp.</summary>
        public static RtviMetricsReceived Create(JToken ttfb, JToken processing, JToken custom, string characterId,
            string participantId) =>
            new(ttfb, processing, custom, characterId, participantId, DateTime.UtcNow);
    }
}
