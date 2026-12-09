namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     The press and mute state the RTVI handler reads while a group conversation runs. The handler holds none
    ///     outside a group conversation.
    /// </summary>
    internal interface IGroupConversationGate
    {
        /// <summary>
        ///     Whether a press muted this character, by character id, until a line of a newer generation. Its
        ///     emotions, spoken lines and action batches are leftovers of the line the press cut off.
        /// </summary>
        bool IsSuppressed(string characterId);

        /// <summary>
        ///     Whether a press can still bring the player's own <c>user-started-speaking</c> and
        ///     <c>user-stopped-speaking</c>. The server also sends that pair for every line it invites, from the
        ///     invited member, while the microphone is muted.
        /// </summary>
        bool IsPressWindowOpen();

        /// <summary>Whether a room event or commit answers the newest local press.</summary>
        bool IsNewestPress(string pressId);

        /// <summary>Closes the press's speech window once the server committed the press.</summary>
        void CloseSpeechWindow(string pressId);
    }
}
