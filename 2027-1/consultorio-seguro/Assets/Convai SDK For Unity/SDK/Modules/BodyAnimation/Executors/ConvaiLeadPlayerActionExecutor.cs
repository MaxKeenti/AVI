using System.Threading;
using System.Threading.Tasks;
using Convai.Modules.BodyAnimation.Components;
using Convai.Runtime.Actions;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Executors
{
    /// <summary>
    ///     Leads the player to a target while waiting when the player falls behind. It stops where
    ///     Walk To would: on the target's nearest reachable movement point, or short of its
    ///     interaction point when it has none.
    /// </summary>
    [AddComponentMenu("Convai/Actions/Lead Player To Target")]
    [ConvaiActionArchetype(
        "Lead Player To Target",
        ActionName = "Lead Player",
        Description = "Guide the player to the named destination by choosing the route, walking " +
                      "ahead, pausing when the player falls behind, and continuing when they catch up.",
        TargetRequirement = ConvaiActionTargetRequirement.Either,
        RequiredPeerHint = typeof(ConvaiNavMeshLocomotion),
        TimeoutSeconds = 120f,
        Family = "Movement")]
    public sealed class ConvaiLeadPlayerActionExecutor : ConvaiCharacterActionExecutor<ConvaiNavMeshLocomotion>
    {
        private const float CheckIntervalSeconds = 0.1f;
        private const float ArrivalTolerance = 0.45f;

        [SerializeField, Min(0f)]
        [Tooltip("How far short of the destination the character stops.")]
        [ConvaiInspectorSection("Destination", 0)]
        private float _arriveDistance = 1.4f;

        [SerializeField, Min(1f)]
        [Tooltip("Pause the journey when the player is farther away than this distance.")]
        [ConvaiInspectorSection("Keeping Together", 10)]
        private float _waitWhenFartherThan = 4.5f;

        [SerializeField, Min(0.5f)]
        [Tooltip("Resume the journey when the player returns within this distance.")]
        [ConvaiInspectorSection("Keeping Together", 11)]
        private float _resumeWhenCloserThan = 2.8f;

        [SerializeField, Min(0f)]
        [Tooltip("Maximum time to wait before continuing to the destination without the player.")]
        [ConvaiInspectorSection("Keeping Together", 12)]
        private float _maximumWaitSeconds = 12f;

        private ConvaiNavMeshLocomotion _activeLocomotion;

        /// <inheritdoc />
        protected override async Task<ConvaiActionExecutionResult> ExecuteCoreAsync(
            ConvaiNavMeshLocomotion locomotion,
            ConvaiActionInvocation invocation,
            CancellationToken cancellationToken)
        {
            GameObject targetObject = ResolveTargetGameObject(invocation);
            Transform authoredPoint = ResolveTargetInteractionPoint(invocation);
            if (targetObject == null && authoredPoint == null)
            {
                return ConvaiActionExecutionResult.Unhandled(
                    "Leading requires a destination. Set the action target to Object, Character, or Either.");
            }

            float arriveDistance = Mathf.Max(0f, GetOverride(invocation, "arriveDistance", _arriveDistance));
            switch (ConvaiWalkDestination.TryResolve(targetObject, authoredPoint, locomotion, arriveDistance,
                        out ConvaiWalkDestination walk))
            {
                case ConvaiWalkDestination.Status.NoActiveMembers:
                    return ConvaiActionExecutionResult.Unhandled("This object group has no active physical members.");
                case ConvaiWalkDestination.Status.NoPath:
                    return NoPathResult(invocation);
            }

            Transform player = ResolvePlayer();
            if (player == null)
            {
                return ConvaiActionExecutionResult.Failed(
                    "No player found. Add a Convai Player or tag the active player camera as MainCamera.",
                    ConvaiActionFailureReason.TargetMissing);
            }

            bool continuedWithoutPlayer = false;
            // Already close enough to an ordinary target: the standing spot would be the target itself.
            bool arrived = !walk.IsExactStandingPoint &&
                           FlatDistance(locomotion.transform.position, walk.Target) <= arriveDistance + ArrivalTolerance;
            _activeLocomotion = locomotion;

            try
            {
                while (!arrived && FlatDistance(locomotion.transform.position, walk.StopAt) > ArrivalTolerance)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    locomotion.SetTravelSubject(walk.InteractionPoint);
                    MoveOutcome outcome = await RunLegAsync(
                        locomotion,
                        walk.StopAt,
                        player,
                        !continuedWithoutPlayer,
                        cancellationToken);

                    if (outcome == MoveOutcome.NoPath)
                        return NoPathResult(invocation);

                    if (outcome == MoveOutcome.Interrupted)
                    {
                        return ConvaiActionExecutionResult.Failed(
                            $"The journey to '{ResolveTargetName(invocation)}' was interrupted.",
                            ConvaiActionFailureReason.Interrupted);
                    }

                    if (outcome == MoveOutcome.Arrived)
                        break;

                    locomotion.SetTravelSubject(player);
                    bool caughtUp = await WaitForPlayerAsync(locomotion, player, cancellationToken);
                    continuedWithoutPlayer |= !caughtUp;
                }

                walk.FaceOnArrival(locomotion);
                locomotion.SetTravelSubject(player);
                return ConvaiActionExecutionResult.Succeeded(
                    continuedWithoutPlayer
                        ? $"Reached '{ResolveTargetName(invocation)}' after continuing ahead."
                        : $"Led the player to '{ResolveTargetName(invocation)}'.");
            }
            finally
            {
                locomotion.ClearTravelSubject();
                if (_activeLocomotion == locomotion)
                    _activeLocomotion = null;
            }
        }

        private static ConvaiActionExecutionResult NoPathResult(ConvaiActionInvocation invocation) =>
            ConvaiActionExecutionResult.Failed(
                $"There is no navigable path to '{ResolveTargetName(invocation)}'. Check the baked NavMesh " +
                "and the target's position.",
                ConvaiActionFailureReason.PathBlocked);

        private async Task<MoveOutcome> RunLegAsync(
            ConvaiNavMeshLocomotion locomotion,
            Vector3 destination,
            Transform player,
            bool mayWait,
            CancellationToken cancellationToken)
        {
            Task<ConvaiMoveResult> move = locomotion.MoveToAsync(destination, cancellationToken);
            while (!move.IsCompleted)
            {
                await ConvaiActionAsyncUtility.WaitSecondsAsync(CheckIntervalSeconds, cancellationToken);
                if (!mayWait || player == null ||
                    FlatDistance(locomotion.transform.position, player.position) <= _waitWhenFartherThan)
                    continue;

                locomotion.StopGracefully();
                return await move == ConvaiMoveResult.Arrived ? MoveOutcome.Arrived : MoveOutcome.WaitingForPlayer;
            }

            return await move switch
            {
                ConvaiMoveResult.Arrived => MoveOutcome.Arrived,
                ConvaiMoveResult.NoPath => MoveOutcome.NoPath,
                _ => MoveOutcome.Interrupted
            };
        }

        private async Task<bool> WaitForPlayerAsync(
            ConvaiNavMeshLocomotion locomotion,
            Transform player,
            CancellationToken cancellationToken)
        {
            if (_maximumWaitSeconds <= 0f)
                return false;

            float elapsed = 0f;
            while (player != null && FlatDistance(locomotion.transform.position, player.position) > _resumeWhenCloserThan)
            {
                float before = Time.realtimeSinceStartup;
                await ConvaiActionAsyncUtility.WaitSecondsAsync(CheckIntervalSeconds, cancellationToken);
                elapsed += Mathf.Max(0f, Time.realtimeSinceStartup - before);
                if (elapsed >= _maximumWaitSeconds)
                    return false;
            }

            return player != null;
        }

        private static float FlatDistance(Vector3 first, Vector3 second)
        {
            Vector3 difference = second - first;
            difference.y = 0f;
            return difference.magnitude;
        }

        private void OnDisable()
        {
            if (_activeLocomotion == null)
                return;
            _activeLocomotion.ClearTravelSubject();
            _activeLocomotion.Stop();
            _activeLocomotion = null;
        }

        private void OnValidate()
        {
            _arriveDistance = Mathf.Max(0f, _arriveDistance);
            _waitWhenFartherThan = Mathf.Max(1f, _waitWhenFartherThan);
            _resumeWhenCloserThan = Mathf.Clamp(_resumeWhenCloserThan, 0.5f, _waitWhenFartherThan - 0.1f);
            _maximumWaitSeconds = Mathf.Max(0f, _maximumWaitSeconds);
        }

        private enum MoveOutcome
        {
            Arrived,
            WaitingForPlayer,
            Interrupted,
            NoPath
        }
    }
}
