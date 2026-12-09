using System;

namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Optional capability of a remote audio stream that replaces the audio filter it writes the voice
    ///     from, and says when it has. The native stream does so after a new audio configuration and when it
    ///     rebuilds a stream whose queued audio stopped rendering. Its new filter is the last component on the
    ///     <see cref="UnityEngine.AudioSource" />'s GameObject, so a filter that has to run behind the voice
    ///     is added again in the handler.
    /// </summary>
    /// <remarks>Raised on the main thread.</remarks>
    internal interface IAudioFilterRebuildSource
    {
        /// <summary>Raised after the stream's new filter is in place.</summary>
        event Action FilterRebuilt;
    }
}
