using System;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Domain event raised when a character's reply ends.
    /// </summary>
    /// <remarks>
    ///     Surfaces the backend's <c>bot-turn-completed</c> signal, and replies the SDK closes itself before any
    ///     backend completion for them arrived (see <see cref="IsSynthesized" />). A reply that calls tools is one
    ///     reply across the model's rounds and completes once, after its last round. This is logical response
    ///     completion; buffered audio may still be playing. It is more reliable than speech-stop events, which
    ///     fire at pauses between sentences.
    /// </remarks>
    public readonly struct CharacterTurnCompleted
    {
        /// <summary>The <see cref="AbortReason" /> of the SDK's synthesized completion for a reply the connection ended.</summary>
        internal const string DisconnectedAbortReason = "disconnected";

        /// <summary>
        ///     The Convai character ID whose turn completed.
        /// </summary>
        public string CharacterId { get; }

        /// <summary>
        ///     The transport-layer participant ID for the character.
        /// </summary>
        public string ParticipantId { get; }

        /// <summary>
        ///     Whether the turn ended because the user interrupted the bot.
        /// </summary>
        public bool WasInterrupted { get; }

        /// <summary>
        ///     Whether the turn ended because the server could not deliver the reply's audio, or because the
        ///     connection ended while the reply was still open (see <see cref="IsSynthesized" />).
        /// </summary>
        public bool WasAborted { get; }

        /// <summary>
        ///     The reason for an aborted turn: the server's, such as <c>audio_delivery_failed</c>, or the SDK's own
        ///     <c>disconnected</c> on its synthesized completion for a reply the connection ended; empty otherwise.
        /// </summary>
        public string AbortReason { get; }

        /// <summary>Whether the player may not have heard the whole reply: it was interrupted or aborted.</summary>
        public bool WasCutShort => WasInterrupted || WasAborted;

        /// <summary>The reply's latest server response id, or <see cref="TurnId" /> when the server sent none.</summary>
        public string ResponseId { get; }

        /// <summary>
        ///     The SDK's id for the reply. The reply's <see cref="CharacterSpeechStateChanged" /> events carry the
        ///     same id, and so do its <c>CharacterTranscriptReceived</c> events when the SDK saw the reply's text and the
        ///     text carried no explicit turn id.
        ///     It never repeats within the app, across reconnects included.
        /// </summary>
        public string TurnId { get; }

        /// <summary>
        ///     Whether the SDK ended the reply itself: before any server completion for it arrived, or a reply
        ///     held for its next tool-call round.
        /// </summary>
        public bool IsSynthesized { get; }

        /// <summary>
        ///     When the turn completed signal was received (UTC).
        /// </summary>
        public DateTime Timestamp { get; }

        /// <summary>
        ///     Creates a new <see cref="CharacterTurnCompleted" /> event.
        /// </summary>
        public CharacterTurnCompleted(string characterId, string participantId, bool wasInterrupted, DateTime timestamp,
            string responseId = null, bool wasAborted = false, string abortReason = null, string turnId = null,
            bool isSynthesized = false)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            WasInterrupted = wasInterrupted;
            Timestamp = timestamp;
            ResponseId = responseId ?? string.Empty;
            WasAborted = wasAborted;
            AbortReason = abortReason ?? string.Empty;
            TurnId = turnId ?? string.Empty;
            IsSynthesized = isSynthesized;
        }

        /// <summary>
        ///     Creates a new event with the current UTC timestamp.
        /// </summary>
        public static CharacterTurnCompleted Create(string characterId, string participantId, bool wasInterrupted,
            string responseId = null, bool wasAborted = false, string abortReason = null, string turnId = null,
            bool isSynthesized = false) =>
            new(characterId, participantId, wasInterrupted, DateTime.UtcNow, responseId, wasAborted, abortReason,
                turnId, isSynthesized);
    }
}
