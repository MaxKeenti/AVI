using Newtonsoft.Json.Linq;

namespace Convai.Domain.DomainEvents.Vision
{
    /// <summary>
    ///     The <c>vision_buffer</c> diagnostics a vision answer carries: the state of the server's frame buffer. Each
    ///     field is null when the server left it out.
    /// </summary>
    public sealed class VisionBufferDiagnostics
    {
        private VisionBufferDiagnostics(JObject buffer)
        {
            RetainedFrames = ExtrasReader.ReadNullableInt(buffer, "retained_frames");
            EvictedFrames = ExtrasReader.ReadNullableInt(buffer, "evicted_frames");
            FirstFramePts = ReadNullableLong(buffer, "first_frame_pts");
            LastFramePts = ReadNullableLong(buffer, "last_frame_pts");
            LastFrameAgeMs = ExtrasReader.ReadNullableInt(buffer, "last_frame_age_ms");
            EffectiveFps = buffer["effective_fps"]?.Type is JTokenType.Float or JTokenType.Integer
                ? (double?)buffer.Value<double>("effective_fps")
                : null;
            SourceActive = ExtrasReader.ReadNullableBool(buffer, "source_active");
            SourceLabel = ExtrasReader.ReadOptionalString(buffer, "source_label");
        }

        /// <summary>Frames the buffer holds now.</summary>
        public int? RetainedFrames { get; }

        /// <summary>Frames the buffer has dropped to make room since the session started.</summary>
        public int? EvictedFrames { get; }

        /// <summary>Presentation timestamp (nanoseconds) of the oldest buffered frame.</summary>
        public long? FirstFramePts { get; }

        /// <summary>Presentation timestamp (nanoseconds) of the newest buffered frame.</summary>
        public long? LastFramePts { get; }

        /// <summary>Age of the newest buffered frame in milliseconds.</summary>
        public int? LastFrameAgeMs { get; }

        /// <summary>The measured frame rate of the buffered source.</summary>
        public double? EffectiveFps { get; }

        /// <summary>Whether the server has a video source selected and active.</summary>
        public bool? SourceActive { get; }

        /// <summary>Source label of the selected video publisher (e.g. webcam, canvas, screen).</summary>
        public string SourceLabel { get; }

        internal static VisionBufferDiagnostics Read(JObject extras) =>
            extras["vision_buffer"] is JObject buffer ? new VisionBufferDiagnostics(buffer) : null;

        private static long? ReadNullableLong(JObject obj, string key)
        {
            JToken token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.Integer) return token.Value<long>();
            return long.TryParse(token.ToString(), out long value) ? value : null;
        }
    }
}
