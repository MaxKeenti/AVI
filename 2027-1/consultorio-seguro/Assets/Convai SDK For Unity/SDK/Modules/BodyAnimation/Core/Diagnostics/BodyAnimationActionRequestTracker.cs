using Convai.Modules.BodyAnimation.Core.Layers;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Diagnostics;

namespace Convai.Modules.BodyAnimation.Core.Diagnostics
{
    /// <summary>
    ///     Explains a controller's by-name action requests: records each outcome, resolves the name
    ///     against the Animation Set with a warning that lists what the set offers, and warns once
    ///     per action when an accepted request will play too weakly to be seen.
    /// </summary>
    /// <remarks>
    ///     Owned by <c>ConvaiBodyAnimationController</c>, which keeps only the calls. Every warning
    ///     goes through the caller's <see cref="ModuleTrace" />, so it reaches both the Console and the
    ///     trace ring buffer the Body Animation window reads.
    /// </remarks>
    internal sealed class BodyAnimationActionRequestTracker
    {
        private const int MaxActionNamesInWarning = 8;

        private readonly BodyAnimationActionRequestLog _log = new();

        /// <summary>The most recent request and its outcome; default after <see cref="Clear" />.</summary>
        internal BodyAnimationActionRequest Last => _log.Last;

        internal void Record(string requestedName, BodyAnimationActionRequestOutcome outcome, string actionName = null) =>
            _log.Record(requestedName, outcome, actionName);

        /// <summary>
        ///     Resolves <paramref name="nameOrAlias" /> against <paramref name="animationSet" />. On
        ///     failure it records the outcome and warns with the names the set does offer, because a
        ///     name the character chose that is absent from the set is the most common reason an
        ///     action never appears.
        /// </summary>
        internal bool TryResolve(
            ModuleTrace trace,
            string operation,
            string nameOrAlias,
            ConvaiBodyAnimationSet animationSet,
            out ActionEntry entry)
        {
            if (animationSet == null)
            {
                entry = null;
                _log.Record(nameOrAlias, BodyAnimationActionRequestOutcome.NoAnimationSet);
                trace.Warning(
                    $"{operation}('{nameOrAlias}') — this character has no Animation Set, so it has no actions to play.");
                return false;
            }

            if (animationSet.TryGetAction(nameOrAlias, out entry))
                return true;

            _log.Record(nameOrAlias, BodyAnimationActionRequestOutcome.NotInAnimationSet);
            trace.Warning(
                $"{operation}('{nameOrAlias}') — no action with that name or alias in set " +
                $"'{animationSet.DisplayName}'. Actions in the set: " +
                $"{animationSet.DescribeActionNames(MaxActionNamesInWarning)}.");
            return false;
        }

        /// <summary>
        ///     Plays a resolved request on <paramref name="actionLayer" /> and records the outcome.
        ///     The active action is read before <c>Play</c>, because a refused request is refused by
        ///     the action that was playing when it arrived.
        /// </summary>
        internal BodyAnimationActionHandle Play(
            ActionLayer actionLayer,
            ModuleTrace trace,
            string operation,
            string nameOrAlias,
            ActionEntry entry,
            in ActionPlayOptions options,
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationSet animationSet)
        {
            string blockingActionName = actionLayer.ActiveActionName;
            BodyAnimationActionHandle handle = actionLayer.Play(entry, in options);
            RecordPlayed(trace, operation, nameOrAlias, entry, handle, blockingActionName, config, animationSet,
                options.WeightMultiplier);
            return handle;
        }

        /// <summary>
        ///     Records a <c>PlayActionAt</c> request whose action resolved and whose approach has
        ///     started. The play on arrival records the request again through <see cref="Play" />.
        /// </summary>
        internal int RecordApproaching(string nameOrAlias, ActionEntry entry) =>
            _log.Record(nameOrAlias, BodyAnimationActionRequestOutcome.Approaching, entry.ActionName).Sequence;

        /// <summary>Closes only the approach that still owns the last request.</summary>
        internal void CancelApproach(int sequence)
        {
            BodyAnimationActionRequest last = _log.Last;
            if (last.Sequence == sequence && last.Outcome == BodyAnimationActionRequestOutcome.Approaching)
                _log.Record(last.RequestedName, BodyAnimationActionRequestOutcome.ApproachCanceled, last.ActionName);
        }

        /// <summary>
        ///     Called when the controller's deferred slot expires. A last request still
        ///     <see cref="BodyAnimationActionRequestOutcome.Deferred" /> becomes
        ///     <see cref="BodyAnimationActionRequestOutcome.Expired" />: the slot holds one request,
        ///     so it either expired with the slot or a later deferred call replaced it, and in both
        ///     cases it never played. Any other last request is left as it is.
        /// </summary>
        internal void ExpireDeferred()
        {
            BodyAnimationActionRequest last = _log.Last;
            if (last.Outcome == BodyAnimationActionRequestOutcome.Deferred)
                _log.Record(last.RequestedName, BodyAnimationActionRequestOutcome.Expired);
        }

        /// <summary>
        ///     Records what an <c>ActionLayer.Play</c> call did with a resolved request: a null
        ///     <paramref name="handle" /> means <paramref name="blockingActionName" />, a
        ///     non-interruptible action, refused it; otherwise it was accepted (see
        ///     <see cref="RecordAccepted" />).
        /// </summary>
        internal void RecordPlayed(
            ModuleTrace trace,
            string operation,
            string nameOrAlias,
            ActionEntry entry,
            BodyAnimationActionHandle handle,
            string blockingActionName,
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationSet animationSet,
            float weightMultiplier)
        {
            if (handle == null)
            {
                _log.Record(nameOrAlias, BodyAnimationActionRequestOutcome.BlockedByActiveAction, blockingActionName);
                return;
            }

            RecordAccepted(trace, operation, nameOrAlias, entry, config, animationSet, weightMultiplier);
        }

        /// <summary>
        ///     Records an accepted request and, once per action until <see cref="Clear" />, warns when
        ///     the action will play too weakly to be seen. Without the warning that case is silent:
        ///     the request succeeds, the handle runs its full lifecycle, and the only sign is the
        ///     Action layer sitting at 0% in the Live tab.
        /// </summary>
        internal void RecordAccepted(
            ModuleTrace trace,
            string operation,
            string nameOrAlias,
            ActionEntry entry,
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationSet animationSet,
            float weightMultiplier)
        {
            float peakStrength = ActionLayer.ResolveFadedInWeight(config, entry, weightMultiplier);
            BodyAnimationActionRequest request = _log.Record(
                nameOrAlias, BodyAnimationActionRequestOutcome.Accepted, entry.ActionName, peakStrength);
            if (!_log.ShouldReportInvisible(in request))
                return;

            trace.Warning(
                $"{operation}('{nameOrAlias}') plays action '{entry.ActionName}' at {peakStrength:P0} strength, " +
                $"so it will not be visible: {DescribeInvisibleCause(config, entry, animationSet, weightMultiplier)}");
        }

        /// <summary>Forgets the last request and which actions were already reported.</summary>
        internal void Clear() => _log.Clear();

        private static string DescribeInvisibleCause(
            ConvaiBodyAnimationConfig config,
            ActionEntry entry,
            ConvaiBodyAnimationSet animationSet,
            float weightMultiplier)
        {
            if (config != null && config.ActionLayerWeight < BodyAnimationActionRequest.InvisibleStrength)
                return $"Action Strength is {config.ActionLayerWeight:P0} on config '{config.name}'. " +
                       "Raise it under Transitions & Idle on the config, or use the fix the " +
                       "Troubleshooter offers.";

            if (entry.TargetWeight < BodyAnimationActionRequest.InvisibleStrength)
                return $"The action's Target Weight is {entry.TargetWeight:P0} in set " +
                       $"'{(animationSet != null ? animationSet.DisplayName : "(none)")}'. " +
                       "Raise it on the action entry.";

            float curveEnd = config != null ? config.BlendCurve.Evaluate(1f) : 1f;
            if (curveEnd < BodyAnimationActionRequest.InvisibleStrength)
                return $"Blend Easing ends at {curveEnd:P0} on config '{config.name}', so every action fades " +
                       "in to nothing. Make the curve end at 1.";

            float actionStrength = config != null ? config.ActionLayerWeight : 1f;
            return $"The combined strength is too low (Action Strength {actionStrength:P0} × " +
                   $"Target Weight {entry.TargetWeight:P0} × WeightMultiplier " +
                   $"{ActionLayer.NormalizeWeightMultiplier(weightMultiplier):0.###} × Blend Easing end " +
                   $"{curveEnd:P0}).";
        }
    }
}
