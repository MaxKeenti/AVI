using Convai.Runtime.NarrativeDesign;
using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound trigger message: exactly one of <c>trigger_name</c> and <c>trigger_message</c>.</summary>
    internal sealed class RTVITriggerMessage : RTVISendMessageBase
    {
        /// <param name="request">Typed narrative trigger request to send.</param>
        public RTVITriggerMessage(ConvaiNarrativeTriggerRequest request)
        {
            Type = "trigger-message";
            bool saved = request.Mode == ConvaiNarrativeTriggerMode.SavedTrigger;
            Data = new TriggerData
            {
                TriggerName = saved ? request.WireFieldValue : null,
                TriggerMessage = saved ? null : request.WireFieldValue
            };
        }

        private sealed class TriggerData
        {
            [JsonProperty("trigger_name", NullValueHandling = NullValueHandling.Ignore)]
            public string TriggerName { get; set; }

            [JsonProperty("trigger_message", NullValueHandling = NullValueHandling.Ignore)]
            public string TriggerMessage { get; set; }
        }
    }
}
