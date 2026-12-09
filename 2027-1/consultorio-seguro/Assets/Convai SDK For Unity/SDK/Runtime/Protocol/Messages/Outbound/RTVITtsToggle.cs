using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound TTS toggle message.</summary>
    internal sealed class RTVITtsToggle : RTVISendMessageBase
    {
        public RTVITtsToggle(bool enabled)
        {
            Type = "tts-toggle";
            Enabled = enabled;
            Data = new TtsToggleData { Enabled = enabled };
        }

        /// <summary>Whether the message turns character speech on.</summary>
        [JsonIgnore]
        public bool Enabled { get; }

        private sealed class TtsToggleData
        {
            [JsonProperty("enabled")] public bool Enabled { get; set; }
        }
    }
}
