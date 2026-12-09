namespace Convai.Domain.DomainEvents.GroupConversation
{
    /// <summary>
    ///     A local group press began, published before its speech can open a transcript turn: only a turn opened after
    ///     it can take the press's <c>player-utterance</c>.
    /// </summary>
    internal readonly struct GroupConversationPressStarted
    {
    }
}
