using Convai.Modules.BodyAnimation.Components;
using Convai.Runtime.SceneMetadata;
using UnityEngine;
using UnityEngine.AI;

namespace Convai.Modules.BodyAnimation.Executors
{
    /// <summary>
    ///     Where a walk to a scene target ends. The target's <see cref="ConvaiObjectMovementPoints" />
    ///     come first: the character walks onto the nearest reachable one exactly and then faces its
    ///     authored direction. Without them the walk stops short of the target's interaction point,
    ///     which is also the point the character aims and acts at.
    /// </summary>
    internal readonly struct ConvaiWalkDestination
    {
        internal enum Status
        {
            Resolved,
            NoActiveMembers,
            NoPath
        }

        /// <summary>The object walked to: a group's chosen member, or null for a bare point.</summary>
        public readonly GameObject PhysicalObject;

        /// <summary>The interaction point of <see cref="PhysicalObject" />.</summary>
        public readonly Transform InteractionPoint;

        /// <summary>The standing point or interaction point the walk is measured against.</summary>
        public readonly Vector3 Target;

        /// <summary>Where the character stops.</summary>
        public readonly Vector3 StopAt;

        public readonly bool IsExactStandingPoint;
        public readonly Quaternion Facing;

        private ConvaiWalkDestination(GameObject physicalObject, Transform interactionPoint, Vector3 target,
            Vector3 stopAt, bool exact, Quaternion facing)
        {
            PhysicalObject = physicalObject;
            InteractionPoint = interactionPoint;
            Target = target;
            StopAt = stopAt;
            IsExactStandingPoint = exact;
            Facing = facing;
        }

        /// <param name="logicalObject">The target's GameObject, or null for a target that is only a point.</param>
        /// <param name="authoredPoint">The target's authored interaction point, or null.</param>
        internal static Status TryResolve(GameObject logicalObject, Transform authoredPoint,
            ConvaiNavMeshLocomotion locomotion, float arriveDistance, out ConvaiWalkDestination destination)
        {
            destination = default;
            Vector3 from = locomotion.transform.position;
            GameObject physical = null;
            Transform point = logicalObject
                ? ConvaiSceneObjectProjection.ResolveInteractionPoint(logicalObject, from, authoredPoint, out physical)
                : authoredPoint;
            if (!point) return Status.NoActiveMembers;

            Vector3 target = point.position;
            bool exact = false;
            Quaternion facing = Quaternion.identity;
            NavMeshAgent agent = locomotion.GetComponent<NavMeshAgent>();
            // Locomotion owns its off-mesh recovery. Only resolve NavMesh-specific
            // standing positions when the agent can actually query a path.
            if (logicalObject && agent && agent.enabled && agent.isOnNavMesh &&
                (logicalObject.GetComponent<ConvaiLogicalObjectGroup>() || logicalObject.GetComponent<ConvaiObjectMovementPoints>()))
            {
                if (!ConvaiObjectMovementResolver.TryResolve(logicalObject, agent, point, out var resolved))
                    return Status.NoPath;
                if (resolved.PhysicalObject != physical)
                    point = ConvaiSceneObjectProjection.InteractionPoint(resolved.PhysicalObject);
                physical = resolved.PhysicalObject;
                target = resolved.Position;
                exact = resolved.IsExactStandingPoint;
                facing = resolved.Facing;
            }

            Vector3 stopAt = exact ? target : StandingSpot(from, target, arriveDistance);
            destination = new ConvaiWalkDestination(physical, point, target, stopAt, exact, facing);
            return Status.Resolved;
        }

        /// <summary>Turns the character to an exact standing point's authored facing; otherwise does nothing.</summary>
        internal void FaceOnArrival(ConvaiNavMeshLocomotion locomotion)
        {
            if (!IsExactStandingPoint) return;
            var body = locomotion.GetComponent<ConvaiBodyAnimationController>();
            if (body) body.FaceTowards(Facing * Vector3.forward, "Object standing position");
        }

        /// <summary>
        ///     Where to actually stand: short of the destination along the line from the character to
        ///     it, on the ground plane. Height is dropped from the approach on purpose — a target
        ///     mounted on a wall should still be approached across the floor, not aimed at through it.
        /// </summary>
        internal static Vector3 StandingSpot(Vector3 from, Vector3 destination, float arriveDistance)
        {
            Vector3 approach = destination - from;
            approach.y = 0f;

            return approach.magnitude > arriveDistance
                ? destination - approach.normalized * arriveDistance
                : destination;
        }
    }
}
