using System;
using Convai.Domain.Models;

namespace Convai.Domain.DomainEvents.Transcript
{
    /// <summary>
    ///     Domain event raised when a character transcript is received.
    /// </summary>
    /// <remarks>
    ///     An SDK-internal ingress signal, published on the event hub (<c>ConvaiManager.Events.Raw</c>) for the
    ///     transcript engine. Games should use <c>ConvaiManager.Transcripts</c> for the conversation's history and
    ///     <c>ConvaiCharacter.OnSpokenLine</c> for what a character speaks.
    /// </remarks>
    public readonly struct CharacterTranscriptReceived
    {
        /// <summary>
        ///     The character's unique identifier.
        /// </summary>
        public string CharacterId { get; }

        /// <summary>
        ///     The character's display name.
        /// </summary>
        public string CharacterName { get; }

        /// <summary>
        ///     The transcript text.
        /// </summary>
        public string Text { get; }

        /// <summary>
        ///     When the transcript was received (UTC).
        /// </summary>
        public DateTime Timestamp { get; }

        /// <summary>
        ///     The character's LiveKit participant ID (SID), if known.
        /// </summary>
        public string ParticipantId { get; }

        /// <summary>
        ///     The speaking turn/session identifier associated with this transcript update.
        /// </summary>
        public string TurnId { get; }

        /// <summary>
        ///     Unique identifier for the rendered transcript message.
        /// </summary>
        public string MessageId { get; }

        /// <summary>
        ///     Optional backend response identifier associated with this character text.
        /// </summary>
        public string ResponseId { get; }

        /// <summary>
        ///     Normalized source of the transcript event.
        /// </summary>
        public TranscriptSegmentSourceKind SourceKind { get; }

        /// <summary>
        ///     The lifecycle this event represents.
        /// </summary>
        public TranscriptLifecycle Lifecycle { get; }

        /// <summary>
        ///     Unique inbound update identifier used for idempotency.
        /// </summary>
        public string UpdateId { get; }

        /// <summary>
        ///     Whether this text reports what the voice spoke (<c>bot-output</c>). Reply text generated for the
        ///     character (<c>bot-llm-text</c>) is <c>false</c>: it runs ahead of the voice
        ///     and is not spoken past an interruption. The server's <c>spoken</c> field wins when it sends one.
        /// </summary>
        public bool IsSpoken { get; }

        /// <summary>
        ///     Backend aggregation mode, when supplied.
        /// </summary>
        public string AggregatedBy { get; }

        /// <summary>
        ///     Backend identifier of the output segment (see <see cref="AggregatedBy" />) this text belongs to,
        ///     when supplied. It is the same on every progress update of one segment, so a consumer can match
        ///     an update to text it has already rendered. It is not a transcript timeline segment identifier.
        /// </summary>
        public long? OutputSegmentId { get; }

        /// <summary>
        ///     Word-level speaking progress within the output segment, when the voice reports it; <c>null</c>
        ///     otherwise. Progress updates repeat the segment text and do not change <see cref="Lifecycle" />
        ///     or <see cref="IsFinal" />.
        /// </summary>
        public TranscriptSpokenProgress? SpokenProgress { get; }

        /// <summary>
        ///     Whether the voice will speak this output segment, from the server's <c>will_be_spoken</c>; <c>null</c>
        ///     when the server omits it. <c>false</c> marks text the character shows but does not say, which captions
        ///     that follow the voice can skip. It differs from <see cref="IsSpoken" />, which says whether this text
        ///     reports speech that has happened.
        /// </summary>
        public bool? WillBeSpoken { get; }

        /// <summary>
        ///     Which model round of the reply this text belongs to: 1 for the first, one more for each round the
        ///     model runs after a tool call; 0 when not known. A reply keeps one entry across its rounds, with one
        ///     segment per round.
        /// </summary>
        public int RoundNumber { get; }

        /// <summary>
        ///     Creates a new CharacterTranscriptReceived event.
        /// </summary>
        public CharacterTranscriptReceived(
            string characterId,
            string characterName,
            string text,
            TranscriptLifecycle lifecycle,
            string participantId = null,
            string turnId = null,
            string messageId = null,
            string responseId = null,
            TranscriptSegmentSourceKind sourceKind = TranscriptSegmentSourceKind.BotOutput,
            string updateId = null,
            bool isSpoken = true,
            string aggregatedBy = null,
            long? outputSegmentId = null,
            TranscriptSpokenProgress? spokenProgress = null,
            bool? willBeSpoken = null,
            int roundNumber = 0,
            DateTime? timestamp = null)
        {
            CharacterId = characterId ?? string.Empty;
            CharacterName = characterName ?? string.Empty;
            Text = text ?? string.Empty;
            Timestamp = timestamp ?? DateTime.UtcNow;
            ParticipantId = participantId ?? string.Empty;
            ResponseId = responseId ?? string.Empty;
            TurnId = string.IsNullOrWhiteSpace(turnId)
                ? ResolveFirstNonEmpty(messageId, ResponseId)
                : turnId;
            MessageId = string.IsNullOrWhiteSpace(messageId)
                ? ResolveFirstNonEmpty(TurnId, ResponseId)
                : messageId;
            SourceKind = sourceKind;
            Lifecycle = lifecycle;
            UpdateId = updateId ?? string.Empty;
            IsSpoken = isSpoken;
            AggregatedBy = aggregatedBy ?? string.Empty;
            OutputSegmentId = outputSegmentId;
            SpokenProgress = spokenProgress;
            WillBeSpoken = willBeSpoken;
            RoundNumber = roundNumber;
        }

        /// <summary>
        ///     Creates a CharacterTranscriptReceived event that carries a piece of the reply's generated text
        ///     (<c>bot-llm-text</c>), which the transcript appends to the reply.
        /// </summary>
        /// <param name="characterId">The character's unique identifier</param>
        /// <param name="displayName">The character's display name</param>
        /// <param name="text">The piece of reply text</param>
        /// <param name="isFinal">Whether this is a final transcript</param>
        /// <returns>A new CharacterTranscriptReceived event</returns>
        public static CharacterTranscriptReceived Create(
            string characterId,
            string displayName,
            string text,
            bool isFinal,
            string turnId = null,
            string messageId = null,
            string responseId = null)
        {
            return new CharacterTranscriptReceived(
                characterId,
                displayName,
                text,
                isFinal ? TranscriptLifecycle.Stable : TranscriptLifecycle.Streaming,
                turnId: turnId,
                messageId: messageId,
                responseId: responseId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);
        }

        /// <summary>
        ///     Checks if this is a final transcript.
        /// </summary>
        public bool IsFinal => Lifecycle != TranscriptLifecycle.Streaming;

        /// <summary>
        ///     Checks if this is an interim transcript.
        /// </summary>
        public bool IsInterim => Lifecycle == TranscriptLifecycle.Streaming;

        private static string ResolveFirstNonEmpty(params string[] values)
        {
            if (values == null) return string.Empty;

            foreach (string value in values)
                if (!string.IsNullOrWhiteSpace(value))
                    return value;

            return string.Empty;
        }
    }
}
