using System;
using Convai.Runtime;
using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Outbound RTVI <c>respond-mode-update</c> message: changes one input lane's respond mode
    ///     for the rest of the session. The backend answers with a <c>server-response</c> echoing
    ///     the applied mode and the full lane snapshot.
    /// </summary>
    internal sealed class RTVIRespondModeUpdate : RTVISendMessageBase
    {
        public RTVIRespondModeUpdate(ConvaiRespondModeLane lane, ConvaiRespondMode mode, string updateId = null)
        {
            string stableUpdateId = string.IsNullOrWhiteSpace(updateId) ? Guid.NewGuid().ToString("N") : updateId.Trim();
            Type = "respond-mode-update";
            Id = stableUpdateId;
            Data = new RespondModeUpdateData
            {
                Modality = lane.ToWireString(),
                Mode = mode.ToWireString(),
                UpdateId = stableUpdateId
            };
        }

        private sealed class RespondModeUpdateData
        {
            [JsonProperty("modality")]
            public string Modality { get; set; }

            [JsonProperty("mode")]
            public string Mode { get; set; }

            [JsonProperty("update_id")]
            public string UpdateId { get; set; }
        }
    }
}
