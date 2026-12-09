namespace Convai.Runtime.Networking.Media
{
    /// <summary>
    ///     The loudness of a published microphone whose samples the SDK never sees, such as WebGL's,
    ///     where the browser owns capture. The counterpart of <see cref="IMicrophonePcmSource" /> for a
    ///     level meter.
    /// </summary>
    /// <remarks>
    ///     Read on demand from the main thread, rather than pushed per buffer, because the only such
    ///     source measures inside the browser and has nothing to push to.
    /// </remarks>
    internal interface IMicrophoneLevelProbe
    {
        /// <summary>Whether this source can measure its level at all.</summary>
        bool IsLevelAvailable { get; }

        /// <summary>
        ///     Root-mean-square amplitude of the most recent 20 ms the microphone captured, 0 to 1, or 0
        ///     while nothing can be measured.
        /// </summary>
        float ReadLevel();
    }
}
