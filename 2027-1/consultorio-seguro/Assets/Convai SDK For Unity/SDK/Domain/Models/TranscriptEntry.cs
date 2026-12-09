using System;
using System.Collections.Generic;

namespace Convai.Domain.Models
{
    /// <summary>Where an entry's text came from.</summary>
    public enum TranscriptEntrySource
    {
        /// <summary>Text the player typed and sent.</summary>
        TypedInput = 0,

        /// <summary>The player's speech as recognised by speech-to-text.</summary>
        Asr = 1,

        /// <summary>The player's speech after the server's processing pass.</summary>
        ProcessedVoice = 2,

        /// <summary>A character's reply text.</summary>
        CharacterText = 3,

        /// <summary>A character's reply from structured model output.</summary>
        ModelOutput = 4
    }

    /// <summary>How an entry ended. <see cref="Open" /> until the entry is final.</summary>
    public enum TranscriptOutcome
    {
        /// <summary>Still being assembled.</summary>
        Open = 0,

        /// <summary>Closed normally.</summary>
        Completed = 1,

        /// <summary>Cut short, for example by the player speaking over a reply.</summary>
        Interrupted = 2,

        /// <summary>Ended by a server-side failure; see <see cref="TranscriptEntry.AbortReason" />.</summary>
        Aborted = 3,

        /// <summary>Closed without its normal end, for example when the connection ended.</summary>
        Incomplete = 4
    }

    /// <summary>What closed an entry. <see cref="None" /> while it is open.</summary>
    public enum TranscriptCompletion
    {
        /// <summary>Not closed yet.</summary>
        None = 0,

        /// <summary>The source delivered its final text, such as a typed submission or a processed voice final.</summary>
        SourceFinal = 1,

        /// <summary>The player's input ended at a turn boundary.</summary>
        InputBoundary = 2,

        /// <summary>The character's response reported its end.</summary>
        ResponseTerminal = 3,

        /// <summary>The SDK closed the entry itself because no terminal signal arrived.</summary>
        LocalRecovery = 4
    }

    /// <summary>How the entry was tied to its turn, response or submission.</summary>
    public enum TranscriptCorrelationQuality
    {
        /// <summary>Matched by an id the server or the SDK assigned.</summary>
        Explicit = 0,

        /// <summary>Matched by timing, speaker or text rather than an id.</summary>
        Inferred = 1,

        /// <summary>No match was found.</summary>
        Unresolved = 2
    }

    /// <summary>Conditions that qualify an entry's content.</summary>
    [Flags]
    public enum TranscriptEntryFlags
    {
        None = 0,

        /// <summary>The text was shortened to fit the per-entry limit.</summary>
        Truncated = 1,

        /// <summary>The SDK could not confirm the server received a typed submission.</summary>
        DeliveryUnknown = 2,

        /// <summary>Part of the entry's input was not captured.</summary>
        CaptureIncomplete = 4
    }

    /// <summary>
    ///     The ids that tie an entry to the server's logical turn, response, typed submission and group conversation
    ///     line. Immutable; absent ids are <c>null</c>.
    /// </summary>
    public sealed class TranscriptCorrelation
    {
        internal TranscriptCorrelation(
            string logicalTurnId,
            string responseId,
            string submissionId,
            TranscriptCorrelationQuality quality,
            string conversationLineId = null)
        {
            LogicalTurnId = logicalTurnId;
            ResponseId = responseId;
            SubmissionId = submissionId;
            Quality = quality;
            ConversationLineId = conversationLineId;
        }

        /// <summary>No ids known; the entry was attributed by inference.</summary>
        public static TranscriptCorrelation Empty { get; } =
            new(null, null, null, TranscriptCorrelationQuality.Inferred);

        /// <summary>The server's logical turn id, when it sent one.</summary>
        public string LogicalTurnId { get; }

        /// <summary>The character response this entry belongs to.</summary>
        public string ResponseId { get; }

        /// <summary>The id of the typed submission this entry records.</summary>
        public string SubmissionId { get; }

        /// <summary>
        ///     How <see cref="ResponseId" /> and <see cref="SubmissionId" /> were matched; inferred when the entry has
        ///     neither. It does not describe <see cref="ConversationLineId" />, which is always matched by speaker
        ///     and order.
        /// </summary>
        public TranscriptCorrelationQuality Quality { get; }

        /// <summary>
        ///     The group conversation line this character reply speaks: the <c>line_id</c> of the
        ///     <c>conversation-line-started</c> that gave the character the floor, set on the first reply the character
        ///     starts after it. <c>null</c> outside a group conversation and on player entries.
        /// </summary>
        public string ConversationLineId { get; }
    }

    /// <summary>One part of an entry's text, such as one recognised phrase or one output of a reply. Immutable.</summary>
    public sealed class TranscriptEntrySegment
    {
        internal TranscriptEntrySegment(string outputId, string channel, string text, bool isFinal)
        {
            OutputId = outputId;
            Channel = channel;
            Text = text ?? string.Empty;
            IsFinal = isFinal;
        }

        /// <summary>The server's output id for this part, when it sent one.</summary>
        public string OutputId { get; }

        /// <summary>The output channel this part came from, when known.</summary>
        public string Channel { get; }

        /// <summary>The complete current text of this part.</summary>
        public string Text { get; }

        /// <summary>Whether this part stopped changing.</summary>
        public bool IsFinal { get; }
    }

    /// <summary>
    ///     One line of room transcript history: a typed submission, one voice contribution, or one character
    ///     response. Immutable; a change publishes a new instance with the same <see cref="Id" />.
    /// </summary>
    public sealed class TranscriptEntry
    {
        internal TranscriptEntry(
            string id,
            int revision,
            long order,
            TranscriptSpeaker speaker,
            TranscriptEntrySource source,
            string text,
            bool isFinal,
            TranscriptOutcome outcome,
            string abortReason,
            TranscriptCompletion completion,
            string spokenText,
            TranscriptSpokenExtent spokenExtent,
            TranscriptCorrelation correlation,
            IReadOnlyList<TranscriptEntrySegment> segments,
            TranscriptEntryFlags flags,
            DateTime createdAtUtc,
            DateTime updatedAtUtc)
        {
            Id = id ?? string.Empty;
            Revision = revision;
            Order = order;
            Speaker = speaker;
            Source = source;
            Text = text ?? string.Empty;
            IsFinal = isFinal;
            Outcome = outcome;
            AbortReason = abortReason;
            Completion = completion;
            SpokenText = spokenText ?? string.Empty;
            SpokenExtent = spokenExtent;
            Correlation = correlation ?? TranscriptCorrelation.Empty;
            Segments = segments ?? Array.Empty<TranscriptEntrySegment>();
            Flags = flags;
            CreatedAtUtc = createdAtUtc;
            UpdatedAtUtc = updatedAtUtc;
        }

        /// <summary>Opaque, stable id. Use it as the key for a rendered row.</summary>
        public string Id { get; }

        /// <summary>Increases with every published change to this entry.</summary>
        public int Revision { get; }

        /// <summary>
        ///     Room-wide position, assigned when the entry is first observed. Stable, monotonic and never reset, so
        ///     it sorts history and pages queries.
        /// </summary>
        public long Order { get; }

        /// <summary>Who said or typed this entry.</summary>
        public TranscriptSpeaker Speaker { get; }

        /// <summary>Where the text came from.</summary>
        public TranscriptEntrySource Source { get; }

        /// <summary>
        ///     The complete current text. Assign it to your label on every change; it is never a delta to append.
        /// </summary>
        public string Text { get; }

        /// <summary>
        ///     Whether normal assembly of this entry has closed. It does not mean the audio finished or the logical
        ///     turn ended, and a final entry can still be corrected.
        /// </summary>
        public bool IsFinal { get; }

        /// <summary>How the entry ended; <see cref="TranscriptOutcome.Open" /> while it is not final.</summary>
        public TranscriptOutcome Outcome { get; }

        /// <summary>The server's reason when <see cref="Outcome" /> is <see cref="TranscriptOutcome.Aborted" />.</summary>
        public string AbortReason { get; }

        /// <summary>What closed the entry; <see cref="TranscriptCompletion.None" /> while it is open.</summary>
        public TranscriptCompletion Completion { get; }

        /// <summary>
        ///     What the character's voice spoke of the reply; see <see cref="SpokenExtent" />. Empty while the
        ///     entry is open and for player entries.
        /// </summary>
        public string SpokenText { get; }

        /// <summary>How much of a character's reply the player heard; final once the entry is final.</summary>
        public TranscriptSpokenExtent SpokenExtent { get; }

        /// <summary>The ids that tie this entry to the server's turn, response and submission.</summary>
        public TranscriptCorrelation Correlation { get; }

        /// <summary>The parts the text was assembled from, in order. Reused while unchanged.</summary>
        public IReadOnlyList<TranscriptEntrySegment> Segments { get; }

        /// <summary>Conditions that qualify the content.</summary>
        public TranscriptEntryFlags Flags { get; }

        /// <summary>When the entry was first observed.</summary>
        public DateTime CreatedAtUtc { get; }

        /// <summary>When the entry last changed.</summary>
        public DateTime UpdatedAtUtc { get; }
    }
}
