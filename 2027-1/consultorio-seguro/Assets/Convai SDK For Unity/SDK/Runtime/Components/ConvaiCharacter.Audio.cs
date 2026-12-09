using System;
using Convai.Domain.Logging;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        private IConvaiRoomAudioService _remoteAudioEventSource;

        /// <summary>
        ///     Gets whether remote audio playback is enabled for this character.
        ///     When false (default), the character's audio track is unsubscribed and no audio packets are received.
        ///     When true, the character's audio track is subscribed and routed to the AudioSource.
        /// </summary>
        public bool IsRemoteAudioEnabled
        {
            get
            {
                if (!IsInjected || AudioService == null) return false;

                return AudioService.IsRemoteAudioEnabled(CharacterId);
            }
        }

        /// <summary>
        ///     Enables or disables remote audio playback for this character.
        ///     When disabled (default), the character's audio track is unsubscribed (no audio packets received).
        ///     When enabled, the character's audio track is subscribed and routed to the AudioSource.
        /// </summary>
        /// <param name="enabled">True to enable audio playback; false to disable.</param>
        /// <returns>True when the operation succeeds; otherwise false.</returns>
        public bool SetRemoteAudioEnabled(bool enabled)
        {
            if (!IsInjected)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{CharacterName}] Cannot set remote audio: dependencies not injected");
                return false;
            }

            if (AudioService == null)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{CharacterName}] Cannot set remote audio: audio service not available");
                return false;
            }

            bool result = AudioService.SetRemoteAudioEnabled(CharacterId, enabled);
            if (result && Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{CharacterName}] Remote audio {(enabled ? "enabled" : "disabled")}");

            return result;
        }

        private void ListenForRemoteAudioChanges(IConvaiRoomAudioService audioService)
        {
            if (ReferenceEquals(_remoteAudioEventSource, audioService)) return;

            if (_remoteAudioEventSource != null)
                _remoteAudioEventSource.RemoteAudioEnabledChanged -= HandleRemoteAudioEnabledChanged;

            _remoteAudioEventSource = audioService;

            if (audioService != null)
                audioService.RemoteAudioEnabledChanged += HandleRemoteAudioEnabledChanged;
        }

        private void HandleRemoteAudioEnabledChanged(string characterId, bool enabled)
        {
            if (!string.Equals(characterId, CharacterId, StringComparison.Ordinal)) return;

            SafeEventInvoker.Invoke(
                OnRemoteAudioEnabledChanged,
                enabled,
                Logger,
                "ConvaiCharacter.OnRemoteAudioEnabledChanged",
                LogCategory.Character);
        }
    }
}
