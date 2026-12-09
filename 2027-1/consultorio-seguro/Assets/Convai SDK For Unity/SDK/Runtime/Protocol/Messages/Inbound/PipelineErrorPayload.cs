#nullable enable

using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Fields of the pipeline's <c>error</c> message, carried in its <c>data</c>.</summary>
    public sealed class PipelineErrorPayload
    {
        /// <summary>The server's description of the error.</summary>
        [JsonProperty("error")]
        public string? Error { get; set; }

        /// <summary>Whether the pipeline stopped because of the error.</summary>
        [JsonProperty("fatal")]
        public bool Fatal { get; set; }
    }
}
