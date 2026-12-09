#nullable enable

using Newtonsoft.Json;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Fields of the room's <c>character-status</c> message, carried in its <c>data</c>. The event names the
    ///     membership it is about, which need not be the character that relayed it.
    /// </summary>
    public sealed class CharacterStatusPayload
    {
        /// <summary>Startup status: <c>starting</c>, <c>ready</c>, <c>failed</c> or <c>dispatch_failed</c>.</summary>
        [JsonProperty("status")]
        public string? Status { get; set; }

        /// <summary>The membership the event is about.</summary>
        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }

        /// <summary>Character ID of the membership.</summary>
        [JsonProperty("character_id")]
        public string? CharacterId { get; set; }

        /// <summary>Resumable conversation session of the membership.</summary>
        [JsonProperty("character_session_id")]
        public string? CharacterSessionId { get; set; }

        /// <summary>Transport identity the membership speaks through.</summary>
        [JsonProperty("participant_identity")]
        public string? ParticipantIdentity { get; set; }

        /// <summary>Roster epoch the event was emitted at.</summary>
        [JsonProperty("roster_epoch")]
        public int? RosterEpoch { get; set; }

        /// <summary>Failure reason code, for a failed status.</summary>
        [JsonProperty("failure_code")]
        public string? FailureCode { get; set; }
    }

    /// <summary>Fields of the room's <c>character-removed</c> message, carried in its <c>data</c>.</summary>
    public sealed class CharacterRemovedPayload
    {
        /// <summary>The membership that left the room.</summary>
        [JsonProperty("membership_id")]
        public string? MembershipId { get; set; }

        /// <summary>Roster epoch the removal was emitted at.</summary>
        [JsonProperty("roster_epoch")]
        public int? RosterEpoch { get; set; }
    }
}
