using System;
using System.Collections.Generic;
using Convai.Domain.Models;

namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Immutable room-scoped transcript turn snapshot.
    /// </summary>
    internal sealed class TranscriptTurnSnapshot
    {
        public TranscriptTurnSnapshot(
            string turnId,
            long roomSequence,
            TranscriptParticipantRef participant,
            DateTime startedAtUtc,
            DateTime lastUpdatedAtUtc,
            DateTime? completedAtUtc,
            TranscriptLifecycle lifecycle,
            string committedText,
            string interimText,
            bool wasInterrupted,
            IReadOnlyList<TranscriptSegmentSnapshot> segments,
            string responseId = null,
            string conversationTargetCharacterId = null,
            TranscriptTurnState? state = null,
            TranscriptSegmentSourceKind primaryTextSource = TranscriptSegmentSourceKind.Unknown,
            int revision = 0,
            string spokenText = null,
            TranscriptSpokenExtent spokenExtent = TranscriptSpokenExtent.Unknown,
            bool wasAborted = false,
            string abortReason = null,
            bool isSynthesized = false,
            TranscriptEntryFlags flags = TranscriptEntryFlags.None,
            TranscriptCorrelationQuality correlationQuality = TranscriptCorrelationQuality.Explicit,
            bool isIncomplete = false,
            string conversationLineId = null)
        {
            TurnId = turnId ?? string.Empty;
            RoomSequence = roomSequence;
            Participant = participant;
            StartedAtUtc = startedAtUtc;
            LastUpdatedAtUtc = lastUpdatedAtUtc;
            CompletedAtUtc = completedAtUtc;
            Lifecycle = lifecycle;
            CommittedText = committedText ?? string.Empty;
            InterimText = interimText ?? string.Empty;
            WasInterrupted = wasInterrupted;
            Segments = segments ?? Array.Empty<TranscriptSegmentSnapshot>();
            ResponseId = responseId ?? string.Empty;
            ConversationTargetCharacterId = conversationTargetCharacterId ?? string.Empty;
            State = state ?? TranscriptModelMapper.MapState(lifecycle, wasInterrupted);
            PrimaryTextSource = primaryTextSource;
            Revision = revision;
            SpokenText = spokenText ?? string.Empty;
            SpokenExtent = spokenExtent;
            WasAborted = wasAborted;
            AbortReason = abortReason ?? string.Empty;
            IsSynthesized = isSynthesized;
            Flags = flags;
            CorrelationQuality = correlationQuality;
            IsIncomplete = isIncomplete;
            ConversationLineId = conversationLineId ?? string.Empty;
        }

        public string TurnId { get; }

        public string MessageId => TurnId;

        public string ResponseId { get; }

        public long RoomSequence { get; }

        public TranscriptParticipantRef Participant { get; }

        public DateTime StartedAtUtc { get; }

        public DateTime LastUpdatedAtUtc { get; }

        public DateTime? CompletedAtUtc { get; }

        public TranscriptLifecycle Lifecycle { get; }

        public TranscriptTurnState State { get; }

        public TranscriptSegmentSourceKind PrimaryTextSource { get; }

        public int Revision { get; }

        public string CommittedText { get; }

        public string InterimText { get; }

        public string DisplayText => TranscriptTextMerge.Append(CommittedText, InterimText);

        public bool WasInterrupted { get; }

        public IReadOnlyList<TranscriptSegmentSnapshot> Segments { get; }

        public string ConversationTargetCharacterId { get; }

        /// <summary>
        ///     What the character's voice spoke of the reply; see <see cref="SpokenExtent" />. Final once the turn
        ///     completes; empty while it is open and for player turns.
        /// </summary>
        public string SpokenText { get; }

        /// <summary>
        ///     How much of a character's reply the player heard. <see cref="TranscriptSpokenExtent.Unknown" />
        ///     while the turn is open; final once it completes.
        /// </summary>
        public TranscriptSpokenExtent SpokenExtent { get; }

        /// <summary>A character reply's completion reported it aborted; <see cref="WasInterrupted" /> is set too.</summary>
        public bool WasAborted { get; }

        /// <summary>The completion's abort reason; empty unless <see cref="WasAborted" />.</summary>
        public string AbortReason { get; }

        /// <summary>
        ///     The SDK closed the character reply itself: its completion was synthesized, or the next reply replaced
        ///     it.
        /// </summary>
        public bool IsSynthesized { get; }

        /// <summary>Conditions that qualify the turn's content, as published on its entry.</summary>
        public TranscriptEntryFlags Flags { get; }

        /// <summary>
        ///     How a typed turn was tied to its submission: <see cref="TranscriptCorrelationQuality.Explicit" /> until an
        ///     echo the SDK matched by text replaced its text.
        /// </summary>
        public TranscriptCorrelationQuality CorrelationQuality { get; }

        /// <summary>
        ///     The SDK closed the turn without its normal end: the connection ended while it was open, or too many
        ///     turns were open at once.
        /// </summary>
        public bool IsIncomplete { get; }

        /// <summary>The group conversation line a character reply speaks; empty outside a group conversation.</summary>
        public string ConversationLineId { get; }

        public bool HasText => !string.IsNullOrWhiteSpace(DisplayText);

    }
}
