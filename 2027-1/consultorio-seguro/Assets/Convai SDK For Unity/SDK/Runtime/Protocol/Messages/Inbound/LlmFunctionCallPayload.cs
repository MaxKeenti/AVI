#nullable enable

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Payload of <c>llm-function-call-started</c>, <c>llm-function-call-in-progress</c>,
    ///     <c>llm-function-call-stopped</c> and the <c>mcp-tool-heartbeat</c> server message. Every field is
    ///     optional: the server omits what its report level for the tool leaves out.
    /// </summary>
    public sealed class LlmFunctionCallPayload
    {
        [JsonProperty("tool_call_id")]
        public string? ToolCallId { get; set; }

        [JsonProperty("function_name")]
        public string? FunctionName { get; set; }

        [JsonProperty("arguments")]
        public JToken? Arguments { get; set; }

        [JsonProperty("result")]
        public JToken? Result { get; set; }

        [JsonProperty("cancelled")]
        public bool Cancelled { get; set; }
    }
}
