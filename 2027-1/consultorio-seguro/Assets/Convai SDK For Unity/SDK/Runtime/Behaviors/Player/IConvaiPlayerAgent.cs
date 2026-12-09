using UnityEngine;

namespace Convai.Runtime.Behaviors
{
    /// <summary>
    ///     Unity-facing abstraction of the local player: identity and name tag color. Typed text goes
    ///     through <c>ConvaiPlayer.TrySendTextMessage</c>.
    /// </summary>
    public interface IConvaiPlayerAgent
    {
        /// <summary>
        ///     The configured player name.
        /// </summary>
        public string PlayerName { get; }

        /// <summary>
        ///     Local player identifier associated with the player.
        /// </summary>
        public string PlayerId { get; }

        /// <summary>
        ///     Gets the name tag color for transcript display.
        /// </summary>
        public Color NameTagColor { get; }
    }
}
