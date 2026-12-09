using System;

namespace Convai.Runtime.Networking.Audio
{
    /// <summary>
    ///     Focused interface for remote character audio subscription.
    ///     Extracted from <see cref="IConvaiRoomController" /> so consumers that only
    ///     manage audio (e.g. audio preference managers) can depend on this narrow contract.
    ///     Microphone and character mute live in AudioTrackManager.
    /// </summary>
    public interface IRoomAudioControl
    {
        /// <summary>
        ///     Sets the audio subscription policy for remote participants.
        /// </summary>
        /// <param name="policy">Function that returns true if the character should receive audio.</param>
        public void SetAudioSubscriptionPolicy(Func<string, bool> policy);

        /// <summary>
        ///     Applies remote audio preference for a specific character.
        /// </summary>
        /// <param name="characterId">The character ID.</param>
        /// <param name="enabled">Whether audio should be enabled.</param>
        public void ApplyRemoteAudioPreference(string characterId, bool enabled);
    }
}
