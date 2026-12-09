using System;

namespace Convai.Domain.DomainEvents.LipSync
{
    /// <summary>
    ///     Asks one character's lip sync to stop now and drop what it has buffered, whichever response that is.
    /// </summary>
    /// <remarks>
    ///     Raised locally when the SDK silences a character, for example when a group conversation press cuts a
    ///     line off. It names no response, because the client does not know which one is on stage; the
    ///     server's own cancel for that response may follow and finds nothing left to stop.
    /// </remarks>
    public readonly struct CharacterLipSyncStopRequested
    {
        public CharacterLipSyncStopRequested(string characterId, DateTime timestamp)
        {
            CharacterId = characterId ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>The Convai character id whose lip sync stops.</summary>
        public string CharacterId { get; }

        /// <summary>When the stop was requested (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a stop request with the current UTC timestamp.</summary>
        public static CharacterLipSyncStopRequested Create(string characterId) => new(characterId, DateTime.UtcNow);
    }
}
