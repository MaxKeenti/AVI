namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Marks an <see cref="IAudioPlaybackStateSource" /> whose start and stop follow the audible signal, so a
    ///     stop means the sound ended and one reply's audio can be told from the next. The native stream does:
    ///     it watches the rendered samples. A source without this marker reports only that its stream is
    ///     playing, as the WebGL stream does, where the browser's element plays for the whole connection.
    /// </summary>
    internal interface IAudibleSignalPlaybackSource
    {
    }
}
