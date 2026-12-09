namespace Convai.Domain.Types
{
    /// <summary>
    ///     Whether long-term memory runs for the current connection, as the service reported it on connect.
    /// </summary>
    public enum LongTermMemoryStatus
    {
        /// <summary>
        ///     The service didn't report a status: the character has memory off, the room is not connected, or it is
        ///     a multi-character or group room, which doesn't report one (memory still runs per character there).
        /// </summary>
        NotReported = 0,

        /// <summary>
        ///     The character has memory on and the connection has an end user, so this conversation is remembered.
        ///     The service doesn't check here whether the plan includes memory.
        /// </summary>
        Active = 1,

        /// <summary>
        ///     The character has memory on, but the connection sent no end-user ID, so nothing is remembered. This
        ///     happens only when the character's End-user ID setting is Optional.
        /// </summary>
        SkippedNoEndUser = 2
    }
}
