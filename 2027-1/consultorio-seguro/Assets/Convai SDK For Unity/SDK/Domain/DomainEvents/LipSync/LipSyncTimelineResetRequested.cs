using System;
using Convai.Domain.Models.LipSync;

namespace Convai.Domain.DomainEvents.LipSync
{
    public readonly struct LipSyncTimelineResetRequested
    {
        internal LipSyncTimelineResetRequested(
            string characterId,
            string participantId,
            LipSyncResponseOwner owner,
            int? validThroughFrameIndex,
            string reason,
            DateTime timestamp)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            Owner = owner;
            ValidThroughFrameIndex = validThroughFrameIndex.HasValue && validThroughFrameIndex.Value >= 0
                ? validThroughFrameIndex
                : null;
            Reason = reason ?? string.Empty;
            Timestamp = timestamp;
        }

        public string CharacterId { get; }
        public string ParticipantId { get; }
        internal LipSyncResponseOwner Owner { get; }
        public int? ValidThroughFrameIndex { get; }
        public string Reason { get; }
        public DateTime Timestamp { get; }

        internal static LipSyncTimelineResetRequested Create(
            string characterId,
            string participantId,
            LipSyncResponseOwner owner,
            int? validThroughFrameIndex,
            string reason) =>
            new(
                characterId,
                participantId,
                owner,
                validThroughFrameIndex,
                reason,
                DateTime.UtcNow);
    }
}
