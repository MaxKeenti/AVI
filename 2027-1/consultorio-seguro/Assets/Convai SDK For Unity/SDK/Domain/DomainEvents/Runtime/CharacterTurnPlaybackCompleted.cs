using System;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Domain event raised when a character's reply is complete and its audio is no longer playing: the
    ///     player has heard all of the reply that was going to play.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Raised once for each reply that played audio, after both its <see cref="CharacterTurnCompleted" />
    ///         and the end of its audio, whichever comes last. A reply that pauses and resumes, between sentences
    ///         or around a tool call, raises it once, at its real end. A reply cut short by an interruption
    ///         raises it when its remaining audio has stopped.
    ///     </para>
    ///     <para>
    ///         Not raised for a reply without audio, and not raised on WebGL, where the browser plays the audio
    ///         and the SDK cannot tell one reply's audio from the next. There, use
    ///         <see cref="CharacterTurnCompleted" />.
    ///     </para>
    /// </remarks>
    public readonly struct CharacterTurnPlaybackCompleted
    {
        /// <summary>The character's unique identifier.</summary>
        public string CharacterId { get; }

        /// <summary>The reply whose playback is over, as <see cref="CharacterTurnCompleted.TurnId" /> names it.</summary>
        public string TurnId { get; }

        /// <summary>When the reply's playback was found to be over (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates the event.</summary>
        public CharacterTurnPlaybackCompleted(string characterId, string turnId, DateTime timestamp)
        {
            CharacterId = characterId;
            TurnId = turnId ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>Creates the event with the current UTC timestamp.</summary>
        public static CharacterTurnPlaybackCompleted Create(string characterId, string turnId) =>
            new(characterId, turnId, DateTime.UtcNow);
    }
}
