using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Errors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Room
{
    /// <summary>One room owns capture closure and commit lifetime, including when a UI controller is disabled.</summary>
    internal sealed class PttReleaseCoordinator : IDisposable
    {
        private readonly Func<string, CancellationToken, Task> _open;
        private readonly Func<CancellationToken, Task> _drain;
        private readonly Func<string, CancellationToken, Task> _mute;
        private readonly Func<string, string, CancellationToken, Task<PttCommitResult>> _commit;
        private readonly Action<string> _warn;
        private readonly Func<int, CancellationToken, Task> _delay;
        private readonly Func<string, (string OpenTurnId, bool Speaking, string[] ToolCalls)?> _serverAnswer;
        private bool _unmuteAckPending, _unmuteSuperseded;
        private readonly CancellationTokenSource _lifetime = new();

        /// <summary>How long a press waits for the server to confirm speech-to-text is listening.</summary>
        internal const int UnmuteAckTimeoutMs = 3000;

        /// <summary><see cref="Error" /> of a press whose capture could not open because the session is text-only.</summary>
        internal const string MicrophoneNotAllowedReason = "microphone_not_allowed";
        // The latest reply number when the player let go: the answer is the first reply opened after it, or, when
        // the server ended the press's turn before the release, the reply it opened for it (see CommittedByServer).
        private long _releaseTurnNumber;
        private bool _answerSpoke, _answerSpeaking, _answerEnded;
        // Ids of the answer's tool calls that are running. While any run the answer is busy, as when it speaks.
        private readonly HashSet<string> _answerToolCallIds = new();
        private string _answerOutcome;
        // Bumped on every speech edge of the answer, so a timer started before the latest edge does nothing.
        private int _speechEdge;
        private Task _opening;
        private Task<PttCommitResult> _release;
        private bool _releaseRequested, _disposed;
        private bool _allowSpeechStoppedFallback;
        private bool _awaitAnswer = true;
        private bool _acknowledgementLossWarned;
        private int _generation;
        private int _botTimeoutMs;
        private int _releaseTailMs;
        public PttState State { get; private set; } = PttState.Idle;
        public string ReleaseId { get; private set; }
        public string ParticipantId { get; private set; }
        /// <summary>
        ///     The <c>TurnId</c> of the reply answering the last release, once that reply opened. When the server ended
        ///     the press's turn before the release, that is the reply it opened during the hold.
        /// </summary>
        public string TurnId { get; private set; }
        public PttCommitResult LastResult { get; private set; }
        /// <summary>
        ///     Why the last press failed, or why the wait for its answer ended without one, with the state back at
        ///     Idle: <c>bot_turn_timeout</c>, <c>llm_no_response</c>, <c>moderation_flagged</c>,
        ///     <c>session_error</c>, or <c>ptt_commit_timeout</c> for a press that waits for no answer.
        /// </summary>
        public string Error { get; private set; }
        /// <summary>
        ///     How long the answer must stay silent after a stop before the speech-stopped fallback ends the wait.
        ///     The next sentence follows a pause between sentences well within it.
        /// </summary>
        internal const int SpeechStoppedFallbackDebounceMs = 1500;
        public bool IsBusy => State is PttState.Preparing or PttState.Capturing or PttState.Draining or PttState.AwaitingCommit;
        public event Action<PttState> StateChanged;
        public event Action<PttCommitResult> CommitCompleted;

        /// <param name="serverAnswer">
        ///     For a participant, the reply the server opened after ending the press's turn by itself, read at the
        ///     release; null while the server still waits for the release. See <c>RTVIHandler.PttServerAnswer</c>.
        /// </param>
        public PttReleaseCoordinator(Func<string, CancellationToken, Task> open, Func<CancellationToken, Task> drain,
            Func<string, CancellationToken, Task> mute,
            Func<string, string, CancellationToken, Task<PttCommitResult>> commit,
            Action<string> warn = null, Func<int, CancellationToken, Task> delay = null,
            Func<string, (string OpenTurnId, bool Speaking, string[] ToolCalls)?> serverAnswer = null)
        {
            _open = open; _drain = drain; _mute = mute; _commit = commit;
            _warn = warn; _delay = delay ?? ConvaiTimers.Delay;
            _serverAnswer = serverAnswer;
        }

        /// <summary>
        ///     Whether <see cref="TryPress" /> could take a press for this participant, before anything is sent. A
        ///     press waiting on the target's answer may still be refused by the press policy.
        /// </summary>
        internal bool CanPress(string participantId) =>
            !_disposed && !IsBusy && !string.IsNullOrWhiteSpace(participantId) &&
            !(State == PttState.Error && LastResult?.ReconnectRequired != false);

        /// <param name="releaseId">The release's id, sent as the envelope id of its commit; null for a new one.</param>
        /// <param name="awaitAnswer">
        ///     Whether the press waits in <see cref="PttState.AwaitingBotTurn" /> for the target's answer after the
        ///     commit. A group conversation's server chooses who answers, so its presses go back to Idle, even when
        ///     the commit's acknowledgement never comes.
        /// </param>
        /// <param name="releaseTailMs">
        ///     How long a source that cannot drain keeps capturing after the release; see
        ///     <see cref="WaitReleaseTailAsync" />. The drain step may take this long plus its own timeout.
        /// </param>
        public bool TryPress(string participantId, bool interrupt, Action interruptBot, int botTimeoutMs,
            bool requireTurnCompletion = true, bool allowSpeechStoppedFallbackAfterSpeechStart = false,
            string releaseId = null, bool awaitAnswer = true, int releaseTailMs = 0)
        {
            if (!CanPress(participantId)) return false;
            if (State == PttState.AwaitingBotTurn)
            {
                if (interrupt) interruptBot();
                else if (requireTurnCompletion) return false;
            }
            ReleaseId = releaseId ?? Guid.NewGuid().ToString();
            _awaitAnswer = awaitAnswer;
            ParticipantId = participantId;
            TurnId = null;
            LastResult = null;
            Error = null;
            _answerSpoke = _answerSpeaking = _answerEnded = false;
            _answerToolCallIds.Clear();
            _answerOutcome = null;
            _allowSpeechStoppedFallback = allowSpeechStoppedFallbackAfterSpeechStart;
            _release = null;
            _releaseRequested = false;
            _botTimeoutMs = botTimeoutMs;
            _releaseTailMs = Math.Max(0, releaseTailMs);
            _generation++;
            _unmuteAckPending = true;
            _unmuteSuperseded = false;
            var opening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _opening = opening.Task;
            SetState(PttState.Preparing);
            _ = OpenAsync(opening);
            _ = WatchUnmuteAckAsync(_generation);
            return State != PttState.Error;
        }

        private async Task OpenAsync(TaskCompletionSource<bool> opening)
        {
            try
            {
                await ConvaiTimers.WithTimeout(_open(ParticipantId, _lifetime.Token), 8000, _lifetime.Token, _delay);
                if (!_releaseRequested && !_disposed) SetState(PttState.Capturing);
            }
            // The session became text-only while this press was opening its capture. Nothing is wrong with
            // the room, so the next press works once the microphone is allowed again.
            catch (ConvaiOperationException refused) when (refused.Code == SessionErrorCodes.AudioMicNotAllowed)
            {
                // The press had already asked the server to listen. Take that back, best effort: nothing
                // will be said into a microphone that did not open.
                try
                {
                    await ConvaiTimers.WithTimeout(_mute(ParticipantId, _lifetime.Token), 5000, _lifetime.Token, _delay);
                }
                catch (Exception)
                {
                    _warn?.Invoke("Push-to-talk could not close speech recognition after its capture was refused.");
                }

                Fail(MicrophoneNotAllowedReason, reconnectRequired: false);
            }
            catch (Exception) { Fail(_disposed ? "session_closed" : "ptt_capture_start_failed"); }
            finally { opening.TrySetResult(true); }
        }

        public Task<PttCommitResult> ReleaseAsync()
        {
            if (_release != null) return _release;
            if (!IsBusy) return Task.FromException<PttCommitResult>(new InvalidOperationException("No active Push To Talk capture."));
            _releaseRequested = true;
            _releaseTurnNumber = CharacterResponseState.LatestTurnNumber;
            var completion = new TaskCompletionSource<PttCommitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = completion.Task;
            _ = CompleteReleaseAsync(completion);
            return _release;
        }

        /// <summary>
        ///     Waits out the press's release tail on the coordinator's clock. A drain step whose source cannot report
        ///     when its last samples left keeps capturing this long, so speech still in flight is followed by silence
        ///     rather than cut off when the microphone mutes.
        /// </summary>
        internal Task WaitReleaseTailAsync(CancellationToken cancellationToken) =>
            _releaseTailMs > 0 ? _delay(_releaseTailMs, cancellationToken) : Task.CompletedTask;

        private async Task CompleteReleaseAsync(TaskCompletionSource<PttCommitResult> completion) =>
            completion.TrySetResult(await ReleaseCoreAsync());

        private async Task<PttCommitResult> ReleaseCoreAsync()
        {
            try
            {
                await _opening;
                if (State == PttState.Error) return LastResult;
                SetState(PttState.Draining);
                await ConvaiTimers.WithTimeout(_drain(_lifetime.Token), _releaseTailMs + 5000, _lifetime.Token, _delay);
                await ConvaiTimers.WithTimeout(_mute(ParticipantId, _lifetime.Token), 5000, _lifetime.Token, _delay);
                SetState(PttState.AwaitingCommit);
                PttCommitResult result = CommittedByServer() ?? await _commit(ReleaseId, ParticipantId, _lifetime.Token);
                if (_disposed) return result;
                // A press that waits for no answer does not need its acknowledgement either: the server ends a press
                // whose transcript never comes by itself (contract §2.4), so one lost on the way leaves the next
                // press free. Every other failure, and a server that asks for a reconnect, still stops push-to-talk.
                bool acknowledgementLost = !_awaitAnswer && result.Reason == PttCommitTracker.CommitTimeoutReason;
                if (acknowledgementLost)
                {
                    result = new PttCommitResult(result.ReleaseId, PttCommitStatus.Failed, reason: result.Reason);
                    if (!_acknowledgementLossWarned)
                    {
                        _acknowledgementLossWarned = true;
                        _warn?.Invoke("Push-to-talk: the server's answer to a release was lost. The server ends that " +
                                      "press by itself, and the next press is accepted.");
                    }
                }
                LastResult = result;
                Error = result.Reason;
                if (!acknowledgementLost && (result.ReconnectRequired || result.Status == PttCommitStatus.Failed))
                    SetState(PttState.Error);
                else if (result.Status == PttCommitStatus.Empty || !_awaitAnswer) SetState(PttState.Idle);
                else if (_answerEnded)
                {
                    Error = _answerOutcome;
                    SetState(PttState.Idle);
                }
                else
                {
                    SetState(PttState.AwaitingBotTurn);
                    if (!_answerSpeaking && _answerToolCallIds.Count == 0) WatchForActivity();
                }
                CommitCompleted?.Invoke(result);
                return result;
            }
            catch (Exception) { Fail(_disposed ? "session_closed" : "ptt_release_failed"); return LastResult; }
        }

        // The server already ended this press's turn and opened its reply, so the release has nothing to commit:
        // a force-user-stopped-speaking now would finalize speech-to-text and push a stop through the pipeline
        // while that reply runs, which cuts it. The answer is that reply, although it opened before the release.
        // Group conversation presses always commit under their press id.
        private PttCommitResult CommittedByServer()
        {
            if (!_awaitAnswer || _serverAnswer?.Invoke(ParticipantId) is not { } answer) return null;
            if (TurnId == null)
            {
                if (answer.OpenTurnId != null)
                {
                    TurnId = answer.OpenTurnId;
                    _answerSpeaking = answer.Speaking;
                    _answerSpoke |= answer.Speaking;
                    // Its tool calls that started while the key was held keep the wait from timing out.
                    _answerToolCallIds.UnionWith(answer.ToolCalls);
                }
                // The reply already ended while the key was held.
                else _answerEnded = true;
            }

            return new PttCommitResult(ReleaseId, PttCommitStatus.Committed);
        }

        /// <summary>
        ///     A speech edge of one of the target's replies, by the reply's <c>TurnId</c>. The answer to a release is
        ///     the first reply the target opens after the player lets go, or, when the server ended the press's turn
        ///     before the release, the reply it opened for it (see <c>CommittedByServer</c>); speech of other replies
        ///     is ignored.
        ///     While the answer speaks or one of its tool calls runs, the wait's inactivity timer is paused. With the speech-stopped fallback on,
        ///     a stop after the answer spoke ends the wait once the answer stays silent for
        ///     <see cref="SpeechStoppedFallbackDebounceMs" />.
        /// </summary>
        public void ObserveSpeech(string participantId, string turnId, bool speaking)
        {
            if (!IsAnswer(participantId, turnId)) return;
            _speechEdge++;
            _answerSpeaking = speaking;
            if (speaking)
            {
                _answerSpoke = true;
                return;
            }

            if (_answerToolCallIds.Count > 0) return;
            if (State == PttState.AwaitingBotTurn) WatchForActivity();
            if (_allowSpeechStoppedFallback && _answerSpoke) _ = EndAfterSilenceAsync(_generation, _speechEdge);
        }

        /// <summary>
        ///     A tool call of a reply of the target, tracked by its id while it is running. While the answer's tool
        ///     calls run the answer is busy, as when it speaks: the wait's inactivity timer restarts only once the
        ///     last one has returned and the answer is silent. A stop for an id not currently running, a duplicate
        ///     the server's own backstop and a late result can each send for the same call, changes nothing. A tool
        ///     call's stop never arms the speech-stopped fallback; a reply with no next round completes on its own
        ///     well within its debounce.
        /// </summary>
        public void ObserveToolCall(string participantId, string turnId, CharacterToolCallStage stage,
            string toolCallId)
        {
            if (!IsAnswer(participantId, turnId)) return;
            string id = toolCallId?.Trim() ?? string.Empty;
            if (stage == CharacterToolCallStage.Stopped &&
                (id.Length == 0 || !_answerToolCallIds.Remove(id))) return;
            if (stage == CharacterToolCallStage.InProgress && id.Length > 0) _answerToolCallIds.Add(id);
            _speechEdge++;
            if (_answerSpeaking || _answerToolCallIds.Count > 0) return;

            if (State == PttState.AwaitingBotTurn) WatchForActivity();
        }

        /// <summary>
        ///     A reply of the target closed. The wait ends when the answer's reply closes, whether the server
        ///     completed it or the SDK closed it: interrupted, replaced by the next reply, or text only.
        /// </summary>
        public void ObserveCompletion(in CharacterTurnCompleted completion)
        {
            if (IsAnswer(completion.ParticipantId, completion.TurnId)) EndAnswer(null);
        }

        /// <summary>
        ///     The server reported that no answer is coming: <c>llm_no_response</c>, <c>moderation_flagged</c> or
        ///     <c>session_error</c>. A notice that names no character applies to the pending wait. Only notices after
        ///     the release reached the server count.
        /// </summary>
        public void ObserveOutcome(string participantId, string outcome)
        {
            if (!string.IsNullOrEmpty(participantId) && participantId != ParticipantId) return;
            if (State is PttState.AwaitingCommit or PttState.AwaitingBotTurn) EndAnswer(outcome);
        }

        // The answer is the first reply the target opened after the release, or the reply CommittedByServer bound
        // when the server ended the turn first; once bound, only its events count.
        private bool IsAnswer(string participantId, string turnId)
        {
            if (participantId != ParticipantId || string.IsNullOrEmpty(turnId) ||
                State is not (PttState.Draining or PttState.AwaitingCommit or PttState.AwaitingBotTurn)) return false;
            if (TurnId != null) return TurnId == turnId;
            if (!CharacterResponseState.IsTurnAfter(turnId, _releaseTurnNumber)) return false;
            TurnId = turnId;
            return true;
        }

        // Before the commit result arrives, the end is remembered and applied once the release is committed.
        private void EndAnswer(string outcome)
        {
            if (State == PttState.AwaitingBotTurn)
            {
                Error = outcome;
                SetState(PttState.Idle);
            }
            else if (State is PttState.Draining or PttState.AwaitingCommit)
            {
                // First end wins: a later completion or notice must not overwrite an outcome already
                // remembered, for example a no-answer notice that arrived before a completion.
                if (_answerEnded) return;
                _answerEnded = true;
                _answerOutcome = outcome;
            }
        }

        /// <summary>
        ///     Applies the server's answer to the press's <c>stt-toggle</c> unmute once it comes. Call it from the
        ///     open step, which sends that unmute. The mic opens without waiting for the answer, because the server
        ///     drops audio until the unmute lands. A refusal ends the press; a superseded unmute cancels it at the
        ///     deadline; no answer leaves it capturing.
        /// </summary>
        internal void ObserveUnmuteAnswer(Task<ServerCommandResult> answer) =>
            _ = ApplyUnmuteAnswerAsync(answer, _generation);

        private async Task ApplyUnmuteAnswerAsync(Task<ServerCommandResult> answer, int generation)
        {
            ServerCommandResult result;
            try { result = await answer; }
            catch (Exception) { return; }
            if (_disposed || generation != _generation || State is not (PttState.Preparing or PttState.Capturing))
                return;
            if (result.Status == ServerCommandStatus.Failed)
            {
                Fail(result.Reason.Length > 0 ? result.Reason : "stt_unmute_failed");
                return;
            }

            bool? muted = result.Status == ServerCommandStatus.Succeeded
                ? ExtrasReader.ReadNullableBool(result.Extras, "muted")
                : null;
            if (!_unmuteAckPending || muted == null) return;
            if (muted == true) _unmuteSuperseded = true;
            else _unmuteAckPending = false;
        }

        private async Task WatchUnmuteAckAsync(int generation)
        {
            try
            {
                Task opening = _opening;
                await _delay(UnmuteAckTimeoutMs, _lifetime.Token);
                // The mic may still be opening when the deadline fires; decide only once it settles,
                // so a superseded answer is never missed while the press is still Preparing.
                if (State == PttState.Preparing) await opening;
                if (_disposed || generation != _generation || !_unmuteAckPending ||
                    State is not (PttState.Preparing or PttState.Capturing)) return;

                _unmuteAckPending = false;
                if (!_unmuteSuperseded)
                {
                    _warn?.Invoke(
                        $"Push-to-talk: the server did not confirm speech-to-text is listening within " +
                        $"{UnmuteAckTimeoutMs} ms; the start of this capture may not be transcribed.");
                    return;
                }

                if (State == PttState.Capturing)
                {
                    try { await ConvaiTimers.WithTimeout(_mute(ParticipantId, _lifetime.Token), 5000, _lifetime.Token, _delay); }
                    catch (Exception)
                    {
                        _warn?.Invoke("Push-to-talk: muting speech-to-text for a superseded unmute failed or timed out.");
                    }
                    // The press may have been released, or a new press started, while the mute above was in flight.
                    if (!_disposed && generation == _generation && State == PttState.Capturing)
                    {
                        _warn?.Invoke("Push-to-talk press cancelled: another mute superseded its speech-to-text unmute.");
                        Fail("stt_unmute_superseded", reconnectRequired: false);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        // The wait counts only time in which nothing of the answer is heard, so a long answer never times out.
        private void WatchForActivity()
        {
            if (_botTimeoutMs > 0) _ = WatchForActivityAsync(_generation, _speechEdge);
        }

        private async Task WatchForActivityAsync(int generation, int edge)
        {
            try
            {
                await _delay(_botTimeoutMs, _lifetime.Token);
                if (_disposed || generation != _generation || edge != _speechEdge ||
                    State != PttState.AwaitingBotTurn) return;
                _warn?.Invoke(
                    $"Push-to-talk stopped waiting for the character's answer: nothing was heard from it for " +
                    $"{_botTimeoutMs} ms.");
                Error = "bot_turn_timeout";
                SetState(PttState.Idle);
            }
            catch (OperationCanceledException) { }
        }

        private async Task EndAfterSilenceAsync(int generation, int edge)
        {
            try
            {
                await _delay(SpeechStoppedFallbackDebounceMs, _lifetime.Token);
                if (!_disposed && generation == _generation && edge == _speechEdge) EndAnswer(null);
            }
            catch (OperationCanceledException) { }
        }
        private void Fail(string reason, bool reconnectRequired = true)
        {
            if (State == PttState.Error) return;
            Error = reason;
            // A cancelled press leaves the session usable; any other failure stops this coordinator.
            if (reconnectRequired) _lifetime.Cancel();
            LastResult = new PttCommitResult(ReleaseId, PttCommitStatus.Failed, reason: reason,
                reconnectRequired: reconnectRequired);
            SetState(PttState.Error);
            CommitCompleted?.Invoke(LastResult);
        }
        private void SetState(PttState state) { State = state; StateChanged?.Invoke(state); }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _lifetime.Cancel();
            if (IsBusy) Fail("session_closed");
        }
    }
}
