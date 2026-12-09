using LogLevel = Convai.Domain.Logging.LogLevel;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Components;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Utilities;
using UnityEngine;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
        private readonly ConversationRoutingMicrophoneGate _conversationRoutingMicrophoneGate = new();
        private readonly ConversationTargetCommandTracker _conversationTargetCommandTracker = new();
        private readonly List<CanonicalConversationTargetNotification> _deferredCanonicalTargetNotifications = new();
        private readonly Dictionary<int, int> _targetRoutingMicrophoneGenerations = new();
        private MultiCharacterRoomSession _observedConversationTargetSession;
        private bool _suppressAutomaticMicrophoneStartForValidation;
        private bool _playerSpeechHoldsDetached;
        private int _playerSpeechHoldThreadId;

        internal event Action<MultiCharacterRoomSession, CharacterRoomMembership, CharacterRoomMembership>
            CanonicalConversationTargetReconciled;

        /// <summary>
        ///     Raised on the main thread when the player's speech becomes held or the last hold is
        ///     released. Nested holds do not raise it; only the transition between none and some.
        /// </summary>
        internal event Action<bool> PlayerSpeechHeldChanged;

        internal bool IsConversationTargetRoutingInFlight => _conversationTargetCommandTracker.IsInFlight;

        internal ConvaiCharacter PendingConversationTarget => _conversationTargetCommandTracker.Pending;

        /// <summary>
        ///     Drains the authored microphone and replaces its factory for an explicit validation run.
        ///     This keeps prerecorded test audio on the normal room audio and LiveKit publication path.
        /// </summary>
        internal IConvaiOperation<Unit> SetValidationMicrophoneSourceFactoryAsync(
            IMicrophoneSourceFactory factory,
            CancellationToken cancellationToken = default)
        {
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            return ConvaiOperation<Unit>.FromTask(
                SetValidationMicrophoneSourceFactoryAsyncCore(factory, cancellationToken));
        }

        private async Task<Unit> SetValidationMicrophoneSourceFactoryAsyncCore(
            IMicrophoneSourceFactory factory,
            CancellationToken cancellationToken)
        {
            SuppressAutomaticMicrophoneStartForValidation();

            // StopListeningAsync serializes behind any auto-start publish already holding the
            // audio gate. Only install the fixture after that publish has fully unpublished and
            // released its source, otherwise the in-flight operation can consume the fixture.
            await StopListeningAsync(cancellationToken).AsTask();
            _microphoneSourceFactory = factory;
            return Unit.Value;
        }

        /// <summary>
        ///     Prevents an authored auto-start request from racing an explicit validation publish.
        ///     The test still drains any publish already in flight before installing its fixture factory.
        /// </summary>
        internal void SuppressAutomaticMicrophoneStartForValidation()
        {
            _suppressAutomaticMicrophoneStartForValidation = true;
            ResetAutoStartMicrophoneState();
        }

        /// <summary>
        ///     True while at least one <see cref="HoldPlayerSpeech" /> handle has not been disposed.
        /// </summary>
        internal bool IsPlayerSpeechHeld => _conversationRoutingMicrophoneGate.IsPlayerSpeechHeld;

        /// <summary>Configured native processing stages, or null for a provider without capability reporting.</summary>
        public bool? MicrophoneAudioProcessingEnabled => _roomAudioRuntimeAdapter?.MicrophoneProcessing?.AudioProcessingEnabled;

        /// <summary>Successful processing for the current native capture format; false until verified.</summary>
        public bool? IsMicrophoneAudioProcessingAvailable => _roomAudioRuntimeAdapter?.MicrophoneProcessing?.IsAudioProcessingAvailable;

        /// <summary>Native AEC readiness for the current capture generation; it is not an acoustic quality measurement.</summary>
        public bool? IsMicrophoneAcousticEchoCancellationActive => _roomAudioRuntimeAdapter?.MicrophoneProcessing?.IsAcousticEchoCancellationActive;

        internal void SetMicMuted(bool mute)
        {
            if (_logger?.IsEnabled(LogLevel.Debug) == true)
                _logger?.Debug($"SetMicMuted called: mute={mute}");
            _conversationRoutingMicrophoneGate.SetUserMuted(mute, ApplyEffectiveMicMute);
        }

        /// <summary>
        ///     Keeps the player's voice out of the conversation until the returned handle is
        ///     disposed, without touching the player's own mute choice.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         An application that speaks first, for example a character delivering a greeting or
        ///         a scripted line the player is meant to hear out, needs the microphone closed for the
        ///         duration without pretending the player asked for it: a mute button would flip, and
        ///         the next unmute would forget what the player actually wanted. A hold sits above that
        ///         choice. While it exists the transport microphone stays muted in both Hands Free and
        ///         Push To Talk, push-to-talk presses are refused before anything is sent, and
        ///         <see cref="SetMicMuted" /> only records intent. Releasing the last hold applies
        ///         whatever would be in force without it.
        ///     </para>
        ///     <para>
        ///         Taking a hold during a live push-to-talk press ends that press the way a conversation
        ///         target change does: what the player has said so far is released as their turn.
        ///     </para>
        ///     <para>
        ///         Holds nest, so overlapping callers each dispose their own handle. They persist
        ///         across reconnects, because the reason for the hold does not end when the room
        ///         does. Disposing is idempotent and safe after this manager has been destroyed.
        ///         Call from the main thread; a handle disposed elsewhere is released on the main
        ///         thread when the scheduler is available.
        ///     </para>
        /// </remarks>
        /// <returns>A handle whose disposal releases this hold.</returns>
        internal IDisposable HoldPlayerSpeech()
        {
            // A live push-to-talk press cannot end normally once presses are refused, so close it
            // the way a route change does: local capture first, then an authoritative stop so the
            // service is not left listening to a turn nobody will finish.
            if (!IsPlayerSpeechHeld)
                PushToTalk.PrepareControllersForPlayerSpeechHold();

            // Awake records the main thread; a manager that was never started (edit-mode tooling)
            // takes the first hold's thread instead. Never the latest hold's, or one hold taken
            // elsewhere would make every main-thread release look off-thread.
            if (_playerSpeechHoldThreadId == 0)
                _playerSpeechHoldThreadId = Thread.CurrentThread.ManagedThreadId;
            bool transitioned = _conversationRoutingMicrophoneGate.BeginPlayerSpeechHold(
                IsMicMuted,
                ApplyEffectiveMicMute);
            if (transitioned)
            {
                if (_logger?.IsEnabled(LogLevel.Debug) == true)
                    _logger?.Debug("Player speech held.", Convai.Domain.Logging.LogCategory.Audio);
                RaisePlayerSpeechHeldChanged(true);
            }

            return new PlayerSpeechHold(this);
        }

        private void ReleasePlayerSpeechHold()
        {
            // Holds are taken on the main thread; a handle disposed from a task continuation is
            // moved back there so the transport and the event see one thread. The scheduler's
            // accessor creates it on demand, which is only legal on the main thread, so it is
            // consulted solely from the thread that needs it and failure falls back to inline.
            // The posted release does not ask again: had it re-checked the thread, a mismatch would
            // post it once more, and on the main thread the scheduler runs it inline, so it recursed.
            if (Thread.CurrentThread.ManagedThreadId != _playerSpeechHoldThreadId)
            {
                try
                {
                    if (UnityScheduler.Post(ReleasePlayerSpeechHoldHere))
                        return;
                }
                catch (Exception exception)
                {
                    if (_logger?.IsEnabled(LogLevel.Warning) == true)
                        _logger?.Warning(
                            $"Player speech hold released off the main thread: {exception.Message}",
                            Convai.Domain.Logging.LogCategory.Audio);
                }
            }

            ReleasePlayerSpeechHoldHere();
        }

        private void ReleasePlayerSpeechHoldHere()
        {
            // After destruction there is no transport to restore and nobody left to notify; the
            // count still drops so a resurrected manager could never inherit a phantom hold.
            bool transitioned = _conversationRoutingMicrophoneGate.EndPlayerSpeechHold(
                _playerSpeechHoldsDetached ? null : ApplyEffectiveMicMute);
            if (!transitioned || _playerSpeechHoldsDetached)
                return;

            if (_logger?.IsEnabled(LogLevel.Debug) == true)
                _logger?.Debug("Player speech released.", Convai.Domain.Logging.LogCategory.Audio);
            RaisePlayerSpeechHeldChanged(false);
        }

        private void RaisePlayerSpeechHeldChanged(bool held) =>
            SafeEventInvoker.Invoke(
                PlayerSpeechHeldChanged,
                held,
                _logger,
                "ConvaiRoomManager.PlayerSpeechHeldChanged",
                Convai.Domain.Logging.LogCategory.Audio);

        /// <summary>
        ///     Re-lands a hold on the transport before the microphone can be published. A new room
        ///     composes a fresh track manager that starts unmuted, and publishing honours that state;
        ///     without this a hold taken before connecting would be silently open for the first
        ///     frames of the next connection.
        /// </summary>
        private void ReassertPlayerSpeechHold()
        {
            if (IsPlayerSpeechHeld)
                ApplyEffectiveMicMute(true);
        }

        private sealed class PlayerSpeechHold : IDisposable
        {
            private ConvaiRoomManager _owner;

            internal PlayerSpeechHold(ConvaiRoomManager owner) => _owner = owner;

            public void Dispose()
            {
                ConvaiRoomManager owner = Interlocked.Exchange(ref _owner, null);
                owner?.ReleasePlayerSpeechHold();
            }
        }

        /// <summary>
        ///     Closes every player-input route for one canonical routing command. This lives below
        ///     the public room APIs so direct set/clear calls and roster handovers cannot bypass it.
        /// </summary>
        private ConversationTargetRoutingLease BeginConversationTargetRouting(
            ConvaiCharacter pendingTarget,
            bool isTargetCommand)
        {
            ObserveConversationTargetSession(CurrentMultiCharacterSession);
            // A transport send can still fail, so preserve the current character-turn guard until
            // an authoritative response actually moves the route. Capture itself still closes now.
            PushToTalk.PrepareControllersForConversationTargetRouting(
                preservesCurrentTurnBoundary: true);
            int targetGeneration = _conversationTargetCommandTracker.Begin(pendingTarget);
            int microphoneGeneration;
            try
            {
                microphoneGeneration = _conversationRoutingMicrophoneGate.Begin(
                    shouldSuppress: true,
                    IsMicMuted,
                    ApplyEffectiveMicMute);
            }
            catch
            {
                _conversationTargetCommandTracker.Complete(targetGeneration);
                throw;
            }
            if (isTargetCommand)
                _targetRoutingMicrophoneGenerations[targetGeneration] = microphoneGeneration;
            return new ConversationTargetRoutingLease(() =>
            {
                CompleteConversationTargetRouting(targetGeneration, microphoneGeneration);
            }, () =>
            {
                _deferredCanonicalTargetNotifications.Clear();
                _targetRoutingMicrophoneGenerations.Clear();
                _conversationTargetCommandTracker.Reset();
                _conversationRoutingMicrophoneGate.AbortForConnectionRecovery(ApplyEffectiveMicMute);
            }, () => CompleteAuthoritativeTargetRoutingThrough(targetGeneration));
        }

        private void CompleteConversationTargetRouting(int targetGeneration, int microphoneGeneration)
        {
            _targetRoutingMicrophoneGenerations.Remove(targetGeneration);
            _conversationTargetCommandTracker.Complete(targetGeneration);
            _conversationRoutingMicrophoneGate.Complete(
                microphoneGeneration,
                ApplyEffectiveMicMute);
            FlushCanonicalConversationTargetNotifications();
        }

        /// <summary>
        ///     A target response is a complete authoritative route, so it retires older target
        ///     commands that can no longer apply. Roster leases are deliberately absent from this
        ///     map because their command-correlated add/remove deltas are not superseded by a route.
        /// </summary>
        private void CompleteAuthoritativeTargetRoutingThrough(int targetGeneration)
        {
            var completed = new List<KeyValuePair<int, int>>();
            foreach (KeyValuePair<int, int> entry in _targetRoutingMicrophoneGenerations)
                if (entry.Key <= targetGeneration)
                    completed.Add(entry);

            for (int i = 0; i < completed.Count; i++)
            {
                KeyValuePair<int, int> entry = completed[i];
                _targetRoutingMicrophoneGenerations.Remove(entry.Key);
                _conversationTargetCommandTracker.Complete(entry.Key);
                _conversationRoutingMicrophoneGate.Complete(entry.Value, ApplyEffectiveMicMute);
            }
            FlushCanonicalConversationTargetNotifications();
        }

        private void ResetConversationTargetRoutingState()
        {
            ObserveConversationTargetSession(null);
            _deferredCanonicalTargetNotifications.Clear();
            _targetRoutingMicrophoneGenerations.Clear();
            _conversationTargetCommandTracker.Reset();
            _conversationRoutingMicrophoneGate.ResetForConnectionBoundary();
        }

        /// <summary>
        ///     Bridges the session's one canonical route stream to high-level manager observers.
        ///     Explicit target commands and roster handovers therefore cannot drift into separate
        ///     event contracts or publish the same acknowledgement twice.
        /// </summary>
        private void ObserveConversationTargetSession(MultiCharacterRoomSession session)
        {
            if (ReferenceEquals(_observedConversationTargetSession, session)) return;

            if (_observedConversationTargetSession != null)
                _observedConversationTargetSession.InteractionTargetChanged -=
                    HandleCanonicalConversationTargetReconciled;
            _observedConversationTargetSession = session;
            if (_observedConversationTargetSession != null)
                _observedConversationTargetSession.InteractionTargetChanged +=
                    HandleCanonicalConversationTargetReconciled;
        }

        private void HandleCanonicalConversationTargetReconciled(
            CharacterRoomMembership previous,
            CharacterRoomMembership current)
        {
            MultiCharacterRoomSession session = _observedConversationTargetSession;
            if (!ReferenceEquals(CurrentMultiCharacterSession, session)) return;
            if (!ReferenceEquals(previous, current))
                PushToTalk.CommitControllersForConversationTargetChange();
            if (session.IsApplyingTargetCommandResponse)
                return;
            if (_conversationTargetCommandTracker.IsInFlight)
            {
                _deferredCanonicalTargetNotifications.Add(
                    new CanonicalConversationTargetNotification(session, previous, current));
                return;
            }

            CanonicalConversationTargetReconciled?.Invoke(session, previous, current);
        }

        /// <summary>
        ///     Publishes one terminal confirmation per target command after its routing lease has
        ///     released. Session transition batching remains free to coalesce roster/lifecycle
        ///     moves, while two Requested commands still receive two terminal outcomes.
        /// </summary>
        internal async System.Threading.Tasks.Task<InteractionTargetResult> ObserveCanonicalTargetCommandAsync(
            MultiCharacterRoomSession session,
            System.Threading.Tasks.Task<InteractionTargetResult> canonicalOutcome)
        {
            try
            {
                InteractionTargetResult result = await canonicalOutcome;
                if (!ReferenceEquals(CurrentMultiCharacterSession, session)) return result;

                CharacterRoomMembership canonical = session.FindByMembershipId(session.ActiveMembershipId);
                CharacterRoomMembership previous =
                    string.Equals(
                        result.ActiveMembershipId,
                        session.ActiveMembershipId,
                        StringComparison.Ordinal)
                        ? session.FindByMembershipId(result.PreviousMembershipId)
                        : canonical;
                CanonicalConversationTargetReconciled?.Invoke(session, previous, canonical);
                return result;
            }
            catch (InteractionTargetCommandException exception)
            {
                if (exception.CanonicalChanged &&
                    ReferenceEquals(CurrentMultiCharacterSession, session))
                {
                    CharacterRoomMembership canonical = session.FindByMembershipId(session.ActiveMembershipId);
                    CanonicalConversationTargetReconciled?.Invoke(session, canonical, canonical);
                }
                throw;
            }
            catch
            {
                // Failure phases belong to ConvaiManager's operation observer; direct room APIs
                // intentionally expose their fault through the returned operation instead.
                throw;
            }
        }

        private void FlushCanonicalConversationTargetNotifications()
        {
            if (_conversationTargetCommandTracker.IsInFlight ||
                _deferredCanonicalTargetNotifications.Count == 0)
                return;

            CanonicalConversationTargetNotification[] pending =
                _deferredCanonicalTargetNotifications.ToArray();
            _deferredCanonicalTargetNotifications.Clear();
            MultiCharacterRoomSession currentSession = CurrentMultiCharacterSession;
            CharacterRoomMembership canonical = currentSession?.FindByMembershipId(
                currentSession.ActiveMembershipId);
            CharacterRoomMembership previous = canonical;
            for (int i = 0; i < pending.Length; i++)
            {
                CanonicalConversationTargetNotification notification = pending[i];
                if (!ReferenceEquals(currentSession, notification.Session)) continue;
                previous = notification.Previous;
                break;
            }

            // Several roster/lifecycle transitions can apply before their main-thread continuations
            // run. Emit one coalesced fact for the final canonical route. Explicit target commands
            // use their command task above, preserving one terminal outcome per request.
            if (currentSession != null)
                CanonicalConversationTargetReconciled?.Invoke(currentSession, previous, canonical);
        }

        private readonly struct CanonicalConversationTargetNotification
        {
            internal CanonicalConversationTargetNotification(
                MultiCharacterRoomSession session,
                CharacterRoomMembership previous,
                CharacterRoomMembership current)
            {
                Session = session;
                Previous = previous;
                Current = current;
            }

            internal MultiCharacterRoomSession Session { get; }
            internal CharacterRoomMembership Previous { get; }
            internal CharacterRoomMembership Current { get; }
        }

        private void ApplyEffectiveMicMute(bool muted) => _audioRuntime?.SetMicMuted(muted);

        private Func<bool> _microphoneAccessGateProvider;

        /// <summary>
        ///     Raised on the main thread when <see cref="IsMicrophoneAllowed" /> changes: after
        ///     <see cref="SetMicrophoneAllowed" />, and when a session starts or ends with a different value.
        /// </summary>
        internal event Action<bool> MicrophoneAllowedChanged;

        /// <summary>
        ///     Whether the session may open the local microphone. While false the session is text-only:
        ///     the SDK does not open or publish the microphone, and typed messages and the character's
        ///     replies work as usual.
        /// </summary>
        /// <remarks>
        ///     During a session this is its <see cref="LocalAudioPolicy.AllowMicrophone" />, or what
        ///     <see cref="SetMicrophoneAllowed" /> last chose for it. With no session it is what the next
        ///     one starts with: a choice already made for it, otherwise the configured policy. Connect
        ///     options that carry their own turn-taking settings are only known once that session starts.
        /// </remarks>
        internal bool IsMicrophoneAllowed => _roomConnectionRuntimeAdapter?.IsMicrophoneAllowed ??
            (_turnTakingOptions?.LocalAudioPolicy?.AllowMicrophone ?? true);

        /// <summary>
        ///     Allows or forbids the microphone for one session, without reconnecting.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Forbidding makes the session text-only: a held push-to-talk press ends the way it does
        ///         under <see cref="HoldPlayerSpeech" />, listening stops and the microphone is unpublished.
        ///         Until it is allowed again a push-to-talk press is refused and
        ///         <see cref="StartListeningAsync" /> fails with
        ///         <see cref="Convai.Domain.Errors.SessionErrorCodes.AudioMicNotAllowed" /> without opening anything; switching
        ///         the input mode still works and is remembered.
        ///     </para>
        ///     <para>
        ///         Allowing opens the microphone the way connecting would have for the current input mode,
        ///         once the character can hear it: Hands Free listens, Push To Talk prewarms muted or waits
        ///         for the first press. Opening the microphone is what makes a browser, or a platform that has
        ///         not been asked yet, show its permission prompt, so allow it when the player has agreed to
        ///         use the microphone.
        ///     </para>
        ///     <para>
        ///         The choice belongs to one session: the current one, or the next to start when none exists,
        ///         where it wins over that session's policy and connect options. It is dropped when that
        ///         session ends, however it ends: a disconnect, a dropped room, or a connect that fails after
        ///         its options were resolved. The session after it, including one a retry or a reconnect
        ///         starts, begins from its own <see cref="LocalAudioPolicy.AllowMicrophone" /> again. An
        ///         application that must stay text-only passes that policy with every connect, or sets the
        ///         choice again from <see cref="MicrophoneAllowedChanged" />. A connect that fails before its
        ///         options are resolved (no credentials, no character) has started no session and keeps the
        ///         choice. Call from the main thread.
        ///     </para>
        /// </remarks>
        /// <param name="allowed">True to let the session open the microphone, false to make it text-only.</param>
        internal void SetMicrophoneAllowed(bool allowed)
        {
            bool previous = IsMicrophoneAllowed;
            ConnectionRuntime.SetMicrophoneAllowed(allowed);
            if (previous == allowed)
                return;

            if (_logger?.IsEnabled(LogLevel.Debug) == true)
                _logger?.Debug(
                    allowed ? "Microphone allowed for the session." : "Microphone forbidden: the session is text-only.",
                    Convai.Domain.Logging.LogCategory.Audio);

            // Whatever automatic start was pending or done belonged to the previous answer.
            ResetAutoStartMicrophoneState();
            try
            {
                PushToTalk.PrepareControllersForMicrophoneAllowedChange();
            }
            catch (Exception exception)
            {
                // A controller that fails must not keep the microphone of a session that is now text-only
                // open, or leave the change unannounced.
                if (_logger?.IsEnabled(LogLevel.Warning) == true)
                    _logger?.Warning(
                        $"Push-to-talk could not follow the microphone change: {exception.Message}",
                        Convai.Domain.Logging.LogCategory.Audio);
            }

            if (allowed)
            {
                if (IsConnected)
                    RequestAutoStartMicrophone("microphone-allowed");
            }
            else
            {
                // Nothing is going to open the microphone, so the voice-processing switch begun for it
                // must not hold the device's communication mode.
                ReleaseVoiceProcessingPreparation();
                CloseMicrophoneForTextOnlySessionAsync().Forget("Closing the microphone for a text-only session");
            }

            RaiseMicrophoneAllowedChanged(allowed);
        }

        /// <summary>
        ///     Stops listening and unpublishes the microphone of a session that became text-only.
        /// </summary>
        /// <remarks>
        ///     A correlated push-to-talk press that was held is being released as the player's turn, and that
        ///     release drains the capture it ends. Stopping before the drain would take the source from under
        ///     it and leave push-to-talk in an error only a reconnect clears, so the release finishes first.
        /// </remarks>
        private async Task CloseMicrophoneForTextOnlySessionAsync()
        {
            // The release reports its own failures through PttState; this await does not throw for them.
            if (PushToTalk.HasPendingPttRelease)
            {
                await PushToTalk.ReleasePttCaptureAsync();
                // The release can wait seconds for its commit. A microphone that was allowed again in the
                // meantime has been reopened for the session and must stay open.
                if (CurrentResolvedTurnTakingOptions.MicrophoneAllowed)
                    return;
            }

            await StopListeningAsync().AsTask();

            // In a browser stopping only mutes the shared publication; the WebGL transport releases the capture.
            if (_transportProvider is Convai.Runtime.Networking.Transport.IMicrophoneAccessGate gate)
                await gate.CloseTransportMicrophoneAsync();
        }

        private void RaiseMicrophoneAllowedChanged(bool allowed) =>
            SafeEventInvoker.Invoke(
                MicrophoneAllowedChanged,
                allowed,
                _logger,
                "ConvaiRoomManager.MicrophoneAllowedChanged",
                Convai.Domain.Logging.LogCategory.Audio);

        /// <summary>
        ///     Lets the transports this room's provider creates ask before they open the microphone
        ///     themselves, which on WebGL is a browser permission prompt.
        /// </summary>
        private void AttachMicrophoneAccessGate()
        {
            if (_transportProvider is not Convai.Runtime.Networking.Transport.IMicrophoneAccessGate gate)
                return;

            _microphoneAccessGateProvider ??= () => IsMicrophoneAllowed;
            gate.MicrophoneAllowedProvider = _microphoneAccessGateProvider;
        }

        private void DetachMicrophoneAccessGate()
        {
            // Only when it is still this room's: another room may have taken the provider over since.
            if (_transportProvider is Convai.Runtime.Networking.Transport.IMicrophoneAccessGate gate &&
                _microphoneAccessGateProvider != null &&
                ReferenceEquals(gate.MicrophoneAllowedProvider, _microphoneAccessGateProvider))
                gate.MicrophoneAllowedProvider = null;
        }

        internal IConvaiOperation<Unit> StartListeningAsync(CancellationToken cancellationToken = default) =>
            StartListeningCoreAsync(
                restoreUserMute: true,
                cancellationToken: cancellationToken);

        private IConvaiOperation<Unit> StartListeningCoreAsync(
            bool restoreUserMute,
            CancellationToken cancellationToken = default)
        {
            // Transport and session readiness can arrive separately. Restore the saved mute before
            // capture starts on the new transport, without waiting for the Connected notification.
            if (restoreUserMute && IsConnected &&
                CurrentState is SessionState.Connecting or SessionState.Reconnecting or SessionState.Connected)
                _conversationRoutingMicrophoneGate.RestoreUserMuteAfterConnectionBoundary(
                    ApplyEffectiveMicMute);
            ReassertPlayerSpeechHold();
            return _audioRuntime == null
                ? ConvaiOperation<Unit>.Succeeded(Unit.Value)
                : ConvaiOperation<Unit>.FromTask(SetListeningAsync(_audioRuntime, true, cancellationToken));
        }

        internal IConvaiOperation<Unit> StopListeningAsync(CancellationToken cancellationToken = default) =>
            _audioRuntime == null
                ? ConvaiOperation<Unit>.Succeeded(Unit.Value)
                : ConvaiOperation<Unit>.FromTask(SetListeningAsync(_audioRuntime, false, cancellationToken));

        private async Task<Unit> SetListeningAsync(
            IRoomAudioRuntimeAdapter audioRuntime,
            bool listening,
            CancellationToken cancellationToken)
        {
            if (listening)
                await audioRuntime.StartListeningAsync(cancellationToken);
            else
                await audioRuntime.StopListeningAsync(cancellationToken);

            // A start or stop that finishes after the room was recomposed belongs to the old room.
            if (ReferenceEquals(audioRuntime, _audioRuntime))
                IsListening = listening;
            return Unit.Value;
        }

        internal bool SetCharacterMuted(string characterId, bool muted) =>
            !string.IsNullOrEmpty(characterId) &&
            (_audioRuntime?.SetCharacterMuted(characterId, muted) ?? false);

        internal bool IsCharacterMuted(string characterId) =>
            !string.IsNullOrEmpty(characterId) && (_audioRuntime?.IsCharacterMuted(characterId) ?? false);

        internal bool SetRemoteAudioEnabled(string characterId, bool enabled)
        {
            if (string.IsNullOrEmpty(characterId) || _remoteAudioPreferences == null)
                return false;

            if (!AgentRegistry.TryGetCharacter(characterId, out IConvaiCharacterAgent character))
                return false;

            _remoteAudioPreferences.SetRemoteAudioEnabled(character.CharacterId, enabled);
            _convaiRoomController?.ApplyRemoteAudioPreference(characterId, enabled);
            return true;
        }

        internal bool IsRemoteAudioEnabled(string characterId)
        {
            if (string.IsNullOrEmpty(characterId) || _remoteAudioPreferences == null)
                return false;

            return AgentRegistry.TryGetCharacter(characterId, out IConvaiCharacterAgent character) &&
                   _remoteAudioPreferences.IsRemoteAudioEnabled(character.CharacterId);
        }

        internal bool BindParticipantAudioOutput(string participantIdentity, AudioSource audioSource) =>
            _audioTrackManager?.BindParticipantAudioOutput(participantIdentity, audioSource) ?? false;

        internal bool SetParticipantAudioEnabled(string participantIdentity, bool enabled) =>
            _audioTrackManager?.SetParticipantAudioEnabled(participantIdentity, enabled) ?? false;

        internal bool ToggleMicMute()
        {
            bool newState = !_conversationRoutingMicrophoneGate.ResolveUserMuted(IsMicMuted);
            SetMicMuted(newState);
            return newState;
        }

        bool IConvaiRoomAudioService.IsMicMuted => IsMicMuted;
        bool IConvaiRoomAudioService.RequiresUserGestureForAudio => RequiresUserGestureForAudio;
        bool IConvaiRoomAudioService.IsAudioPlaybackActive => IsAudioPlaybackActive;
        bool IConvaiRoomAudioService.CanEnableAudioPlayback => CanEnableAudioPlayback;
        bool IConvaiRoomAudioService.IsPlayerSpeechHeld => IsPlayerSpeechHeld;
        bool IConvaiRoomAudioService.IsMicrophoneAllowed => IsMicrophoneAllowed;
        float IConvaiRoomAudioService.MicrophoneLevel => MicrophoneLevel;
        bool IConvaiRoomAudioService.IsMicrophoneLevelAvailable => IsMicrophoneLevelAvailable;

        event Action<bool> IConvaiRoomAudioService.MicMuteChanged
        {
            add => MicMuteChanged += value;
            remove => MicMuteChanged -= value;
        }

        event Action<string, bool> IConvaiRoomAudioService.RemoteAudioEnabledChanged
        {
            add => RemoteAudioEnabledChanged += value;
            remove => RemoteAudioEnabledChanged -= value;
        }

        event Action<bool> IConvaiRoomAudioService.PlayerSpeechHeldChanged
        {
            add => PlayerSpeechHeldChanged += value;
            remove => PlayerSpeechHeldChanged -= value;
        }

        event Action<bool> IConvaiRoomAudioService.MicrophoneAllowedChanged
        {
            add => MicrophoneAllowedChanged += value;
            remove => MicrophoneAllowedChanged -= value;
        }

        IConvaiOperation<Unit> IConvaiRoomAudioService.StartListeningAsync(CancellationToken cancellationToken) =>
            StartListeningAsync(cancellationToken);

        IConvaiOperation<Unit> IConvaiRoomAudioService.StopListeningAsync(CancellationToken cancellationToken) =>
            StopListeningAsync(cancellationToken);

        void IConvaiRoomAudioService.SetMicMuted(bool muted) => SetMicMuted(muted);
        bool IConvaiRoomAudioService.ToggleMicMute() => ToggleMicMute();
        IDisposable IConvaiRoomAudioService.HoldPlayerSpeech() => HoldPlayerSpeech();
        void IConvaiRoomAudioService.SetMicrophoneAllowed(bool allowed) => SetMicrophoneAllowed(allowed);

        bool IConvaiRoomAudioService.SetCharacterMuted(string characterId, bool muted) =>
            SetCharacterMuted(characterId, muted);

        bool IConvaiRoomAudioService.IsCharacterMuted(string characterId) => IsCharacterMuted(characterId);

        bool IConvaiRoomAudioService.SetRemoteAudioEnabled(string characterId, bool enabled) =>
            SetRemoteAudioEnabled(characterId, enabled);

        bool IConvaiRoomAudioService.IsRemoteAudioEnabled(string characterId) => IsRemoteAudioEnabled(characterId);

        bool IConvaiRoomAudioService.BindParticipantAudioOutput(string participantIdentity, AudioSource audioSource) =>
            BindParticipantAudioOutput(participantIdentity, audioSource);

        bool IConvaiRoomAudioService.SetParticipantAudioEnabled(string participantIdentity, bool enabled) =>
            SetParticipantAudioEnabled(participantIdentity, enabled);

        void IConvaiRoomAudioService.EnableAudioPlayback() => EnableAudioPlayback();
        void IConvaiRoomAudioService.EnableAudioAndStartListening() => EnableAudioAndStartListening();

        bool IConvaiRoomAudioService.TryGetCharacterAudioTimeline(
            string characterId,
            out AudioTimelineSnapshot snapshot)
        {
            snapshot = default;
            return !string.IsNullOrEmpty(characterId) &&
                   _audioTrackManager != null &&
                   _audioTrackManager.TryGetAudioTimeline(characterId, out snapshot);
        }

        bool IConvaiRoomAudioService.TryGetCharacterAudioMediaTimeline(
            string characterId,
            out AudioMediaTimelineSnapshot snapshot)
        {
            snapshot = default;
            return !string.IsNullOrEmpty(characterId) &&
                   _audioTrackManager != null &&
                   _audioTrackManager.TryGetAudioMediaTimeline(characterId, out snapshot);
        }

        bool IConvaiRoomAudioService.IsCharacterAudioLevelAvailable(string characterId) =>
            _audioTrackManager != null && _audioTrackManager.IsAudioOutputLevelAvailable(characterId);

        float IConvaiRoomAudioService.GetCharacterAudioLevel(string characterId) =>
            _audioTrackManager != null ? _audioTrackManager.GetAudioOutputLevel(characterId) : 0f;

        bool IConvaiRoomAudioService.IsCharacterAudioPlaying(string characterId) =>
            _audioTrackManager != null && _audioTrackManager.IsCharacterAudioPlaying(characterId);

        void IConvaiRoomAudioService.SyncAudioOutputVolume(AudioSource audioSource) =>
            _audioTrackManager?.SyncAudioOutputVolume(audioSource);

        private void HandleMicMuteChanged(bool isMuted)
        {
            _eventHub?.Publish(Domain.DomainEvents.Runtime.MicMuteChanged.Create(isMuted));
            SafeEventInvoker.Invoke(
                MicMuteChanged,
                isMuted,
                _logger,
                "ConvaiRoomManager.MicMuteChanged",
                Convai.Domain.Logging.LogCategory.Audio);
        }
    }
}
