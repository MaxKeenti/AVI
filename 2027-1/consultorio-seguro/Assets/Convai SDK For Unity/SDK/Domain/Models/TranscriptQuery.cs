using System;
using System.Collections.Generic;

namespace Convai.Domain.Models
{
    /// <summary>Selects one page of entries, newest first, for <c>ConvaiTranscripts.GetEntries</c>.</summary>
    public sealed class TranscriptQuery
    {
        public TranscriptSpeakerType? SpeakerType { get; set; }

        /// <summary>Matches the speaker's player or character id, or a player's server speaker id.</summary>
        public string SpeakerId { get; set; }

        public string ParticipantId { get; set; }

        public bool IncludeOpen { get; set; } = true;

        public bool IncludeFinal { get; set; } = true;

        /// <summary>Only entries with a smaller <see cref="TranscriptEntry.Order" />; <c>null</c> starts at the newest.</summary>
        public long? BeforeOrder { get; set; }

        /// <summary>Page size, clamped to 1..200.</summary>
        public int Limit { get; set; } = 50;

        internal bool Matches(TranscriptEntry entry) =>
            entry != null &&
            (entry.IsFinal ? IncludeFinal : IncludeOpen) &&
            (!BeforeOrder.HasValue || entry.Order < BeforeOrder.Value) &&
            TranscriptSpeaker.Matches(entry.Speaker, SpeakerType, SpeakerId, ParticipantId);
    }

    /// <summary>One page of entries returned by <c>ConvaiTranscripts.GetEntries</c>.</summary>
    public sealed class TranscriptPage
    {
        internal TranscriptPage(
            IReadOnlyList<TranscriptEntry> entries,
            long version,
            bool hasMore,
            long? nextBeforeOrder,
            bool reachedRetentionStart)
        {
            Entries = entries ?? Array.Empty<TranscriptEntry>();
            Version = version;
            HasMore = hasMore;
            NextBeforeOrder = nextBeforeOrder;
            ReachedRetentionStart = reachedRetentionStart;
        }

        /// <summary>
        ///     Ascending <see cref="TranscriptEntry.Order" />: the matching entries just before the query's
        ///     <c>BeforeOrder</c>, or the newest ones.
        /// </summary>
        public IReadOnlyList<TranscriptEntry> Entries { get; }

        /// <summary>The timeline version the page was read from.</summary>
        public long Version { get; }

        /// <summary>Whether older matching entries exist.</summary>
        public bool HasMore { get; }

        /// <summary>Pass as <c>BeforeOrder</c> to read the next older page; set only when <see cref="HasMore" />.</summary>
        public long? NextBeforeOrder { get; }

        /// <summary>Whether the page includes the oldest retained matching entry.</summary>
        public bool ReachedRetentionStart { get; }
    }

    /// <summary>Options for <c>ConvaiTranscripts.Export</c>.</summary>
    public sealed class TranscriptExportOptions
    {
        public TranscriptExportFormat Format { get; set; } = TranscriptExportFormat.PlainText;

        /// <summary>Whether entries that are not final yet are exported.</summary>
        public bool IncludeOpen { get; set; }

        public TranscriptSpeakerType? SpeakerType { get; set; }

        /// <summary>Matches the speaker's player or character id, or a player's server speaker id.</summary>
        public string SpeakerId { get; set; }

        internal bool Matches(TranscriptEntry entry) =>
            entry != null &&
            (IncludeOpen || entry.IsFinal) &&
            TranscriptSpeaker.Matches(entry.Speaker, SpeakerType, SpeakerId, null);
    }
}
