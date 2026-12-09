using System;
using Convai.Domain.Models;

namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Immutable snapshot of a normalized transcript segment within a turn.
    /// </summary>
    internal sealed class TranscriptSegmentSnapshot
    {
        public TranscriptSegmentSnapshot(
            string segmentId,
            string turnId,
            TranscriptParticipantRef participant,
            string committedText,
            string interimText,
            string processedOverrideText,
            DateTime startedAtUtc,
            DateTime updatedAtUtc,
            DateTime? stoppedAtUtc,
            TranscriptLifecycle lifecycle,
            TranscriptSegmentSourceKind sourceKind)
        {
            SegmentId = segmentId ?? string.Empty;
            TurnId = turnId ?? string.Empty;
            Participant = participant;
            CommittedText = committedText ?? string.Empty;
            InterimText = interimText ?? string.Empty;
            ProcessedOverrideText = processedOverrideText ?? string.Empty;
            StartedAtUtc = startedAtUtc;
            UpdatedAtUtc = updatedAtUtc;
            StoppedAtUtc = stoppedAtUtc;
            Lifecycle = lifecycle;
            SourceKind = sourceKind;
        }

        public string SegmentId { get; }

        public string TurnId { get; }

        public TranscriptParticipantRef Participant { get; }

        public string CommittedText { get; }

        public string InterimText { get; }

        public string ProcessedOverrideText { get; }

        public string DisplayText => !string.IsNullOrWhiteSpace(ProcessedOverrideText)
            ? ProcessedOverrideText
            : TranscriptTextMerge.Append(CommittedText, InterimText);

        public DateTime StartedAtUtc { get; }

        public DateTime UpdatedAtUtc { get; }

        public DateTime? StoppedAtUtc { get; }

        public TranscriptLifecycle Lifecycle { get; }

        public TranscriptSegmentSourceKind SourceKind { get; }

    }
}
