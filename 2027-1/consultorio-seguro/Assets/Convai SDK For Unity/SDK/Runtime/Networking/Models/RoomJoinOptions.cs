using Convai.Runtime.Room;

namespace Convai.Runtime.Networking.Models
{
    /// <summary>
    ///     Options for joining or creating a room during connection.
    ///     Used to pass join hints to the connection flow.
    /// </summary>
    public sealed class RoomJoinOptions
    {
        /// <summary>
        ///     Creates options for joining an existing room.
        /// </summary>
        public RoomJoinOptions(
            string roomName,
            string characterSessionId = null,
            bool spawnAgent = true,
            int? maxNumParticipants = null,
            string characterId = null)
        {
            RoomName = roomName;
            CharacterSessionId = characterSessionId;
            SpawnAgent = spawnAgent;
            MaxNumParticipants = maxNumParticipants;
            CharacterId = characterId;
        }

        /// <summary>
        ///     The room name to join. If null or empty, a new room will be created.
        /// </summary>
        public string RoomName { get; }

        /// <summary>
        ///     Whether to spawn the agent in the room. Default: true.
        /// </summary>
        public bool SpawnAgent { get; }

        /// <summary>
        ///     Maximum number of participants allowed in the room.
        ///     Null means use server default.
        /// </summary>
        public int? MaxNumParticipants { get; }

        /// <summary>
        ///     The character session ID to resume. If null, a new session will be started.
        /// </summary>
        public string CharacterSessionId { get; }

        /// <summary>
        ///     The character ID for the connection.
        /// </summary>
        public string CharacterId { get; }

        /// <summary>
        ///     Returns true when these options name a room to join. A multi-character join made without a room
        ///     name is not visible here; read <see cref="RoomConnectRequest.IsJoinRequest" /> for the join intent
        ///     of a connect.
        /// </summary>
        public bool IsJoinRequest => !string.IsNullOrEmpty(RoomName);

        /// <summary>
        ///     Creates options for creating a new room.
        /// </summary>
        public static RoomJoinOptions CreateNew(string characterSessionId = null, int? maxNumParticipants = null) =>
            new(null, characterSessionId, true, maxNumParticipants);

        /// <summary>
        ///     Creates options from a ConnectionContext and ReconnectPolicy.
        /// </summary>
        public static RoomJoinOptions FromContext(ConnectionContext context, ReconnectPolicy policy)
        {
            if (context == null || !context.HasValidRoom || !context.IsRoomValidForRejoin(policy.RoomRejoinTtlSeconds))
            {
                string sessionId = policy.ResumePolicy != ResumePolicy.AlwaysFresh && context?.CanResumeSession == true
                    ? context.CharacterSessionId
                    : null;
                return new RoomJoinOptions(null, sessionId);
            }

            string characterSessionId = policy.ResumePolicy != ResumePolicy.AlwaysFresh && context.CanResumeSession
                ? context.CharacterSessionId
                : null;

            return new RoomJoinOptions(
                context.RoomName,
                characterSessionId,
                policy.SpawnAgentOnRejoin);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            if (IsJoinRequest)
                return $"[RoomJoinOptions Join room={RoomName}, spawnAgent={SpawnAgent}]";
            return "[RoomJoinOptions Create new room]";
        }
    }
}
