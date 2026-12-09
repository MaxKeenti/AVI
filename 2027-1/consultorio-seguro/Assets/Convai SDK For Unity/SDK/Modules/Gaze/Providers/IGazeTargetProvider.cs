using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.Gaze.Providers
{
    /// <summary>
    ///     One gaze target candidate offered by a provider for the current frame.
    /// </summary>
    public readonly struct GazeTargetCandidate
    {
        /// <summary>Source classification (Player, WorldObject, …).</summary>
        public GazeTargetKind Kind { get; }

        /// <summary>
        ///     Static priority tier. Higher tiers always win; relevance and interest only
        ///     compete within a tier.
        /// </summary>
        public int Priority { get; }

        /// <summary>Normalized relevance in <c>[0, 1]</c>; <c>0</c> removes the candidate.</summary>
        public float Relevance { get; }

        /// <summary>Optional transform behind the candidate (used for identity/follow).</summary>
        public Transform Target { get; }

        /// <summary>World-space point to gaze at this frame.</summary>
        public Vector3 WorldPoint { get; }

        /// <summary>Stable display name used in diagnostics.</summary>
        public string DebugName { get; }

        /// <summary>
        ///     Whether there is a face at <see cref="WorldPoint" /> worth looking around.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Looking at a person is not looking at a point: the gaze moves between their eyes
        ///         and their mouth rather than freezing on one spot. That is right for a face and
        ///         wrong for anything else — aimed at a camera, a doorway or a prop it simply lands
        ///         a degree or two off whatever the character is supposed to be looking at, which
        ///         reads as the character not looking at it.
        ///     </para>
        ///     <para>
        ///         Defaults to <c>false</c>, so a provider that does not answer gets exact aim.
        ///         Say <c>true</c> only when the point really is somebody's face.
        ///     </para>
        /// </remarks>
        public bool HasFace { get; }

        public GazeTargetCandidate(
            GazeTargetKind kind,
            int priority,
            float relevance,
            Transform target,
            Vector3 worldPoint,
            string debugName,
            bool hasFace = false)
        {
            Kind = kind;
            Priority = priority;
            Relevance = relevance < 0f ? 0f : relevance > 1f ? 1f : relevance;
            Target = target;
            WorldPoint = worldPoint;
            DebugName = debugName;
            HasFace = hasFace;
        }
    }

    /// <summary>
    ///     The character asking providers for candidates this frame.
    /// </summary>
    public readonly struct GazeObserver
    {
        /// <summary>The observing character's root transform (distance math).</summary>
        public Transform Root { get; }

        /// <summary>
        ///     Whether candidate debug names are read this frame. A provider may skip refreshing
        ///     an expensive name when this is <c>false</c>.
        /// </summary>
        public bool WantsNames { get; }

        /// <summary>The observer's embodiment context, or <c>null</c>; keeps it from looking at itself.</summary>
        internal EmbodimentContext Context { get; }

        /// <summary>How the observer looks at other characters; the zero value looks at none.</summary>
        internal CharacterGazeTuning CharacterTuning { get; }

        /// <summary>Who conversation gaze is attending to; filters character candidates.</summary>
        internal ConversationGazeState Attention { get; }

        /// <summary>Key of the character conversation gaze has decided to look at, or 0.</summary>
        internal int AttendedKey { get; }

        /// <summary>Whether the observer belongs to a group conversation.</summary>
        internal bool InGroup { get; }

        /// <summary>Who the observer cannot see, or <c>null</c> when nothing is checking.</summary>
        internal ConversationOcclusionSet Occlusion { get; }

        /// <summary>The observer's own conversation room: its group's while in one, the shared room otherwise.</summary>
        internal ConversationRoomSnapshot Room { get; }

        public GazeObserver(Transform root, bool wantsNames = true)
            : this(root, wantsNames, null, default, default, 0, false, null, default)
        {
        }

        internal GazeObserver(
            Transform root,
            bool wantsNames,
            EmbodimentContext context,
            CharacterGazeTuning characterTuning,
            ConversationGazeState attention,
            int attendedKey,
            bool inGroup,
            ConversationOcclusionSet occlusion,
            ConversationRoomSnapshot room)
        {
            Root = root;
            WantsNames = wantsNames;
            Context = context;
            CharacterTuning = characterTuning;
            Attention = attention;
            AttendedKey = attendedKey;
            InGroup = inGroup;
            Occlusion = occlusion;
            Room = room;
        }
    }

    /// <summary>
    ///     Supplies gaze target candidates to the <c>ConvaiGazeController</c>. Providers on
    ///     the character hierarchy are discovered automatically; additional providers can be
    ///     registered at runtime through <c>ConvaiGazeController.RegisterTargetProvider</c>.
    /// </summary>
    /// <remarks>
    ///     Implementations must be cheap — <see cref="CollectCandidates" /> runs every
    ///     cognition tick. Adding nothing (or a candidate with relevance <c>0</c>) simply
    ///     offers nothing for that frame; the arbiter handles acquisition/release smoothing.
    /// </remarks>
    public interface IGazeTargetProvider
    {
        /// <summary>
        ///     Adds this provider's candidates for the current frame to <paramref name="into" />.
        ///     Never clear the list; other providers have already added to it.
        /// </summary>
        /// <param name="observer">The character asking.</param>
        /// <param name="into">The frame's candidate list.</param>
        void CollectCandidates(in GazeObserver observer, List<GazeTargetCandidate> into);
    }
}
