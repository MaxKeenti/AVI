using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.CoreApi
{
    [Serializable]
    public sealed class RoomCharacterDetails
    {
        [JsonProperty("membership_id")]
        public string MembershipId { get; internal set; }

        [JsonProperty("character_id")]
        public string CharacterId { get; internal set; }

        [JsonProperty("session_id")]
        public string SessionId { get; private set; }

        [JsonProperty("character_session_id")]
        public string CharacterSessionId { get; internal set; }

        [JsonProperty("participant_identity")]
        public string ParticipantIdentity { get; internal set; }

        [JsonProperty("is_initial")]
        public bool IsInitial { get; private set; }

        [JsonProperty("provisioning_status")]
        public string ProvisioningStatus { get; internal set; }

        [JsonProperty("failure_code")]
        public string FailureCode { get; internal set; }

        /// <summary>
        /// Preserves per-character response additions, as <see cref="RoomDetails.AdditionalData" /> does for the room.
        /// </summary>
        [JsonExtensionData]
        public IDictionary<string, JToken> AdditionalData { get; private set; } =
            new Dictionary<string, JToken>();
    }

    [Serializable]
    public class RoomDetails
    {
        public RoomDetails(
            string token,
            string roomName,
            string sessionId,
            string roomURL,
            string characterSessionId = "",
            string speakerId = "",
            string transport = "livekit",
            string requestTraceId = "",
            string endUserId = "",
            Dictionary<string, object> endUserMetadata = null,
            string roomSessionId = "",
            string activeMembershipId = "",
            int? routeEpoch = null,
            int? rosterEpoch = null,
            bool partialDispatch = false,
            List<RoomCharacterDetails> characters = null)
        {
            Token = token;
            RoomName = roomName;
            SessionId = sessionId;
            RoomURL = roomURL;
            CharacterSessionId = characterSessionId;
            SpeakerId = speakerId;
            Transport = transport;
            RequestTraceId = requestTraceId;
            EndUserId = endUserId;
            EndUserMetadata = endUserMetadata;
            RoomSessionId = roomSessionId;
            ActiveMembershipId = activeMembershipId;
            RouteEpoch = routeEpoch;
            RosterEpoch = rosterEpoch;
            PartialDispatch = partialDispatch;
            Characters = characters;
        }

        public static RoomDetails Default()
        {
            return new RoomDetails(string.Empty, string.Empty, string.Empty, string.Empty);
        }

        [JsonProperty("token")]
        public string Token { get; private set; }

        [JsonProperty("room_name")]
        public string RoomName { get; private set; }

        [JsonProperty("session_id")]
        public string SessionId { get; private set; }

        /// <summary>
        /// Backend request trace ID for correlating Unity-side connect logs with backend logs.
        /// </summary>
        [JsonProperty("request_trace_id")]
        public string RequestTraceId { get; private set; }

        [JsonProperty("room_url")]
        public string RoomURL { get; private set; }

        [JsonProperty("character_session_id")]
        public string CharacterSessionId { get; private set; }

        /// <summary>
        /// Optional backend-resolved speaker identifier.
        /// This is internal/backend-facing state and may be omitted from current WebRTC connect responses.
        /// </summary>
        [JsonProperty("speaker_id")]
        public string SpeakerId { get; private set; }

        /// <summary>
        /// Backend-resolved or echoed end-user identifier used for player/account scoped memory.
        /// </summary>
        [JsonProperty("end_user_id")]
        public string EndUserId { get; private set; }

        /// <summary>
        /// Backend-resolved or echoed metadata for the active end user.
        /// </summary>
        [JsonProperty("end_user_metadata")]
        public Dictionary<string, object> EndUserMetadata { get; private set; }

        /// <summary>
        /// Whether long-term memory runs for this connection: <c>active</c> or <c>skipped_no_end_user</c>.
        /// Absent when the character has memory off, and on multi-character and group connects.
        /// </summary>
        [JsonProperty("memory_status")]
        public string MemoryStatus { get; private set; }

        [JsonProperty("room_session_id")]
        public string RoomSessionId { get; private set; }

        [JsonProperty("active_membership_id")]
        public string ActiveMembershipId { get; private set; }

        [JsonProperty("route_epoch")]
        public int? RouteEpoch { get; private set; }

        [JsonProperty("roster_epoch")]
        public int? RosterEpoch { get; private set; }

        [JsonProperty("partial_dispatch")]
        public bool PartialDispatch { get; private set; }

        [JsonProperty("characters")]
        public List<RoomCharacterDetails> Characters { get; private set; }

        /// <summary>
        /// Transport type (defaults to "livekit" if not provided by server).
        /// This field may not be present in all server responses.
        /// </summary>
        [JsonProperty("transport")]
        public string Transport { get; private set; }

        /// <summary>
        /// Preserves response additions for forward compatibility without weakening known-field types.
        /// </summary>
        [JsonExtensionData]
        public IDictionary<string, JToken> AdditionalData { get; private set; } =
            new Dictionary<string, JToken>();
    }
}
