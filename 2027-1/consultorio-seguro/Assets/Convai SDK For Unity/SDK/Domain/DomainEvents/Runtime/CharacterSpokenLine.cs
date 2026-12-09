using System;
using Convai.Domain.Models;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Domain event raised for each line of a character's reply as the character speaks it.
    /// </summary>
    /// <remarks>
    ///     The SDK publishes one per sentence. Once a voice has reported word timings — from the character's
    ///     second reply on a connection, since the mode is fixed for a reply when it starts speaking — a
    ///     sentence is published when the voice reaches its first word (<see cref="TranscriptCaptionTiming.ServerProgress" />).
    ///     Otherwise, and for every voice's first reply, the reply's sentences are published when the character
    ///     starts speaking, then each later sentence once the server has generated it, and the text after the
    ///     last sentence end when the reply completes (<see cref="TranscriptCaptionTiming.SpeechActivity" />).
    ///     An interrupted reply publishes no line after the interruption; for voices without word timings, a
    ///     line already published may not have been spoken, because publishing runs ahead of the audio. Text
    ///     the character never speaks publishes none. Room captions
    ///     (<c>ConvaiManager.Transcripts.SubscribeCaptions</c>) and <c>ConvaiCharacter.OnSpokenLine</c> are
    ///     built from these events.
    ///     Typically use EventDeliveryPolicy.MainThread for UI updates and
    ///     EventDeliveryPolicy.Immediate for lightweight logging or analytics.
    /// </remarks>
    public readonly struct CharacterSpokenLine
    {
        /// <summary>
        ///     The participant ID of the speaking character.
        /// </summary>
        public string ParticipantId { get; }

        /// <summary>
        ///     The Convai character ID, or the participant ID when the character could not be resolved.
        /// </summary>
        public string CharacterId { get; }

        /// <summary>
        ///     The line's text.
        /// </summary>
        public string Text { get; }

        /// <summary>
        ///     When the line was published (UTC).
        /// </summary>
        public DateTime Timestamp { get; }

        /// <summary>
        ///     The line's position in its reply, from 0, when known.
        /// </summary>
        public int? LineIndex { get; }

        /// <summary>
        ///     The reply the line belongs to: the same id as the reply's <c>CharacterTurnCompleted.TurnId</c> and
        ///     <c>CharacterSpeechStateChanged.TurnId</c>, empty when not known.
        /// </summary>
        public string TurnId { get; }

        /// <summary>
        ///     What the line's publication follows: the voice's word progress, or the start of speech.
        /// </summary>
        public TranscriptCaptionTiming Timing { get; }

        /// <summary>
        ///     Creates a new CharacterSpokenLine event.
        /// </summary>
        public CharacterSpokenLine(
            string participantId,
            string text,
            DateTime timestamp,
            int? lineIndex = null,
            string characterId = null,
            string turnId = null,
            TranscriptCaptionTiming timing = TranscriptCaptionTiming.SpeechActivity)
        {
            ParticipantId = participantId ?? throw new ArgumentNullException(nameof(participantId));
            Text = text ?? string.Empty;
            Timestamp = timestamp;
            LineIndex = lineIndex;
            CharacterId = characterId ?? string.Empty;
            TurnId = turnId ?? string.Empty;
            Timing = timing;
        }

        /// <summary>
        ///     Creates a CharacterSpokenLine event with the current UTC timestamp.
        /// </summary>
        /// <param name="participantId">The participant ID of the character</param>
        /// <param name="text">The line's text</param>
        /// <param name="lineIndex">The line's position in its reply, when known</param>
        /// <param name="characterId">The Convai character ID, when resolved</param>
        /// <param name="turnId">The reply the line belongs to, when known</param>
        /// <param name="timing">What the line's publication follows</param>
        /// <returns>A new CharacterSpokenLine event</returns>
        public static CharacterSpokenLine Create(
            string participantId,
            string text,
            int? lineIndex = null,
            string characterId = null,
            string turnId = null,
            TranscriptCaptionTiming timing = TranscriptCaptionTiming.SpeechActivity) =>
            new(participantId, text, DateTime.UtcNow, lineIndex, characterId, turnId, timing);

        /// <summary>
        ///     Checks if the text is empty.
        /// </summary>
        public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
    }
}
