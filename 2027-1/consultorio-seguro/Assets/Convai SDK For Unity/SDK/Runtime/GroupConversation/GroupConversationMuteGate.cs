using System;
using System.Collections.Generic;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Rule U-1: after a press every member stays muted until it is given a line of a newer generation, so
    ///     audio that was already on its way when the player pressed never plays.
    /// </summary>
    internal sealed class GroupConversationMuteGate
    {
        private readonly HashSet<string> _muted = new(StringComparer.Ordinal);
        private int _muteUntilGeneration;
        // What the unsettled presses replaced, until the server settles the newest: the bar before the first of them,
        // and the members they muted.
        private int _muteUntilBeforePress;
        private List<string> _mutedByPress;
        // A press made while an earlier one is unsettled, with no line of its generation seen yet, is stepped past a
        // generation this client has not seen. Its bar is then only a lower bound, and a line meeting it may be the
        // earlier press's answer, invited before the server saw this press; nobody is unmuted until it settles.
        private bool _barIsLowerBound;

        /// <summary>The highest generation any server event has carried.</summary>
        public int LastSeenGeneration { get; private set; }

        public IReadOnlyCollection<string> MutedMembers => _muted;

        public void ObserveGeneration(int generation)
        {
            if (generation > LastSeenGeneration) LastSeenGeneration = generation;
        }

        /// <summary>Mutes every member until a line of the generation the server opens for this press.</summary>
        public void OnPress(IEnumerable<string> memberships)
        {
            // A press with no answer and no line of its generation yet may never have reached the conversation
            // either, so it is undone together with this one.
            _barIsLowerBound = _mutedByPress != null && LastSeenGeneration < _muteUntilGeneration;
            if (!_barIsLowerBound)
            {
                _muteUntilBeforePress = _muteUntilGeneration;
                _mutedByPress = new List<string>();
            }

            _muteUntilGeneration = LastSeenGeneration + 1;
            foreach (string membership in memberships)
                if (!string.IsNullOrEmpty(membership) && _muted.Add(membership))
                    _mutedByPress.Add(membership);
        }

        /// <summary>
        ///     The server took the newest press and stepped to <paramref name="generation" />, so only lines of that
        ///     generation unmute. The press counted from the newest generation seen, which lags when the player
        ///     presses again before the previous press's lines arrive. With no generation the press is only settled.
        /// </summary>
        public void ConfirmPress(int? generation)
        {
            _mutedByPress = null;
            _barIsLowerBound = false;
            if (!generation.HasValue) return;

            ObserveGeneration(generation.Value);
            if (generation.Value > _muteUntilGeneration) _muteUntilGeneration = generation.Value;
        }

        /// <summary>
        ///     The server took a press older than the unsettled newest one and stepped to
        ///     <paramref name="generation" />: the newest press can only open a later generation, and undoing it now
        ///     returns to this one.
        /// </summary>
        public void AcceptEarlierPress(int generation)
        {
            ObserveGeneration(generation);
            if (_mutedByPress == null) return;

            if (generation > _muteUntilBeforePress) _muteUntilBeforePress = generation;
            if (generation >= _muteUntilGeneration) _muteUntilGeneration = generation + 1;
            _barIsLowerBound = false;
        }

        /// <summary>
        ///     Undoes the unsettled presses, which never reached the conversation: the bar from before the first of
        ///     them returns and the members they muted are let go. Nothing changes once a line of the newest press's
        ///     generation has been seen, because then the server did step a press.
        /// </summary>
        /// <returns>The members to let play again.</returns>
        public IReadOnlyList<string> UndoPress()
        {
            List<string> mutedByPress = _mutedByPress;
            _mutedByPress = null;
            _barIsLowerBound = false;
            if (mutedByPress == null || LastSeenGeneration >= _muteUntilGeneration) return Array.Empty<string>();

            _muteUntilGeneration = _muteUntilBeforePress;
            var released = new List<string>(mutedByPress.Count);
            foreach (string membership in mutedByPress)
                if (_muted.Remove(membership))
                    released.Add(membership);
            return released;
        }

        /// <summary>
        ///     Lets every muted member go, for a press whose answer or lines never came: what its mute held back is
        ///     long gone, because the server interrupts everyone at a press. The press is settled, so nothing is left to
        ///     undo; the next press sets its own bar.
        /// </summary>
        /// <returns>The members to let play again.</returns>
        public IReadOnlyList<string> ReleaseAll()
        {
            _mutedByPress = null;
            _barIsLowerBound = false;
            if (_muted.Count == 0) return Array.Empty<string>();

            var released = new List<string>(_muted);
            _muted.Clear();
            return released;
        }

        /// <summary>Whether the line unmutes its speaker; the caller then lets its audio play again.</summary>
        public bool OnLineStarted(string membershipId, int generation)
        {
            ObserveGeneration(generation);
            return !_barIsLowerBound && generation >= _muteUntilGeneration && membershipId != null &&
                   _muted.Remove(membershipId);
        }

        public bool IsMuted(string membershipId) => membershipId != null && _muted.Contains(membershipId);
    }
}
