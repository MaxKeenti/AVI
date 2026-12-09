using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Protocol;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Runtime.Core.Async;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.Room
{
    internal sealed class RoomPushToTalk
    {
        private readonly RoomPttHost _host;

        internal RoomPushToTalk(RoomPttHost host, Func<int, CancellationToken, Task> delay = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _delay = delay;
        }

        private PttReleaseCoordinator _pttRelease;
        private RTVIHandler _pttHandler;
        private string _pttCharacterId;
        private SubscriptionToken _pttSpeechToken, _pttCompletionToken, _pttToolCallToken;
        private SubscriptionToken _pttNoResponseToken, _pttModerationToken, _pttSessionErrorToken;

        public PttState PttState => _pttRelease?.State ?? PttState.Idle;
        public string PttReleaseId => _pttRelease?.ReleaseId ?? string.Empty;
        public string PttError => _pttRelease?.Error ?? string.Empty;
        // Why the last press was refused before reaching the coordinator, so the controller can report it.
        internal string PttRefusalReason { get; private set; } = string.Empty;
        public PttCommitResult LastPttCommitResult => _pttRelease?.LastResult;
        public event Action<PttState> PttStateChanged;
        public event Action<PttCommitResult> PttCommitCompleted;
        internal bool HasPendingPttRelease => _pttRelease?.IsBusy == true;
        // The clock of the press coordinator's timers, the release tail among them; null uses real time.
        private readonly Func<int, CancellationToken, Task> _delay;

        private void PrepareExplicitPttCapture()
        {
            if (!_host.Policy.EnableAcousticEchoCancellation ||
                _host.Audio?.MicrophoneProcessing?.IsAcousticEchoCancellationActive == true) return;
            _host.BargeIn?.BeginExplicitCaptureProtection();
            _host.Audio?.RefreshMicrophoneEchoSuppression();
        }

        private void CompleteExplicitPttCaptureProtection()
        {
            _host.BargeIn?.EndExplicitCaptureProtection();
            _host.Audio?.RefreshMicrophoneEchoSuppression();
        }

        internal bool BeginPttCapture(string characterId)
        {
            PttRefusalReason = string.Empty;
            if (!_host.TryAdmitCapture(out RTVIHandler handler, out string refusal))
            {
                PttRefusalReason = refusal;
                if (refusal.Length > 0) _host.Logger?.Warning(PttRefusalReason);
                return false;
            }

            if (_pttHandler != handler)
            {
                ResetPttSession();
                _pttHandler = handler;
                handler.PttSessionInvalidated += ResetPttSession;
                PttReleaseCoordinator release = null;
                release = new PttReleaseCoordinator(
                    async (participant, ct) =>
                    {
                        PrepareExplicitPttCapture();
                        handler.BeginPttTurn(participant);
                        await SendPttSttToggleAsync(handler, false, participant, ct, release.ObserveUnmuteAnswer);
                        _host.SetMicMuted(false);
                        // A microphone already published stays published between presses: rebuilding it would
                        // republish the track, which on WebGL is a new browser track that loses the first words.
                        if ((_host.Audio?.CaptureDrain ?? CaptureDrainMode.Untracked) == CaptureDrainMode.Untracked)
                            await _host.StartListeningAsync(ct);
                    },
                    ct => DrainPttCaptureAsync(release, ct),
                    (participant, ct) => SendPttSttToggleAsync(handler, true, participant, ct),
                    (id, participant, ct) => handler.PttCommits.CommitAsync(id, participant, ct),
                    warn: message => _host.Logger?.Warning(message),
                    delay: _delay,
                    serverAnswer: handler.PttServerAnswer);
                _pttRelease = release;
                _pttRelease.StateChanged += state =>
                {
                    if (state == PttState.Error)
                    {
                        _host.SetMicMuted(true);
                        _ = StopPttCaptureAfterFailureAsync();
                        // The controller drops a press that failed, so its release never comes to end it.
                        _host.Group?.AbortPress();
                    }
                    PttStateChanged?.Invoke(state);
                };
                _pttRelease.CommitCompleted += result => PttCommitCompleted?.Invoke(result);
                if (_host.Events != null)
                {
                    _pttSpeechToken = _host.Events.Subscribe<CharacterSpeechStateChanged>(speech =>
                    {
                        if (speech.CharacterId == _pttCharacterId)
                            _pttRelease?.ObserveSpeech(handler.ResolvePttParticipant(speech.CharacterId), speech.TurnId, speech.IsSpeaking);
                    });
                    _pttCompletionToken = _host.Events.Subscribe<CharacterTurnCompleted>(completion =>
                        _pttRelease?.ObserveCompletion(completion));
                    _pttToolCallToken = _host.Events.Subscribe<CharacterToolCallChanged>(toolCall =>
                    {
                        if (toolCall.CharacterId == _pttCharacterId)
                            _pttRelease?.ObserveToolCall(handler.ResolvePttParticipant(toolCall.CharacterId),
                                toolCall.TurnId, toolCall.Stage, toolCall.ToolCallId);
                    });
                    // The server's notices that no answer is coming end the wait with their reason.
                    _pttNoResponseToken = _host.Events.Subscribe<LlmNoResponseReceived>(notice =>
                        _pttRelease?.ObserveOutcome(notice.ParticipantId, "llm_no_response"));
                    _pttModerationToken = _host.Events.Subscribe<ModerationResponseReceived>(moderation =>
                    {
                        if (moderation.WasFlagged) _pttRelease?.ObserveOutcome(moderation.ParticipantId, "moderation_flagged");
                    });
                    // The same error rule as the awaiting-reply wait.
                    _pttSessionErrorToken = _host.Events.Subscribe<SessionError>(error =>
                    {
                        if (AwaitingReplyTracker.EndsReplyWait(error))
                            _pttRelease?.ObserveOutcome(error.ParticipantId, "session_error");
                    });
                }
            }
            _pttCharacterId = characterId;
            GroupConversationSession group = _host.Group;
            if (group != null) return BeginGroupPttCapture(group, handler, characterId);
            return _pttRelease.TryPress(handler.ResolvePttParticipant(characterId),
                _host.Policy.InterruptBotOnPress, () => _host.InterruptBot(),
                _host.Policy.TurnCompletionTimeoutMs,
                _host.Policy.RequireTurnCompletionBeforeNextPress,
                _host.Policy.AllowSpeechStoppedFallbackAfterSpeechStart,
                releaseTailMs: _host.Policy.ReleaseTailMs);
        }

        // A source that can drain reports when its last samples reached the sender, and is then unpublished. Any
        // other source, WebGL's among them, keeps capturing for the release tail, so what is still in flight when
        // the microphone mutes is trailing silence; it stays published for the next press.
        private async Task DrainPttCaptureAsync(PttReleaseCoordinator release, CancellationToken ct)
        {
            if (_host.Audio?.CaptureDrain == CaptureDrainMode.SenderDrain)
                await _host.Audio.StopAndDrainCaptureAsync(ct);
            else
            {
                await release.WaitReleaseTailAsync(ct);
                _host.SetMicMuted(true);
            }
            CompleteExplicitPttCaptureProtection();
        }

        // stt-toggle answers repeat no id and are matched oldest first, so every push-to-talk mute and unmute is
        // tracked: an untracked mute's answer would be taken as the next press's unmute answer. Tracked before the
        // send, which can be answered in-process; a send that fails is untracked.
        private async Task SendPttSttToggleAsync(RTVIHandler handler, bool muted, string participant,
            CancellationToken ct, Action<Task<ServerCommandResult>> observeAnswer = null)
        {
            using var unsent = new CancellationTokenSource();
            Task<ServerCommandResult> answer =
                handler.TrackCommand("stt-toggle", participant, _pttCharacterId, null, null, unsent.Token);
            observeAnswer?.Invoke(answer);
            try
            {
                await handler.SendPttControlAsync(new RTVISttToggle(muted), participant, ct);
            }
            catch
            {
                unsent.Cancel();
                throw;
            }
        }

        // Contract §2.3: everyone is silenced and player-speech-start is sent before stt-toggle opens the input owner.
        // The server chooses who answers, so the press neither interrupts the target nor waits for its answer, and
        // the release is committed under the press id.
        private bool BeginGroupPttCapture(GroupConversationSession group, RTVIHandler handler, string characterId)
        {
            if (!_host.TryAdmitGroupCapture(group, characterId, out string membershipId, out string refusal))
            {
                PttRefusalReason = refusal;
                if (refusal.Length > 0) _host.Logger?.Warning(PttRefusalReason);
                return false;
            }

            // Admission is checked first: the press edge alone makes the server cut off whoever is speaking.
            string participant = handler.ResolvePttParticipant(characterId);
            if (!_pttRelease.CanPress(participant)) return false;

            string pressId = group.BeginPress(membershipId);
            if (pressId == null)
            {
                PttRefusalReason = "Push-to-talk refused: the group conversation has ended.";
                return false;
            }
            if (_pttRelease.TryPress(participant, false, null,
                    _host.Policy.TurnCompletionTimeoutMs,
                    _host.Policy.RequireTurnCompletionBeforeNextPress,
                    _host.Policy.AllowSpeechStoppedFallbackAfterSpeechStart,
                    releaseId: pressId, awaitAnswer: false,
                    releaseTailMs: _host.Policy.ReleaseTailMs))
                return true;

            // The open failed at once, or the press policy refused while a wait from before group mode was open.
            group.AbortPress();
            return false;
        }

        private async Task StopPttCaptureAfterFailureAsync()
        {
            try
            {
                await _host.StopListeningAsync(default);
                CompleteExplicitPttCaptureProtection();
            }
            catch (Exception) { _host.Logger?.Warning("Push To Talk microphone cleanup failed; reconnect to the conversation room."); }
        }

        internal Task<PttCommitResult> ReleasePttCaptureAsync()
        {
            // Contract §2.4: player-speech-end goes out before force-user-stopped-speaking finalizes the transcript.
            _host.Group?.EndPress();
            return _pttRelease?.ReleaseAsync()
                ?? Task.FromException<PttCommitResult>(new InvalidOperationException("No active Push To Talk capture."));
        }

        internal void CompleteGroupPress(string pressId, PttCommitStatus status)
        {
            if (_pttRelease == null || _pttHandler == null ||
                !string.Equals(pressId, _pttRelease.ReleaseId, StringComparison.Ordinal)) return;
            _pttHandler.PttCommits.Complete(pressId, status);
        }

        // The identity of the reply answering this release. Only tests read it, in place of the coordinator.
        internal string AnswerTurnId => _pttRelease?.TurnId;
        internal string ParticipantId => _pttRelease?.ParticipantId;

        internal void ClearCompletedPttTurn()
        {
            if (!HasPendingPttRelease && PttState != PttState.Error) ResetPttSession();
        }

        internal void ResetPttSession()
        {
            _pttRelease?.Dispose();
            _pttRelease = null;
            if (_pttHandler != null)
            {
                _pttHandler.PttSessionInvalidated -= ResetPttSession;
                _pttHandler.ResetPttRequests();
            }
            _pttHandler = null;
            if (_host.Events != null)
            {
                if (_pttSpeechToken != default) _host.Events.Unsubscribe(_pttSpeechToken);
                if (_pttCompletionToken != default) _host.Events.Unsubscribe(_pttCompletionToken);
                if (_pttToolCallToken != default) _host.Events.Unsubscribe(_pttToolCallToken);
                if (_pttNoResponseToken != default) _host.Events.Unsubscribe(_pttNoResponseToken);
                if (_pttModerationToken != default) _host.Events.Unsubscribe(_pttModerationToken);
                if (_pttSessionErrorToken != default) _host.Events.Unsubscribe(_pttSessionErrorToken);
            }
            _pttSpeechToken = _pttCompletionToken = _pttToolCallToken = default;
            _pttNoResponseToken = _pttModerationToken = _pttSessionErrorToken = default;
            PttStateChanged?.Invoke(PttState.Idle);
        }

        internal bool PrepareControllersForModeTransition(
            ResolvedTurnTakingOptions nextResolvedOptions,
            string reason)
        {
            bool prepared = true;
            foreach (IRoomPttController controller in RegisteredControllers())
                prepared &= controller.PrepareForConversationInputModeTransition(nextResolvedOptions, reason);

            return prepared;
        }

        internal bool PrepareControllersForDisconnect() =>
            PrepareControllersForModeTransition(
                _host.Policy,
                "explicit-disconnect");

        internal void PrepareControllersForConversationTargetRouting(
            bool preservesCurrentTurnBoundary) =>
            PrepareControllersForCaptureClose(
                "conversation-target-routing",
                preservesCurrentTurnBoundary,
                "Push-to-talk capture could not close cleanly before conversation routing. " +
                "The microphone remains force-muted for the routing window.");

        /// <summary>
        ///     A player-speech hold is not a route change either: the current character's turn
        ///     guard stays where it is, and the microphone's publication state is untouched.
        /// </summary>
        internal void PrepareControllersForPlayerSpeechHold() =>
            PrepareControllersForCaptureClose(
                "player-speech-hold",
                preservesCurrentTurnBoundary: true,
                "Push-to-talk capture could not close cleanly before the player's speech was held. " +
                "The microphone remains force-muted for the hold.");

        private void PrepareControllersForCaptureClose(
            string reason,
            bool preservesCurrentTurnBoundary,
            string failureWarning)
        {
            if (_host.InputMode != ConversationInputMode.PushToTalk) return;

            bool prepared = true;
            foreach (IRoomPttController controller in RegisteredControllers())
                prepared &= controller.PrepareForConversationTargetRouting(
                    reason,
                    preservesCurrentTurnBoundary);

            if (!prepared)
                _host.Logger?.Warning(failureWarning, LogCategory.SDK);
        }

        /// <summary>
        ///     Forbidding the microphone ends a held press and unpublishes what the controllers had opened;
        ///     allowing it reopens the microphone only where the policy opens it without a press. Either way
        ///     each controller has to learn whether its next press still finds a published microphone.
        /// </summary>
        internal void PrepareControllersForMicrophoneAllowedChange()
        {
            const string reason = "microphone-allowed-changed";
            ResolvedTurnTakingOptions policy = _host.Policy;
            bool prepared = true;
            foreach (IRoomPttController controller in RegisteredControllers())
                prepared &= controller.PrepareForMicrophoneAllowedChange(policy, reason);

            if (!prepared)
                _host.Logger?.Warning(
                    "Push-to-talk capture could not close cleanly when the microphone setting changed. " +
                    "A forbidden microphone is unpublished regardless.",
                    LogCategory.SDK);
        }

        internal void CommitControllersForConversationTargetChange()
        {
            if (_host.InputMode != ConversationInputMode.PushToTalk) return;

            foreach (IRoomPttController controller in RegisteredControllers())
                controller.CommitConversationTargetChange("conversation-target-confirmed");
        }

        internal bool IsUtteranceInProgress
        {
            get
            {
                if (_host.InputMode != ConversationInputMode.PushToTalk) return false;
                foreach (IRoomPttController controller in RegisteredControllers())
                    if (controller.IsCapturingOrFinalizing)
                        return true;
                return false;
            }
        }

        // A controller registers whenever it binds to this room and stays registered while disabled, so a mode
        // switch or disconnect still prepares it.
        private readonly List<IRoomPttController> _controllers = new();

        internal void RegisterController(IRoomPttController controller)
        {
            if (IsControllerAlive(controller) && !_controllers.Contains(controller))
                _controllers.Add(controller);
        }

        internal void UnregisterController(IRoomPttController controller) =>
            _controllers.Remove(controller);

        // A copy, so a controller that registers or unregisters while it is prepared does not break the loop.
        private List<IRoomPttController> RegisteredControllers()
        {
            _controllers.RemoveAll(controller => !IsControllerAlive(controller));
            return new List<IRoomPttController>(_controllers);
        }

        private static bool IsControllerAlive(IRoomPttController controller) =>
            controller != null && (controller is not UnityEngine.Object unityObject || unityObject != null);
    }
}
