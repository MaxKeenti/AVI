using System;
using System.Collections.Generic;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>Whether a scene fact may prompt a character to volunteer a reply.</summary>
    public enum SceneEventReaction { None, Volunteer }

    /// <summary>
    ///     Why a member got the floor. Unknown on an inferred line until its line-started arrives, and for
    ///     server values this SDK does not recognise.
    /// </summary>
    public enum ConversationLineReason { Unknown, Addressed, Handoff, Volunteered, Topic, Greeting, Report, SceneEvent }

    /// <summary>
    ///     How a line ended. Unknown until it ends, when the SDK closed it without its line-ended, and for server
    ///     values this SDK does not recognise.
    /// </summary>
    public enum ConversationLineStatus { Unknown, Completed, Interrupted, Declined, Failed }

    /// <summary>
    ///     Whom a line is aimed at. Unknown until its addressee arrives, and for server values this SDK does not
    ///     recognise.
    /// </summary>
    public enum ConversationAddresseeKind { Unknown, Character, Player, Everyone }

    /// <summary>
    ///     What a line answers: a player press or an earlier line. Unknown when it answers nothing in particular,
    ///     and for server values this SDK does not recognise.
    /// </summary>
    public enum ConversationReplyToKind { Unknown, Player, Line }

    /// <summary>How the server addressed a player press. Unrecognised server values map to Unknown.</summary>
    public enum PlayerUtteranceMode { Unknown, All, Tagged, Open, None }

    /// <summary>Why the server addressed a press the way it did. Unrecognised server values map to Unknown.</summary>
    public enum PlayerUtteranceReason { Unknown, GroupCue, Name, OpenCue, Gaze, ReplyToQuestion, Default, EmptyTranscript, NobodyInRange }

    /// <summary>A snapshot of server conversation state. Later room events never modify this object.</summary>
    public sealed class GroupConversationStatus
    {
        internal GroupConversationStatus(ConversationStatePayload value)
        {
            RoomSessionId = value.RoomSessionId;
            Seq = value.Seq;
            ContractVersion = value.ContractVersion;
            Generation = value.Generation;
            State = GroupConversationStates.Parse(value.State);
            Topic = value.Topic == null ? null : new GroupConversationTopicInfo(value.Topic);
            Floor = value.Floor == null ? null : new GroupConversationFloor(value.Floor);
            PlayerInRange = value.Player?.InRange ?? false;
            var busy = new List<GroupConversationActivity>();
            if (value.Busy != null)
                foreach (ConversationBusyPayload item in value.Busy)
                    if (item != null) busy.Add(new GroupConversationActivity(item));
            Busy = busy.AsReadOnly();
        }
        /// <summary>The room's id; every event of one connection carries the same one.</summary>
        public string RoomSessionId { get; }

        /// <summary>The room event's sequence number. It increases per room, so a higher one is newer.</summary>
        public long Seq { get; }

        /// <summary>The group conversation contract version the server speaks.</summary>
        public string ContractVersion { get; }

        /// <summary>The server's press generation: each player press it takes opens a newer one.</summary>
        public int Generation { get; }

        /// <summary>The conversation's state.</summary>
        public GroupConversationState State { get; }

        /// <summary>The current topic; null when there is none.</summary>
        public GroupConversationTopicInfo Topic { get; }

        /// <summary>The member and line holding the floor; null when nobody does.</summary>
        public GroupConversationFloor Floor { get; }

        /// <summary>The members performing an activity, and what each is doing.</summary>
        public IReadOnlyList<GroupConversationActivity> Busy { get; }

        /// <summary>Whether the player is within the hearing range.</summary>
        public bool PlayerInRange { get; }
    }

    /// <summary>The current topic, copied from one state event.</summary>
    public sealed class GroupConversationTopicInfo
    {
        internal GroupConversationTopicInfo(ConversationTopicPayload value) { Id = value.Id; Text = value.Text; }
        public string Id { get; }
        public string Text { get; }
    }

    /// <summary>The member and line currently holding the floor.</summary>
    public sealed class GroupConversationFloor
    {
        internal GroupConversationFloor(ConversationFloorPayload value)
        { LineId = value.LineId; MembershipId = value.MembershipId; }
        public string LineId { get; }
        public string MembershipId { get; }
    }

    /// <summary>A member currently performing an activity.</summary>
    public sealed class GroupConversationActivity
    {
        internal GroupConversationActivity(ConversationBusyPayload value)
        { MembershipId = value.MembershipId; Description = value.Description; }
        public string MembershipId { get; }
        public string Description { get; }
    }

    /// <summary>One line at the time its event was raised. Correlate later snapshots by LineId.</summary>
    public sealed class GroupConversationLine
    {
        internal GroupConversationLine(ConversationLine value)
        {
            LineId = value.LineId;
            SpeakerMembershipId = value.SpeakerMembershipId;
            Generation = value.Generation;
            Reason = value.Reason;
            InReplyToKind = value.InReplyToKind;
            InReplyToPressId = value.InReplyToPressId;
            InReplyToLineId = value.InReplyToLineId;
            AddresseeKind = value.AddresseeKind;
            AddresseeMembershipId = value.AddresseeMembershipId;
            Status = value.Status;
            Text = value.Text;
            HasEnded = value.HasEnded;
            IsCutOff = value.IsCutOff;
            IsInferred = value.IsInferred;
            IsSuperseded = value.IsSuperseded;
        }
        /// <summary>The line's id; every snapshot of one line carries the same one.</summary>
        public string LineId { get; }

        /// <summary>The member speaking it. Map it to a scene character with <c>TryGetCharacter</c>.</summary>
        public string SpeakerMembershipId { get; }

        /// <summary>The press generation the line belongs to; a press after it started opens a newer one.</summary>
        public int Generation { get; }

        /// <summary>Why the speaker got the floor. Unknown on an inferred line.</summary>
        public ConversationLineReason Reason { get; }

        /// <summary>What the line answers. Unknown when it answers nothing in particular, and on an inferred line.</summary>
        public ConversationReplyToKind InReplyToKind { get; }

        /// <summary>The press it answers when <see cref="InReplyToKind" /> is Player; otherwise null.</summary>
        public string InReplyToPressId { get; }

        /// <summary>The line it answers when <see cref="InReplyToKind" /> is Line; otherwise null.</summary>
        public string InReplyToLineId { get; }

        /// <summary>Whom the line is aimed at; Unknown until its addressee arrives.</summary>
        public ConversationAddresseeKind AddresseeKind { get; }

        /// <summary>The member addressed when <see cref="AddresseeKind" /> is Character; otherwise null.</summary>
        public string AddresseeMembershipId { get; }

        /// <summary>
        ///     How the line ended; Unknown until it ends, and when the SDK closed it because its line-ended never
        ///     arrived. The LineEnded snapshot is final.
        /// </summary>
        public ConversationLineStatus Status { get; }

        /// <summary>
        ///     What the character said: null until the line ends, and when its line-ended never arrived. The
        ///     LineEnded snapshot is final. Do not log it.
        /// </summary>
        public string Text { get; }

        /// <summary>True for a real or inferred end, including an end whose status is Unknown.</summary>
        public bool HasEnded { get; }

        /// <summary>
        ///     Whether a player press had cut this line off when the event was raised, so its audio is not played. It
        ///     describes that moment only: a press that is refused, or released before a newer generation passes the
        ///     line by, lets the line be heard after all.
        /// </summary>
        public bool IsCutOff { get; }

        /// <summary>
        ///     Whether the line was reported without its line-started, which was lost or late. Its
        ///     <see cref="Reason" /> and reply fields stay Unknown or null.
        /// </summary>
        public bool IsInferred { get; }

        /// <summary>
        ///     Whether a newer line or state passed this line before it ended, so nothing should treat it as the
        ///     current speaker. A line that completed normally can carry it too; it does not mean the line went unheard.
        /// </summary>
        public bool IsSuperseded { get; }
    }

    /// <summary>The server's addressing decision for one player press, independent of later events.</summary>
    public sealed class GroupConversationPlayerUtterance
    {
        internal GroupConversationPlayerUtterance(PlayerUtterancePayload value)
        {
            RoomSessionId = value.RoomSessionId;
            Seq = value.Seq;
            Generation = value.Generation;
            PressId = value.PressId;
            Transcript = value.Transcript;
            Mode = GroupConversationValues.ParsePlayerUtteranceMode(value.Mode);
            Reason = GroupConversationValues.ParsePlayerUtteranceReason(value.Reason);
            AddressedMembershipIds = Array.AsReadOnly(value.AddressedMembershipIds?.ToArray() ?? Array.Empty<string>());
            Queue = Array.AsReadOnly(value.Queue?.ToArray() ?? Array.Empty<string>());
        }
        /// <summary>The room's id; every event of one connection carries the same one.</summary>
        public string RoomSessionId { get; }

        /// <summary>The room event's sequence number. It increases per room, so a higher one is newer.</summary>
        public long Seq { get; }

        /// <summary>The press generation the press opened.</summary>
        public int Generation { get; }

        /// <summary>The press this decision is for.</summary>
        public string PressId { get; }

        /// <summary>What the player said. Do not log it.</summary>
        public string Transcript { get; }

        /// <summary>How the press was addressed.</summary>
        public PlayerUtteranceMode Mode { get; }

        /// <summary>Why it was addressed that way.</summary>
        public PlayerUtteranceReason Reason { get; }

        /// <summary>The members the press addressed.</summary>
        public IReadOnlyList<string> AddressedMembershipIds { get; }

        /// <summary>The members who will answer, in the order they will.</summary>
        public IReadOnlyList<string> Queue { get; }
    }

    /// <summary>A group command refusal. Message may contain scene text and must not be logged.</summary>
    public sealed class GroupConversationCommandFailure
    {
        internal GroupConversationCommandFailure(string commandType, string code, string message)
        { CommandType = commandType; Code = code; Message = message; }
        public string CommandType { get; }
        public string Code { get; }
        public string Message { get; }
    }

    internal static class GroupConversationValues
    {
        internal static ConversationLineReason ParseConversationLineReason(string value) => value switch
        {
            "addressed" => ConversationLineReason.Addressed,
            "handoff" => ConversationLineReason.Handoff,
            "volunteered" => ConversationLineReason.Volunteered,
            "topic" => ConversationLineReason.Topic,
            "greeting" => ConversationLineReason.Greeting,
            "report" => ConversationLineReason.Report,
            "scene-event" => ConversationLineReason.SceneEvent,
            _ => ConversationLineReason.Unknown
        };
        internal static ConversationLineStatus ParseConversationLineStatus(string value) => value switch
        {
            "completed" => ConversationLineStatus.Completed,
            "interrupted" => ConversationLineStatus.Interrupted,
            "declined" => ConversationLineStatus.Declined,
            "failed" => ConversationLineStatus.Failed,
            _ => ConversationLineStatus.Unknown
        };
        internal static ConversationAddresseeKind ParseConversationAddresseeKind(string value) => value switch
        {
            "character" => ConversationAddresseeKind.Character,
            "player" => ConversationAddresseeKind.Player,
            "everyone" => ConversationAddresseeKind.Everyone,
            _ => ConversationAddresseeKind.Unknown
        };
        internal static ConversationReplyToKind ParseConversationReplyToKind(string value) => value switch
        {
            "player" => ConversationReplyToKind.Player,
            "line" => ConversationReplyToKind.Line,
            _ => ConversationReplyToKind.Unknown
        };
        internal static PlayerUtteranceMode ParsePlayerUtteranceMode(string value) => value switch
        {
            "all" => PlayerUtteranceMode.All,
            "tagged" => PlayerUtteranceMode.Tagged,
            "open" => PlayerUtteranceMode.Open,
            "none" => PlayerUtteranceMode.None,
            _ => PlayerUtteranceMode.Unknown
        };
        internal static PlayerUtteranceReason ParsePlayerUtteranceReason(string value) => value switch
        {
            "group-cue" => PlayerUtteranceReason.GroupCue,
            "name" => PlayerUtteranceReason.Name,
            "open-cue" => PlayerUtteranceReason.OpenCue,
            "gaze" => PlayerUtteranceReason.Gaze,
            "reply-to-question" => PlayerUtteranceReason.ReplyToQuestion,
            "default" => PlayerUtteranceReason.Default,
            "empty-transcript" => PlayerUtteranceReason.EmptyTranscript,
            "nobody-in-range" => PlayerUtteranceReason.NobodyInRange,
            _ => PlayerUtteranceReason.Unknown
        };
    }
}
