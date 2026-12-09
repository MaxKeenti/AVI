using System;
using System.Collections.Generic;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Decides when a <c>spatial-update</c> goes out (contract §2.2): the first snapshot at once, then
    ///     whenever it has changed enough, never more often than 0.2 seconds, and at least once per
    ///     2 seconds.
    /// </summary>
    /// <remarks>
    ///     Changes are measured against the last snapshot <em>sent</em>, not the last one sampled. Measured
    ///     against the last sample, a player walking slowly would move under the threshold every frame and
    ///     never trigger a send; and a change held back by the rate limit would be forgotten by the next
    ///     frame instead of going out at the next allowed tick. Time is injected in seconds.
    /// </remarks>
    internal sealed class SpatialUpdateScheduler
    {
        private const double MinInterval = 0.2d;
        private const double Heartbeat = 2d;
        private const float DistanceEpsilon = 0.25f;
        private SpatialSnapshot _lastSent;
        private double _lastSentAt;

        /// <summary>Whether <paramref name="current" /> should be sent at <paramref name="now" />.</summary>
        public bool ShouldSend(SpatialSnapshot current, double now)
        {
            if (current == null) return false;
            if (_lastSent == null) return true;
            if (now < _lastSentAt + MinInterval) return false;

            return now >= _lastSentAt + Heartbeat || HasChanged(_lastSent, current);
        }

        /// <summary>Records the snapshot that went out; later changes are measured against it.</summary>
        public void MarkSent(SpatialSnapshot sent, double now)
        {
            _lastSent = sent;
            _lastSentAt = now;
        }

        /// <summary>Forgets the last sent snapshot, so the next one goes out at once.</summary>
        public void Reset() => _lastSent = null;

        private bool HasChanged(SpatialSnapshot sent, SpatialSnapshot current)
        {
            if (!string.Equals(sent.GazeMembershipId, current.GazeMembershipId, StringComparison.Ordinal)) return true;
            if (sent.Characters.Count != current.Characters.Count) return true;

            for (int i = 0; i < current.Characters.Count; i++)
            {
                SpatialCharacter now = current.Characters[i];
                if (!TryFind(sent.Characters, now.MembershipId, out SpatialCharacter before)) return true;

                if (before.InView != now.InView
                    || Math.Abs(before.DistanceToPlayerM - now.DistanceToPlayerM) >= DistanceEpsilon
                    || Math.Abs(before.DistanceToGroupM - now.DistanceToGroupM) >= DistanceEpsilon)
                    return true;
            }

            return false;
        }

        private static bool TryFind(IReadOnlyList<SpatialCharacter> characters, string membershipId,
            out SpatialCharacter found)
        {
            for (int i = 0; i < characters.Count; i++)
            {
                if (!string.Equals(characters[i].MembershipId, membershipId, StringComparison.Ordinal)) continue;

                found = characters[i];
                return true;
            }

            found = default;
            return false;
        }
    }
}
