using System;
using System.Threading;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Networking.Audio;
using UnityEngine;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     The room's microphone and character audio controls, behind <c>ConvaiManager.Audio</c>.
    /// </summary>
    internal interface IConvaiRoomAudioService
    {
        /// <summary>
        ///     Indicates whether the microphone is currently muted.
        /// </summary>
        public bool IsMicMuted { get; }

        /// <summary>
        ///     Whether the current platform requires a user gesture before audio playback can start (e.g., WebGL).
        /// </summary>
        public bool RequiresUserGestureForAudio { get; }

        /// <summary>
        ///     Whether audio playback is currently active.
        /// </summary>
        public bool IsAudioPlaybackActive { get; }

        /// <summary>
        ///     Whether audio playback can be enabled (e.g., after a user gesture on WebGL).
        /// </summary>
        public bool CanEnableAudioPlayback { get; }

        /// <summary>The published microphone's level, 0 to 1. See <c>ConvaiAudio.MicrophoneLevel</c>.</summary>
        public float MicrophoneLevel { get; }

        /// <summary>Whether the SDK can measure the published microphone's level.</summary>
        public bool IsMicrophoneLevelAvailable { get; }

        /// <summary>
        ///     Raised whenever the local microphone mute state changes.
        /// </summary>
        public event Action<bool> MicMuteChanged;

        /// <summary>
        ///     Starts microphone capture and publishes the audio track.
        /// </summary>
        /// <remarks>
        ///     The device is the runtime settings' <c>PreferredMicrophoneDeviceId</c>, or the first device when
        ///     that id does not resolve.
        ///     In a text-only session (<c>LocalAudioPolicy.AllowMicrophone</c> off, or
        ///     <see cref="SetMicrophoneAllowed" />(false)) the operation fails with a
        ///     <see cref="ConvaiOperationException" /> whose code is <c>SessionErrorCodes.AudioMicNotAllowed</c>
        ///     and opens nothing, on native platforms and on WebGL alike.
        /// </remarks>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        public IConvaiOperation<Unit> StartListeningAsync(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Stops microphone capture and unpublishes the audio track.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        public IConvaiOperation<Unit> StopListeningAsync(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Sets the microphone mute state for the local participant.
        /// </summary>
        /// <param name="muted">True to mute; false to unmute.</param>
        public void SetMicMuted(bool muted);

        /// <summary>
        ///     Flips the player's saved mute choice, not a temporary mute held by routing or a speech hold.
        /// </summary>
        /// <returns>The new mute choice.</returns>
        public bool ToggleMicMute();

        /// <summary>True while at least one <see cref="HoldPlayerSpeech" /> handle has not been disposed.</summary>
        public bool IsPlayerSpeechHeld { get; }

        /// <summary>Raised when the player's speech becomes held or the last hold is released.</summary>
        public event Action<bool> PlayerSpeechHeldChanged;

        /// <summary>
        ///     Keeps the player's voice out of the conversation until the returned handle is disposed,
        ///     without touching the player's own mute choice.
        /// </summary>
        public IDisposable HoldPlayerSpeech();

        /// <summary>Whether the session may open the local microphone; false makes it text-only.</summary>
        public bool IsMicrophoneAllowed { get; }

        /// <summary>Raised when <see cref="IsMicrophoneAllowed" /> changes.</summary>
        public event Action<bool> MicrophoneAllowedChanged;

        /// <summary>Allows or forbids the microphone for one session, without reconnecting.</summary>
        public void SetMicrophoneAllowed(bool allowed);

        /// <summary>
        ///     Sets the mute state for the supplied Character identifier.
        /// </summary>
        /// <param name="characterId">Convai character identifier.</param>
        /// <param name="muted">True to mute; false to unmute.</param>
        /// <returns>True when the operation succeeds.</returns>
        public bool SetCharacterMuted(string characterId, bool muted);

        /// <summary>
        ///     Checks whether the supplied Character identifier is muted.
        /// </summary>
        /// <param name="characterId">Convai character identifier.</param>
        /// <returns>True when the Character is muted; otherwise false.</returns>
        public bool IsCharacterMuted(string characterId);

        /// <summary>
        ///     Raised whenever the remote audio enabled state changes for a character.
        ///     Parameters: (characterId, enabled)
        /// </summary>
        public event Action<string, bool> RemoteAudioEnabledChanged;

        /// <summary>
        ///     Enables or disables remote audio playback for the specified character.
        ///     When disabled, the character's audio track is unsubscribed (no audio packets received).
        ///     When enabled, the character's audio track is subscribed and routed to the AudioSource.
        /// </summary>
        /// <param name="characterId">Convai character identifier.</param>
        /// <param name="enabled">True to enable audio playback; false to disable.</param>
        /// <returns>True when the operation succeeds; otherwise false.</returns>
        public bool SetRemoteAudioEnabled(string characterId, bool enabled);

        /// <summary>
        ///     Checks whether remote audio playback is enabled for the specified character.
        /// </summary>
        /// <param name="characterId">Convai character identifier.</param>
        /// <returns>True when remote audio is enabled; otherwise false.</returns>
        public bool IsRemoteAudioEnabled(string characterId);

        /// <summary>
        ///     Binds any LiveKit participant identity (character or human) to a game-owned AudioSource.
        ///     Human identities use the backend form <c>human:{speaker_id}</c>.
        /// </summary>
        public bool BindParticipantAudioOutput(string participantIdentity, AudioSource audioSource);

        /// <summary>Enables or silences playback for a bound participant identity.</summary>
        public bool SetParticipantAudioEnabled(string participantIdentity, bool enabled);

        /// <summary>
        ///     Enables audio playback after a user gesture. Required on platforms like WebGL.
        /// </summary>
        public void EnableAudioPlayback();

        /// <summary>
        ///     Enables audio playback and starts microphone capture from one user gesture. In a text-only
        ///     session it only enables playback.
        /// </summary>
        public void EnableAudioAndStartListening();

        /// <summary>
        ///     Whether one character's voice level can be measured now. Behind
        ///     <c>ConvaiAudioOutput.IsVoiceLevelAvailable</c>.
        /// </summary>
        public bool IsCharacterAudioLevelAvailable(string characterId);

        /// <summary>
        ///     How loud one character's voice is playing, wherever the platform plays it. Behind
        ///     <c>ConvaiAudioOutput.VoiceLevel</c>.
        /// </summary>
        public float GetCharacterAudioLevel(string characterId);

        /// <summary>
        ///     Whether one character's voice is playing now, for a listener that starts after the
        ///     playback-started event went out. Behind <c>ConvaiAudioOutput.IsVoicePlaying</c>.
        /// </summary>
        public bool IsCharacterAudioPlaying(string characterId);

        /// <summary>
        ///     Reads one character's sample-clock audio timeline, the playback position lip sync follows.
        /// </summary>
        public bool TryGetCharacterAudioTimeline(string characterId, out AudioTimelineSnapshot snapshot);

        /// <summary>
        ///     Reads one character's browser media-element timeline, for voices the browser plays in a WebGL player.
        /// </summary>
        public bool TryGetCharacterAudioMediaTimeline(string characterId, out AudioMediaTimelineSnapshot snapshot);

        /// <summary>
        ///     Applies <paramref name="audioSource" />'s current volume to the voices routed to it, for a voice
        ///     that plays outside the AudioSource, as the browser's playback does in a WebGL player.
        /// </summary>
        public void SyncAudioOutputVolume(AudioSource audioSource);
    }
}
