namespace Convai.Runtime.Protocol
{
    /// <summary>The RTVI protocol version this SDK speaks.</summary>
    internal static class RtviProtocol
    {
        /// <summary>
        ///     Announced in client-ready. A 1.x client is served pipecat's legacy output, which drops spoken_progress,
        ///     so word-timed captions would run ahead of the voice.
        /// </summary>
        public const string Version = "2.0.0";

        /// <summary>The major version the SDK reads; transcript word progress needs 2.x.</summary>
        public static readonly string MajorVersion = Version.Split('.')[0];
    }
}
