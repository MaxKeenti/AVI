#nullable enable

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Fields of a <c>server-response</c>, the server's answer to a client command. Everything specific to
    ///     the command is in <see cref="Extras" />.
    /// </summary>
    public sealed class ServerResponsePayload
    {
        /// <summary>The client message type this answers.</summary>
        [JsonProperty("event_type")]
        public string? EventType { get; set; }

        /// <summary><c>success</c>, <c>error</c>, <c>processing</c> or <c>pending</c>.</summary>
        [JsonProperty("status")]
        public string? Status { get; set; }

        /// <summary>Optional human-readable message.</summary>
        [JsonProperty("message")]
        public string? Message { get; set; }

        /// <summary>Command-specific result fields; null when the server sent none.</summary>
        [JsonProperty("extras")]
        public JObject? Extras { get; set; }
    }
}
