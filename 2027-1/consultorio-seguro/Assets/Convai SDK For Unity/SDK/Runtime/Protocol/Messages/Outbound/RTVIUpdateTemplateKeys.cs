using System.Collections.Generic;
using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound template keys update message.</summary>
    internal sealed class RTVIUpdateTemplateKeys : RTVISendMessageBase
    {
        /// <param name="templateKeys">Template key map to send to the server.</param>
        public RTVIUpdateTemplateKeys(Dictionary<string, string> templateKeys)
        {
            Type = "update-template-keys";
            Data = new TemplateKeysData { TemplateKeys = templateKeys };
        }

        private sealed class TemplateKeysData
        {
            [JsonProperty("template_keys")] public Dictionary<string, string> TemplateKeys { get; set; }
        }
    }
}
