using System;
using System.Collections.Generic;
using System.Threading;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Lightweight mock for IConvaiRoomAudioService used in edit-mode tests.
    /// </summary>
    public sealed class MockRoomAudioService : IConvaiRoomAudioService
    {
        private readonly HashSet<string> _mutedCharacters = new();
        private readonly HashSet<string> _remoteAudioEnabledCharacters = new();

        public event Action<bool> MicMuteChanged;
        public event Action<string, bool> RemoteAudioEnabledChanged;

        public bool IsMicMuted { get; private set; }

        public bool RequiresUserGestureForAudio { get; set; }

        public bool IsAudioPlaybackActive { get; set; } = true;

        public bool CanEnableAudioPlayback { get; set; } = true;

        public float MicrophoneLevel { get; set; }

        public bool IsMicrophoneLevelAvailable { get; set; }

        public int ToggleMicMuteCallCount { get; private set; }

        public int StartListeningCallCount { get; private set; }

        public Func<bool> ToggleMicMuteOverride { get; set; }

        public event Action<bool> PlayerSpeechHeldChanged;
        public event Action<bool> MicrophoneAllowedChanged;

        public bool IsPlayerSpeechHeld { get; private set; }

        public bool IsMicrophoneAllowed { get; private set; } = true;

        public void EnableAudioPlayback() => IsAudioPlaybackActive = true;

        public void EnableAudioAndStartListening()
        {
            EnableAudioPlayback();
            if (IsMicrophoneAllowed)
                StartListeningAsync();
        }

        public IDisposable HoldPlayerSpeech()
        {
            IsPlayerSpeechHeld = true;
            PlayerSpeechHeldChanged?.Invoke(true);
            return new SpeechHold(this);
        }

        private sealed class SpeechHold : IDisposable
        {
            private MockRoomAudioService _owner;

            internal SpeechHold(MockRoomAudioService owner) => _owner = owner;

            public void Dispose()
            {
                if (_owner == null) return;

                _owner.IsPlayerSpeechHeld = false;
                _owner.PlayerSpeechHeldChanged?.Invoke(false);
                _owner = null;
            }
        }

        public void SetMicrophoneAllowed(bool allowed)
        {
            if (IsMicrophoneAllowed == allowed) return;

            IsMicrophoneAllowed = allowed;
            MicrophoneAllowedChanged?.Invoke(allowed);
        }

        public IConvaiOperation<Unit> StartListeningAsync(CancellationToken cancellationToken = default)
        {
            StartListeningCallCount++;
            return ConvaiOperation<Unit>.Succeeded(Unit.Value);
        }

        public IConvaiOperation<Unit> StopListeningAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.Succeeded(Unit.Value);

        public void SetMicMuted(bool muted)
        {
            if (IsMicMuted == muted) return;

            IsMicMuted = muted;
            MicMuteChanged?.Invoke(muted);
        }

        public bool ToggleMicMute()
        {
            ToggleMicMuteCallCount++;
            if (ToggleMicMuteOverride != null) return ToggleMicMuteOverride();

            bool muted = !IsMicMuted;
            SetMicMuted(muted);
            return muted;
        }

        public bool SetCharacterMuted(string characterId, bool muted)
        {
            if (string.IsNullOrEmpty(characterId)) return false;

            if (muted)
                _mutedCharacters.Add(characterId);
            else
                _mutedCharacters.Remove(characterId);

            return true;
        }

        public bool IsCharacterMuted(string characterId) =>
            characterId != null && _mutedCharacters.Contains(characterId);

        public bool SetRemoteAudioEnabled(string characterId, bool enabled)
        {
            if (string.IsNullOrEmpty(characterId)) return false;

            bool wasEnabled = _remoteAudioEnabledCharacters.Contains(characterId);
            if (enabled == wasEnabled) return true;

            if (enabled)
                _remoteAudioEnabledCharacters.Add(characterId);
            else
                _remoteAudioEnabledCharacters.Remove(characterId);

            RemoteAudioEnabledChanged?.Invoke(characterId, enabled);
            return true;
        }

        public bool IsRemoteAudioEnabled(string characterId) =>
            characterId != null && _remoteAudioEnabledCharacters.Contains(characterId);

        public bool BindParticipantAudioOutput(string participantIdentity, AudioSource audioSource) =>
            !string.IsNullOrWhiteSpace(participantIdentity);

        public bool SetParticipantAudioEnabled(string participantIdentity, bool enabled) =>
            !string.IsNullOrWhiteSpace(participantIdentity);

        internal AudioTimelineSnapshot? AudioTimeline { get; set; }
        internal AudioMediaTimelineSnapshot? AudioMediaTimeline { get; set; }

        /// <summary>When set, the timelines above are returned only for this character ID.</summary>
        internal string TimelineCharacterId { get; set; }

        private bool HasTimelineFor(string characterId) =>
            !string.IsNullOrEmpty(characterId) &&
            (TimelineCharacterId == null || string.Equals(TimelineCharacterId, characterId, StringComparison.Ordinal));

        bool IConvaiRoomAudioService.TryGetCharacterAudioTimeline(
            string characterId,
            out AudioTimelineSnapshot snapshot)
        {
            snapshot = AudioTimeline ?? default;
            return AudioTimeline.HasValue && HasTimelineFor(characterId);
        }

        bool IConvaiRoomAudioService.TryGetCharacterAudioMediaTimeline(
            string characterId,
            out AudioMediaTimelineSnapshot snapshot)
        {
            snapshot = AudioMediaTimeline ?? default;
            return AudioMediaTimeline.HasValue && HasTimelineFor(characterId);
        }

        /// <summary>Each SyncAudioOutputVolume call: the AudioSource and the volume it had at the call.</summary>
        internal List<(AudioSource source, float volume)> OutputVolumeSyncs { get; } = new();

        void IConvaiRoomAudioService.SyncAudioOutputVolume(AudioSource audioSource) =>
            OutputVolumeSyncs.Add((audioSource, audioSource.volume));

        bool IConvaiRoomAudioService.IsCharacterAudioLevelAvailable(string characterId) => false;

        float IConvaiRoomAudioService.GetCharacterAudioLevel(string characterId) => 0f;

        bool IConvaiRoomAudioService.IsCharacterAudioPlaying(string characterId) => false;

        public void RaiseMicMuteChanged(bool muted) => MicMuteChanged?.Invoke(muted);

        public void RaiseRemoteAudioEnabledChanged(string characterId, bool enabled) =>
            RemoteAudioEnabledChanged?.Invoke(characterId, enabled);
    }
}
