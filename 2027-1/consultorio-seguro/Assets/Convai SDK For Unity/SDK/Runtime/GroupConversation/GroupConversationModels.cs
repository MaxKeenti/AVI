using Convai.Runtime.Components;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>One character seated in the group conversation.</summary>
    internal readonly struct GroupMember
    {
        public GroupMember(string membershipId, string characterId, ConvaiCharacter character)
        {
            MembershipId = membershipId;
            CharacterId = characterId;
            Character = character;
        }

        /// <summary>The room's id for this seat; every group conversation message names members by it.</summary>
        public string MembershipId { get; }

        /// <summary>The Convai character id; audio and lip sync are keyed by it.</summary>
        public string CharacterId { get; }

        /// <summary>The scene character, or null when the seat is bound to none.</summary>
        public ConvaiCharacter Character { get; }
    }

    /// <summary>
    ///     One line of the conversation: a member given the floor (contract §3.2–3.4). The same instance is
    ///     updated as its addressee and its end arrive. The session parses the wire values once, as they arrive.
    ///     <see cref="GroupConversationLine" /> documents the fields.
    /// </summary>
    /// <remarks>
    ///     Every line raises <c>LineStarted</c>, at most one <c>LineAddressee</c> per addressee, and exactly one
    ///     <c>LineEnded</c>, in that order, even when room events are lost or late.
    /// </remarks>
    internal sealed class ConversationLine
    {
        internal ConversationLine(string lineId, string speakerMembershipId, ConversationLineReason reason,
            int generation, ConversationReplyToKind inReplyToKind, string inReplyToPressId, string inReplyToLineId)
        {
            LineId = lineId;
            SpeakerMembershipId = speakerMembershipId;
            Reason = reason;
            Generation = generation;
            InReplyToKind = inReplyToKind;
            InReplyToPressId = inReplyToPressId;
            InReplyToLineId = inReplyToLineId;
        }

        public string LineId { get; }
        public string SpeakerMembershipId { get; }

        /// <summary>Unknown on an inferred line until its line-started arrives.</summary>
        public ConversationLineReason Reason { get; internal set; }

        public int Generation { get; }

        /// <summary>Unknown when the line answers nothing in particular.</summary>
        public ConversationReplyToKind InReplyToKind { get; internal set; }

        public string InReplyToPressId { get; internal set; }
        public string InReplyToLineId { get; internal set; }

        /// <summary>Unknown until the addressee arrives.</summary>
        public ConversationAddresseeKind AddresseeKind { get; internal set; }

        public string AddresseeMembershipId { get; internal set; }

        /// <summary>
        ///     Unknown until the line ends, and when it was closed without its line-ended. A line-ended that arrives
        ///     later still updates it.
        /// </summary>
        public ConversationLineStatus Status { get; private set; }

        /// <summary>What the speaker said; null until the line ends. Do not log it.</summary>
        public string Text { get; internal set; }

        public bool HasEnded { get; private set; }

        /// <summary>A press cut the line off; cleared if the speaker is let play again first.</summary>
        public bool IsCutOff { get; internal set; }

        /// <summary>Reported before its line-started arrived.</summary>
        public bool IsInferred { get; internal set; }

        /// <summary>A newer line or state passed this line before it ended; a completed line can carry it.</summary>
        public bool IsSuperseded { get; internal set; }

        // The session's bookkeeping: the room seq it started at (for an inferred line, its earliest event), the seq
        // of the addressee applied, when it arrived, when newer evidence lets it be closed, and whether its
        // LineEnded has been raised.
        internal long Seq { get; set; }
        internal long AddresseeSeq { get; set; } = long.MinValue;
        internal double ReceivedAt { get; set; }
        internal double? CloseDueAt { get; set; }
        internal bool EndRaised { get; set; }

        internal void End(ConversationLineStatus status)
        {
            Status = status;
            HasEnded = true;
        }
    }
}
