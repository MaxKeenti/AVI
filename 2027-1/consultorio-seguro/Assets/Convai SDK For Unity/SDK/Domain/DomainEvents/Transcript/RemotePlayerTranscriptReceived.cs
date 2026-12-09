using System;
using Convai.Domain.Models;

namespace Convai.Domain.DomainEvents.Transcript
{
    /// <summary>
    ///     Speech of another player in the same room. The server sends every player's transcripts to every client; the
    ///     local player's own speech reaches <c>ConvaiManager.Transcripts</c> instead.
    /// </summary>
    /// <remarks>
    ///     <see cref="ParticipantId" /> is the other player's transport participant id. <see cref="SpeakerId" /> and
    ///     <see cref="SpeakerName" /> come from the server's speaker directory and arrive with the processed final
    ///     only. <see cref="Text" /> is what the player said; do not log it.
    ///     An SDK-internal ingress signal, published on the event hub (<c>ConvaiManager.Events.Raw</c>) for the
    ///     transcript engine. Games should use <c>ConvaiManager.Transcripts</c> for the conversation's history and
    ///     <c>ConvaiCharacter.OnSpokenLine</c> for what a character speaks.
    /// </remarks>
    public readonly struct RemotePlayerTranscriptReceived
    {
        /// <summary>
        ///     Creates another player's transcript. Null ids, name and text become empty strings.
        ///     <paramref name="text" /> is what the player said; do not log it.
        /// </summary>
        public RemotePlayerTranscriptReceived(
            string participantId,
            string speakerId,
            string speakerName,
            string text,
            TranscriptionPhase phase,
            DateTime timestamp)
        {
            ParticipantId = participantId ?? string.Empty;
            SpeakerId = speakerId ?? string.Empty;
            SpeakerName = speakerName ?? string.Empty;
            Text = text ?? string.Empty;
            Phase = phase;
            Timestamp = timestamp;
        }

        /// <summary>The other player's transport participant id.</summary>
        public string ParticipantId { get; }

        /// <summary>The server's speaker-directory id for the player; empty until the processed final.</summary>
        public string SpeakerId { get; }

        /// <summary>The server's display name for the player; empty until the processed final.</summary>
        public string SpeakerName { get; }

        /// <summary>What the player said.</summary>
        public string Text { get; }

        /// <summary>
        ///     <see cref="TranscriptionPhase.Interim" />, <see cref="TranscriptionPhase.AsrFinal" /> (the recogniser's
        ///     final) or <see cref="TranscriptionPhase.ProcessedFinal" /> (the server's final, with the speaker).
        /// </summary>
        public TranscriptionPhase Phase { get; }

        /// <summary>When the transcript was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a transcript with the current UTC timestamp.</summary>
        public static RemotePlayerTranscriptReceived Create(
            string participantId,
            string speakerId,
            string speakerName,
            string text,
            TranscriptionPhase phase) =>
            new(participantId, speakerId, speakerName, text, phase, DateTime.UtcNow);
    }
}
