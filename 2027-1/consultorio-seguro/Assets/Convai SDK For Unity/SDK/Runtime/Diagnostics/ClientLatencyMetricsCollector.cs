#nullable enable
using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Media;

namespace Convai.Runtime.Diagnostics
{
    /// <summary>
    ///     Collects client-side latency timestamps for the conversation pipeline when debug mode is enabled.
    ///     Records the player's stop and final transcript, and for each character's reply its first transcript,
    ///     speech start, first lip sync and audible audio. Writes one summary per reply, when the reply ends.
    /// </summary>
    internal sealed class ClientLatencyMetricsCollector : IDisposable
    {
        // Whether a character's reply answers the player; in a multi-character room only the conversation target's does.
        private readonly Func<string, bool>? _answersPlayer;
        // In a group conversation the server picks who answers, so the answer is the first character heard after the
        // player's stop.
        private readonly Func<bool>? _groupConversationActive;
        private readonly Func<bool?>? _clientBargeInAecActive;
        private readonly Func<bool> _isEnabled;
        private readonly object _lock = new();
        private readonly ILogger? _logger;

        // The reply each character is giving, from its first event until its turn completes.
        private readonly Dictionary<string, ReplyTimes> _replies = new(StringComparer.Ordinal);

        private SubscriptionToken? _audioPlaybackToken;
        private SubscriptionToken? _characterSpeechToken;
        private SubscriptionToken? _characterTranscriptToken;
        private SubscriptionToken? _characterTurnCompletedToken;
        private bool _disposed;
        private IEventHub? _eventHub;
        private SubscriptionToken? _lipSyncToken;
        private long? _playerFinalTranscriptAt;
        private SubscriptionToken? _playerFinalTranscriptToken;
        private SubscriptionToken? _playerSpeakingToken;
        private long? _playerStoppedSpeakingAt;
        private string? _groupAnswerer;
        private long? _clientSpeechCandidateTicks;
        private long? _firstClientCandidateAt;
        private long? _firstClientConfirmedAt;
        private int _clientCandidateCount;
        private bool _aecActiveAtLastClientMarker;

        public ClientLatencyMetricsCollector(
            IEventHub eventHub,
            Func<bool> isEnabled,
            ILogger? logger = null,
            Func<bool?>? clientBargeInAecActive = null,
            Func<string, bool>? answersPlayer = null,
            Func<bool>? groupConversationActive = null)
        {
            _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
            _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
            _logger = logger.WithSource(nameof(ClientLatencyMetricsCollector), LogCategory.Transport);
            _clientBargeInAecActive = clientBargeInAecActive;
            _answersPlayer = answersPlayer;
            _groupConversationActive = groupConversationActive;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unbind();
            _eventHub = null;
        }

        /// <summary>
        ///     Subscribes to transcript, speech, lip sync, audio playback and turn events. Call when room is composed.
        /// </summary>
        public void Bind()
        {
            if (_eventHub == null || _disposed) return;

            _playerSpeakingToken =
                _eventHub.Subscribe<PlayerSpeakingStateChanged>(HandlePlayerSpeakingStateChangedSafe);
            _playerFinalTranscriptToken =
                _eventHub.Subscribe<FinalUserTranscriptionReceived>(HandleFinalUserTranscriptionReceivedSafe);
            _characterTranscriptToken =
                _eventHub.Subscribe<CharacterTranscriptReceived>(HandleCharacterTranscriptReceivedSafe);
            _characterSpeechToken =
                _eventHub.Subscribe<CharacterSpeechStateChanged>(HandleCharacterSpeechStateChangedSafe);
            _lipSyncToken = _eventHub.Subscribe<LipSyncPackedDataReceived>(HandleLipSyncPackedDataReceivedSafe);
            _audioPlaybackToken = _eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(
                HandleCharacterAudioPlaybackStateChangedSafe);
            _characterTurnCompletedToken =
                _eventHub.Subscribe<CharacterTurnCompleted>(HandleCharacterTurnCompletedSafe);
        }

        /// <summary>
        ///     Unsubscribes from all events. Call when room composition is disposed.
        /// </summary>
        public void Unbind()
        {
            if (_eventHub == null) return;

            if (_playerSpeakingToken.HasValue)
            {
                _eventHub.Unsubscribe(_playerSpeakingToken.Value);
                _playerSpeakingToken = null;
            }

            if (_playerFinalTranscriptToken.HasValue)
            {
                _eventHub.Unsubscribe(_playerFinalTranscriptToken.Value);
                _playerFinalTranscriptToken = null;
            }

            if (_characterTranscriptToken.HasValue)
            {
                _eventHub.Unsubscribe(_characterTranscriptToken.Value);
                _characterTranscriptToken = null;
            }

            if (_characterSpeechToken.HasValue)
            {
                _eventHub.Unsubscribe(_characterSpeechToken.Value);
                _characterSpeechToken = null;
            }

            if (_lipSyncToken.HasValue)
            {
                _eventHub.Unsubscribe(_lipSyncToken.Value);
                _lipSyncToken = null;
            }

            if (_audioPlaybackToken.HasValue)
            {
                _eventHub.Unsubscribe(_audioPlaybackToken.Value);
                _audioPlaybackToken = null;
            }

            if (_characterTurnCompletedToken.HasValue)
            {
                _eventHub.Unsubscribe(_characterTurnCompletedToken.Value);
                _characterTurnCompletedToken = null;
            }
        }

        internal void RecordBargeInMarker(BargeInMarker marker)
        {
            if (!_isEnabled()) return;

            lock (_lock)
            {
                bool clientStage = marker.Stage is BargeInMarkerStage.ClientSpeechCandidate
                    or BargeInMarkerStage.ClientSpeechConfirmed;
                if (marker.Stage == BargeInMarkerStage.ClientSpeechCandidate)
                {
                    _clientSpeechCandidateTicks = marker.TimestampTicks;
                    _clientCandidateCount++;
                    _firstClientCandidateAt ??= Now();
                    _aecActiveAtLastClientMarker = marker.AecActive;
                }
                else if (marker.Stage == BargeInMarkerStage.ClientSpeechConfirmed)
                {
                    _firstClientConfirmedAt ??= Now();
                    _aecActiveAtLastClientMarker = marker.AecActive;
                }

                double? sinceCandidateMs = _clientSpeechCandidateTicks.HasValue
                    ? ElapsedMs(_clientSpeechCandidateTicks.Value, marker.TimestampTicks)
                    : null;
                // Only the on-device detector's stages measure echo cancellation.
                string payload =
                    $"stage={marker.Stage} trigger={marker.Trigger} affectedStreams={marker.AffectedStreams}" +
                    (clientStage ? $" aec={marker.AecActive}" : string.Empty) +
                    (sinceCandidateMs.HasValue ? $" sinceCandidate_ms={sinceCandidateMs.Value:F1}" : string.Empty);
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.Audio) == true)
                    _logger?.Debug($"[ClientBargeIn] {payload}", LogCategory.Audio);

                if (marker.Stage is BargeInMarkerStage.PlaybackRestored or BargeInMarkerStage.DuckCancelled)
                    _clientSpeechCandidateTicks = null;
            }
        }

        private void HandlePlayerSpeakingStateChangedSafe(PlayerSpeakingStateChanged e)
        {
            try
            {
                OnPlayerSpeakingStateChanged(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling PlayerSpeakingStateChanged: isSpeaking={e.IsSpeaking}. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleFinalUserTranscriptionReceivedSafe(FinalUserTranscriptionReceived e)
        {
            try
            {
                OnFinalUserTranscriptionReceived();
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling FinalUserTranscriptionReceived: messageId={e.MessageId}. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleCharacterTranscriptReceivedSafe(CharacterTranscriptReceived e)
        {
            try
            {
                OnCharacterTranscriptReceived(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling CharacterTranscriptReceived: characterId='{e.CharacterId}', participantId='{e.ParticipantId}'. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleCharacterSpeechStateChangedSafe(CharacterSpeechStateChanged e)
        {
            try
            {
                OnCharacterSpeechStateChanged(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling CharacterSpeechStateChanged: characterId='{e.CharacterId}', isSpeaking={e.IsSpeaking}. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleLipSyncPackedDataReceivedSafe(LipSyncPackedDataReceived e)
        {
            try
            {
                OnLipSyncPackedDataReceived(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling LipSyncPackedDataReceived: characterId='{e.CharacterId}', valid={e.IsValid}. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleCharacterAudioPlaybackStateChangedSafe(CharacterAudioPlaybackStateChanged e)
        {
            try
            {
                OnCharacterAudioPlaybackStateChanged(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling CharacterAudioPlaybackStateChanged: characterId='{e.CharacterId}', isPlaying={e.IsPlaying}. {ex}",
                    LogCategory.Events);
            }
        }

        private void HandleCharacterTurnCompletedSafe(CharacterTurnCompleted e)
        {
            try
            {
                OnCharacterTurnCompleted(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Failed handling CharacterTurnCompleted: characterId='{e.CharacterId}', turnId={e.TurnId}. {ex}",
                    LogCategory.Events);
            }
        }

        private void OnPlayerSpeakingStateChanged(PlayerSpeakingStateChanged e)
        {
            if (!_isEnabled()) return;
            if (!e.IsEndOfSpeech) return;

            lock (_lock)
            {
                _playerStoppedSpeakingAt = Now();
                _playerFinalTranscriptAt = null;
                // Replies under way answer what the player said before; the next ones answer this stop.
                _replies.Clear();
                _groupAnswerer = null;
            }
        }

        private void OnFinalUserTranscriptionReceived()
        {
            if (!_isEnabled()) return;

            lock (_lock)
            {
                if (_playerFinalTranscriptAt.HasValue) return;
                _playerFinalTranscriptAt = Now();
            }
        }

        private void OnCharacterTranscriptReceived(CharacterTranscriptReceived e)
        {
            if (!_isEnabled()) return;

            lock (_lock)
            {
                ReplyTimes reply = Reply(e.CharacterId);
                if (reply.FirstTranscript.HasValue) return;
                reply.FirstTranscript = Now();
            }
        }

        private void OnCharacterSpeechStateChanged(CharacterSpeechStateChanged e)
        {
            if (!_isEnabled()) return;

            lock (_lock)
            {
                // A stop is often a pause between sentences; the summary waits for the reply to complete.
                if (!e.IsSpeaking) return;

                ReplyTimes reply = Reply(e.CharacterId);
                if (reply.TtsStarted.HasValue) return;
                reply.TtsStarted = Now();
            }
        }

        private void OnLipSyncPackedDataReceived(LipSyncPackedDataReceived e)
        {
            if (!_isEnabled() || !e.IsValid) return;

            lock (_lock)
            {
                ReplyTimes reply = Reply(e.CharacterId);
                if (reply.FirstLipSync.HasValue) return;
                reply.FirstLipSync = Now();
            }
        }

        private void OnCharacterAudioPlaybackStateChanged(CharacterAudioPlaybackStateChanged e)
        {
            if (!_isEnabled() || !e.IsPlaying) return;

            lock (_lock)
            {
                if (_groupAnswerer == null && _playerStoppedSpeakingAt.HasValue &&
                    _groupConversationActive?.Invoke() == true)
                    _groupAnswerer = e.CharacterId ?? string.Empty;

                ReplyTimes reply = Reply(e.CharacterId);
                if (reply.AudioPlaying.HasValue) return;
                reply.AudioPlaying = Now();
            }
        }

        private void OnCharacterTurnCompleted(CharacterTurnCompleted e)
        {
            if (!_isEnabled()) return;

            lock (_lock)
            {
                string characterId = e.CharacterId ?? string.Empty;
                _replies.Remove(characterId, out ReplyTimes? reply);
                // Another character's reply neither answers the player nor uses up their stop.
                bool answersPlayer;
                if (_groupConversationActive?.Invoke() == true)
                {
                    answersPlayer = string.Equals(characterId, _groupAnswerer, StringComparison.Ordinal);
                    // A cut-short answer leaves the stop for whoever is heard next.
                    if (answersPlayer) _groupAnswerer = null;
                }
                else
                    answersPlayer = _answersPlayer?.Invoke(characterId) ?? true;

                LogTurnSummary(reply, e.WasCutShort || !answersPlayer);
            }
        }

        private ReplyTimes Reply(string? characterId)
        {
            string key = characterId ?? string.Empty;
            if (!_replies.TryGetValue(key, out ReplyTimes? reply))
                _replies[key] = reply = new ReplyTimes();
            return reply;
        }

        private void LogTurnSummary(ReplyTimes? reply, bool cutShort)
        {
            // Client barge-in evidence is relative to when the character became audible, not to
            // the player's last turn, so it is reported even for the opening turn.
            string bargeInPart = BuildClientBargeInSummary(reply);
            // The first reply that completes after the player's stop answers it; a cut-short reply did not.
            long? t0 = cutShort || reply == null ? null : _playerStoppedSpeakingAt;
            if (!t0.HasValue)
            {
                if (bargeInPart.Length == 0) return;
                LogSummaryLine(bargeInPart);
                ResetClientBargeIn();
                return;
            }

            double? stopToFinalPlayerMs = _playerFinalTranscriptAt.HasValue
                ? ElapsedMs(t0.Value, _playerFinalTranscriptAt.Value)
                : null;
            double? stopToFirstCharTranscriptMs = reply!.FirstTranscript.HasValue
                ? ElapsedMs(t0.Value, reply.FirstTranscript.Value)
                : null;
            double? stopToTtsStartedMs = reply.TtsStarted.HasValue
                ? ElapsedMs(t0.Value, reply.TtsStarted.Value)
                : null;
            double? stopToFirstLipSyncMs = reply.FirstLipSync.HasValue
                ? ElapsedMs(t0.Value, reply.FirstLipSync.Value)
                : null;
            double? stopToAudioPlayingMs = reply.AudioPlaying.HasValue
                ? ElapsedMs(t0.Value, reply.AudioPlaying.Value)
                : null;
            double? audioHoldMs = null;
            if (reply.TtsStarted.HasValue && reply.AudioPlaying.HasValue)
                audioHoldMs = ElapsedMs(reply.TtsStarted.Value, reply.AudioPlaying.Value);

            string playerPart = stopToFinalPlayerMs.HasValue
                ? $"Player: stop→finalTranscript={stopToFinalPlayerMs.Value:F0}ms"
                : "Player: (no final transcript this turn)";
            string charPart = "Character: ";
            if (stopToFirstCharTranscriptMs.HasValue)
                charPart += $"stop→firstTranscript={stopToFirstCharTranscriptMs.Value:F0}ms ";
            if (stopToTtsStartedMs.HasValue) charPart += $"stop→ttsStarted={stopToTtsStartedMs.Value:F0}ms ";
            if (stopToFirstLipSyncMs.HasValue) charPart += $"stop→firstLipSync={stopToFirstLipSyncMs.Value:F0}ms ";
            if (stopToAudioPlayingMs.HasValue) charPart += $"stop→audioPlaying={stopToAudioPlayingMs.Value:F0}ms ";
            if (audioHoldMs.HasValue) charPart += $"(ttsNotificationToPlaybackNotification={audioHoldMs.Value:F0}ms)";

            string summaryLine = $"{playerPart} | {charPart.TrimEnd()}";
            if (bargeInPart.Length > 0) summaryLine += $" | {bargeInPart}";
            LogSummaryLine(summaryLine);

            _playerStoppedSpeakingAt = null;
            _playerFinalTranscriptAt = null;
            ResetClientBargeIn();
        }

        private void LogSummaryLine(string summaryLine)
        {
            if (_logger?.IsEnabled(LogLevel.Info) == true)
                _logger?.Info($"[ClientLatency] {summaryLine}");
        }

        /// <summary>
        ///     What the local detector did during this character turn, measured from the moment
        ///     the character became audible. Printed every turn while the detector is running, so
        ///     "0 candidates" is distinguishable from "detection was off"; empty when it is not
        ///     running and raised nothing.
        /// </summary>
        private string BuildClientBargeInSummary(ReplyTimes? reply)
        {
            // Null when no detector is running; otherwise whether echo cancellation is live now.
            bool? aecAtTurnEnd = _clientBargeInAecActive?.Invoke();
            if (_clientCandidateCount == 0 && !aecAtTurnEnd.HasValue) return string.Empty;

            bool aecWarm = _clientCandidateCount > 0 ? _aecActiveAtLastClientMarker : aecAtTurnEnd!.Value;
            string part = $"ClientBargeIn: candidates={_clientCandidateCount} aecWarm={aecWarm}";
            if (aecAtTurnEnd.HasValue) part += $" aecAtTurnEnd={aecAtTurnEnd.Value}";
            if (reply?.AudioPlaying is not long audible) return part;

            if (_firstClientCandidateAt.HasValue)
                part += $" audioPlaying→firstCandidate={ElapsedMs(audible, _firstClientCandidateAt.Value):F0}ms";
            if (_firstClientConfirmedAt.HasValue)
                part += $" audioPlaying→firstConfirmed={ElapsedMs(audible, _firstClientConfirmedAt.Value):F0}ms";
            return part;
        }

        private void ResetClientBargeIn()
        {
            _firstClientCandidateAt = null;
            _firstClientConfirmedAt = null;
            _clientCandidateCount = 0;
            _aecActiveAtLastClientMarker = false;
        }

        // Stopwatch timestamps, so system clock changes cannot skew the deltas.
        private static long Now() => Stopwatch.GetTimestamp();

        private static double ElapsedMs(long from, long to) => (to - from) * 1000d / Stopwatch.Frequency;

        private sealed class ReplyTimes
        {
            public long? FirstTranscript;
            public long? TtsStarted;
            public long? FirstLipSync;
            public long? AudioPlaying;
        }
    }
}
