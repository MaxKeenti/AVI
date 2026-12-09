#nullable enable

using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Payload for user transcription events emitted by the server.</summary>
    public class UserTranscriptionPayload
    {
        /// <summary>Gets or sets the transcribed text.</summary>
        [JsonProperty("text")]
        public string? Text { get; set; }

        /// <summary>Gets or sets a value indicating whether this transcription segment is final.</summary>
        [JsonProperty("final")]
        public bool IsFinal { get; set; }

        /// <summary>Gets or sets the transport participant id of the player who spoke.</summary>
        [JsonProperty("user_id")]
        public string? UserId { get; set; }
    }
}
