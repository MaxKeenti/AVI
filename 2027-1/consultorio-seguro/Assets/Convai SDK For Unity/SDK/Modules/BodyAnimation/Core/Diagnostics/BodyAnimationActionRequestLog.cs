using System;
using System.Collections.Generic;

namespace Convai.Modules.BodyAnimation.Core.Diagnostics
{
    /// <summary>
    ///     Remembers a controller's most recent by-name action request and which actions have
    ///     already been reported as playing invisibly, so that warning is raised once per action
    ///     rather than on every request.
    /// </summary>
    internal sealed class BodyAnimationActionRequestLog
    {
        private readonly HashSet<string> _reportedInvisibleActions = new(StringComparer.Ordinal);
        private int _sequence;

        internal BodyAnimationActionRequest Last { get; private set; }

        internal BodyAnimationActionRequest Record(
            string requestedName,
            BodyAnimationActionRequestOutcome outcome,
            string actionName = null,
            float peakStrength = 0f)
        {
            Last = new BodyAnimationActionRequest(requestedName, outcome, actionName, peakStrength, ++_sequence);
            return Last;
        }

        /// <summary>
        ///     True the first time <paramref name="request" /> plays an action invisibly since the
        ///     last <see cref="Clear" />; false for visible requests and for repeats.
        /// </summary>
        internal bool ShouldReportInvisible(in BodyAnimationActionRequest request) =>
            request.PlaysInvisibly && _reportedInvisibleActions.Add(request.ActionName);

        /// <summary>
        ///     Forgets the last request and the reported actions. The sequence keeps counting, so a
        ///     request recorded after a clear never matches one cached before it.
        /// </summary>
        internal void Clear()
        {
            Last = default;
            _reportedInvisibleActions.Clear();
        }
    }
}
