using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound STT toggle message.</summary>
    internal sealed class RTVISttToggle : RTVISendMessageBase
    {
        public RTVISttToggle(bool muted)
        {
            Type = "stt-toggle";
            Data = new SttToggleData { Muted = muted };
        }

        private sealed class SttToggleData
        {
            [JsonProperty("muted")] public bool Muted { get; set; }
        }
    }
}
