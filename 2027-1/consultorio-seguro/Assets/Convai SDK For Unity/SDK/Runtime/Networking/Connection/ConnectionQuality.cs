namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     How well the player's own connection to the room is carrying media, as the media server
    ///     judges it from packet loss, jitter and round-trip time.
    /// </summary>
    /// <remarks>
    ///     Ordered from worst to best after <see cref="Unknown" />, so <c>quality &lt;= Poor</c> reads
    ///     "struggling or gone" once a quality is known.
    /// </remarks>
    public enum ConnectionQuality
    {
        /// <summary>
        ///     Not connected, or connected and no judgement has arrived yet. The server reports quality
        ///     only after it has measured some traffic.
        /// </summary>
        Unknown = 0,

        /// <summary>The server has stopped hearing from this client. A reconnect usually follows.</summary>
        Lost = 1,

        /// <summary>Audio is likely breaking up or arriving late.</summary>
        Poor = 2,

        /// <summary>Usable, with some loss or delay.</summary>
        Good = 3,

        /// <summary>No noticeable loss or delay.</summary>
        Excellent = 4
    }
}
