using System;
using System.Collections.Generic;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Keeps local audio capture muted while a conversation route is changing without losing
    ///     the mute state the player asked for. It covers hands-free, prewarmed PTT, and direct room
    ///     routing APIs.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Routing commands may overlap, so audio is restored only after every unresolved
    ///         generation has released. User mute requests made while routing is suppressed are
    ///         retained as intent; an unmute request cannot reopen the microphone mid-route.
    ///     </para>
    ///     <para>
    ///         An application can also hold the player's speech outright, for example while a
    ///         character delivers an opening line the player should not be able to talk over. A hold
    ///         is the strongest input to the effective mute: while at least one exists every
    ///         computation below resolves to muted, whatever routing, recovery, or the player's own
    ///         preference would otherwise say. Holds count, so overlapping callers release
    ///         independently, and they deliberately survive connection boundaries because the reason
    ///         for the hold does not end when the transport reconnects.
    ///     </para>
    /// </remarks>
    internal sealed class ConversationRoutingMicrophoneGate
    {
        private int _generation;
        private readonly HashSet<int> _suppressingGenerations = new();
        private bool _isRecoveryMuted;
        // Starts true so the first listening start applies a mute the player chose before connecting.
        private bool _restoreUserMuteAfterConnectionBoundary = true;
        private bool _userMuted;
        private int _playerSpeechHoldCount;

        internal bool IsSuppressing => _suppressingGenerations.Count > 0;

        internal bool IsRecoveryMuted => _isRecoveryMuted;

        internal bool IsUserMuted => _userMuted;

        /// <summary>
        ///     True while at least one player-speech hold has not been released.
        /// </summary>
        internal bool IsPlayerSpeechHeld => _playerSpeechHoldCount > 0;

        /// <summary>
        ///     Returns the player's saved preference rather than a temporary effective mute while
        ///     routing suppression, recovery, or an application hold owns the transport.
        /// </summary>
        internal bool ResolveUserMuted(bool effectiveMuted) =>
            IsPlayerSpeechHeld || IsSuppressing || _isRecoveryMuted || _restoreUserMuteAfterConnectionBoundary
                ? _userMuted
                : effectiveMuted;

        internal int Begin(
            bool shouldSuppress,
            bool isCurrentlyMuted,
            Action<bool> applyEffectiveMute)
        {
            int generation = ++_generation;

            if (!shouldSuppress)
                return generation;

            // The first overlapping command captures the state the player actually had. Later
            // commands see our temporary mute and must not mistake it for a user preference.
            if (!IsSuppressing)
            {
                // Recovery deliberately leaves the transport muted while disconnect starts. Do
                // not mistake that fail-closed mute for a preference if stale code attempts one
                // more route before the connection boundary finishes. A player-speech hold is
                // likewise an effective mute that says nothing about what the player wants.
                if (!_isRecoveryMuted && !_restoreUserMuteAfterConnectionBoundary && !IsPlayerSpeechHeld)
                    _userMuted = isCurrentlyMuted;
                _restoreUserMuteAfterConnectionBoundary = false;
            }

            _suppressingGenerations.Add(generation);
            try
            {
                ApplyEffectiveMute(applyEffectiveMute, true);
            }
            catch
            {
                // Beginning a route is transactional. If transport/event application throws before
                // the caller receives its lease, no later finally can release this generation.
                _suppressingGenerations.Remove(generation);
                try
                {
                    ApplyEffectiveMute(applyEffectiveMute, isCurrentlyMuted);
                }
                catch
                {
                    // Preserve the original failure; routing state is already rolled back.
                }
                throw;
            }
            return generation;
        }

        internal void SetUserMuted(bool muted, Action<bool> applyEffectiveMute)
        {
            _userMuted = muted;
            ApplyEffectiveMute(applyEffectiveMute, IsSuppressing || _isRecoveryMuted || muted);
        }

        internal void Complete(int generation, Action<bool> applyEffectiveMute)
        {
            if (!_suppressingGenerations.Remove(generation)) return;
            if (IsSuppressing) return;

            ApplyEffectiveMute(applyEffectiveMute, _isRecoveryMuted || _userMuted);
        }

        /// <summary>
        ///     Adds one player-speech hold and closes the microphone if this is the first. Returns
        ///     true when the transport moved from unheld to held, so the owner can announce it once.
        /// </summary>
        /// <remarks>
        ///     The first hold captures the player's preference the same way the first routing
        ///     command does, so a release restores what the player had rather than a stale value.
        ///     While routing, recovery, or a pending connection-boundary restore already own the
        ///     effective mute, the saved preference is already the truth and is left alone.
        /// </remarks>
        internal bool BeginPlayerSpeechHold(bool isCurrentlyMuted, Action<bool> applyEffectiveMute)
        {
            if (IsPlayerSpeechHeld)
            {
                _playerSpeechHoldCount++;
                return false;
            }

            if (!IsSuppressing && !_isRecoveryMuted && !_restoreUserMuteAfterConnectionBoundary)
                _userMuted = isCurrentlyMuted;

            _playerSpeechHoldCount = 1;
            try
            {
                applyEffectiveMute?.Invoke(true);
            }
            catch
            {
                // Same contract as Begin: a hold whose mute never landed must not exist, or the
                // caller's dispose would later restore a state the transport never left.
                _playerSpeechHoldCount = 0;
                try
                {
                    ApplyEffectiveMute(applyEffectiveMute, isCurrentlyMuted);
                }
                catch
                {
                    // Preserve the original failure; hold state is already rolled back.
                }
                throw;
            }
            return true;
        }

        /// <summary>
        ///     Releases one player-speech hold. When it was the last, the transport receives exactly
        ///     the mute that would be in force had no hold existed. Returns true on that transition.
        /// </summary>
        internal bool EndPlayerSpeechHold(Action<bool> applyEffectiveMute)
        {
            if (!IsPlayerSpeechHeld) return false;

            _playerSpeechHoldCount--;
            if (IsPlayerSpeechHeld) return false;

            // A pending connection-boundary restore means teardown's fail-closed mute is still the
            // right answer; startup reapplies the saved preference when capture is safe again.
            applyEffectiveMute?.Invoke(
                IsSuppressing || _isRecoveryMuted || _restoreUserMuteAfterConnectionBoundary || _userMuted);
            return true;
        }

        /// <summary>
        ///     Releases a routing generation after an ambiguous room has been retired, but leaves
        ///     the effective microphone muted while transport teardown runs.
        /// </summary>
        internal void AbortForConnectionRecovery(Action<bool> applyEffectiveMute)
        {
            // Room recovery retires every target command in this connection, including a newer
            // overlapping generation. Invalidate them all before the lease that discovered the
            // ambiguity releases; a generation-specific completion could otherwise leave the
            // newest route able to restore audio during disconnect.
            _generation++;
            _suppressingGenerations.Clear();
            _isRecoveryMuted = true;
            _restoreUserMuteAfterConnectionBoundary = true;
            applyEffectiveMute?.Invoke(true);
        }

        /// <summary>
        ///     Reapplies the player's saved preference when microphone startup is safe in the next
        ///     connection. Until this point teardown's effective mute remains in place.
        /// </summary>
        internal void RestoreUserMuteAfterConnectionBoundary(Action<bool> applyEffectiveMute)
        {
            if (!_restoreUserMuteAfterConnectionBoundary) return;

            _restoreUserMuteAfterConnectionBoundary = false;
            ApplyEffectiveMute(applyEffectiveMute, _userMuted);
        }

        /// <summary>
        ///     Consumes connection-boundary restoration when startup intentionally owns the
        ///     effective mute (for example prewarmed push-to-talk). The first user toggle should
        ///     then be based on that effective policy mute, not the previous connection's intent.
        /// </summary>
        internal void AcceptPolicyMuteAfterConnectionBoundary()
        {
            _restoreUserMuteAfterConnectionBoundary = false;

            // Unheld, the policy mute lands on the transport and the next toggle reads it from
            // there. Held, the transport is already muted for another reason, so the only place the
            // policy can survive until the hold releases is the saved preference.
            if (IsPlayerSpeechHeld)
                _userMuted = true;
        }

        /// <summary>
        ///     Clears connection-only suppression without changing the effective transport state.
        ///     The player's saved mute preference and any player-speech holds are retained for the
        ///     next room.
        /// </summary>
        internal void ResetForConnectionBoundary()
        {
            _generation++;
            _suppressingGenerations.Clear();
            _isRecoveryMuted = false;
            _restoreUserMuteAfterConnectionBoundary = true;
        }

        private void ApplyEffectiveMute(Action<bool> applyEffectiveMute, bool muted) =>
            applyEffectiveMute?.Invoke(IsPlayerSpeechHeld || muted);
    }
}
