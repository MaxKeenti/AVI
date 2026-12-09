using System;
using System.Collections.Generic;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>The state the server reports for a group conversation (contract §3.1).</summary>
    public enum GroupConversationState
    {
        /// <summary>No state has arrived yet, or the server sent one this SDK does not know.</summary>
        Unknown,

        /// <summary>Not started yet, or the player is out of range.</summary>
        Idle,

        /// <summary>Characters are talking or about to.</summary>
        Running,

        /// <summary>From a push-to-talk press until the replies start.</summary>
        PlayerTurn,

        /// <summary>A character asked the player something and the floor is held for the player.</summary>
        WaitingForPlayer,

        /// <summary>Nobody wants to speak; the next topic starts after the lull.</summary>
        Lull,

        /// <summary>Paused by a <c>conversation-control</c> pause.</summary>
        Paused
    }

    /// <summary>Maps a wire value to <see cref="GroupConversationState" />.</summary>
    internal static class GroupConversationStates
    {
        /// <summary>The state a wire value names; <see cref="GroupConversationState.Unknown" /> for anything else.</summary>
        public static GroupConversationState Parse(string wire) => wire switch
        {
            "idle" => GroupConversationState.Idle,
            "running" => GroupConversationState.Running,
            "player_turn" => GroupConversationState.PlayerTurn,
            "waiting_for_player" => GroupConversationState.WaitingForPlayer,
            "lull" => GroupConversationState.Lull,
            "paused" => GroupConversationState.Paused,
            _ => GroupConversationState.Unknown
        };
    }

    /// <summary>One character's spatial facts in a <c>spatial-update</c> (contract §2.2).</summary>
    public readonly struct SpatialCharacter
    {
        public SpatialCharacter(string membershipId, float distanceToPlayerM, float distanceToGroupM, bool inView)
        {
            MembershipId = membershipId;
            DistanceToPlayerM = distanceToPlayerM;
            DistanceToGroupM = distanceToGroupM;
            InView = inView;
        }

        public string MembershipId { get; }

        /// <summary>From the player's camera to the character's head, in metres.</summary>
        public float DistanceToPlayerM { get; }

        /// <summary>From the character to the conversation anchor, in metres.</summary>
        public float DistanceToGroupM { get; }

        /// <summary>Inside the camera frustum and not fully occluded.</summary>
        public bool InView { get; }
    }

    /// <summary>A full snapshot of every member's spatial facts; the server takes no deltas.</summary>
    public sealed class SpatialSnapshot
    {
        public SpatialSnapshot(string gazeMembershipId, IReadOnlyList<SpatialCharacter> characters)
        {
            GazeMembershipId = gazeMembershipId;
            Characters = characters ?? Array.Empty<SpatialCharacter>();
        }

        /// <summary>The member the camera's centre ray hits; null when none.</summary>
        public string GazeMembershipId { get; }

        public IReadOnlyList<SpatialCharacter> Characters { get; }
    }

    /// <summary>The share of a push-to-talk hold the player looked at one member (contract §2.4).</summary>
    internal readonly struct GazeDwell
    {
        public GazeDwell(string membershipId, float ratio)
        {
            MembershipId = membershipId;
            Ratio = ratio;
        }

        public string MembershipId { get; }
        public float Ratio { get; }
    }

    /// <summary>
    ///     The fields of a <c>character-event</c> (contract §2.6): an action batch a member started or finished.
    ///     Build one with <see cref="Started" /> or <see cref="Finished" />; fields the kind does not use stay null.
    /// </summary>
    internal sealed class CharacterEventPayload
    {
        public const string ActivityStarted = "activity-started";
        public const string ActivityFinished = "activity-finished";

        private CharacterEventPayload(string membershipId, string kind, string activityId)
        {
            MembershipId = membershipId;
            Kind = kind;
            ActivityId = activityId;
        }

        public string MembershipId { get; }

        /// <summary><c>activity-started</c> or <c>activity-finished</c>.</summary>
        public string Kind { get; }

        /// <summary>Pairs a finished event with its started one.</summary>
        public string ActivityId { get; }

        /// <summary>A present-progressive phrase such as "walking to valve 2"; started only.</summary>
        public string Description { get; private set; }

        /// <summary><c>succeeded</c>, <c>failed</c>, <c>partial</c> or <c>cancelled</c>; finished only.</summary>
        public string Status { get; private set; }

        /// <summary>The relay's composed fact, in the second person; finished only.</summary>
        public string Fact { get; private set; }

        /// <summary>The action's answer, or null; finished only.</summary>
        public string Answer { get; private set; }

        /// <summary><c>remember</c>, <c>mention</c> or <c>tell</c>; finished only.</summary>
        public string Delivery { get; private set; }

        public static CharacterEventPayload Started(string membershipId, string activityId, string description) =>
            new(membershipId, ActivityStarted, activityId) { Description = description };

        public static CharacterEventPayload Finished(string membershipId, string activityId, string status,
            string fact, string answer, string delivery) =>
            new(membershipId, ActivityFinished, activityId)
            {
                Status = status,
                Fact = fact,
                Answer = answer,
                Delivery = delivery
            };
    }
}
