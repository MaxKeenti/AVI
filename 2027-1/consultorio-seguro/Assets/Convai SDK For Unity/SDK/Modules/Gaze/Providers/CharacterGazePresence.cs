using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Shared.Compatibility;
using UnityEngine;

namespace Convai.Modules.Gaze.Providers
{
    /// <summary>
    ///     How one character looks at the others. A <see cref="CharacterGazeTargetProvider" />
    ///     authors it; a character without one uses <see cref="Default" />, which matches that
    ///     component's own defaults. The zero value looks at nobody.
    /// </summary>
    internal readonly struct CharacterGazeTuning
    {
        internal static readonly CharacterGazeTuning Default = new(
            true, 7, 9, 12f, 4f, 0.35f, true, 5f, 12f, 1.4f, 0.5f);

        internal readonly bool LookAtOthers;
        internal readonly int Priority;
        internal readonly int SpeakingPriority;
        internal readonly float MaxDistance;
        internal readonly float FullRelevanceDistance;
        internal readonly float IdleGlanceRelevance;
        internal readonly bool EnableIdleGlances;
        internal readonly float IdleGlanceIntervalMin;
        internal readonly float IdleGlanceIntervalMax;
        internal readonly float IdleGlanceDuration;
        internal readonly float IdleGlanceEngagement;

        internal CharacterGazeTuning(
            bool lookAtOthers,
            int priority,
            int speakingPriority,
            float maxDistance,
            float fullRelevanceDistance,
            float idleGlanceRelevance,
            bool enableIdleGlances,
            float idleGlanceIntervalMin,
            float idleGlanceIntervalMax,
            float idleGlanceDuration,
            float idleGlanceEngagement)
        {
            LookAtOthers = lookAtOthers;
            Priority = priority;
            SpeakingPriority = speakingPriority;
            MaxDistance = maxDistance;
            FullRelevanceDistance = fullRelevanceDistance;
            IdleGlanceRelevance = idleGlanceRelevance;
            EnableIdleGlances = enableIdleGlances && lookAtOthers;
            IdleGlanceIntervalMin = idleGlanceIntervalMin;
            IdleGlanceIntervalMax = Mathf.Max(idleGlanceIntervalMax, idleGlanceIntervalMin);
            IdleGlanceDuration = idleGlanceDuration;
            IdleGlanceEngagement = Mathf.Clamp01(idleGlanceEngagement);
        }
    }

    /// <summary>
    ///     How one character can be looked at by the others (character-to-character mutual gaze):
    ///     its eye line, display name and identity. Every character that runs gaze, belongs to a
    ///     gaze-driving group or carries a <see cref="CharacterGazeTargetProvider" /> holds one
    ///     reference-counted presence, published as a service on its <see cref="EmbodimentContext" />
    ///     through <see cref="EnsureFor" /> and <see cref="ReleaseFor" />. Lookups walk
    ///     <see cref="EmbodimentCharacterRegistry.All" /> and skip contexts without one — no scene
    ///     scans, no <c>Find*</c>.
    /// </summary>
    internal sealed class CharacterGazePresence
    {
        /// <summary>How far above its root a character with no head bone is looked at, in metres.</summary>
        internal const float DefaultEyeLineOffset = 1.6f;

        /// <summary>How many owners hold this presence; it is withdrawn from the context at zero.</summary>
        internal int References;

        /// <summary>
        ///     Whether other characters may look at this one. Off when its Character Target
        ///     says not to publish it; the presence stays so its owners keep one identity.
        /// </summary>
        public bool Published = true;

        /// <summary>The character's embodiment context (dialogue-state source + identity).</summary>
        public EmbodimentContext Context;

        /// <summary>Character root — used as the candidate identity and diagnostics name.</summary>
        public Transform Root;

        /// <summary>
        ///     Eye-line gaze point (head bone). Falls back to <see cref="Root" /> until the
        ///     rig binds; consumers re-resolve lazily because the first rig bind does not
        ///     raise <c>RigBindingChanged</c>.
        /// </summary>
        public Transform HeadAnchor;

        /// <summary>Stable display name for diagnostics.</summary>
        public string DisplayName;

        /// <summary>The character itself, when this presence belongs to a Convai character.</summary>
        public ConvaiCharacter Character;

        /// <summary>Vertical lift applied while the gaze point falls back to the root.</summary>
        public float EyeLineOffset = DefaultEyeLineOffset;

        /// <summary>Whether the gaze point is still the root fallback (no head bone yet).</summary>
        public bool HeadIsFallback => HeadAnchor == null || HeadAnchor == Root;

        /// <summary>
        ///     Stable identity of this participant, so a consumer can tell one speaker from
        ///     another across frames: <see cref="RoomKeyOf" /> of the character root, with the
        ///     display name as the fallback for a presence whose root has gone.
        /// </summary>
        public int Key => Root != null
            ? RoomKeyOf(Root)
            : DisplayName?.GetHashCode() ?? 0;

        /// <summary>
        ///     Re-resolves the head bone from <paramref name="rigBinding" /> (or the
        ///     context's current binding). Downgrades to the root when the binding has no
        ///     head, so a rebind to a headless rig never leaves a stale anchor behind.
        /// </summary>
        public void RefreshHeadAnchor(IStandardRigBinding rigBinding = null)
        {
            HeadAnchor = Root;
            LeftEye = RightEye = null;

            IStandardRigBinding rig = rigBinding ?? Context?.RigBinding;
            if (rig == null || !rig.TryGetBone(StandardBone.Head, out Transform head) || head == null) return;

            HeadAnchor = head;
            rig.TryGetBone(StandardBone.LeftEye, out LeftEye);
            rig.TryGetBone(StandardBone.RightEye, out RightEye);
        }

        /// <summary>Eye bones of the bound rig, or null; with both, the gaze point is between them.</summary>
        public Transform LeftEye, RightEye;

        /// <summary>
        ///     The world-space point other characters gaze at: between the eyes when the rig has
        ///     both eye bones, the head bone when it has only that, otherwise the root lifted to
        ///     the eye line. Returns <c>false</c> when the presence has no usable transform at all.
        /// </summary>
        public bool TryGetGazePoint(out Vector3 point)
        {
            if (HeadAnchor != null && HeadAnchor != Root)
            {
                point = FacePoint(HeadAnchor, LeftEye, RightEye);
                return true;
            }

            if (Root != null)
            {
                point = Root.position + Vector3.up * Mathf.Max(0f, EyeLineOffset);
                return true;
            }

            point = default;
            return false;
        }

        /// <summary>
        ///     Where to look at a face: between the eyes when both eye bones are there, else the head
        ///     bone. A humanoid head bone pivots at the base of the skull, several centimetres below
        ///     and behind the eyes, so a look aimed at it reads as a look at the chin or the throat.
        /// </summary>
        internal static Vector3 FacePoint(Transform head, Transform leftEye, Transform rightEye) =>
            leftEye != null && rightEye != null ? (leftEye.position + rightEye.position) * 0.5f : head.position;

        /// <summary>
        ///     A character's identity in a conversation room and in its presence: the object-id hash
        ///     of its root. 0 means nobody and -1 the player, so a hash landing on either is nudged
        ///     off it; a hash is arbitrary, so nudging one costs nothing.
        /// </summary>
        internal static int RoomKeyOf(Transform root)
        {
            if (root == null) return ConversationRoomModel.NobodyKey;

            int key = ConvaiObjectId.Of(root).GetHashCode();
            return key is ConversationRoomModel.NobodyKey or ConversationRoomModel.PlayerKey ? 1 : key;
        }

        /// <summary>
        ///     The scene-wide provider that offers each observer one candidate per other
        ///     published character, built from the observer's character-gaze tuning.
        /// </summary>
        internal static readonly IGazeTargetProvider Provider = new CharacterProvider();

        private sealed class CharacterProvider : IGazeTargetProvider
        {
            public void CollectCandidates(in GazeObserver observer, List<GazeTargetCandidate> into)
            {
                CharacterGazeTuning tuning = observer.CharacterTuning;
                if (!tuning.LookAtOthers) return;

                ConversationGazeState attention = observer.Attention;
                IReadOnlyList<EmbodimentContext> contexts = EmbodimentCharacterRegistry.All;
                for (int i = 0; i < contexts.Count; i++)
                {
                    CharacterGazePresence other = Of(contexts[i]);
                    if (other == null) continue;
                    if (!ConversationCandidateFilter.ShouldOffer(
                            GazeTargetKind.Character, other.Key, in attention, observer.InGroup)) continue;

                    if (TryBuildCandidate(
                            in tuning, observer.Context, observer.Root, other, out GazeTargetCandidate candidate,
                            observer.AttendedKey, observer.Occlusion, observer.Room))
                        into.Add(candidate);
                }
            }
        }

        /// <summary>The presence published on <paramref name="context" />, or <c>null</c>.</summary>
        internal static CharacterGazePresence Of(EmbodimentContext context) =>
            context != null ? context.GetService<CharacterGazePresence>() : null;

        /// <summary>
        ///     Takes a reference on the one presence for <paramref name="context" />, creating and
        ///     publishing it on the first reference. Returns <c>null</c> without a context.
        /// </summary>
        /// <param name="context">The character's embodiment context; its root is the presence's root.</param>
        /// <param name="character">The character, when the caller knows it.</param>
        internal static CharacterGazePresence EnsureFor(EmbodimentContext context, ConvaiCharacter character)
        {
            if (context == null) return null;

            CharacterGazePresence presence = context.GetService<CharacterGazePresence>();
            if (presence == null)
            {
                Transform root = context.CharacterRoot;
                presence = new CharacterGazePresence { Context = context, Root = root, DisplayName = root.name };
                presence.RefreshHeadAnchor();
                // The first rig bind does not raise this; readers upgrade a fallback anchor lazily.
                context.RigBindingChanged += presence.RefreshHeadAnchor;
                context.Provide<CharacterGazePresence>(presence);
            }

            if (character != null) presence.Character = character;
            presence.References++;
            return presence;
        }

        /// <summary>Drops one reference taken by <see cref="EnsureFor" />; the last one withdraws the presence.</summary>
        internal static void ReleaseFor(EmbodimentContext context)
        {
            // A destroyed context is still released, so its handler and service go with the last reference.
            if (ReferenceEquals(context, null)) return;

            CharacterGazePresence presence = context.GetService<CharacterGazePresence>();
            if (presence == null || --presence.References > 0) return;

            context.RigBindingChanged -= presence.RefreshHeadAnchor;
            context.Withdraw<CharacterGazePresence>(presence);
        }

        /// <summary>
        ///     Builds one observer's gaze candidate for another character's presence. Returns
        ///     <c>false</c> for the observer's own presence (or any in the same hierarchy), an
        ///     unpublished, out-of-range or transformless one, somebody the observer cannot see,
        ///     or when the tuning does not look at others.
        /// </summary>
        /// <param name="tuning">The observer's character-gaze tuning.</param>
        /// <param name="observerContext">The observer's embodiment context, or <c>null</c>.</param>
        /// <param name="observerRoot">The looking character's root.</param>
        /// <param name="other">The other character's presence.</param>
        /// <param name="candidate">The candidate built, when this returns <c>true</c>.</param>
        /// <param name="attendedKey">Who conversation gaze has decided to look at, or 0.</param>
        /// <param name="occluded">
        ///     Who the observer cannot see, or <c>null</c> when nothing is checking. The same set
        ///     the conversation director reads, so the arbiter and the conversation cannot
        ///     disagree about whether there is a wall in the way.
        /// </param>
        /// <param name="room">
        ///     The observer's own conversation room, which says who is heard speaking; the default
        ///     snapshot hears nobody.
        /// </param>
        internal static bool TryBuildCandidate(
            in CharacterGazeTuning tuning,
            EmbodimentContext observerContext,
            Transform observerRoot,
            CharacterGazePresence other,
            out GazeTargetCandidate candidate,
            int attendedKey = 0,
            ConversationOcclusionSet occluded = null,
            ConversationRoomSnapshot room = default)
        {
            candidate = default;
            if (!tuning.LookAtOthers || other == null || !other.Published) return false;
            if (observerContext != null && other.Context == observerContext) return false;
            // A character root nested inside another's (a rig sub-object with its own context) is
            // still the same character, so it never looks at itself through either presence.
            if (other.Root != null && observerRoot != null &&
                (observerRoot.IsChildOf(other.Root) || other.Root.IsChildOf(observerRoot))) return false;
            // A character on the far side of a wall is not a candidate at all. Without this the
            // conversation layer could stand down on somebody it cannot see and the arbiter would
            // still find them here, as a bystander worth an idle look through the masonry.
            if (occluded != null && occluded.IsOccluded(other.Key)) return false;

            // The first rig bind does not raise RigBindingChanged, so upgrade the fallback
            // anchor lazily — a dictionary lookup per unresolved presence per tick, nothing more.
            if (other.HeadIsFallback) other.RefreshHeadAnchor();
            if (!other.TryGetGazePoint(out Vector3 worldPoint)) return false;

            float distance = observerRoot != null
                ? Vector3.Distance(observerRoot.position, worldPoint)
                : 0f;
            float maxDistance = tuning.MaxDistance;
            float fullRelevanceDistance = tuning.FullRelevanceDistance;
            if (maxDistance > 0f && distance > maxDistance) return false;

            float relevance = tuning.IdleGlanceRelevance;
            // The person talking — or the one this character's conversation attention has
            // decided to look at while the room is quiet (the last speaker, or whoever is
            // expected to answer) — is published as fully relevant at the speaking tier, so the
            // arbiter picks THAT character and not whichever silent bystander it scored first.
            bool otherSpeaking = room.TryGetParticipant(other.Key, out ConversationParticipant participant) &&
                                 participant.IsSpeaking ||
                                 attendedKey != 0 && other.Key == attendedKey;
            if (otherSpeaking) relevance = 1f;

            if (maxDistance > fullRelevanceDistance && distance > fullRelevanceDistance)
                relevance *= 1f - Mathf.InverseLerp(fullRelevanceDistance, maxDistance, distance);

            if (relevance <= 0f) return false;

            candidate = new GazeTargetCandidate(
                GazeTargetKind.Character,
                // The person talking is not one of the room's furniture. Publishing them a tier
                // up is what stops the arbiter's interest budget from breaking a settled listener
                // off the speaker and onto a silent bystander after a long turn: a forced break
                // only fires when the incumbent's own tier holds an alternative, and at this tier
                // it does not.
                otherSpeaking ? Mathf.Max(tuning.Priority, tuning.SpeakingPriority) : tuning.Priority,
                relevance,
                other.Root != null ? other.Root : other.HeadAnchor,
                worldPoint,
                other.DisplayName,
                // The point resolved above is another character's head. There is a face there,
                // and looking at a person means moving between their eyes and their mouth.
                hasFace: true);
            return true;
        }

        /// <summary>
        ///     Finds the presence published for a <see cref="ConvaiCharacter" /> and its current
        ///     gaze point. False when that character has no presence or is not published.
        /// </summary>
        internal static bool TryGetByCharacter(ConvaiCharacter character, out CharacterGazePresence presence, out Vector3 point)
        {
            presence = null;
            point = default;
            if (character == null) return false;

            IReadOnlyList<EmbodimentContext> contexts = EmbodimentCharacterRegistry.All;
            for (int i = 0; i < contexts.Count; i++)
            {
                CharacterGazePresence candidate = Of(contexts[i]);
                if (candidate == null || !candidate.Published || candidate.Character != character) continue;

                if (candidate.HeadIsFallback) candidate.RefreshHeadAnchor();
                if (!candidate.TryGetGazePoint(out point)) return false;

                presence = candidate;
                return true;
            }

            return false;
        }

        internal static bool TryGetByKey(int key, out CharacterGazePresence presence, out Vector3 point)
        {
            presence = null;
            point = default;
            if (key == 0) return false;

            IReadOnlyList<EmbodimentContext> contexts = EmbodimentCharacterRegistry.All;
            for (int i = 0; i < contexts.Count; i++)
            {
                CharacterGazePresence candidate = Of(contexts[i]);
                if (candidate == null || !candidate.Published || candidate.Key != key) continue;

                if (candidate.HeadIsFallback) candidate.RefreshHeadAnchor();
                if (!candidate.TryGetGazePoint(out point)) return false;

                presence = candidate;
                return true;
            }

            return false;
        }
    }
}
