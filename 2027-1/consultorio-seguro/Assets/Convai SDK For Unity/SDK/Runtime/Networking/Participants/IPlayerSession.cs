namespace Convai.Runtime.Networking.Participants
{
    /// <summary>
    ///     Represents the local player's identity for a room connection.
    /// </summary>
    public interface IPlayerSession
    {
        /// <summary>Gets the unique identifier for the local player.</summary>
        public string PlayerId { get; }

        /// <summary>Gets the display name for the local player.</summary>
        public string PlayerName { get; }
    }
}
