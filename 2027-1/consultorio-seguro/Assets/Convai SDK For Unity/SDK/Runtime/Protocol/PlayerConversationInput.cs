using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Owns local player speech-cycle, transcription-session, and typed-echo protocol state.
    /// </summary>
    internal sealed class PlayerConversationInput
    {
        private const int ProcessedFinalGracePeriodMs = 200;

        // A sent line is recognised in the server's echo of it for this long, and at most this many lines wait at
        // once. The echo normally lands within a second; a second quick message, or a server still finishing a
        // reply, can hold it back.
        private const double TypedEchoWindowSeconds = 10d;
        private const int MaxPendingTypedEchoes = 4;

        // How long an echo's suppressed speech cycle may stay open without its closing user-stopped-speaking.
        private const double TypedEchoSpeechCycleSeconds = 3d;

        // A sent line without an echo after this long is reported as of unknown delivery. At most this many sent
        // lines are tracked; the oldest is dropped first.
        private const int TypedSubmissionStatusMs = 30000;
        private const int MaxTrackedTypedSubmissions = 16;

        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly List<PendingTypedEcho> _pendingTypedEchoes = new();

        // Sent lines whose echo has not arrived, oldest first. Separate from the echo window, which is shorter.
        private readonly List<string> _unconfirmedTypedSubmissions = new();
        private readonly CancellationTokenSource _typedTextTimers = new();
        private readonly Func<int, CancellationToken, Task> _delay;
        private readonly IPlayerSession _playerSession;
        private readonly LifecycleRepairs _lifecycleRepairs;
        private readonly object _stateLock = new();
        private readonly Func<DateTime> _utcNow;

        private string _asrFinalText = string.Empty;
        private bool _completionDispatched;

        // The session's latest transcript is a final: no interim came after it, so the player has gone quiet.
        private bool _finalIsLatest;
        private bool _isPlayerSpeaking;
        private bool _speechStartInferred;

        // The last speech was ended by its final transcript; a stop packet that follows it is not another stop.
        private bool _speechEndInferred;
        private CancellationTokenSource _processedFinalGraceCts;
        private string _processedFinalText = string.Empty;
        private bool _receivedAsrFinal;
        private bool _receivedProcessedFinal;
        private bool _sessionActive;
        private string _sessionId = string.Empty;
        private bool _stopPending;
        private bool _suppressPlayerSpeechCycle;
        private DateTime _suppressPlayerSpeechCycleStartedUtc;

        public PlayerConversationInput(
            IPlayerSession playerSession,
            IUnityScheduler scheduler,
            IEventHub eventHub = null,
            ILogger logger = null,
            Func<DateTime> utcNow = null,
            Func<int, CancellationToken, Task> delay = null,
            LifecycleRepairs lifecycleRepairs = null)
        {
            _playerSession = playerSession ?? throw new ArgumentNullException(nameof(playerSession));
            _lifecycleRepairs = lifecycleRepairs;
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _eventHub = eventHub;
            _logger = logger.WithSource(nameof(PlayerConversationInput), LogCategory.Player);
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _delay = delay ?? ConvaiTimers.Delay;
        }

        public SpeakerInfo CurrentSpeakerInfo { get; private set; } = SpeakerInfo.Empty;

        public string CurrentSessionId
        {
            get
            {
                lock (_stateLock) return _sessionId;
            }
        }

        /// <summary>
        ///     Records a typed line about to be sent, before the send, so an echo that arrives before the send
        ///     completes still finds it. A line with no echo after 30 seconds is reported as of unknown delivery.
        /// </summary>
        public void RegisterTypedText(string messageId, string text)
        {
            if (string.IsNullOrWhiteSpace(messageId)) return;

            string normalizedText = NormalizeTranscriptText(text);
            lock (_stateLock)
            {
                if (normalizedText.Length > 0)
                {
                    _pendingTypedEchoes.Add(new PendingTypedEcho(messageId, normalizedText, _utcNow()));
                    if (_pendingTypedEchoes.Count > MaxPendingTypedEchoes)
                        _pendingTypedEchoes.RemoveAt(0);
                }

                _unconfirmedTypedSubmissions.Add(messageId);
                if (_unconfirmedTypedSubmissions.Count > MaxTrackedTypedSubmissions)
                    _unconfirmedTypedSubmissions.RemoveAt(0);
            }

            _ = ReportUnconfirmedTypedTextAsync(messageId);
        }

        /// <summary>The transport failed to send a registered line: its echo is no longer expected.</summary>
        public void FailTypedText(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId)) return;

            lock (_stateLock)
            {
                if (RemovePendingTypedEchoLocked(messageId)) ClearPlayerSpeechCycleSuppressionLocked();
                _unconfirmedTypedSubmissions.Remove(messageId);
            }

            PublishTypedSubmissionStatus(messageId, TypedSubmissionStatus.SendFailed);
        }

        /// <summary>Stops the waits for typed lines' echoes; the connection they were sent on has ended.</summary>
        public void CancelTypedTextTimers() => _typedTextTimers.Cancel();

        private async Task ReportUnconfirmedTypedTextAsync(string messageId)
        {
            try
            {
                await _delay(TypedSubmissionStatusMs, _typedTextTimers.Token)
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_typedTextTimers.IsCancellationRequested) return;

            bool unconfirmed;
            lock (_stateLock) unconfirmed = _unconfirmedTypedSubmissions.Remove(messageId);
            if (unconfirmed) PublishTypedSubmissionStatus(messageId, TypedSubmissionStatus.DeliveryUnknown);
        }

        private void PublishTypedSubmissionStatus(string messageId, TypedSubmissionStatus status)
        {
            if (_eventHub == null) return;

            var statusChanged = new TypedSubmissionStatusChanged(messageId, status, _utcNow());
            Dispatch(() => _eventHub.Publish(statusChanged));
        }

        public void HandleStartedSpeaking()
        {
            bool suppressTypedEcho;
            bool speechAlreadyActive;

            lock (_stateLock)
            {
                ExpireStaleTypedEchoSuppressionLocked();

                if (_isPlayerSpeaking && !_speechStartInferred)
                {
                    _logger.Debug("Ignoring duplicate user-started-speaking event.", LogCategory.Player);
                    return;
                }

                // A VAD start can follow the interim that inferred a start. Promote that cycle to
                // explicit speech so consumers wait for its real stop, without restarting transcription.
                speechAlreadyActive = _isPlayerSpeaking;
                _isPlayerSpeaking = true;
                _speechStartInferred = false;
                _speechEndInferred = false;
                suppressTypedEcho = speechAlreadyActive
                    ? _suppressPlayerSpeechCycle
                    : HasRecentPendingTypedEchoLocked();
                _suppressPlayerSpeechCycle = suppressTypedEcho;
                _suppressPlayerSpeechCycleStartedUtc = suppressTypedEcho ? _utcNow() : DateTime.MinValue;
            }

            if (suppressTypedEcho)
            {
                _logger.Debug("Suppressing typed text echo user-started-speaking event.", LogCategory.Player);
                return;
            }

            _logger.Info("Player started speaking", LogCategory.Player);
            if (!speechAlreadyActive) HandleStart();
            _eventHub?.Publish(PlayerSpeakingStateChanged.StartedSpeaking(CurrentSessionId));
        }

        public void HandleStoppedSpeaking()
        {
            bool suppressTypedEcho;
            bool wasSpeaking;
            bool hasActiveSession;
            bool stopAlreadyInferred;

            lock (_stateLock)
            {
                ExpireStaleTypedEchoSuppressionLocked();

                wasSpeaking = _isPlayerSpeaking;
                hasActiveSession = !string.IsNullOrEmpty(_sessionId);
                suppressTypedEcho = _suppressPlayerSpeechCycle;
                stopAlreadyInferred = !wasSpeaking && _speechEndInferred;
                _isPlayerSpeaking = false;
                _speechStartInferred = false;
                _speechEndInferred = false;
                if (suppressTypedEcho)
                    ClearPlayerSpeechCycleSuppressionLocked();
            }

            if (suppressTypedEcho)
            {
                _logger.Debug("Suppressing typed text echo user-stopped-speaking event.", LogCategory.Player);
                return;
            }

            if (stopAlreadyInferred)
            {
                _logger.Debug(
                    "Ignoring user-stopped-speaking for a speech its final transcript already ended.",
                    LogCategory.Player);
                return;
            }

            if (!wasSpeaking && !hasActiveSession)
            {
                _logger.Debug(
                    "Ignoring user-stopped-speaking without an active speech session.",
                    LogCategory.Player);
                return;
            }

            _logger.Info("Player stopped speaking", LogCategory.Player);
            string sessionId = CurrentSessionId;
            HandleStop();
            _eventHub?.Publish(PlayerSpeakingStateChanged.StoppedSpeaking(sessionId));
        }

        public void HandleTranscription(UserTranscriptionPayload payload)
        {
            if (payload == null) return;

            string text = payload.Text ?? string.Empty;
            string normalizedText = NormalizeTranscriptText(text);

            bool suppressTypedEcho;
            bool startRealSpeechCycle;
            bool inferSpeechStart;
            lock (_stateLock)
            {
                ExpireStaleTypedEchoSuppressionLocked();
                suppressTypedEcho = TrySuppressTypedEchoTranscriptionLocked(normalizedText, out startRealSpeechCycle);
                inferSpeechStart = !suppressTypedEcho &&
                                   !payload.IsFinal &&
                                   !_isPlayerSpeaking;
                if (inferSpeechStart)
                {
                    _isPlayerSpeaking = true;
                    _speechStartInferred = true;
                    _speechEndInferred = false;
                }
            }

            if (suppressTypedEcho)
            {
                LogPlayerTranscription("Suppressed typed text echo", payload.IsFinal, text.Length);
                return;
            }

            // An interim is positive evidence that speech resumed; restore the acoustic cycle before publishing
            // transcript data. The inferred start is a lifecycle repair, see LifecycleRepairs.
            if (startRealSpeechCycle || inferSpeechStart)
            {
                _logger.Info("Player started speaking", LogCategory.Player);
                if (inferSpeechStart) _lifecycleRepairs?.RecordPlayerSpeechStartInferred();
                HandleStart();
                _eventHub?.Publish(inferSpeechStart
                    ? PlayerSpeakingStateChanged.StartedSpeakingFromTranscription(CurrentSessionId)
                    : PlayerSpeakingStateChanged.StartedSpeaking(CurrentSessionId));
            }

            LogPlayerTranscription("Received", payload.IsFinal, text.Length);

            if (payload.IsFinal)
            {
                HandleAsrFinal(text);
                EndInferredSpeech();
            }
            else
            {
                HandleInterim(text);
            }
        }

        /// <summary>
        ///     Ends a speech the SDK opened from an interim, at its final transcript. A service that sent no
        ///     user-started-speaking for it sends no stop either, so without this the player stays speaking
        ///     and the transcript never completes. A speech that voice activity started, or took over, is
        ///     left to its own stop: Hands Free sends a final for each segment while the player still talks.
        /// </summary>
        private void EndInferredSpeech()
        {
            string sessionId;
            lock (_stateLock)
            {
                if (!_isPlayerSpeaking || !_speechStartInferred) return;

                _isPlayerSpeaking = false;
                _speechStartInferred = false;
                _speechEndInferred = true;
                sessionId = _sessionId;
            }

            _logger.Info("Player stopped speaking", LogCategory.Player);
            HandleStop();
            _eventHub?.Publish(PlayerSpeakingStateChanged.StoppedSpeakingFromTranscription(sessionId));
        }

        /// <summary>
        ///     Ends the player's speech when the server has shown the player's turn is over but its
        ///     user-stopped-speaking was lost: a character started replying, or a group conversation resolved the
        ///     press. It ends the way that stop would, and the stop is ignored if it still arrives. Speech of a
        ///     typed line's echo is left to its own handling.
        /// </summary>
        /// <param name="requireFinal">
        ///     Only end a speech whose latest transcript is a final, so the player has gone quiet.
        /// </param>
        public void EndSpeechOnServerTurnEvidence(bool requireFinal)
        {
            string sessionId;
            bool startInferred;
            lock (_stateLock)
            {
                ExpireStaleTypedEchoSuppressionLocked();
                if (!_isPlayerSpeaking || _suppressPlayerSpeechCycle ||
                    (requireFinal && (!_finalIsLatest || !HasAnyFinalLocked())))
                    return;

                startInferred = _speechStartInferred;
                _isPlayerSpeaking = false;
                _speechStartInferred = false;
                _speechEndInferred = true;
                sessionId = _sessionId;
            }

            _logger.Info("Player stopped speaking: the server ended the turn without user-stopped-speaking",
                LogCategory.Player);
            HandleStop();
            _eventHub?.Publish(startInferred
                ? PlayerSpeakingStateChanged.StoppedSpeakingFromTranscription(sessionId)
                : PlayerSpeakingStateChanged.StoppedSpeaking(sessionId));
        }

        private void LogPlayerTranscription(string action, bool isFinal, int textLength)
        {
            if (!_logger.IsEnabled(LogLevel.Debug, LogCategory.Player)) return;

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                _logger.Debug(
                $"{action} player transcription: phase={(isFinal ? "final" : "interim")}, length={textLength}",
                LogCategory.Player);
        }

        public void HandleProcessedFinal(FinalUserTranscriptionPayload payload)
        {
            if (payload == null) return;

            string cleanedText = payload.Text ?? string.Empty;
            var speakerInfo = new SpeakerInfo(payload.SpeakerId, payload.SpeakerName, payload.ParticipantId);
            string messageId = ResolveFinalUserTranscriptionMessageId(payload.MessageId, cleanedText);
            TranscriptCorrelationQuality messageIdQuality = string.IsNullOrWhiteSpace(payload.MessageId)
                ? TranscriptCorrelationQuality.Inferred
                : TranscriptCorrelationQuality.Explicit;

            // Acknowledged first, so the line's 30 s wait can no longer report it once its echo is published.
            AcknowledgePendingTypedText(messageId);
            _eventHub?.Publish(FinalUserTranscriptionReceived.Create(cleanedText, speakerInfo, messageId,
                messageIdQuality));

            // A typed line's echo is complete as the processed final; anything else is the player's speech.
            if (string.IsNullOrWhiteSpace(messageId))
            {
                HandleProcessedFinal(cleanedText, speakerInfo);
                // The processed final ends an inferred speech that got no ASR final.
                EndInferredSpeech();
            }

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                {
                    if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                        _logger.Debug(
                        $"Received final player transcription: length={cleanedText.Length}, hasSpeakerName={!string.IsNullOrEmpty(payload.SpeakerName)}",
                        LogCategory.Player);
                }
        }

        public void HandleStart()
        {
            bool shouldCompletePrevious;
            lock (_stateLock)
            {
                if (_sessionActive && !_stopPending) return;
                shouldCompletePrevious = _stopPending && HasAnyFinalLocked();
            }

            if (shouldCompletePrevious) CompleteSession();
            StartNewSession();
        }

        public void HandleInterim(string interimText)
        {
            EnsureSession();
            string sessionId;
            lock (_stateLock)
            {
                _finalIsLatest = false;
                sessionId = _sessionId;
            }

            PublishPlayerTranscript(TranscriptionPhase.Interim, interimText, SpeakerInfo.Empty, sessionId);
        }

        public void HandleAsrFinal(string finalText)
        {
            EnsureSession();

            string sessionId;
            lock (_stateLock)
            {
                _asrFinalText = finalText ?? string.Empty;
                _receivedAsrFinal = _asrFinalText.Length > 0;
                _finalIsLatest = true;
                sessionId = _sessionId;
            }

            PublishPlayerTranscript(TranscriptionPhase.AsrFinal, finalText, SpeakerInfo.Empty, sessionId);
        }

        public void HandleProcessedFinal(string cleanedText, SpeakerInfo speakerInfo)
        {
            bool ignoreOrphanedProcessedFinal;

            lock (_stateLock)
            {
                ignoreOrphanedProcessedFinal = string.IsNullOrEmpty(_sessionId);
                if (!ignoreOrphanedProcessedFinal)
                {
                    _processedFinalText = cleanedText ?? string.Empty;
                    _receivedProcessedFinal = _processedFinalText.Length > 0;
                    _finalIsLatest = true;
                    CurrentSpeakerInfo = speakerInfo;
                    CancelGraceTimerLocked();
                }
            }

            if (ignoreOrphanedProcessedFinal)
            {
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.Player) == true)
                    _logger.Debug(
                        $"Late processed final without a speaking session: length={(cleanedText ?? string.Empty).Length}",
                        LogCategory.Player);
                return;
            }

            bool shouldComplete;
            lock (_stateLock) shouldComplete = _stopPending;
            if (shouldComplete) CompleteSession();
        }

        public void HandleProcessedFinal(string cleanedText) => HandleProcessedFinal(cleanedText, SpeakerInfo.Empty);

        public void HandleStop()
        {
            bool completeImmediately;

            lock (_stateLock)
            {
                if (string.IsNullOrEmpty(_sessionId)) return;

                _stopPending = true;
                _sessionActive = false;

                completeImmediately = _receivedProcessedFinal;
                bool scheduleGraceTimer = !_receivedProcessedFinal && _receivedAsrFinal;
                // A speech that produced no transcript ends without one.
                bool endWithoutTranscript = !_receivedProcessedFinal && !_receivedAsrFinal;

                if (completeImmediately || endWithoutTranscript) CancelGraceTimerLocked();
                if (scheduleGraceTimer) ScheduleGraceTimerLocked(_sessionId);

                if (endWithoutTranscript) ResetStateLocked();
            }

            if (completeImmediately) CompleteSession();
        }

        public void Reset()
        {
            lock (_stateLock)
            {
                CancelGraceTimerLocked();
                ResetStateLocked();
                _isPlayerSpeaking = false;
                _speechStartInferred = false;
                _speechEndInferred = false;
            }
        }

        private void StartNewSession()
        {
            string newSessionId;

            lock (_stateLock)
            {
                CancelGraceTimerLocked();
                ResetStateLocked();
                _sessionId = Guid.NewGuid().ToString("N");
                _sessionActive = true;
                newSessionId = _sessionId;
            }

            PublishPlayerTranscript(TranscriptionPhase.Listening, string.Empty, SpeakerInfo.Empty, newSessionId);
        }

        private void EnsureSession()
        {
            lock (_stateLock)
                if (!string.IsNullOrEmpty(_sessionId))
                    return;

            StartNewSession();
        }

        private void CompleteSession()
        {
            string sessionId;
            SpeakerInfo speakerInfo;

            lock (_stateLock)
            {
                if (_completionDispatched || string.IsNullOrEmpty(_sessionId))
                {
                    ResetStateLocked();
                    return;
                }

                sessionId = _sessionId;
                speakerInfo = CurrentSpeakerInfo;
                _completionDispatched = true;

                CancelGraceTimerLocked();
                ResetStateLocked();
            }

            PublishPlayerTranscript(TranscriptionPhase.Completed, string.Empty, speakerInfo, sessionId);
        }

        /// <summary>
        ///     Publishes one phase of the local player's voice turn. The turn is keyed by its speech session, and
        ///     the player's name is read when the event is delivered so a rename mid-turn applies.
        /// </summary>
        private void PublishPlayerTranscript(TranscriptionPhase phase, string text, SpeakerInfo speakerInfo,
            string sessionId)
        {
            if (_eventHub == null) return;

            string safeText = text ?? string.Empty;
            Dispatch(() => _eventHub.Publish(PlayerTranscriptReceived.Create(
                _playerSession.PlayerId,
                PlayerDisplayName.Resolve(_playerSession.PlayerName, speakerInfo),
                safeText,
                phase,
                speakerInfo: speakerInfo,
                turnId: sessionId,
                messageId: sessionId)));
        }

        private void ScheduleGraceTimerLocked(string sessionId)
        {
            CancelGraceTimerLocked();
            _processedFinalGraceCts = new CancellationTokenSource();
            _ = ExpireProcessedFinalGraceAsync(sessionId, _processedFinalGraceCts.Token);
        }

        private async Task ExpireProcessedFinalGraceAsync(string sessionId, CancellationToken cancellationToken)
        {
            try
            {
                await ConvaiTimers.Delay(ProcessedFinalGracePeriodMs, cancellationToken)
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            OnProcessedFinalGraceExpired(sessionId);
        }

        private void OnProcessedFinalGraceExpired(string sessionId)
        {
            bool shouldComplete;

            lock (_stateLock)
            {
                shouldComplete = !_completionDispatched &&
                                 _stopPending &&
                                 _receivedAsrFinal &&
                                 !_receivedProcessedFinal &&
                                 _sessionId == sessionId;
            }

            if (shouldComplete) CompleteSession();
        }

        /// <summary>
        ///     Retires a typed line once it has come back as the player's own final transcript. Other pending
        ///     lines stay: their echoes can still arrive.
        /// </summary>
        private void AcknowledgePendingTypedText(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId))
                return;

            lock (_stateLock)
            {
                if (RemovePendingTypedEchoLocked(messageId)) ClearPlayerSpeechCycleSuppressionLocked();
                _unconfirmedTypedSubmissions.Remove(messageId);
            }
        }

        private bool RemovePendingTypedEchoLocked(string messageId)
        {
            bool removed = false;
            for (int i = _pendingTypedEchoes.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(_pendingTypedEchoes[i].MessageId, messageId, StringComparison.Ordinal))
                    continue;

                _pendingTypedEchoes.RemoveAt(i);
                removed = true;
            }

            return removed;
        }

        private string ResolveFinalUserTranscriptionMessageId(string messageId, string text)
        {
            if (!string.IsNullOrWhiteSpace(messageId))
                return messageId;

            string normalizedText = NormalizeTranscriptText(text);
            if (normalizedText.Length == 0)
                return string.Empty;

            lock (_stateLock)
            {
                ExpireStaleTypedEchoSuppressionLocked();
                int index = IndexOfPendingTypedEchoLocked(normalizedText);
                return index >= 0 ? _pendingTypedEchoes[index].MessageId : string.Empty;
            }
        }

        private static string NormalizeTranscriptText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            return text.Trim().TrimEnd('.', '!', '?').Trim().ToLowerInvariant();
        }

        private void ExpireStaleTypedEchoSuppressionLocked()
        {
            DateTime now = _utcNow();
            for (int i = _pendingTypedEchoes.Count - 1; i >= 0; i--)
                if ((now - _pendingTypedEchoes[i].RegisteredAtUtc).TotalSeconds > TypedEchoWindowSeconds)
                    _pendingTypedEchoes.RemoveAt(i);

            if (_suppressPlayerSpeechCycle &&
                _suppressPlayerSpeechCycleStartedUtc != DateTime.MinValue &&
                (now - _suppressPlayerSpeechCycleStartedUtc).TotalSeconds > TypedEchoSpeechCycleSeconds)
            {
                _isPlayerSpeaking = false;
                ClearPlayerSpeechCycleSuppressionLocked();
            }
        }

        private bool HasRecentPendingTypedEchoLocked() => _pendingTypedEchoes.Count > 0;

        private bool TrySuppressTypedEchoTranscriptionLocked(string normalizedText, out bool startRealSpeechCycle)
        {
            startRealSpeechCycle = false;

            if (normalizedText.Length == 0)
                return false;

            if (_suppressPlayerSpeechCycle)
            {
                if (IsMatchingPendingTypedEchoLocked(normalizedText))
                    return true;

                // Real speech inside a suppressed cycle. The pending lines stay: their echoes can still come.
                ClearPlayerSpeechCycleSuppressionLocked();
                startRealSpeechCycle = _isPlayerSpeaking;
                return false;
            }

            if (!IsMatchingPendingTypedEchoLocked(normalizedText))
                return false;

            // The server repeats user-stopped-speaking after an echoed transcript; that stop is suppressed too.
            // The player is not marked as speaking: if the repeat never comes, a real start must still count.
            _suppressPlayerSpeechCycle = true;
            _suppressPlayerSpeechCycleStartedUtc = _utcNow();
            return true;
        }

        private int IndexOfPendingTypedEchoLocked(string normalizedText)
        {
            for (int i = 0; i < _pendingTypedEchoes.Count; i++)
                if (string.Equals(_pendingTypedEchoes[i].Text, normalizedText, StringComparison.Ordinal))
                    return i;

            return -1;
        }

        private bool IsMatchingPendingTypedEchoLocked(string normalizedText) =>
            IndexOfPendingTypedEchoLocked(normalizedText) >= 0;

        private void ClearPlayerSpeechCycleSuppressionLocked()
        {
            _suppressPlayerSpeechCycle = false;
            _suppressPlayerSpeechCycleStartedUtc = DateTime.MinValue;
        }

        private bool HasAnyFinalLocked() => _receivedAsrFinal || _receivedProcessedFinal;

        private void CancelGraceTimerLocked()
        {
            _processedFinalGraceCts?.Cancel();
            _processedFinalGraceCts?.Dispose();
            _processedFinalGraceCts = null;
        }

        private void ResetStateLocked()
        {
            _sessionId = string.Empty;
            _sessionActive = false;
            _receivedAsrFinal = false;
            _receivedProcessedFinal = false;
            _finalIsLatest = false;
            _stopPending = false;
            _completionDispatched = false;
            _asrFinalText = string.Empty;
            _processedFinalText = string.Empty;
            CurrentSpeakerInfo = SpeakerInfo.Empty;
        }

        private void Dispatch(Action action)
        {
            void SafeInvoke()
            {
                try
                {
                    action?.Invoke();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PlayerConversationInput] Exception in dispatch callback: {ex}");
                }
            }

            if (!_scheduler.TryScheduleOnMainThread(SafeInvoke))
                _logger.Warning("Failed to enqueue work on main thread scheduler.", LogCategory.Transport);
        }

        private readonly struct PendingTypedEcho
        {
            public PendingTypedEcho(string messageId, string text, DateTime registeredAtUtc)
            {
                MessageId = messageId;
                Text = text;
                RegisteredAtUtc = registeredAtUtc;
            }

            public string MessageId { get; }
            public string Text { get; }
            public DateTime RegisteredAtUtc { get; }
        }
    }
}
