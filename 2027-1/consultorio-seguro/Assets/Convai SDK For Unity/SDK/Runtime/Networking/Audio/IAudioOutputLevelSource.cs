namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Optional capability of a remote audio stream whose sound does not pass through the character's
    ///     <see cref="UnityEngine.AudioSource" />, so its loudness cannot be read there. On WebGL the browser
    ///     plays remote audio in media elements and measures it itself. The counterpart of
    ///     <see cref="IPlaybackMuteControl" /> for a level meter.
    /// </summary>
    /// <remarks>Read on demand from the main thread.</remarks>
    internal interface IAudioOutputLevelSource
    {
        /// <summary>Whether this stream can measure its level right now.</summary>
        bool IsOutputLevelAvailable { get; }

        /// <summary>
        ///     Root-mean-square amplitude of the most recent 20 ms the stream played, 0 to 1, at the gain it
        ///     played them, or 0 while nothing can be measured.
        /// </summary>
        float ReadOutputLevel();
    }
}
