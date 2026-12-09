namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Optional playback capability for a stream whose sound does not pass through the character's
    ///     <see cref="UnityEngine.AudioSource" />. On WebGL the browser plays remote audio in media
    ///     elements, so muting the AudioSource alone leaves the character audible.
    /// </summary>
    internal interface IPlaybackMuteControl
    {
        /// <summary>
        ///     Silences or restores the stream's output. Playback keeps running while muted, so playback
        ///     state and lip sync timing are unchanged.
        /// </summary>
        void SetPlaybackMuted(bool muted);
    }
}
