using System;
using System.Collections.Generic;

namespace Convai.Domain.Models
{
    /// <summary>What happened to an entry, or to the whole history.</summary>
    public enum TranscriptChangeKind
    {
        /// <summary>The entry became visible: it has text for the first time.</summary>
        Added = 0,

        /// <summary>An open entry changed, or a final entry changed only its metadata or outcome.</summary>
        Updated = 1,

        /// <summary>The entry became final. Sent once per entry.</summary>
        Finalized = 2,

        /// <summary>A final entry's text changed.</summary>
        Corrected = 3,

        /// <summary>A previously visible entry left the history.</summary>
        Removed = 4,

        /// <summary>The whole history was replaced; clear everything you rendered.</summary>
        Reset = 5
    }

    /// <summary>Whether a change describes live activity or replays history to a new subscriber.</summary>
    public enum TranscriptChangeOrigin
    {
        Live = 0,
        Replay = 1
    }

    /// <summary>Why the history was reset.</summary>
    public enum TranscriptResetReason
    {
        /// <summary>History was cleared on request.</summary>
        Cleared = 0
    }

    /// <summary>
    ///     Immutable view of the room transcript history at one <see cref="Version" />. Unchanged entries keep
    ///     their instances across versions.
    /// </summary>
    public sealed class TranscriptTimeline
    {
        private readonly IReadOnlyList<TranscriptEntry> _open;
        private readonly IReadOnlyList<TranscriptEntry> _settled;
        private readonly IReadOnlyDictionary<string, TranscriptEntry> _byId;
        private TranscriptEntry[] _entries;

        internal TranscriptTimeline(
            long version,
            IReadOnlyList<TranscriptEntry> open,
            IReadOnlyList<TranscriptEntry> settled,
            IReadOnlyDictionary<string, TranscriptEntry> byId)
        {
            Version = version;
            _open = open ?? Array.Empty<TranscriptEntry>();
            _settled = settled ?? Array.Empty<TranscriptEntry>();
            _byId = byId ?? new Dictionary<string, TranscriptEntry>();
        }

        public static TranscriptTimeline Empty { get; } = new(0, null, null, null);

        /// <summary>Increases with every published change. Never reset.</summary>
        public long Version { get; }

        /// <summary>Every visible entry in ascending <see cref="TranscriptEntry.Order" />.</summary>
        public IReadOnlyList<TranscriptEntry> Entries => _entries ??= Merge(_settled, _open);

        public bool TryGetEntry(string id, out TranscriptEntry entry)
        {
            if (id == null)
            {
                entry = null;
                return false;
            }

            return _byId.TryGetValue(id, out entry);
        }

        private static TranscriptEntry[] Merge(IReadOnlyList<TranscriptEntry> first, IReadOnlyList<TranscriptEntry> second)
        {
            var merged = new TranscriptEntry[first.Count + second.Count];
            int i = 0, j = 0, k = 0;
            while (i < first.Count && j < second.Count)
                merged[k++] = first[i].Order <= second[j].Order ? first[i++] : second[j++];
            while (i < first.Count) merged[k++] = first[i++];
            while (j < second.Count) merged[k++] = second[j++];
            return merged;
        }
    }

    /// <summary>One change to the history.</summary>
    public sealed class TranscriptChange
    {
        internal TranscriptChange(
            TranscriptChangeKind kind,
            TranscriptEntry entry,
            string entryId,
            long version,
            TranscriptChangeOrigin origin,
            TranscriptResetReason? resetReason = null,
            TranscriptEntry previousEntry = null)
        {
            Kind = kind;
            Entry = entry;
            EntryId = entryId;
            Version = version;
            Origin = origin;
            ResetReason = resetReason;
            PreviousEntry = previousEntry;
        }

        public TranscriptChangeKind Kind { get; }

        /// <summary>The entry as it is now; <c>null</c> for <see cref="TranscriptChangeKind.Removed" /> and <see cref="TranscriptChangeKind.Reset" />.</summary>
        public TranscriptEntry Entry { get; }

        /// <summary>The entry's id; <c>null</c> for <see cref="TranscriptChangeKind.Reset" />.</summary>
        public string EntryId { get; }

        /// <summary>The timeline version this change belongs to.</summary>
        public long Version { get; }

        public TranscriptChangeOrigin Origin { get; }

        /// <summary>Set only on <see cref="TranscriptChangeKind.Reset" />.</summary>
        public TranscriptResetReason? ResetReason { get; }

        /// <summary>
        ///     On a <see cref="TranscriptChangeKind.Removed" /> change, the entry as it was last published, so a
        ///     filtered consumer can tell whose entry left. <c>null</c> on other changes.
        /// </summary>
        public TranscriptEntry PreviousEntry { get; }
    }

    /// <summary>The changes one engine update produced, with the timeline they produced.</summary>
    public sealed class TranscriptChangeBatch
    {
        internal TranscriptChangeBatch(TranscriptTimeline timeline, IReadOnlyList<TranscriptChange> changes, long version)
        {
            Timeline = timeline ?? TranscriptTimeline.Empty;
            Changes = changes ?? Array.Empty<TranscriptChange>();
            Version = version;
        }

        /// <summary>The whole history after these changes, regardless of subscription filters.</summary>
        public TranscriptTimeline Timeline { get; }

        /// <summary>The changes in the order they apply.</summary>
        public IReadOnlyList<TranscriptChange> Changes { get; }

        public long Version { get; }
    }

    /// <summary>Selects which entries a subscription receives.</summary>
    public sealed class TranscriptSubscriptionOptions
    {
        /// <summary>
        ///     Whether to send the current history first. <c>null</c> uses the method's default: on for
        ///     <c>Subscribe</c>, off for <c>SubscribeFinalized</c>.
        /// </summary>
        public bool? Replay { get; set; }

        public TranscriptSpeakerType? SpeakerType { get; set; }

        /// <summary>Matches the speaker's player or character id, or a player's server speaker id.</summary>
        public string SpeakerId { get; set; }

        public string ParticipantId { get; set; }

        /// <summary>Whether entries that are not final yet are included.</summary>
        public bool IncludeOpen { get; set; } = true;

        public bool Matches(TranscriptEntry entry)
        {
            if (entry == null) return false;
            if (!IncludeOpen && !entry.IsFinal) return false;
            return TranscriptSpeaker.Matches(entry.Speaker, SpeakerType, SpeakerId, ParticipantId);
        }

        internal bool MatchesEverything =>
            IncludeOpen && !SpeakerType.HasValue && string.IsNullOrWhiteSpace(SpeakerId) &&
            string.IsNullOrWhiteSpace(ParticipantId);

        internal TranscriptSubscriptionOptions Copy() => new()
        {
            Replay = Replay,
            SpeakerType = SpeakerType,
            SpeakerId = SpeakerId,
            ParticipantId = ParticipantId,
            IncludeOpen = IncludeOpen
        };
    }
}
