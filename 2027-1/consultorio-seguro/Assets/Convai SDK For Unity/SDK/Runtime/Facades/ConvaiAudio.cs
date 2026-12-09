using System;
using System.Threading;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.Facades
{
    /// <summary>
    ///     Convenience facade that exposes common room audio controls.
    ///     Accessed through ConvaiManager.Audio.
    /// </summary>
    public sealed class ConvaiAudio
    {
        private readonly IConvaiRoomAudioService _audioService;

        internal ConvaiAudio(IConvaiRoomAudioService audioService)
        {
            _audioService = audioService ?? throw new ArgumentNullException(nameof(audioService));
        }

        /// <summary>Whether the microphone is currently muted.</summary>
        public bool IsMicMuted => _audioService.IsMicMuted;

        /// <summary>Whether the platform requires a user gesture before audio playback can start.</summary>
        public bool RequiresUserGesture => _audioService.RequiresUserGestureForAudio;

        /// <summary>Whether audio playback is currently active.</summary>
        public bool IsAudioPlaybackActive => _audioService.IsAudioPlaybackActive;

        /// <summary>Whether audio playback can currently be enabled.</summary>
        public bool CanEnableAudioPlayback => _audioService.CanEnableAudioPlayback;

        /// <summary>
        ///     How loud the player's microphone is right now: the root-mean-square amplitude of the
        ///     last 20 ms the SDK captured, from 0 (silence) to 1 (full scale).
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         For level meters and "I can hear you" feedback. With echo cancellation enabled in the
        ///         turn-taking options, it is measured after the SDK's echo cancellation, so the
        ///         character's voice from the speakers is already removed. Without it, the level is
        ///         the raw capture, and that voice moves it too. It shows what the microphone hears
        ///         even while the SDK holds the uplink silent as echo cancellation warms up. On WebGL
        ///         the browser measures it on the published microphone track, after the browser's own
        ///         echo cancellation.
        ///     </para>
        ///     <para>
        ///         The value is linear and unsmoothed, and how high speech reads depends on the device
        ///         and its gain. Convert with <c>20 * log10(level)</c> for decibels, and smooth it
        ///         before drawing. Poll it once per frame from the main thread.
        ///     </para>
        ///     <para>
        ///         It reads 0 while the microphone is muted or not capturing, including while it is
        ///         not published, and for a microphone the SDK cannot measure, such as a custom
        ///         source. Check <see cref="IsMicrophoneLevelAvailable" /> before treating 0 as
        ///         silence.
        ///     </para>
        ///     <para>
        ///         This is a continuous reading. Whether a sound is the player starting to talk is a
        ///         separate question, answered by the
        ///         <see cref="Convai.Domain.DomainEvents.Runtime.LocalPlayerActivityChanged" /> event.
        ///     </para>
        /// </remarks>
        public float MicrophoneLevel => _audioService.MicrophoneLevel;

        /// <summary>
        ///     True while a microphone is published and the SDK can measure its level, muted or not.
        ///     False before the microphone is published, after it closes, in the Editor for a WebGL
        ///     transport, and for custom or clip-driven microphone sources that neither expose their
        ///     samples nor measure themselves.
        /// </summary>
        public bool IsMicrophoneLevelAvailable => _audioService.IsMicrophoneLevelAvailable;

        /// <summary>Raised whenever the local microphone mute state changes.</summary>
        public event Action<bool> OnMicMuteChanged
        {
            add => _audioService.MicMuteChanged += value;
            remove => _audioService.MicMuteChanged -= value;
        }

        /// <summary>Raised whenever remote audio enabled state changes for a character. Parameters: (characterId, enabled).</summary>
        public event Action<string, bool> OnRemoteAudioEnabledChanged
        {
            add => _audioService.RemoteAudioEnabledChanged += value;
            remove => _audioService.RemoteAudioEnabledChanged -= value;
        }

        /// <summary>Sets the local microphone mute state.</summary>
        public void SetMicMuted(bool muted) => _audioService.SetMicMuted(muted);

        /// <summary>
        ///     Toggles the player's saved mute choice. A microphone kept closed by a conversation-target
        ///     change or <see cref="HoldPlayerSpeech" /> stays closed until that ends.
        /// </summary>
        /// <returns>The new mute choice.</returns>
        public bool ToggleMicMuted() => _audioService.ToggleMicMute();

        /// <summary>True while at least one <see cref="HoldPlayerSpeech" /> handle has not been disposed.</summary>
        public bool IsPlayerSpeechHeld => _audioService.IsPlayerSpeechHeld;

        /// <summary>
        ///     Raised on the main thread when the player's speech becomes held or the last hold is
        ///     released. Nested holds do not raise it; only the transition between none and some.
        /// </summary>
        public event Action<bool> OnPlayerSpeechHeldChanged
        {
            add => _audioService.PlayerSpeechHeldChanged += value;
            remove => _audioService.PlayerSpeechHeldChanged -= value;
        }

        /// <summary>
        ///     Keeps the player's voice out of the conversation until the returned handle is
        ///     disposed, without touching the player's own mute choice.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         For an application that speaks first, such as a greeting the player is meant to hear out.
        ///         While a hold exists the microphone stays muted in both Hands Free and Push To Talk,
        ///         push-to-talk presses are refused, and <see cref="SetMicMuted" /> only records the player's
        ///         choice. Releasing the last hold applies whatever would be in force without it. Taking a hold
        ///         during a live push-to-talk press releases what the player has said so far as their turn.
        ///     </para>
        ///     <para>
        ///         Holds nest, so overlapping callers each dispose their own handle. They persist across
        ///         reconnects. Disposing is idempotent. Call from the main thread.
        ///     </para>
        /// </remarks>
        /// <returns>A handle whose disposal releases this hold.</returns>
        public IDisposable HoldPlayerSpeech() => _audioService.HoldPlayerSpeech();

        /// <summary>
        ///     Whether the session may open the local microphone. While false the session is text-only:
        ///     the SDK does not open or publish the microphone, and typed messages and the character's
        ///     replies work as usual.
        /// </summary>
        public bool IsMicrophoneAllowed => _audioService.IsMicrophoneAllowed;

        /// <summary>
        ///     Raised on the main thread when <see cref="IsMicrophoneAllowed" /> changes: after
        ///     <see cref="SetMicrophoneAllowed" />, and when a session starts or ends with a different value.
        /// </summary>
        public event Action<bool> OnMicrophoneAllowedChanged
        {
            add => _audioService.MicrophoneAllowedChanged += value;
            remove => _audioService.MicrophoneAllowedChanged -= value;
        }

        /// <summary>Allows or forbids the microphone for one session, without reconnecting.</summary>
        /// <remarks>
        ///     <para>
        ///         Forbidding makes the session text-only: a held push-to-talk press ends, listening stops and
        ///         the microphone is unpublished. Until it is allowed again a push-to-talk press is refused and
        ///         <see cref="StartListeningAsync" /> fails with
        ///         <see cref="Convai.Domain.Errors.SessionErrorCodes.AudioMicNotAllowed" />.
        ///     </para>
        ///     <para>
        ///         Allowing opens the microphone the way connecting would have for the current input mode.
        ///         That is what shows a browser or platform permission prompt, so allow it when the player has
        ///         agreed to use the microphone.
        ///     </para>
        ///     <para>
        ///         The choice belongs to the current session, or to the next one when none exists, where it
        ///         wins over that session's <c>LocalAudioPolicy.AllowMicrophone</c>. It is dropped when that
        ///         session ends. Call from the main thread.
        ///     </para>
        /// </remarks>
        /// <param name="allowed">True to let the session open the microphone, false to make it text-only.</param>
        public void SetMicrophoneAllowed(bool allowed) => _audioService.SetMicrophoneAllowed(allowed);

        /// <summary>
        ///     Starts microphone capture on the runtime settings' <c>PreferredMicrophoneDeviceId</c> and publishes an
        ///     audio track.
        /// </summary>
        public IConvaiOperation<Unit> StartListeningAsync(CancellationToken cancellationToken = default) =>
            _audioService.StartListeningAsync(cancellationToken);

        /// <summary>Stops microphone capture and unpublishes the audio track.</summary>
        public IConvaiOperation<Unit> StopListeningAsync(CancellationToken cancellationToken = default) =>
            _audioService.StopListeningAsync(cancellationToken);

        /// <summary>
        ///     Mutes or unmutes local playback of a character's audio. The audio track stays subscribed; use
        ///     <see cref="SetRemoteAudioEnabled" /> to stop receiving it.
        /// </summary>
        public bool SetCharacterMuted(string characterId, bool muted) =>
            _audioService.SetCharacterMuted(characterId, muted);

        /// <summary>Checks whether a character is muted.</summary>
        public bool IsCharacterMuted(string characterId) => _audioService.IsCharacterMuted(characterId);

        /// <summary>Enables or disables remote audio playback for a specific character.</summary>
        public bool SetRemoteAudioEnabled(string characterId, bool enabled) =>
            _audioService.SetRemoteAudioEnabled(characterId, enabled);

        /// <summary>Checks whether remote audio playback is enabled for a specific character.</summary>
        public bool IsRemoteAudioEnabled(string characterId) => _audioService.IsRemoteAudioEnabled(characterId);

        /// <summary>
        ///     Binds any participant identity (character or human) to a game-owned AudioSource.
        ///     Human identities use the backend form <c>human:{speaker_id}</c>.
        /// </summary>
        public bool BindParticipantAudioOutput(string participantIdentity, AudioSource audioSource) =>
            _audioService.BindParticipantAudioOutput(participantIdentity, audioSource);

        /// <summary>Enables or silences playback for a bound participant identity.</summary>
        public bool SetParticipantAudioEnabled(string participantIdentity, bool enabled) =>
            _audioService.SetParticipantAudioEnabled(participantIdentity, enabled);

        /// <summary>Enables audio playback after a required user gesture (WebGL).</summary>
        public void EnableAudioPlayback() => _audioService.EnableAudioPlayback();

        /// <summary>
        ///     Enables audio playback and starts microphone capture from one user gesture, the WebGL
        ///     permission flow. In a text-only session (<see cref="IsMicrophoneAllowed" /> false) it only
        ///     enables playback.
        /// </summary>
        public void EnableAudioAndStartListening() => _audioService.EnableAudioAndStartListening();
    }
}
