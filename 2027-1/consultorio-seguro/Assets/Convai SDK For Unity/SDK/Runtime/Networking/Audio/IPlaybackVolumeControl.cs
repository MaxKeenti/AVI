namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Optional playback capability for a stream whose sound does not pass through the character's
    ///     <see cref="UnityEngine.AudioSource" />. On WebGL the browser plays remote audio in media
    ///     elements, so the AudioSource's volume alone changes nothing the player hears.
    /// </summary>
    internal interface IPlaybackVolumeControl
    {
        /// <summary>
        ///     Sets the volume the stream plays at, from silent (0) to full (1). It is separate from a
        ///     mute (<see cref="IPlaybackMuteControl" />) and is the level a barge-in duck
        ///     (<see cref="IBargeInPlaybackControl" />) scales and restores to.
        /// </summary>
        void SetPlaybackVolume(float volume);
    }
}
