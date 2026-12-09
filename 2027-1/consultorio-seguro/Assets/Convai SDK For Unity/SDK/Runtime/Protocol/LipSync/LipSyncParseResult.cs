using Convai.Domain.Models.LipSync;

namespace Convai.Runtime.Protocol.LipSync
{
    internal readonly struct LipSyncParseResult
    {
        public LipSyncParseResult(
            bool handled,
            bool parsed,
            string payloadType,
            LipSyncPackedChunk chunk,
            string dropReasonCode)
        {
            Handled = handled;
            Parsed = parsed;
            PayloadType = payloadType ?? string.Empty;
            Chunk = chunk;
            DropReasonCode = dropReasonCode ?? string.Empty;
        }

        public bool Handled { get; }
        public bool Parsed { get; }
        public string PayloadType { get; }
        public LipSyncPackedChunk Chunk { get; }
        /// <summary>Why the payload was dropped; on a parsed chunk, why some of its rows were held.</summary>
        public string DropReasonCode { get; }
    }
}
