#nullable enable

using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Fields of the <c>session-ending</c> message, sent just before the server ends the session.</summary>
    public sealed class SessionEndingPayload
    {
        /// <summary>Why the server is ending the session, as a reason code.</summary>
        [JsonProperty("reason")]
        public string? Reason { get; set; }

        /// <summary>Whether the client may reconnect to the same session.</summary>
        [JsonProperty("reconnectable")]
        public bool Reconnectable { get; set; }

        /// <summary>Optional human-readable explanation.</summary>
        [JsonProperty("message")]
        public string? Message { get; set; }
    }
}
