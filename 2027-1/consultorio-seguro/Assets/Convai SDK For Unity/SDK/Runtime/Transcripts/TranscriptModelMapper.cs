using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models;

namespace Convai.Runtime.Transcripts
{
    internal enum TranscriptTurnState
    {
        Listening = 0,
        Streaming = 1,
        Stable = 2,
        Committed = 4,
        Interrupted = 5,
        Discarded = 6
    }

    /// <summary>Maps engine turn snapshots to public entries.</summary>
    internal static class TranscriptModelMapper
    {
        /// <summary>
        ///     Maps a turn to its entry, or returns <c>null</c> while the turn is not visible: it has no text yet or
        ///     was discarded. <paramref name="previous" /> is the entry last mapped for the same turn; its segment
        ///     instances are reused where they did not change.
        /// </summary>
        public static TranscriptEntry FromSnapshot(TranscriptTurnSnapshot snapshot, TranscriptEntry previous = null)
        {
            if (snapshot == null || snapshot.State == TranscriptTurnState.Discarded) return null;

            string text = snapshot.DisplayText;
            if (string.IsNullOrWhiteSpace(text)) return null;

            bool isPlayer = snapshot.Participant.Kind == TranscriptParticipantKind.Player;
            bool isFinal = snapshot.State == TranscriptTurnState.Committed ||
                           snapshot.State == TranscriptTurnState.Interrupted;
            TranscriptEntrySource source = MapEntrySource(ResolveTextSource(snapshot), isPlayer);
            TranscriptOutcome outcome = MapOutcome(snapshot, isFinal, isPlayer);

            return new TranscriptEntry(
                snapshot.TurnId,
                snapshot.Revision,
                snapshot.RoomSequence,
                TranscriptSpeaker.FromParticipant(snapshot.Participant),
                source,
                text,
                isFinal,
                outcome,
                outcome == TranscriptOutcome.Aborted && !string.IsNullOrEmpty(snapshot.AbortReason)
                    ? snapshot.AbortReason
                    : null,
                MapCompletion(isFinal, isPlayer, source, snapshot.IsSynthesized),
                snapshot.SpokenText,
                snapshot.SpokenExtent,
                source == TranscriptEntrySource.TypedInput
                    ? MapCorrelation(null, snapshot.MessageId, snapshot.CorrelationQuality)
                    : MapCorrelation(snapshot.ResponseId, null, TranscriptCorrelationQuality.Explicit,
                        snapshot.ConversationLineId),
                MapSegments(snapshot.Segments, previous?.Segments),
                snapshot.Flags,
                snapshot.StartedAtUtc,
                snapshot.LastUpdatedAtUtc);
        }

        public static TranscriptEntrySource MapEntrySource(TranscriptSegmentSourceKind source, bool isPlayer) => source switch
        {
            TranscriptSegmentSourceKind.PlayerTypedText => TranscriptEntrySource.TypedInput,
            TranscriptSegmentSourceKind.PlayerAsr => TranscriptEntrySource.Asr,
            TranscriptSegmentSourceKind.PlayerProcessedFinal => TranscriptEntrySource.ProcessedVoice,
            TranscriptSegmentSourceKind.BotOutput or TranscriptSegmentSourceKind.BotLlmPreview =>
                TranscriptEntrySource.CharacterText,
            _ => isPlayer ? TranscriptEntrySource.Asr : TranscriptEntrySource.CharacterText
        };

        // Aborted wins over interrupted. The SDK's own close of a reply the connection ended is Incomplete. A player
        // entry is aborted only when its typed submission failed to send.
        private static TranscriptOutcome MapOutcome(TranscriptTurnSnapshot snapshot, bool isFinal, bool isPlayer)
        {
            if (!isFinal) return TranscriptOutcome.Open;
            if (snapshot.IsIncomplete) return TranscriptOutcome.Incomplete;
            if (snapshot.WasAborted)
                return snapshot.IsSynthesized && string.Equals(snapshot.AbortReason,
                    CharacterTurnCompleted.DisconnectedAbortReason, StringComparison.Ordinal)
                    ? TranscriptOutcome.Incomplete
                    : TranscriptOutcome.Aborted;
            return snapshot.State == TranscriptTurnState.Interrupted
                ? TranscriptOutcome.Interrupted
                : TranscriptOutcome.Completed;
        }

        private static TranscriptCompletion MapCompletion(
            bool isFinal,
            bool isPlayer,
            TranscriptEntrySource source,
            bool isSynthesized)
        {
            if (!isFinal) return TranscriptCompletion.None;
            if (isSynthesized) return TranscriptCompletion.LocalRecovery;
            if (!isPlayer) return TranscriptCompletion.ResponseTerminal;
            return source is TranscriptEntrySource.TypedInput or TranscriptEntrySource.ProcessedVoice
                ? TranscriptCompletion.SourceFinal
                : TranscriptCompletion.InputBoundary;
        }

        // A line id alone was matched by speaker and order, not by an id, so it keeps the inferred quality.
        private static TranscriptCorrelation MapCorrelation(
            string responseId,
            string submissionId,
            TranscriptCorrelationQuality quality,
            string conversationLineId = null)
        {
            if (string.IsNullOrEmpty(responseId)) responseId = null;
            if (string.IsNullOrEmpty(submissionId)) submissionId = null;
            if (string.IsNullOrEmpty(conversationLineId)) conversationLineId = null;
            if (responseId == null && submissionId == null)
                return conversationLineId == null
                    ? TranscriptCorrelation.Empty
                    : new TranscriptCorrelation(null, null, null, TranscriptCorrelationQuality.Inferred,
                        conversationLineId);
            return new TranscriptCorrelation(null, responseId, submissionId, quality, conversationLineId);
        }

        private static IReadOnlyList<TranscriptEntrySegment> MapSegments(
            IReadOnlyList<TranscriptSegmentSnapshot> segments,
            IReadOnlyList<TranscriptEntrySegment> previous)
        {
            if (segments.Count == 0) return Array.Empty<TranscriptEntrySegment>();

            int previousCount = previous?.Count ?? 0;
            TranscriptEntrySegment[] mapped = null;
            for (int i = 0; i < segments.Count; i++)
            {
                string text = segments[i].DisplayText;
                bool isFinal = segments[i].Lifecycle != TranscriptLifecycle.Streaming;
                TranscriptEntrySegment reused = i < previousCount && previous[i].IsFinal == isFinal &&
                                                string.Equals(previous[i].Text, text, StringComparison.Ordinal)
                    ? previous[i]
                    : null;
                if (reused != null && mapped == null) continue;

                mapped ??= CopyPrefix(previous, segments.Count, i);
                mapped[i] = reused ?? new TranscriptEntrySegment(null, null, text, isFinal);
            }

            if (mapped != null) return mapped;
            return previousCount == segments.Count ? previous : CopyPrefix(previous, segments.Count, segments.Count);
        }

        private static TranscriptEntrySegment[] CopyPrefix(
            IReadOnlyList<TranscriptEntrySegment> previous,
            int length,
            int prefix)
        {
            var copy = new TranscriptEntrySegment[length];
            for (int i = 0; i < prefix; i++) copy[i] = previous[i];
            return copy;
        }

        private static TranscriptSegmentSourceKind ResolveTextSource(TranscriptTurnSnapshot snapshot)
        {
            if (snapshot.PrimaryTextSource != TranscriptSegmentSourceKind.Unknown) return snapshot.PrimaryTextSource;

            for (int i = snapshot.Segments.Count - 1; i >= 0; i--)
            {
                TranscriptSegmentSnapshot segment = snapshot.Segments[i];
                if (!string.IsNullOrWhiteSpace(segment.DisplayText)) return segment.SourceKind;
            }

            return TranscriptSegmentSourceKind.Unknown;
        }

        public static TranscriptTurnState MapState(TranscriptLifecycle lifecycle, bool wasInterrupted)
        {
            if (wasInterrupted) return TranscriptTurnState.Interrupted;
            return lifecycle switch
            {
                TranscriptLifecycle.Completed => TranscriptTurnState.Committed,
                TranscriptLifecycle.Stable => TranscriptTurnState.Stable,
                TranscriptLifecycle.Streaming => TranscriptTurnState.Streaming,
                _ => TranscriptTurnState.Streaming
            };
        }
    }
}
