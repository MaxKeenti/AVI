using System;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using UnityEngine;

namespace Convai.Runtime.Networking.Media
{
    /// <summary>
    ///     Owns one participant's remote audio stream and its playback callbacks.
    /// </summary>
    internal sealed class RemoteAudioPlaybackRegistration : IDisposable
    {
        private readonly Action _startedHandler;
        private readonly Action _stoppedHandler;
        private AudioOutputLevelTap _levelTap;
        private bool _disposed;
        private bool _playbackTrackingStarted;

        internal RemoteAudioPlaybackRegistration(
            string participantSid,
            string characterId,
            IRemoteAudioTrack track,
            IRemoteParticipant participant,
            AudioSource audioSource,
            IDisposable stream,
            Action startedHandler,
            Action stoppedHandler)
        {
            ParticipantSid = participantSid ?? throw new ArgumentNullException(nameof(participantSid));
            CharacterId = characterId ?? throw new ArgumentNullException(nameof(characterId));
            Track = track;
            Participant = participant;
            AudioSource = audioSource;
            Stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _startedHandler = startedHandler;
            _stoppedHandler = stoppedHandler;
            // After the stream, so the tap runs behind the filter that writes the voice.
            if (Stream is not IAudioOutputLevelSource && audioSource != null)
            {
                _levelTap = AudioOutputLevelTap.Attach(audioSource);
                if (Stream is IAudioFilterRebuildSource rebuilds) rebuilds.FilterRebuilt += ReattachLevelTap;
                else AudioSettings.OnAudioConfigurationChanged += ReattachLevelTapAfterConfigurationChange;
            }
        }

        // The native stream replaces its filter with one added last, after a new audio configuration and
        // when it rebuilds a stream whose queued audio stopped rendering (AudioStream.FilterRebuilt). The
        // tap moves behind the new filter; left in front of it, it would measure the carrier.
        private void ReattachLevelTap()
        {
            if (_disposed || _levelTap == null || AudioSource == null) return;

            _levelTap.Detach();
            _levelTap = AudioOutputLevelTap.Attach(AudioSource);
        }

        // A stream that does not say when it has rebuilt: a new audio configuration is the cue. The stream
        // subscribed to it before this registration existed, so its new filter is already in place.
        private void ReattachLevelTapAfterConfigurationChange(bool deviceWasChanged) => ReattachLevelTap();

        /// <summary>
        ///     Starts playback callbacks after the owner has made this registration discoverable.
        ///     WebGL may invoke <see cref="IAudioPlaybackStateSource.PlaybackStarted" /> immediately
        ///     when a handler is added to an element that is already playing.
        /// </summary>
        internal void StartPlaybackTracking()
        {
            if (_disposed || _playbackTrackingStarted)
                return;

            if (Stream is IAudioPlaybackStateSource playbackSource)
            {
                _playbackTrackingStarted = true;
                playbackSource.PlaybackStopped += HandlePlaybackStopped;
                // Subscribe to the immediate-capable event last. WebGL's add accessor may invoke
                // this callback synchronously for an element that is already playing.
                playbackSource.PlaybackStarted += HandlePlaybackStarted;
            }
        }

        internal string ParticipantSid { get; }
        internal string CharacterId { get; }
        internal IRemoteAudioTrack Track { get; }
        internal IRemoteParticipant Participant { get; }
        internal AudioSource AudioSource { get; }
        internal IDisposable Stream { get; }
        internal bool IsPlaying { get; private set; }
        internal bool IsDucked { get; private set; }
        internal bool IsInterrupted { get; private set; }
        internal bool IsQuietForCapture { get; private set; }

        internal bool QuietForCapture(bool responding)
        {
            if (IsInterrupted || !Duck(0f, 0f, responding)) return false;
            IsQuietForCapture = true;
            return true;
        }

        /// <param name="responding">
        ///     The character is still giving its reply, so a silent registration is ducked too: native playback
        ///     reports a stop in a pause between sentences, and the reply resumes after it.
        /// </param>
        internal bool Duck(float targetGain, float durationSeconds, bool responding = false)
        {
            if (_disposed || !(IsPlaying || (responding && !IsInterrupted)) ||
                Stream is not IBargeInPlaybackControl playback)
                return false;

            playback.Duck(targetGain, durationSeconds);
            IsDucked = true;
            return true;
        }

        /// <param name="responding">
        ///     The character is still giving its reply, so a silent registration is interrupted too, and the
        ///     reply's audio is suppressed when it resumes after the pause.
        /// </param>
        internal bool CommitInterruption(float durationSeconds, bool responding = false)
        {
            if (_disposed || !IsBargeInTarget(responding) || Stream is not IBargeInPlaybackControl playback)
                return false;

            IsDucked = false;
            IsQuietForCapture = false;
            IsInterrupted = true;
            playback.CommitInterruption(durationSeconds);
            HandlePlaybackStopped();
            return true;
        }

        /// <summary>
        ///     Whether barge-in can act on this playback: it is playing or ducked, or its character is still
        ///     responding and the playback is not already interrupted.
        /// </summary>
        internal bool IsBargeInTarget(bool responding) =>
            IsPlaying || IsDucked || (responding && !IsInterrupted);

        internal bool Restore(float durationSeconds)
        {
            if (_disposed || (!IsDucked && !IsInterrupted) || Stream is not IBargeInPlaybackControl playback)
                return false;

            bool playbackAlreadyActive = playback.Restore(durationSeconds);
            IsDucked = false;
            IsQuietForCapture = false;
            IsInterrupted = false;
            if (playbackAlreadyActive)
                HandlePlaybackStarted();
            return true;
        }

        internal bool TryGetTimeline(out AudioTimelineSnapshot snapshot)
        {
            snapshot = default;
            return !_disposed && Stream is IAudioTimelineSnapshotSource source &&
                   source.TryGetAudioTimelineSnapshot(out snapshot);
        }

        internal bool TryGetMediaTimeline(out AudioMediaTimelineSnapshot snapshot)
        {
            snapshot = default;
            return !_disposed && !IsInterrupted &&
                   Stream is IAudioMediaTimelineSnapshotSource source &&
                   source.TryGetAudioMediaTimelineSnapshot(out snapshot);
        }

        /// <summary>
        ///     Whether this playback's level can be measured: by the stream itself when its sound does not
        ///     pass through the <see cref="AudioSource" />, otherwise by an <see cref="AudioOutputLevelTap" />
        ///     behind the stream on that source.
        /// </summary>
        internal bool IsOutputLevelAvailable =>
            !_disposed &&
            (Stream is IAudioOutputLevelSource source ? source.IsOutputLevelAvailable : _levelTap != null);

        /// <summary>
        ///     Root-mean-square amplitude of the last 20 ms this playback put out, 0 to 1, or 0 while it
        ///     cannot be measured. Main thread only.
        /// </summary>
        internal float ReadOutputLevel()
        {
            if (!IsOutputLevelAvailable) return 0f;

            float level = Stream is IAudioOutputLevelSource source
                ? source.ReadOutputLevel()
                : _levelTap.Read();
            return float.IsNaN(level) || level < 0f ? 0f : level > 1f ? 1f : level;
        }

        internal void StopOutput()
        {
            if (AudioSource == null) return;
            AudioSource.Stop();
            AudioSource.clip = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_playbackTrackingStarted && Stream is IAudioPlaybackStateSource playbackSource)
            {
                playbackSource.PlaybackStarted -= HandlePlaybackStarted;
                playbackSource.PlaybackStopped -= HandlePlaybackStopped;
            }

            _playbackTrackingStarted = false;
            if (Stream is IAudioFilterRebuildSource rebuilds) rebuilds.FilterRebuilt -= ReattachLevelTap;
            AudioSettings.OnAudioConfigurationChanged -= ReattachLevelTapAfterConfigurationChange;
            if (_levelTap != null) _levelTap.Detach();
            Stream.Dispose();
        }

        private void HandlePlaybackStarted()
        {
            if (IsInterrupted || IsPlaying) return;
            IsPlaying = true;
            _startedHandler?.Invoke();
        }

        private void HandlePlaybackStopped()
        {
            if (!IsPlaying) return;
            IsPlaying = false;
            _stoppedHandler?.Invoke();
        }
    }
}
