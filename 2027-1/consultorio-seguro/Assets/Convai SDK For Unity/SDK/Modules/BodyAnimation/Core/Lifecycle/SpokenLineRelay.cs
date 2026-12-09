using Convai.Runtime.Components;

namespace Convai.Modules.BodyAnimation.Core.Lifecycle
{
    /// <summary>
    ///     Owns the character's spoken-line feed used by referential gestures and
    ///     co-speech timing — the <see cref="ConvaiCharacter.OnSpokenLine" /> subscription (one
    ///     call per line the character speaks), the pending-line lock (written from an arbitrary
    ///     thread, drained on the tick) and the single pending slot.
    /// </summary>
    /// <remarks>
    ///     Independent of the runtime build/rebuild lifecycle by design (mirroring
    ///     <c>GazeReferentialGlances</c>): <see cref="Attach" /> once in <c>OnEnable</c>,
    ///     <see cref="Detach" /> once in <c>OnDisable</c> — a line that arrives before the runtime
    ///     is built is simply queued and dispatched to nothing by the owner (the referential
    ///     director/co-speech planner aren't built yet), never dropped or thrown on.
    /// </remarks>
    internal sealed class SpokenLineRelay
    {
        private readonly object _lock = new();
        private string _pendingLine;

        private ConvaiCharacter _character;
        private bool _characterSubscribed;

        /// <summary>
        ///     The character resolved by <see cref="SetCharacter" /> — used by the controller's
        ///     random seed resolution (<c>CharacterId</c> when present), independent of whether the
        ///     event subscription below ever fires.
        /// </summary>
        internal ConvaiCharacter Character => _character;

        /// <summary>
        ///     Records the character without subscribing yet. Split from <see cref="Attach" /> so
        ///     the controller can resolve <see cref="Character" /> (for its build-time seed) before
        ///     <c>BuildRuntime</c> runs, while the actual event subscription still happens after —
        ///     mirroring the previous ordering exactly.
        /// </summary>
        internal void SetCharacter(ConvaiCharacter character) => _character = character;

        /// <summary>
        ///     Subscribes to the character set via <see cref="SetCharacter" />. Safe to call more
        ///     than once: subscribing twice to the same character is a no-op.
        /// </summary>
        internal void Attach()
        {
            if (_character == null || _characterSubscribed) return;

            _character.OnSpokenLine += QueueLine;
            _characterSubscribed = true;
        }

        /// <summary>Unsubscribes and drops any pending (not-yet-consumed) line.</summary>
        internal void Detach()
        {
            lock (_lock) _pendingLine = null;

            if (_character != null && _characterSubscribed)
            {
                _character.OnSpokenLine -= QueueLine;
                _characterSubscribed = false;
            }
        }

        /// <summary>
        ///     Drains the pending slot (if any). Called once per tick; the caller fans the result
        ///     out to whichever consumers are currently built (referential director, co-speech
        ///     planner) — those references change identity across a set-swap handoff, so the fan-
        ///     out itself stays with the tick rather than this always-alive relay.
        /// </summary>
        internal bool TryConsumePending(out string text)
        {
            lock (_lock)
            {
                text = _pendingLine;
                _pendingLine = null;
            }

            return !string.IsNullOrWhiteSpace(text);
        }

        private void QueueLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (_lock) _pendingLine = line;
        }
    }
}
