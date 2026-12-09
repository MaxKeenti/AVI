namespace Convai.Runtime.GroupConversation
{
    // The session's interpretation of room events, published on the event hub for the transcript. The session raises
    // them on the main thread in the order it ingests room events, after it has dropped duplicates, relays, other
    // rooms' events and lines that were already over.
    // These are not copies of the public line events: supersession ends transcript eligibility immediately,
    // and a late real end can repair text after the public LineEnded has already been raised once.

    /// <summary>A line now holds the floor and waits for its speaker's reply.</summary>
    internal readonly struct GroupLineStarted
    {
        public GroupLineStarted(string lineId, string speakerMembershipId)
        {
            LineId = lineId;
            SpeakerMembershipId = speakerMembershipId;
        }

        public string LineId { get; }
        public string SpeakerMembershipId { get; }
    }

    /// <summary>
    ///     A line is over: a newer line or state showed it, its line-ended arrived, or it was closed without one. A real
    ///     line-ended that arrives after the line was closed is published again. Status and text are those of its
    ///     line-ended; <see cref="ConversationLineStatus.Unknown" /> and null until one arrives.
    /// </summary>
    internal readonly struct GroupLineEnded
    {
        public GroupLineEnded(string lineId, ConversationLineStatus status, string text)
        {
            LineId = lineId;
            Status = status;
            Text = text;
        }

        public string LineId { get; }
        public ConversationLineStatus Status { get; }
        public string Text { get; }
    }

    /// <summary>The newest local press's <c>player-utterance</c>, published once per press.</summary>
    internal readonly struct GroupPressUtterance
    {
        public GroupPressUtterance(string transcript) => Transcript = transcript;

        public string Transcript { get; }
    }
}
