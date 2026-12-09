namespace Convai.Modules.BodyAnimation.Core.Diagnostics
{
    /// <summary>
    ///     One by-name action request and its outcome, kept so the editor can answer "what
    ///     happened when the character asked to play X?" after the moment has passed.
    /// </summary>
    internal readonly struct BodyAnimationActionRequest
    {
        /// <summary>
        ///     Peak strength below which an accepted action counts as invisible. It is half a
        ///     percent, the point under which the Live tab's whole-percent readout shows 0%.
        /// </summary>
        internal const float InvisibleStrength = 0.005f;

        internal BodyAnimationActionRequest(
            string requestedName,
            BodyAnimationActionRequestOutcome outcome,
            string actionName,
            float peakStrength,
            int sequence)
        {
            RequestedName = requestedName ?? string.Empty;
            Outcome = outcome;
            ActionName = actionName ?? string.Empty;
            PeakStrength = peakStrength;
            Sequence = sequence;
        }

        /// <summary>The name or alias exactly as the caller passed it.</summary>
        internal string RequestedName { get; }

        internal BodyAnimationActionRequestOutcome Outcome { get; }

        /// <summary>
        ///     For <see cref="BodyAnimationActionRequestOutcome.Accepted" /> and
        ///     <see cref="BodyAnimationActionRequestOutcome.Approaching" />, the action the name
        ///     resolved to. For <see cref="BodyAnimationActionRequestOutcome.BlockedByActiveAction" />,
        ///     the action that blocked it. Empty otherwise.
        /// </summary>
        internal string ActionName { get; }

        /// <summary>
        ///     For <see cref="BodyAnimationActionRequestOutcome.Accepted" />, the weight the action
        ///     layer settles at once fully faded in (see <c>ActionLayer.ResolveFadedInWeight</c>).
        ///     Zero otherwise.
        /// </summary>
        internal float PeakStrength { get; }

        /// <summary>
        ///     Increases with every recorded request on a controller and never repeats, so a
        ///     consumer can cache what it derives from a request until the sequence changes.
        ///     Zero only for the empty request.
        /// </summary>
        internal int Sequence { get; }

        /// <summary>True when the action was accepted but plays too weakly to be seen.</summary>
        internal bool PlaysInvisibly =>
            Outcome == BodyAnimationActionRequestOutcome.Accepted && PeakStrength < InvisibleStrength;
    }
}
