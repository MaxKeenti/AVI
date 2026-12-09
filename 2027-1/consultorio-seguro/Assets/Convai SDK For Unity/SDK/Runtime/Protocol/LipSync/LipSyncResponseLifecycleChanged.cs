using System;
using Convai.Domain.Models.LipSync;

namespace Convai.Runtime.Protocol.LipSync
{
    /// <summary>
    ///     Response-scoped speech lifecycle, the lip-sync bridge's only speech signal. Unlike the public
    ///     <c>CharacterSpeechStateChanged</c>, it carries the full owner and still reports stops for another
    ///     reply's owner or for a reply whose close already reported the character stopped.
    /// </summary>
    internal readonly struct LipSyncResponseLifecycleChanged
    {
        internal LipSyncResponseLifecycleChanged(
            string characterId,
            string participantId,
            bool isSpeaking,
            in LipSyncResponseOwner owner,
            DateTime timestamp)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            IsSpeaking = isSpeaking;
            Owner = owner;
            Timestamp = timestamp;
        }

        internal string CharacterId { get; }
        internal string ParticipantId { get; }
        internal bool IsSpeaking { get; }
        internal LipSyncResponseOwner Owner { get; }
        internal DateTime Timestamp { get; }
    }
}
