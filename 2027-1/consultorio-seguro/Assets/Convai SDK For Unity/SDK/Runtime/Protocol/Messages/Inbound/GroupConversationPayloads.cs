#nullable enable

using System.Collections.Generic;
using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     The fields every group conversation room event carries (contract §3). Events are ordered by
    ///     <see cref="Seq" />, which increases per room.
    /// </summary>
    internal abstract class GroupConversationEventPayload
    {
        [JsonProperty("room_session_id")]
        public string? RoomSessionId { get; set; }

        [JsonProperty("seq")]
        public long Seq { get; set; }
    }

    /// <summary><c>conversation-state</c>: sent on every change of state, topic, floor or busy list (contract §3.1).</summary>
    internal sealed class ConversationStatePayload : GroupConversationEventPayload
    {
        [JsonProperty("contract_version")]
        public string? ContractVersion { get; set; }

        [JsonProperty("generation")]
        public int Generation { get; set; }

        /// <summary>The wire state; read it with <c>GroupConversationStates.Parse</c>.</summary>
        [JsonProperty("state")]
        public string? State { get; set; }

        [JsonProperty("topic")]
        public ConversationTopicPayload? Topic { get; set; }

        /// <summary>Who holds the floor; null when nobody does.</summary>
        [JsonProperty("floor")]
        public ConversationFloorPayload? Floor { get; set; }

        [JsonProperty("busy")]
        public List<ConversationBusyPayload>? Busy { get; set; }

        [JsonProperty("player")]
        public ConversationPlayerPayload? Player { get; set; }
    }

    internal sealed class ConversationTopicPayload
    {
        [JsonProperty("id")]
        public string? Id { get; set; }

        [JsonProperty("text")]
        public string? Text { get; set; }
    }

    internal sealed class ConversationFloorPayload
    {
        [JsonProperty("line_id")]
        public string? LineId { get; set; }

        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }
    }

    /// <summary>A member running an activity, and what it is doing.</summary>
    internal sealed class ConversationBusyPayload
    {
        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }

        [JsonProperty("description")]
        public string? Description { get; set; }
    }

    internal sealed class ConversationPlayerPayload
    {
        [JsonProperty("in_range")]
        public bool InRange { get; set; }
    }

    /// <summary>
    ///     <c>conversation-line-started</c>: a member was given the floor, before it makes any sound (contract §3.2).
    /// </summary>
    internal sealed class ConversationLineStartedPayload : GroupConversationEventPayload
    {
        [JsonProperty("generation")]
        public int Generation { get; set; }

        [JsonProperty("line_id")]
        public string? LineId { get; set; }

        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }

        /// <summary>
        ///     <c>addressed</c>, <c>handoff</c>, <c>volunteered</c>, <c>topic</c>, <c>greeting</c>, <c>report</c>
        ///     or <c>scene-event</c>.
        /// </summary>
        [JsonProperty("reason")]
        public string? Reason { get; set; }

        /// <summary>What the line answers; null when it answers nothing in particular.</summary>
        [JsonProperty("in_reply_to")]
        public ConversationReplyRefPayload? InReplyTo { get; set; }
    }

    /// <summary>A player press (<c>kind</c> <c>player</c>, <c>press_id</c>) or a line (<c>line</c>, <c>line_id</c>).</summary>
    internal sealed class ConversationReplyRefPayload
    {
        [JsonProperty("kind")]
        public string? Kind { get; set; }

        [JsonProperty("press_id")]
        public string? PressId { get; set; }

        [JsonProperty("line_id")]
        public string? LineId { get; set; }
    }

    /// <summary>
    ///     <c>conversation-line-addressee</c>: who a line is aimed at. It may arrive after the speech started
    ///     (contract §3.3).
    /// </summary>
    internal sealed class ConversationLineAddresseePayload : GroupConversationEventPayload
    {
        [JsonProperty("line_id")]
        public string? LineId { get; set; }

        [JsonProperty("addressee")]
        public ConversationAddresseePayload? Addressee { get; set; }
    }

    /// <summary><c>character</c> with a <c>membership_id</c>, <c>player</c> or <c>everyone</c>.</summary>
    internal sealed class ConversationAddresseePayload
    {
        [JsonProperty("kind")]
        public string? Kind { get; set; }

        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }
    }

    /// <summary>
    ///     <c>conversation-line-ended</c>: a line finished, was interrupted, declined or failed (contract §3.4).
    ///     <see cref="Text" /> is what the character said; do not log it.
    /// </summary>
    internal sealed class ConversationLineEndedPayload : GroupConversationEventPayload
    {
        [JsonProperty("line_id")]
        public string? LineId { get; set; }

        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }

        /// <summary><c>completed</c>, <c>interrupted</c>, <c>declined</c> or <c>failed</c>.</summary>
        [JsonProperty("status")]
        public string? Status { get; set; }

        [JsonProperty("text")]
        public string? Text { get; set; }
    }

    /// <summary>
    ///     A room event this client does not model, such as <c>conversation-debug</c>. Only the common fields are
    ///     read, so its <c>seq</c> still counts towards missed-event accounting.
    /// </summary>
    internal sealed class UnmodeledRoomEventPayload : GroupConversationEventPayload
    {
    }

    /// <summary>
    ///     <c>player-utterance</c>: what the server understood from a press and who will answer (contract §3.5).
    ///     <see cref="Transcript" /> is what the player said; do not log it.
    /// </summary>
    internal sealed class PlayerUtterancePayload : GroupConversationEventPayload
    {
        [JsonProperty("generation")]
        public int Generation { get; set; }

        [JsonProperty("press_id")]
        public string? PressId { get; set; }

        [JsonProperty("transcript")]
        public string? Transcript { get; set; }

        /// <summary><c>all</c>, <c>tagged</c>, <c>open</c> or <c>none</c>.</summary>
        [JsonProperty("mode")]
        public string? Mode { get; set; }

        [JsonProperty("addressed_membership_ids")]
        public List<string>? AddressedMembershipIds { get; set; }

        /// <summary>The order members will answer in.</summary>
        [JsonProperty("queue")]
        public List<string>? Queue { get; set; }

        /// <summary>
        ///     <c>group-cue</c>, <c>name</c>, <c>open-cue</c>, <c>gaze</c>, <c>reply-to-question</c>, <c>default</c>,
        ///     <c>empty-transcript</c> or <c>nobody-in-range</c>.
        /// </summary>
        [JsonProperty("reason")]
        public string? Reason { get; set; }
    }
}
