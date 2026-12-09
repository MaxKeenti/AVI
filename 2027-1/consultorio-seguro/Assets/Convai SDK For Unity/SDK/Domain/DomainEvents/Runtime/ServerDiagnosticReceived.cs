using System;
using Newtonsoft.Json.Linq;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     A server diagnostic message: <c>turn-trace</c> (per-turn latency breakdown, needs connect debug),
    ///     <c>server-log</c> (a server warning or error line, only when the deploy enables server logs) or
    ///     <c>usage-update</c> (per-turn usage records, needs connect debug and a server setting off by default).
    /// </summary>
    /// <remarks>
    ///     <see cref="Payload" /> is the server's message as sent. A <c>server-log</c> line can quote
    ///     anything the server logged, including player input; treat it as sensitive.
    /// </remarks>
    public readonly struct ServerDiagnosticReceived
    {
        public ServerDiagnosticReceived(string type, string characterId, string participantId, JObject payload,
            DateTime timestamp)
        {
            Type = type ?? string.Empty;
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Payload = payload ?? new JObject();
            Timestamp = timestamp;
        }

        /// <summary><c>turn-trace</c>, <c>server-log</c> or <c>usage-update</c>.</summary>
        public string Type { get; }

        /// <summary>The character whose pipeline sent it.</summary>
        public string CharacterId { get; }

        /// <summary>The transport participant id of that character.</summary>
        public string ParticipantId { get; }

        /// <summary>The message as the server sent it.</summary>
        public JObject Payload { get; }

        /// <summary>When it was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a diagnostic with the current UTC timestamp.</summary>
        public static ServerDiagnosticReceived Create(string type, string characterId, string participantId,
            JObject payload) =>
            new(type, characterId, participantId, payload, DateTime.UtcNow);
    }
}
