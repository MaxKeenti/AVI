#nullable enable

using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Fields of the bot lifecycle messages <c>bot-started-speaking</c>, <c>bot-stopped-speaking</c> and
    ///     <c>bot-turn-completed</c>. The speech messages carry the reply's owner; the completion also carries
    ///     how the turn ended.
    /// </summary>
    public sealed class SpeechLifecyclePayload
    {
        [JsonProperty("response_id")]
        public string? ResponseId { get; set; }

        [JsonProperty("neurosync_turn_id")]
        public int? NeurosyncTurnId { get; set; }

        [JsonProperty("epoch")]
        public int? Epoch { get; set; }

        [JsonProperty("sequence")]
        public int? Sequence { get; set; }

        /// <summary>Gets or sets a value indicating whether the turn ended via interruption.</summary>
        [JsonProperty("was_interrupted")]
        public bool WasInterrupted { get; set; }

        /// <summary>Gets or sets a value indicating whether the server could not deliver the turn's audio.</summary>
        [JsonProperty("was_aborted")]
        public bool WasAborted { get; set; }

        /// <summary>Gets or sets why the turn was aborted, for example <c>audio_delivery_failed</c>.</summary>
        [JsonProperty("error_reason")]
        public string? ErrorReason { get; set; }
    }
}
