namespace Convai.Runtime.Networking.Transport
{
    /// <summary>
    ///     Static platform capabilities for a transport implementation.
    ///     Use for "can this platform ever support X?" questions.
    /// </summary>
    public struct TransportCapabilities
    {
        /// <summary>Whether user gesture is required for audio playback/microphone.</summary>
        public bool RequiresUserGestureForAudio { get; set; }

        /// <summary>
        ///     Creates capabilities for native desktop/mobile platforms.
        /// </summary>
        public static TransportCapabilities Native() => new() { RequiresUserGestureForAudio = false };

        /// <summary>
        ///     Creates capabilities for WebGL platform.
        /// </summary>
        public static TransportCapabilities WebGL() => new() { RequiresUserGestureForAudio = true };
    }
}
