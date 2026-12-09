using System;
using Convai.Domain.Models;

namespace Convai.Domain.DomainEvents.Transcript
{
    /// <summary>
    ///     Raised when a processed final user transcription arrives from the backend.
    /// </summary>
    /// <remarks>
    ///     An SDK-internal ingress signal for the transcript engine. Games should use <c>ConvaiManager.Transcripts</c>
    ///     for the conversation's history and <c>ConvaiCharacter.OnSpokenLine</c> for what a character speaks.
    /// </remarks>
    internal readonly struct FinalUserTranscriptionReceived
    {
        public FinalUserTranscriptionReceived(
            string text,
            SpeakerInfo speakerInfo,
            string messageId,
            DateTime timestamp,
            TranscriptCorrelationQuality messageIdQuality = TranscriptCorrelationQuality.Explicit)
        {
            Text = text ?? string.Empty;
            SpeakerInfo = speakerInfo.IsValid ? speakerInfo : SpeakerInfo.Empty;
            MessageId = messageId ?? string.Empty;
            Timestamp = timestamp;
            MessageIdQuality = MessageId.Length == 0 ? TranscriptCorrelationQuality.Unresolved : messageIdQuality;
        }

        public string Text { get; }
        public SpeakerInfo SpeakerInfo { get; }

        /// <summary>The typed submission this transcription echoes; empty for speech.</summary>
        public string MessageId { get; }

        /// <summary>
        ///     How <see cref="MessageId" /> was found: <see cref="TranscriptCorrelationQuality.Explicit" /> when the
        ///     server echoed it, <see cref="TranscriptCorrelationQuality.Inferred" /> when the SDK matched the text to a
        ///     pending typed submission, and <see cref="TranscriptCorrelationQuality.Unresolved" /> without one.
        /// </summary>
        public TranscriptCorrelationQuality MessageIdQuality { get; }

        public DateTime Timestamp { get; }
        public string SpeakerId => SpeakerInfo.SpeakerId;
        public string SpeakerName => SpeakerInfo.SpeakerName;
        public string ParticipantId => SpeakerInfo.ParticipantId;

        public static FinalUserTranscriptionReceived Create(
            string text,
            SpeakerInfo speakerInfo,
            string messageId = null,
            TranscriptCorrelationQuality messageIdQuality = TranscriptCorrelationQuality.Explicit) =>
            new(text, speakerInfo, messageId, DateTime.UtcNow, messageIdQuality);
    }
}
