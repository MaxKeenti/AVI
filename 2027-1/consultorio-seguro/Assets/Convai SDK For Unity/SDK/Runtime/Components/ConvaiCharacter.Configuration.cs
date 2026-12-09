using System;
using Convai.Domain.DomainEvents.Session;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        /// <summary>
        ///     Programmatically configures the character ID and name.
        /// </summary>
        /// <param name="characterId">The character ID from the Convai dashboard.</param>
        /// <param name="characterName">Optional display name (defaults to characterId).</param>
        /// <remarks>
        ///     Only allowed while the session is <see cref="SessionState.Disconnected" />.
        ///     A room that is still connecting, reconnecting, closing or failed can deliver its messages after
        ///     the change, and they would be credited to the new character.
        /// </remarks>
        /// <exception cref="InvalidOperationException">Thrown unless the session is disconnected.</exception>
        public void Configure(string characterId, string characterName = null)
        {
            SessionState state = SessionState;
            if (state != SessionState.Disconnected)
            {
                throw new InvalidOperationException(
                    $"Cannot configure character while the session is {state}. Disconnect the room " +
                    "(ConvaiManager.DisconnectAsync) and wait for it to finish first.");
            }

            _characterId = characterId;
            _characterName = characterName ?? characterId;
        }
    }
}
