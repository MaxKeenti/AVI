using System;
using Convai.Domain.Models;

namespace Convai.Domain.DomainEvents.Transcript
{
    /// <summary>
    ///     Domain event raised when a player transcript is received.
    /// </summary>
    /// <remarks>
    ///     An SDK-internal ingress signal for the transcript engine. Games should use <c>ConvaiManager.Transcripts</c>
    ///     for the conversation's history and <c>ConvaiCharacter.OnSpokenLine</c> for what a character speaks.
    /// </remarks>
    internal readonly struct PlayerTranscriptReceived
    {
        /// <summary>
        ///     The player's unique identifier.
        /// </summary>
        public string PlayerId { get; }

        /// <summary>
        ///     The player's display name.
        /// </summary>
        public string PlayerName { get; }

        /// <summary>
        ///     The transcript text.
        /// </summary>
        public string Text { get; }

        /// <summary>
        ///     When the transcript was received (UTC).
        /// </summary>
        public DateTime Timestamp { get; }

        /// <summary>
        ///     The LiveKit participant ID (SID) from the speaker attribution, if available.
        /// </summary>
        public string ParticipantId { get; }

        /// <summary>
        ///     The transcription phase this event represents.
        /// </summary>
        public TranscriptionPhase Phase { get; }

        /// <summary>
        ///     Speaker attribution data for multi-user scenarios.
        /// </summary>
        public SpeakerInfo SpeakerInfo { get; }

        /// <summary>
        ///     The speaking turn/session identifier associated with this transcript update.
        /// </summary>
        public string TurnId { get; }

        /// <summary>
        ///     Unique identifier for the rendered transcript message.
        /// </summary>
        public string MessageId { get; }

        /// <summary>
        ///     Normalized source of the transcript event.
        /// </summary>
        public TranscriptSegmentSourceKind SourceKind { get; }

        private PlayerTranscriptReceived(
            string playerId,
            string displayName,
            string text,
            TranscriptionPhase phase,
            SpeakerInfo speakerInfo,
            string turnId,
            string messageId,
            TranscriptSegmentSourceKind sourceKind,
            DateTime? timestamp)
        {
            PlayerId = playerId ?? string.Empty;
            PlayerName = displayName ?? string.Empty;
            Text = text ?? string.Empty;
            Timestamp = timestamp ?? DateTime.UtcNow;
            ParticipantId = speakerInfo.ParticipantId ?? string.Empty;
            Phase = phase;
            SpeakerInfo = speakerInfo.IsValid ? speakerInfo : SpeakerInfo.Empty;
            TurnId = string.IsNullOrWhiteSpace(turnId) ? PlayerId : turnId;
            MessageId = string.IsNullOrWhiteSpace(messageId) ? TurnId : messageId;
            SourceKind = sourceKind == TranscriptSegmentSourceKind.Unknown
                ? TranscriptSegmentSourceKind.PlayerAsr
                : sourceKind;
        }

        /// <summary>
        ///     Creates a PlayerTranscriptReceived event.
        /// </summary>
        /// <param name="playerId">The player's unique identifier</param>
        /// <param name="displayName">The player's display name</param>
        /// <param name="text">The transcript text</param>
        /// <param name="phase">The transcription phase</param>
        /// <param name="speakerInfo">Optional speaker attribution data</param>
        /// <param name="timestamp">When the transcript was received (UTC); now when omitted</param>
        /// <returns>A new PlayerTranscriptReceived event</returns>
        public static PlayerTranscriptReceived Create(
            string playerId,
            string displayName,
            string text,
            TranscriptionPhase phase = TranscriptionPhase.Interim,
            SpeakerInfo speakerInfo = default,
            string turnId = null,
            string messageId = null,
            TranscriptSegmentSourceKind sourceKind = TranscriptSegmentSourceKind.Unknown,
            DateTime? timestamp = null)
        {
            return new PlayerTranscriptReceived(playerId, displayName, text, phase, speakerInfo, turnId, messageId,
                sourceKind, timestamp);
        }

        /// <summary>
        ///     Creates a typed-text player transcript event keyed by a stable message ID.
        /// </summary>
        public static PlayerTranscriptReceived CreateTypedText(
            string playerId,
            string displayName,
            string text,
            string messageId,
            SpeakerInfo speakerInfo = default)
        {
            return Create(
                playerId,
                displayName,
                text,
                TranscriptionPhase.Completed,
                speakerInfo: speakerInfo,
                turnId: messageId,
                messageId: messageId,
                sourceKind: TranscriptSegmentSourceKind.PlayerTypedText);
        }

        /// <summary>
        ///     Checks if this is a final transcript.
        /// </summary>
        public bool IsFinal => Lifecycle != TranscriptLifecycle.Streaming;

        /// <summary>
        ///     Checks if this is an interim transcript.
        /// </summary>
        public bool IsInterim => Lifecycle == TranscriptLifecycle.Streaming;

        /// <summary>
        ///     Gets the lifecycle of this player transcript update.
        /// </summary>
        public TranscriptLifecycle Lifecycle => Phase switch
        {
            TranscriptionPhase.AsrFinal => TranscriptLifecycle.Stable,
            TranscriptionPhase.Completed => TranscriptLifecycle.Completed,
            _ => TranscriptLifecycle.Streaming
        };

        /// <summary>
        ///     Gets whether multi-user speaker attribution is available.
        /// </summary>
        public bool HasSpeakerInfo => SpeakerInfo.IsValid;
    }
}
