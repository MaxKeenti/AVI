namespace Convai.Domain.Models
{
    /// <summary>
    ///     A summary of the retained transcript history for diagnostics, read from
    ///     <c>ConvaiManager.Transcripts.Health</c>. Holds counts only, never text.
    /// </summary>
    public sealed class TranscriptHealth
    {
        internal TranscriptHealth(
            int retainedEntryCount,
            long retainedTextLength,
            int openEntryCount,
            int truncatedEntryCount,
            long evictedEntryCount)
        {
            RetainedEntryCount = retainedEntryCount;
            RetainedTextLength = retainedTextLength;
            OpenEntryCount = openEntryCount;
            TruncatedEntryCount = truncatedEntryCount;
            EvictedEntryCount = evictedEntryCount;
        }

        /// <summary>Entries the history holds now.</summary>
        public int RetainedEntryCount { get; }

        /// <summary>The length of their text, in UTF-16 code units.</summary>
        public long RetainedTextLength { get; }

        /// <summary>Retained entries that are not final yet.</summary>
        public int OpenEntryCount { get; }

        /// <summary>Retained entries whose text was cut at the per-entry limit.</summary>
        public int TruncatedEntryCount { get; }

        /// <summary>Entries removed so far to keep the history within its retention limits.</summary>
        public long EvictedEntryCount { get; }
    }
}
