using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Protocol.LipSync;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Owns character reply observations and their ordered speech, spoken-line and completion outcomes,
    ///     including held and missing completions, conversation-line binding and the push-to-talk answer view.
    /// </summary>
    /// <remarks>
    ///     Decisions run under their own lock; collaborators and publications run outside every lock. Preserve
    ///     mutations between publications because subscribers can reenter and observe the current reply.
    /// </remarks>
    internal sealed partial class CharacterResponseState : IDisposable
    {
        // Real-time grace for a tool result to start the model's next round.
        internal const int NextToolRoundWaitMs = 1000;
        // The server normally completes about a second after audio drains; this repairs a lost completion.
        internal const int CompletionAfterSpeechStopWaitMs = 10000;
        // Another member may relay the line end before its owner's completion arrives.
        internal const int CompletionAfterLineEndedWaitMs = 3000;

        private readonly Decisions _decisions;
        private readonly SpokenLineProjector _spokenLines = new();
        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly Func<string, (string CharacterId, string DisplayName)> _resolveCharacterInfo;
        private readonly Func<string, int, bool> _isSilenced;
        private readonly Func<bool> _isGroupConversation;
        private readonly PlayerConversationInput _playerConversationInput;
        private readonly Func<int, CancellationToken, Task> _delay;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly CancellationToken _lifetimeToken;
        private int _connectionGeneration;
        private int _disposed;
        private int _repliesClosed;
        private int _speechStopsSynthesized;
        private readonly object _lineLock = new();
        // Per-participant wire evidence for missing-completion recovery. This is not transcript tagging:
        // the transcript keeps one accepted floor line and consumes it only when a new text turn is created.
        private readonly Dictionary<string, (string LineId, long Seq, bool Ended, string TurnId)> _conversationLines =
            new(StringComparer.Ordinal);

        internal CharacterResponseState(IUnityScheduler scheduler, IEventHub eventHub, ILogger logger,
            Func<string, (string CharacterId, string DisplayName)> resolveCharacterInfo,
            Func<string, int, bool> isSilenced, Func<bool> isGroupConversation,
            PlayerConversationInput playerConversationInput,
            Func<DateTime> utcNow = null,
            Func<int, CancellationToken, Task> delay = null)
        {
            _decisions = new Decisions(utcNow);
            _scheduler = scheduler;
            _eventHub = eventHub;
            _logger = logger;
            _resolveCharacterInfo = resolveCharacterInfo;
            _isSilenced = isSilenced;
            _isGroupConversation = isGroupConversation;
            _playerConversationInput = playerConversationInput;
            _delay = delay ?? ConvaiTimers.Delay;
            _lifetimeToken = _lifetime.Token;
        }

        // Existing process-wide identity ordering, also used by playback and pending-reply consumers.
        internal static long LatestTurnNumber => Decisions.LatestTurnNumber;
        internal static bool IsTurnAfter(string turnId, long turnNumber) => Decisions.IsTurnAfter(turnId, turnNumber);
        internal static bool TryGetTurnNumber(string turnId, out long number) => Decisions.TryGetTurnNumber(turnId, out number);
        internal string OpenReplyTurnId(string participantId) => _decisions.OpenReplyTurnId(participantId);
        internal string ResolveReplyForEffect(string participantId, out bool replyCutShort) =>
            _decisions.ResolveReplyForEffect(participantId, out replyCutShort);
        internal void PromoteAnonymousParticipant(string participantId) => _decisions.PromoteAnonymousParticipant(participantId);
        internal Action ObserveLocalInterrupt(Func<string, bool> isTarget, bool awaitsAnswer = false) =>
            _decisions.ObserveLocalInterrupt(isTarget, awaitsAnswer);

        /// <summary>Replaces only the missing-completion wait in tests; null uses real time.</summary>
        internal Func<int, CancellationToken, Task> ReplyCloseDelay { get; set; }
        internal int RepliesClosed => Volatile.Read(ref _repliesClosed);
        internal int SpeechStopsSynthesized => Volatile.Read(ref _speechStopsSynthesized);

        internal void Disconnect()
        {
            // Supersession invalidates old scheduled work without replacing the module's lifetime source.
            Interlocked.Increment(ref _connectionGeneration);
            lock (_lineLock) _conversationLines.Clear();
            foreach ((string participantId, Decisions.TurnCompletion completion) in _decisions.CloseOpenRepliesOnDisconnect())
                PublishTurnCompleted(participantId, completion);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }

        private bool IsCurrentWait(int generation) =>
            !_lifetimeToken.IsCancellationRequested && generation == Volatile.Read(ref _connectionGeneration);
        private string ResolveCharacterId(string participantId) => _resolveCharacterInfo(participantId).CharacterId;
        private (string CharacterId, string DisplayName) ResolveCharacterInfo(string participantId) =>
            _resolveCharacterInfo(participantId);
        private bool IsSilencedByGroupConversation(string characterId, int count) => _isSilenced(characterId, count);

        // How far the server got with the player's turn of the current push-to-talk press in a one-to-one room.
        // core-service keeps its own end-of-turn detection on while the key is held, so it can end the turn and
        // open the reply before the release. Protocol handlers may run off the main thread, so this is guarded.
        private enum PttServerTurn { None, PlayerSpeaking, PlayerStopped, Answered }
        private readonly object _pttTurnLock = new();
        private string _pttTurnParticipantId;
        private PttServerTurn _pttServerTurn;
        private string _pttServerAnswerTurnId;
        // Ids of that reply's tool calls that are running. The release seeds the answer with them, because the
        // coordinator saw none of the reply's events while the key was held.
        private readonly HashSet<string> _pttServerAnswerToolCalls = new(StringComparer.Ordinal);

        /// <summary>A push-to-talk press to <paramref name="participantId" /> opens: nothing of its turn is known yet.</summary>
        internal void BeginPttTurn(string participantId)
        {
            lock (_pttTurnLock)
            {
                _pttTurnParticipantId = participantId;
                _pttServerTurn = PttServerTurn.None;
                _pttServerAnswerTurnId = null;
                _pttServerAnswerToolCalls.Clear();
            }
        }

        /// <summary>
        ///     The reply the server opened for the current press's turn when it already ended that turn itself: a
        ///     user-stopped-speaking after the press's last user-started-speaking, then a reply. Null while the turn
        ///     is open on the server, so the release still has to end it. OpenTurnId is null once that reply closed;
        ///     ToolCalls holds the ids of its tool calls that are running.
        /// </summary>
        internal (string OpenTurnId, bool Speaking, string[] ToolCalls)? PttServerAnswer(string participantId)
        {
            string turnId;
            string[] toolCalls;
            lock (_pttTurnLock)
            {
                if (_pttServerTurn != PttServerTurn.Answered ||
                    !string.Equals(participantId, _pttTurnParticipantId, StringComparison.Ordinal)) return null;
                turnId = _pttServerAnswerTurnId;
                toolCalls = new string[_pttServerAnswerToolCalls.Count];
                _pttServerAnswerToolCalls.CopyTo(toolCalls);
            }

            if (_decisions.OpenReplyTurnId(participantId) != turnId)
                return (null, false, Array.Empty<string>());
            return (turnId, _decisions.IsSpeaking(participantId), toolCalls);
        }

        // A tool-call edge of the reply the server opened for the press's turn, by the id the coordinator tracks.
        private void ObservePttServerAnswerToolCall(string participantId, string turnId,
            CharacterToolCallStage stage, string toolCallId)
        {
            string id = toolCallId?.Trim() ?? string.Empty;
            if (id.Length == 0 || stage is not (CharacterToolCallStage.InProgress or CharacterToolCallStage.Stopped))
                return;
            lock (_pttTurnLock)
            {
                if (_pttServerTurn != PttServerTurn.Answered || turnId != _pttServerAnswerTurnId ||
                    !string.Equals(participantId, _pttTurnParticipantId, StringComparison.Ordinal)) return;
                if (stage == CharacterToolCallStage.InProgress) _pttServerAnswerToolCalls.Add(id);
                else _pttServerAnswerToolCalls.Remove(id);
            }
        }

        // Group conversation presses follow their own contract and are not tracked here.
        private void ObservePttServerTurn(string participantId, PttServerTurn edge)
        {
            if (_isGroupConversation()) return;
            string openTurnId = _decisions.OpenReplyTurnId(participantId);
            lock (_pttTurnLock)
            {
                if (_pttTurnParticipantId == null ||
                    !string.Equals(participantId, _pttTurnParticipantId, StringComparison.Ordinal)) return;
                switch (edge)
                {
                    case PttServerTurn.PlayerSpeaking:
                        _pttServerTurn = PttServerTurn.PlayerSpeaking;
                        _pttServerAnswerTurnId = null;
                        _pttServerAnswerToolCalls.Clear();
                        break;
                    case PttServerTurn.PlayerStopped when _pttServerTurn == PttServerTurn.PlayerSpeaking:
                        _pttServerTurn = PttServerTurn.PlayerStopped;
                        break;
                    case PttServerTurn.Answered when _pttServerTurn == PttServerTurn.PlayerStopped:
                        string turnId = openTurnId;
                        if (turnId.Length == 0) break;
                        _pttServerTurn = PttServerTurn.Answered;
                        _pttServerAnswerTurnId = turnId;
                        break;
                }
            }
        }

        internal void ObserveConversationLineStarted(string participantId, ConversationLineStartedPayload started)
        {
            if (participantId == null || string.IsNullOrEmpty(started.LineId)) return;
            lock (_lineLock)
            {
                if (_conversationLines.TryGetValue(participantId, out var newest) &&
                    (string.Equals(newest.LineId, started.LineId, StringComparison.Ordinal) || newest.Seq > started.Seq))
                    return;
                _conversationLines[participantId] = (started.LineId, started.Seq, false, null);
            }
            _decisions.ExpectNewReply(participantId);
        }

        internal void ObserveConversationLineEnded(string participantId, ConversationLineEndedPayload ended)
        {
            if (participantId == null || string.IsNullOrEmpty(ended.LineId)) return;
            string lineTurnId;
            lock (_lineLock)
            {
                if (_conversationLines.TryGetValue(participantId, out var newest) &&
                    (string.Equals(newest.LineId, ended.LineId, StringComparison.Ordinal)
                        ? newest.Ended
                        : newest.Seq > ended.Seq))
                    return;
                lineTurnId = string.Equals(newest.LineId, ended.LineId, StringComparison.Ordinal)
                    ? newest.TurnId : null;
                _conversationLines[participantId] = (ended.LineId, ended.Seq, true, lineTurnId);
            }
            // Unknown associations and delayed ends of an older reply supply no evidence against a newer reply.
            if (string.IsNullOrEmpty(lineTurnId) ||
                !string.Equals(lineTurnId, _decisions.OpenReplyTurnId(participantId), StringComparison.Ordinal))
                return;
            if (_decisions.ObserveLineEnded(participantId, out long activityVersion))
                CloseReplyIfStaleLater(participantId, activityVersion, CompletionAfterLineEndedWaitMs,
                    interrupted: ended.Status is "interrupted" or "failed", "conversation-line-ended",
                    _lifetimeToken, Volatile.Read(ref _connectionGeneration));
        }

        private void BindConversationLineReply(string participantId)
        {
            string turnId = _decisions.OpenReplyTurnId(participantId);
            if (string.IsNullOrEmpty(turnId)) return;
            lock (_lineLock)
            {
                if (!_conversationLines.TryGetValue(participantId, out var line) || line.Ended || line.TurnId != null)
                    return;
                _conversationLines[participantId] = (line.LineId, line.Seq, false, turnId);
            }
        }

        internal void HandleLlmStarted(string safeParticipantId)
        {
            Decisions.TurnCompletion? interrupted =
                _decisions.ObserveLlmStarted(safeParticipantId, out int continuedRound);
            ObservePttServerTurn(safeParticipantId, PttServerTurn.Answered);
            BindConversationLineReply(safeParticipantId);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    continuedRound > 0
                        ? $"Character LLM continued for participant: {safeParticipantId}, round={continuedRound}"
                        : $"Character LLM started for participant: {safeParticipantId}",
                    LogCategory.Character);
            PublishTurnCompleted(safeParticipantId, interrupted);
        }

        internal void HandleLlmStopped(string participantId, bool ttsEnabled)
        {
            _decisions.ObserveLlmStopped(participantId);
            // With character speech off the server sends no bot-turn-completed: the reply ends with its text,
            // after its last tool-call round.
            if (!ttsEnabled)
            {
                Decisions.TurnCompletion? completion =
                    _decisions.CloseUnspokenReply(participantId, out bool held);
                PublishTurnCompleted(participantId, completion);
                if (held && _logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug(
                        $"Character reply held for its next tool-call round: participant={participantId}",
                        LogCategory.Character);
                ReleaseHeldCompletionLater(participantId);
            }
        }

        internal void HandleToolCall(string participantId, CharacterToolCallStage stage,
            string toolCallId, string functionName, string argumentsJson, string resultJson, bool cancelled)
        {
            // The server sends no reply id with a tool call: it belongs to the character's current reply, which
            // waits for its tool calls before it completes.
            string turnId = _decisions.ObserveToolCall(participantId, stage, toolCallId,
                cancelled, out Decisions.TurnCompletion? completion);
            ObservePttServerAnswerToolCall(participantId, turnId, stage, toolCallId);
            BindConversationLineReply(participantId);

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Character tool call {ToolCallStageName(stage)}: participant={participantId}, turnId={turnId}, toolCallId={toolCallId}, named={!string.IsNullOrEmpty(functionName)}, cancelled={cancelled}, argumentsLength={argumentsJson.Length}, resultLength={resultJson.Length}",
                    LogCategory.Character);

            _eventHub?.Publish(CharacterToolCallChanged.Create(
                ResolveCharacterId(participantId),
                participantId,
                turnId,
                stage,
                toolCallId,
                functionName,
                argumentsJson,
                resultJson,
                cancelled));

            PublishTurnCompleted(participantId, completion);
            ReleaseHeldCompletionLater(participantId);
        }

        internal void HandleSpeechStarted(string participantId, in LipSyncResponseOwner owner)
        {
            Decisions.SpeechObservation speech = _decisions.ObserveSpeech(
                participantId,
                owner,
                isSpeaking: true);
            if (!speech.IsStale) BindConversationLineReply(participantId);
            if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                _logger.Info($"Character started speaking for participant: {participantId}",
                    LogCategory.Character);
            // The server interrupts the character at the player's VAD start, so a character that starts speaking
            // after the player went quiet (a final with no interim after it) is replying: a player speech whose
            // user-stopped-speaking was lost is over. A group conversation invites lines on its own and ends a
            // press's speech by its player-utterance instead.
            if (!_isGroupConversation() && !speech.IsStale)
                _playerConversationInput.EndSpeechOnServerTurnEvidence(requireFinal: true);
            PublishSpeechStateChanged(participantId, true, speech);
            PublishSpokenLines(_spokenLines.StartSpeech(participantId, speech.TurnId));
        }

        internal void HandleSpeechStopped(string participantId, in LipSyncResponseOwner owner)
        {
            Decisions.SpeechObservation speech = _decisions.ObserveSpeech(
                participantId,
                owner,
                isSpeaking: false);
            if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                _logger.Info($"Character stopped speaking for participant: {participantId}",
                    LogCategory.Character);
            PublishSpeechStateChanged(participantId, false, speech);
            PublishTurnCompleted(participantId, speech.Completion);
            // The server completes a reply about a second after its audio drained; a reply that stays idle much
            // longer lost its bot-turn-completed.
            if (!speech.IsStale && _decisions.TryGetIdleReply(participantId, out long activityVersion))
                CloseReplyIfStaleLater(participantId, activityVersion,
                    CompletionAfterSpeechStopWaitMs, interrupted: false, "bot-stopped-speaking",
                    _lifetimeToken, Volatile.Read(ref _connectionGeneration));
        }

        internal void HandleTurnCompleted(string resolvedParticipantId, SpeechLifecyclePayload payload)
        {
            Decisions.TurnCompletion? completion = _decisions.ObserveTurnCompleted(
                resolvedParticipantId,
                payload.ResponseId,
                payload.WasInterrupted,
                payload.WasAborted,
                payload.ErrorReason,
                out string dropReason);
            if (completion == null && _logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"{(dropReason == Decisions.HeldForNextRoundReason ? "Held" : "Dropped")} bot-turn-completed: participant={resolvedParticipantId}, responseId={payload.ResponseId ?? "none"}, interrupted={payload.WasInterrupted}, reason={dropReason}",
                    LogCategory.Character);
            PublishTurnCompleted(resolvedParticipantId, completion);
            ReleaseHeldCompletionLater(resolvedParticipantId);
        }

        private void ReleaseHeldCompletionLater(string participantId)
        {
            if (_decisions.TryGetReleasableHold(participantId, out long holdVersion))
                _ = ReleaseHeldCompletionAsync(participantId, holdVersion, _lifetimeToken, Volatile.Read(ref _connectionGeneration));
        }

        private async Task ReleaseHeldCompletionAsync(string participantId, long holdVersion,
            CancellationToken cancellationToken, int generation)
        {
            try
            {
                await _delay(NextToolRoundWaitMs, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            void Release()
            {
                if (!IsCurrentWait(generation)) return;
                try
                {
                    // A reply the player is interrupting is not released and the wait is not repeated: the
                    // player's stop closes it as interrupted.
                    Decisions.TurnCompletion? completion =
                        _decisions.ReleaseHeldCompletion(participantId, holdVersion);
                    if (completion is { } released && _logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                        _logger.Debug(
                            $"No tool-call round followed within {NextToolRoundWaitMs} ms; the reply ends: participant={participantId}, turnId={released.TurnId}, interrupted={released.WasInterrupted}",
                            LogCategory.Character);
                    PublishTurnCompleted(participantId, completion);
                }
                catch (Exception ex)
                {
                    _logger.Error($"Failed to complete a reply after its tool call: {ex.GetType().Name}",
                        LogCategory.Character);
                }
            }

            if (!IsCurrentWait(generation)) return;

            // Timer completions are published on the main thread only; without it the reply stays held until its next
            // message.
            if (!_scheduler.TryScheduleOnMainThread(Release) && _logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Main thread unavailable; the reply's held completion is not released: participant={participantId}",
                    LogCategory.Character);
        }

        private void PublishSpeechStateChanged(
            string participantId,
            bool isSpeaking,
            in Decisions.SpeechObservation speech)
        {
            if (_eventHub == null)
            {
                _logger.Debug("EventHub is null - skipping CharacterSpeechStateChanged publish",
                    LogCategory.Events);
                return;
            }

            string characterId = ResolveCharacterId(participantId);
            DateTime timestamp = DateTime.UtcNow;
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                characterId,
                participantId,
                isSpeaking,
                speech.Owner,
                timestamp));

            // A stop naming another reply's owner ends that owner for lip-sync, but the character is still
            // speaking its current reply.
            if (speech.IsStale)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug(
                        $"Ignored bot-stopped-speaking for another reply: participant={participantId}, owner={speech.Owner.CanonicalKey}",
                        LogCategory.Character);
                return;
            }

            // The reply's close already reported that the character stopped.
            if (speech.StopAlreadyReported)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug(
                        $"Ignored a late bot-stopped-speaking for a reply already closed: participant={participantId}, turnId={speech.TurnId}",
                        LogCategory.Character);
                return;
            }

            _eventHub.Publish(new CharacterSpeechStateChanged(
                characterId,
                isSpeaking,
                timestamp,
                speech.ResponseId,
                speech.TurnId));
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                    $"Published CharacterSpeechStateChanged: characterId={characterId}, isSpeaking={isSpeaking}, owner={speech.Owner.CanonicalKey}, turnId={speech.TurnId}",
                    LogCategory.Events);
        }

        private void PublishTurnCompleted(string participantId, Decisions.TurnCompletion? decision)
        {
            if (decision is not { } completion) return;
            if (completion.EndedOpenSpeech && _eventHub != null)
                SynthesizeSpeechStopped(ResolveCharacterId(participantId), participantId, completion);

            // The reply's last line goes out before its completion, which finalizes its caption.
            PublishSpokenLines(_spokenLines.CloseReply(
                participantId, completion.TurnId, completion.WasInterrupted || completion.WasAborted));
            if (_eventHub == null)
            {
                _logger.Debug("EventHub is null - skipping CharacterTurnCompleted publish", LogCategory.Events);
                return;
            }

            string characterId = ResolveCharacterId(participantId);
            if (string.IsNullOrWhiteSpace(characterId) && string.IsNullOrWhiteSpace(participantId))
            {
                _logger.Warning(
                    "Dropping CharacterTurnCompleted publish: unable to resolve characterId or participantId.",
                    LogCategory.Character);
                return;
            }

            // The SDK's own synthesized aborts (e.g. a disconnect mid-reply) are expected traffic, not a server
            // failure; only a server-reported abort warrants a Warning.
            if (completion.WasAborted && !completion.IsSynthesized &&
                _logger.IsEnabled(LogLevel.Warning, LogCategory.Character))
                _logger.Warning(
                    $"Character turn aborted: characterId={characterId}, responseId={completion.ResponseId}, " +
                    $"reason={ProtocolGateway.DescribeType(completion.AbortReason, allowUnderscore: true)}",
                    LogCategory.Character);
            _eventHub.Publish(CharacterTurnCompleted.Create(
                characterId,
                participantId,
                completion.WasInterrupted,
                completion.ResponseId,
                completion.WasAborted,
                completion.AbortReason,
                completion.TurnId,
                completion.IsSynthesized));
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                    $"Published CharacterTurnCompleted: characterId={characterId}, turnId={completion.TurnId}, interrupted={completion.WasInterrupted}, synthesized={completion.IsSynthesized}, aborted={completion.WasAborted}, abortReason={(completion.WasAborted ? ProtocolGateway.DescribeType(completion.AbortReason, allowUnderscore: true) : string.Empty)}",
                    LogCategory.Events);
        }

        private static string ToolCallStageName(CharacterToolCallStage stage) =>
            stage switch
            {
                CharacterToolCallStage.Started => "started",
                CharacterToolCallStage.InProgress => "in-progress",
                CharacterToolCallStage.Stopped => "stopped",
                _ => "heartbeat"
            };

        private void PublishSpokenLines(IReadOnlyList<SpokenLine> lines)
        {
            if (lines.Count == 0 || _eventHub == null) return;

            string characterId = ResolveCharacterInfo(lines[0].ParticipantId).CharacterId;
            if (IsSilencedByGroupConversation(characterId, lines.Count)) return;
            for (int i = 0; i < lines.Count; i++)
            {
                SpokenLine line = lines[i];
                _eventHub.Publish(CharacterSpokenLine.Create(
                    line.ParticipantId, line.Text, line.Index, characterId, line.TurnId, line.Timing));
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                    _logger.Debug(
                        $"Published spoken line: participant={line.ParticipantId}, turnId={line.TurnId}, index={line.Index}, length={line.Text.Length}",
                        LogCategory.Events);
            }
        }

        internal void HandleTranscript(string participantId, string characterId, string characterName,
            BotTranscriptionPayload payload, TranscriptSegmentSourceKind sourceKind, TranscriptLifecycle lifecycle,
            string envelopeId, TranscriptSpokenProgress? spokenProgress)
        {
            string text = payload.Text ?? string.Empty;
            // Reply text runs ahead of the voice and may never be spoken; only bot-output follows it.
            bool isSpoken = payload.Spoken ?? sourceKind == TranscriptSegmentSourceKind.BotOutput;
            Decisions.TranscriptIdentity identity = _decisions.ResolveTranscriptIdentity(
                participantId,
                payload.ResponseId,
                payload.MessageId,
                payload.TurnId);
            BindConversationLineReply(participantId);
            _eventHub.Publish(new CharacterTranscriptReceived(
                characterId,
                characterName,
                text,
                lifecycle,
                participantId,
                identity.TurnId,
                identity.MessageId,
                identity.ResponseId,
                sourceKind,
                envelopeId,
                isSpoken,
                payload.AggregatedBy,
                payload.SegmentId,
                spokenProgress,
                payload.WillBeSpoken,
                identity.RoundNumber));

            switch (sourceKind)
            {
                case TranscriptSegmentSourceKind.BotLlmPreview:
                    _spokenLines.AppendGeneratedText(participantId, identity.SlotTurnId, text);
                    break;
                // A word-timing update: the voice is playing this segment now.
                case TranscriptSegmentSourceKind.BotOutput
                    when isSpoken && payload.SegmentId.HasValue && payload.SpokenProgress != null:
                    PublishSpokenLines(_spokenLines.ObserveSpokenSegment(
                        participantId, identity.SlotTurnId, payload.SegmentId.Value, text));
                    break;
            }

        }

        internal void HandleSentenceEnd(string participantId) =>
            PublishSpokenLines(_spokenLines.EndSentence(participantId));

        internal void HandleNoResponse(string participantId, string characterId, string reason)
        {
            // Read before ObserveNoResponse, which can close the reply.
            string turnId = _decisions.OpenReplyTurnId(participantId);

            if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                _logger.Info(
                    $"LLM no-response received. characterId={characterId}, participantId={participantId}, reason={reason}, turnId={turnId}",
                    LogCategory.Character);
            _eventHub?.Publish(LlmNoResponseReceived.Create(characterId, participantId, reason, turnId));
            // The model declined through a tool that asks for no next round: a reply held for one ends.
            PublishTurnCompleted(participantId, _decisions.ObserveNoResponse(participantId));
        }

        internal void HandleInterruptAnswer(string participantId, bool refused)
        {
            PublishTurnCompleted(participantId, _decisions.ObserveInterruptAnswer(participantId, refused));
            ReleaseHeldCompletionLater(participantId);
        }

        // Player input retains its own state; these calls preserve its publications between response observations.
        internal void HandlePlayerSpeech(string participantId, bool started)
        {
            if (started)
            {
                if (!_isGroupConversation()) _decisions.ObserveUserStartedSpeaking(participantId);
                ObservePttServerTurn(participantId, PttServerTurn.PlayerSpeaking);
                _playerConversationInput.HandleStartedSpeaking();
            }
            else
            {
                ObservePttServerTurn(participantId, PttServerTurn.PlayerStopped);
                _playerConversationInput.HandleStoppedSpeaking();
                if (!_isGroupConversation())
                    PublishTurnCompleted(participantId, _decisions.ObserveUserStoppedSpeaking(participantId));
            }
        }

        private void CloseReplyIfStaleLater(string participantId, long activityVersion, int waitMs, bool interrupted,
            string evidence, CancellationToken cancellationToken, int generation) =>
            _ = CloseReplyIfStaleAsync(participantId, _decisions.OpenReplyTurnId(participantId), activityVersion, waitMs,
                interrupted, evidence, cancellationToken, generation);

        private async Task CloseReplyIfStaleAsync(string participantId, string turnId, long activityVersion, int waitMs,
            bool interrupted, string evidence, CancellationToken cancellationToken, int generation)
        {
            try
            {
                await (ReplyCloseDelay ?? ConvaiTimers.Delay)(waitMs, cancellationToken)
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            void Close()
            {
                if (!IsCurrentWait(generation) ||
                    !string.Equals(_decisions.OpenReplyTurnId(participantId), turnId, StringComparison.Ordinal))
                    return;
                try
                {
                    Decisions.TurnCompletion? completion =
                        _decisions.CloseIfStale(participantId, activityVersion, interrupted);
                    if (completion is not { } closed)
                    {
                        // Late text or speech restarts this same reply's inactivity grace. A newer reply must never
                        // inherit the previous reply's line-end or speech-stop evidence.
                        if ((evidence == "conversation-line-ended" || !_decisions.IsSpeaking(participantId)) &&
                            _decisions.TryGetIdleReply(participantId, out long newerVersion))
                            _ = CloseReplyIfStaleAsync(participantId, turnId, newerVersion, waitMs, interrupted,
                                evidence, cancellationToken, generation);
                        return;
                    }

                    int count = Interlocked.Increment(ref _repliesClosed);
                    if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                        _logger.Info(
                            $"Closed a reply whose bot-turn-completed never arrived, {waitMs} ms after its {evidence}: participant={participantId}, turnId={closed.TurnId}, interrupted={closed.WasInterrupted}",
                            LogCategory.Character);
                    if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                        _logger.Debug(
                            $"Lifecycle repair: server sent no bot-turn-completed; replies closed by the SDK on this connection={count}",
                            LogCategory.Character);
                    PublishTurnCompleted(participantId, completion);
                }
                catch (Exception ex)
                {
                    _logger.Error($"Failed to close a reply whose completion was lost: {ex.GetType().Name}",
                        LogCategory.Character);
                }
            }

            if (!IsCurrentWait(generation)) return;

            // Timer completions are published on the main thread only; without it the reply stays open until its next
            // message.
            if (!_scheduler.TryScheduleOnMainThread(Close) && _logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Main thread unavailable; a reply whose completion was lost stays open: participant={participantId}",
                    LogCategory.Character);
        }

        private void SynthesizeSpeechStopped(string characterId, string participantId,
            in Decisions.TurnCompletion completion)
        {
            if (_eventHub == null) return;

            DateTime timestamp = DateTime.UtcNow;
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                characterId, participantId, false, completion.SpeechOwner, timestamp));
            _eventHub.Publish(new CharacterSpeechStateChanged(characterId, false, timestamp,
                completion.ResponseId, completion.TurnId));
            int count = Interlocked.Increment(ref _speechStopsSynthesized);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                    $"Published CharacterSpeechStateChanged for a reply that closed while speaking: characterId={characterId}, isSpeaking=False, turnId={completion.TurnId}",
                    LogCategory.Events);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Lifecycle repair: server sent no bot-stopped-speaking before the reply closed; speech stops synthesized on this connection={count}",
                    LogCategory.Character);
        }
    }
}
