namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Published on the event hub each time <see cref="AwaitingReplyTracker.IsAwaiting" /> changes. The one
    ///     change notification of the wait: <c>ConvaiManager.Events.OnAwaitingReplyChanged</c> forwards it.
    /// </summary>
    internal readonly struct AwaitingReplyChanged
    {
        internal AwaitingReplyChanged(string characterId, bool isAwaiting)
        {
            CharacterId = characterId;
            IsAwaiting = isAwaiting;
        }

        /// <summary>
        ///     The character that owes the reply, or null when any character may answer: in a group
        ///     conversation, or while the room has settled on no target.
        /// </summary>
        internal string CharacterId { get; }

        internal bool IsAwaiting { get; }
    }
}
