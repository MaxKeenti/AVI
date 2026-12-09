using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Conversation;
using UnityEngine;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Measures a <c>spatial-update</c> (contract §2.2) from the player's view: how far each member is,
    ///     which member the player is looking at, and which members the player can see.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         It runs every frame during a press and at 10 Hz otherwise; <see cref="SpatialUpdateScheduler" />
    ///         decides which samples go out. Apart from the snapshot it returns, sampling does not allocate.
    ///     </para>
    ///     <para>
    ///         <c>in_view</c> is the approximation the contract allows: a 0.3 m box at the head inside the
    ///         camera frustum, and one ray to the head that nothing outside the member's own hierarchy
    ///         (and the excluded player root) blocks.
    ///     </para>
    ///     <para>
    ///         Gaze raycasts first and falls back to a 5 degree cone over visible members, unlike the
    ///         angle-only <see cref="ConversationTargetSolver" />. The server addresses by the
    ///         <c>gaze_dwell</c> ratios built from this gaze and does no occlusion check of its own, so a
    ///         member behind a wall must never count as looked at here.
    ///     </para>
    /// </remarks>
    internal sealed class GroupConversationSpatialSampler
    {
        private const float GazeRayLengthM = 50f;
        private const float GazeConeDegrees = 5f;

        // Without a Camera there are no frustum planes; a cone this wide stands in for a typical field of view.
        private const float ViewConeDegrees = 30f;

        private static readonly Vector3 HeadBoxSize = new(0.3f, 0.3f, 0.3f);

        // Shared by every sampler and by the gaze and occlusion rays: sampling only runs on the main thread.
        private static readonly RaycastHit[] Hits = new RaycastHit[64];
        internal const float UnreachableDistanceM = 100000f;
        private static readonly Plane[] FrustumPlanes = new Plane[6];

        private readonly string[] _membershipIds;
        private readonly ConvaiCharacter[] _characters;
        private readonly ConversationAimPoint[] _aimPoints;
        private readonly float[] _gazeAngles;
        private readonly Func<Transform> _viewProvider;
        private readonly Transform _anchorOverride;
        private readonly Transform _excludeRoot;
        private readonly Vector3 _startCentroid;
        private readonly int _queryLayers;
        private bool _warnedSaturated;

        /// <param name="excludeRoot">
        ///     The player's own body. A third-person camera looks past it, so its colliders must not
        ///     take the gaze ray or hide the members beyond it.
        /// </param>
        /// <param name="manager">Supplies the members' cached aim points; without it they come from their transforms.</param>
        public GroupConversationSpatialSampler(
            IReadOnlyList<(string MembershipId, ConvaiCharacter Character)> members,
            Func<Transform> viewProvider,
            Transform anchorOverride,
            Transform excludeRoot = null,
            int queryLayers = Physics.DefaultRaycastLayers,
            ConvaiManager manager = null)
        {
            int count = members?.Count ?? 0;
            _membershipIds = new string[count];
            _characters = new ConvaiCharacter[count];
            _aimPoints = new ConversationAimPoint[count];
            _gazeAngles = new float[count];
            _viewProvider = viewProvider;
            _anchorOverride = anchorOverride;
            _excludeRoot = excludeRoot;
            _queryLayers = queryLayers;

            Vector3 sum = Vector3.zero;
            int located = 0;
            for (int i = 0; i < count; i++)
            {
                (string membershipId, ConvaiCharacter character) = members[i];
                _membershipIds[i] = membershipId;
                _characters[i] = character;
                if (character == null) continue;

                _aimPoints[i] = manager != null
                    ? manager.ResolveCachedAimPoint(character)
                    : ConversationAimPoint.For(character.transform);

                sum += character.transform.position;
                located++;
            }

            _startCentroid = located > 0 ? sum / located : Vector3.zero;
        }

        /// <summary>The authored anchor's position when set, else the members' centroid when the sampler was built.</summary>
        public Vector3 AnchorPosition => _anchorOverride != null ? _anchorOverride.position : _startCentroid;

        /// <summary>A full snapshot of every member, in member order; null when there is no view to measure from.</summary>
        public SpatialSnapshot Sample()
        {
            Transform view = _viewProvider?.Invoke();
            if (view == null) return null;

            Vector3 eye = view.position;
            Vector3 forward = view.forward;
            bool hasCamera = view.TryGetComponent(out Camera camera);
            if (hasCamera) GeometryUtility.CalculateFrustumPlanes(camera, FrustumPlanes);

            Vector3 anchor = AnchorPosition;
            var characters = new SpatialCharacter[_characters.Length];
            for (int i = 0; i < _characters.Length; i++)
            {
                ConvaiCharacter character = _characters[i];
                if (character == null)
                {
                    // Destroyed mid-session: nowhere near and out of sight, rather than measured at the world origin.
                    characters[i] = new SpatialCharacter(_membershipIds[i], UnreachableDistanceM, UnreachableDistanceM, false);
                    _gazeAngles[i] = float.PositiveInfinity;
                    continue;
                }

                Vector3 head = _aimPoints[i].Resolve();
                float angle = Vector3.Angle(forward, head - eye);
                bool inFrustum = hasCamera
                    ? GeometryUtility.TestPlanesAABB(FrustumPlanes, new Bounds(head, HeadBoxSize))
                    : angle <= ViewConeDegrees;
                bool inView = inFrustum && !Occluded(eye, head, character.transform);

                characters[i] = new SpatialCharacter(
                    _membershipIds[i],
                    Vector3.Distance(eye, head),
                    Vector3.Distance(character.transform.position, anchor),
                    inView);

                // The cone fallback must not pick a member behind a wall the player is staring at.
                _gazeAngles[i] = inView ? angle : float.PositiveInfinity;
            }

            return new SpatialSnapshot(ResolveGaze(eye, forward), characters);
        }

        /// <summary>The index of the smallest angle at or under <paramref name="maxDegrees" />; -1 when none is.</summary>
        internal static int IndexOfSmallestWithin(IReadOnlyList<float> angles, float maxDegrees)
        {
            int best = -1;
            for (int i = 0; i < angles.Count; i++)
            {
                if (angles[i] > maxDegrees) continue;
                if (best < 0 || angles[i] < angles[best]) best = i;
            }

            return best;
        }

        /// <summary>
        ///     The member the camera's centre ray hits first, past the player's own body; when that is no
        ///     member collider (characters without colliders, or a non-member in the way), the visible member
        ///     closest to the centre within 5°.
        /// </summary>
        private string ResolveGaze(Vector3 eye, Vector3 forward)
        {
            int count = Physics.RaycastNonAlloc(eye, forward, Hits, GazeRayLengthM, _queryLayers,
                QueryTriggerInteraction.Ignore);
            if (IsSaturated(count)) return null;
            Collider first = null;
            float firstDistance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Collider collider = Hits[i].collider;
                if (collider == null || IsExcluded(collider.transform) || Hits[i].distance >= firstDistance) continue;

                first = collider;
                firstDistance = Hits[i].distance;
            }

            if (first != null)
            {
                int hitMember = IndexOf(first.GetComponentInParent<ConvaiCharacter>());
                if (hitMember >= 0) return _membershipIds[hitMember];
            }

            int nearest = IndexOfSmallestWithin(_gazeAngles, GazeConeDegrees);
            return nearest >= 0 ? _membershipIds[nearest] : null;
        }

        private int IndexOf(ConvaiCharacter character)
        {
            if (character == null) return -1;

            for (int i = 0; i < _characters.Length; i++)
                if (_characters[i] == character)
                    return i;

            return -1;
        }

        /// <summary>
        ///     Whether a collider outside <paramref name="characterRoot" />'s hierarchy and the player's own
        ///     body blocks the line from <paramref name="eye" /> to <paramref name="head" />. The head sits
        ///     inside the member's own colliders, so without the exclusion every member would hide itself.
        /// </summary>
        private bool Occluded(Vector3 eye, Vector3 head, Transform characterRoot)
        {
            Vector3 delta = head - eye;
            float distance = delta.magnitude;
            if (distance < 1e-4f) return false;

            int count = Physics.RaycastNonAlloc(eye, delta / distance, Hits, distance,
                _queryLayers, QueryTriggerInteraction.Ignore);
            if (IsSaturated(count)) return true;
            for (int i = 0; i < count; i++)
            {
                Collider collider = Hits[i].collider;
                if (collider == null) continue;

                Transform node = collider.transform;
                if (!node.IsChildOf(characterRoot) && !IsExcluded(node)) return true;
            }

            return false;
        }

        private bool IsSaturated(int count)
        {
            if (count < Hits.Length) return false;
            if (!_warnedSaturated)
            {
                _warnedSaturated = true;
                ConvaiLogger.Warning("[Convai Group Conversation] A spatial ray hit 64 colliders. " +
                                    "Narrow Spatial Query Layers; visibility is treated as blocked until the query fits.",
                    LogCategory.SDK);
            }
            return true;
        }

        private bool IsExcluded(Transform node) => _excludeRoot != null && node.IsChildOf(_excludeRoot);
    }
}
