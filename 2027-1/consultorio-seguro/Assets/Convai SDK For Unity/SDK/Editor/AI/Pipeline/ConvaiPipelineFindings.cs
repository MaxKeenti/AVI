using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Pipeline.Models;

namespace Convai.Editor.AI.Pipeline
{
    /// <summary>A report whose findings mean the project is not ready, with those findings kept as structured data.</summary>
    internal sealed class ConvaiPipelineFindings : CommandExecutionResponse
    {
        internal ConvaiPipelineFindings(JObject envelope)
        {
            Success = false;
            Message = envelope.Value<string>("message");
            Error = Message;
            ErrorCode = "CONVAI_SETUP_BLOCKED";
            Data = envelope["data"];
        }

        [JsonProperty("data")]
        public JToken Data { get; }
    }
}
