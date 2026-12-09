using System;
using System.Collections.Generic;
using System.Diagnostics;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Room;

namespace Convai.Runtime.Networking.Media
{
    internal enum BargeInTrigger
    {
        Manual = 0,
        ServerVoiceActivity = 1,
        ClientVoiceActivity = 2
    }

    internal enum BargeInMarkerStage
    {
        ClientSpeechCandidate = 0,
        ClientSpeechConfirmed = 1,
        DuckStarted = 2,
        DuckCancelled = 3,
        FadeStarted = 4,
        PlaybackRestored = 5,
        InterruptRequested = 6,
        InterruptSent = 7,
        ServerSpeechStarted = 8
    }

    internal readonly struct BargeInMarker
    {
        internal BargeInMarker(
            BargeInMarkerStage stage,
            BargeInTrigger trigger,
            int affectedStreams,
            long timestampTicks,
            bool aecActive = false)
        {
            Stage = stage;
            Trigger = trigger;
            AffectedStreams = affectedStreams;
            TimestampTicks = timestampTicks;
            AecActive = aecActive;
        }

        internal BargeInMarkerStage Stage { get; }
        internal BargeInTrigger Trigger { get; }
        internal int AffectedStreams { get; }
        internal long TimestampTicks { get; }

        /// <summary>Whether echo cancellation was verified running when the marker was raised.</summary>
        internal bool AecActive { get; }

        internal static BargeInMarker Create(
            BargeInMarkerStage stage,
            BargeInTrigger trigger,
            int affectedStreams = 0,
            bool aecActive = false) =>
            new(stage, trigger, affectedStreams, Stopwatch.GetTimestamp(), aecActive);
    }

    /// <summary>
    ///     Owns the client-side presentation state for a character interruption.
    ///     Transport messages, server VAD, and local VAD all converge here so duplicate
    ///     signals cannot restart envelopes or suppress multiple turns.
    /// </summary>
    internal sealed class BargeInCoordinator : IDisposable
    {
        internal const float DefaultDuckGain = 0.25f;
        internal const float DefaultDuckSeconds = 0.05f;
        internal const float DefaultRestoreSeconds = 0.1f;

        /// <summary>
        ///     How long after a reply's last speech stop its silent track stays a barge-in target, covering a
        ///     pause between sentences. A completion that comes late, or never, then cannot leave the idle
        ///     track a target for the player's next turn.
        /// </summary>
        internal const double SilentReplyWindowSeconds = 2d;

        private readonly Func<AudioTrackManager> _audioTrackManagerProvider;
        private readonly Func<ResolvedTurnTakingOptions> _turnTakingOptionsProvider;
        private readonly Action<BargeInMarker> _markerSink;
        private readonly Func<DateTime> _utcNow;

        // In a multi-character room only the conversation target stops for the player; the others keep talking.
        private readonly Func<string, bool> _isInterruptTarget;
        private readonly HashSet<string> _duckedCharacterIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, BargeInTrigger> _interruptionTriggers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _interruptedUtteranceIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _lastUtteranceIds = new(StringComparer.Ordinal);

        // Characters giving a reply, from its first speech until the reply completes, by the reply's turn id.
        // A pause between sentences keeps the character here, so an interruption still reaches the reply; its
        // silent track only within SilentReplyWindowSeconds of the last stop.
        private readonly Dictionary<string, string> _respondingTurnIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> _stoppedAfterInterruption = new(StringComparer.Ordinal);

        // When each character's latest speech stop happened; a start clears it.
        private readonly Dictionary<string, DateTime> _lastSpeechStops = new(StringComparer.Ordinal);
        private BargeInTrigger _activeTrigger;
        private readonly Dictionary<string, string> _quietCaptureReplyIds = new(StringComparer.Ordinal);
        private bool _explicitCaptureProtection;
        private readonly Dictionary<string, string> _requestedInterruptionReplyIds = new(StringComparer.Ordinal);

        internal void ObserveInterruptRequested()
        {
            foreach (string characterId in _respondingTurnIds.Keys)
            {
                if (!_isInterruptTarget(characterId)) continue;
                _lastUtteranceIds.TryGetValue(characterId, out string replyId);
                _requestedInterruptionReplyIds[characterId] = replyId ?? string.Empty;
            }
        }

        /// <summary>Quiets the current target before an explicit microphone open when requested AEC is unavailable.</summary>
        internal void BeginExplicitCaptureProtection()
        {
            _explicitCaptureProtection = true;
            AudioTrackManager manager = _audioTrackManagerProvider();
            if (manager == null) return;
            foreach (string characterId in _respondingTurnIds.Keys)
            {
                if (!_isInterruptTarget(characterId) ||
                    !manager.QuietCharacterAudioForCapture(characterId, CanInterruptSilently(characterId))) continue;
                _lastUtteranceIds.TryGetValue(characterId, out string replyId);
                _quietCaptureReplyIds[characterId] = replyId ?? string.Empty;
                // Protection owns this zero-gain duck. A cancelled VAD candidate must not undo it.
                _duckedCharacterIds.Remove(characterId);
            }
            // Playback can arrive before server speech metadata. Quiet it immediately, but keep
            // restoration conservative until a response identity is known.
            manager.QuietAudibleCharactersForCapture(_isInterruptTarget, characterId =>
            {
                _lastUtteranceIds.TryGetValue(characterId, out string replyId);
                _quietCaptureReplyIds[characterId] = replyId ?? string.Empty;
                _duckedCharacterIds.Remove(characterId);
            });
        }

        internal void EndExplicitCaptureProtection()
        {
            _explicitCaptureProtection = false;
            foreach (var quiet in _quietCaptureReplyIds)
            {
                if (_interruptedUtteranceIds.ContainsKey(quiet.Key) ||
                    (_requestedInterruptionReplyIds.TryGetValue(quiet.Key, out string interruptedReply) &&
                     string.Equals(interruptedReply, quiet.Value, StringComparison.Ordinal)) ||
                    !_respondingTurnIds.ContainsKey(quiet.Key) ||
                    !_lastUtteranceIds.TryGetValue(quiet.Key, out string replyId) ||
                    !string.Equals(replyId, quiet.Value, StringComparison.Ordinal)) continue;
                _audioTrackManagerProvider()?.RestoreQuietCharacterAudioAfterCapture(quiet.Key);
            }
            // Keep response identities until fresh speech. A completed/cancelled reply is never restored here.
        }

        internal BargeInCoordinator(
            Func<AudioTrackManager> audioTrackManagerProvider,
            Func<ResolvedTurnTakingOptions> turnTakingOptionsProvider,
            Action<BargeInMarker> markerSink = null,
            Func<DateTime> utcNow = null,
            Func<string, bool> isInterruptTarget = null)
        {
            _audioTrackManagerProvider = audioTrackManagerProvider ??
                                         throw new ArgumentNullException(nameof(audioTrackManagerProvider));
            _turnTakingOptionsProvider = turnTakingOptionsProvider ??
                                         throw new ArgumentNullException(nameof(turnTakingOptionsProvider));
            _markerSink = markerSink;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _isInterruptTarget = isInterruptTarget ?? (_ => true);
        }

        internal bool IsInterrupted => _interruptedUtteranceIds.Count > 0;
        internal bool IsDucked => _duckedCharacterIds.Count > 0;

        internal bool HasActivePlayback
        {
            get
            {
                AudioTrackManager manager = _audioTrackManagerProvider();
                if (manager == null)
                    return false;

                foreach (string characterId in _respondingTurnIds.Keys)
                {
                    if (_isInterruptTarget(characterId) &&
                        manager.IsCharacterAudioInterruptible(characterId, CanInterruptSilently(characterId)))
                        return true;
                }

                return false;
            }
        }

        /// <summary>
        ///     Whether a reply is in a silent pause between sentences: the conversation target's playback is
        ///     silent and can still be interrupted, and no character's audio is playing. Any character's audio
        ///     reaches the microphone through the same speakers, so one that is not the target counts too.
        /// </summary>
        internal bool IsReplyPaused
        {
            get
            {
                AudioTrackManager manager = _audioTrackManagerProvider();
                return manager != null && !manager.IsAnyCharacterAudioPlaying && HasActivePlayback;
            }
        }

        internal bool Duck(BargeInTrigger trigger)
        {
            if (IsDucked || _explicitCaptureProtection)
                return false;

            ResolvedTurnTakingOptions options = ResolveOptions();
            if (!options.SmoothInterruption)
                return false;

            AudioTrackManager manager = _audioTrackManagerProvider();
            if (manager == null)
                return false;

            int affected = 0;
            foreach (string characterId in _respondingTurnIds.Keys)
            {
                if (!_isInterruptTarget(characterId) ||
                    !manager.DuckCharacterAudio(
                        characterId,
                        DefaultDuckGain,
                        DefaultDuckSeconds,
                        CanInterruptSilently(characterId)))
                    continue;

                _duckedCharacterIds.Add(characterId);
                affected++;
            }

            if (affected == 0)
                return false;

            _activeTrigger = trigger;
            Record(BargeInMarkerStage.DuckStarted, trigger, affected);
            return true;
        }

        internal bool Commit(BargeInTrigger trigger)
        {
            ResolvedTurnTakingOptions options = ResolveOptions();
            if (!options.SmoothInterruption)
                return false;

            AudioTrackManager manager = _audioTrackManagerProvider();
            if (manager == null)
                return false;

            bool hadDuckedTargets = IsDucked;
            if (hadDuckedTargets)
            {
                foreach (string characterId in _duckedCharacterIds)
                {
                    if (!_respondingTurnIds.ContainsKey(characterId))
                    {
                        manager.RestoreInterruptedCharacterAudio(
                            characterId,
                            DefaultRestoreSeconds);
                    }
                }
            }

            int affected = 0;
            foreach (string characterId in _respondingTurnIds.Keys)
            {
                // A ducked character that stopped being the target in the meantime is restored, not faded.
                if (!_isInterruptTarget(characterId) ||
                    !manager.CommitCharacterAudioInterruption(
                        characterId,
                        options.BargeInFadeOutSeconds,
                        CanInterruptSilently(characterId)))
                {
                    if (hadDuckedTargets && _duckedCharacterIds.Contains(characterId))
                    {
                        manager.RestoreInterruptedCharacterAudio(
                            characterId,
                            DefaultRestoreSeconds);
                    }

                    continue;
                }

                _lastUtteranceIds.TryGetValue(characterId, out string utteranceId);
                _interruptedUtteranceIds[characterId] = utteranceId ?? string.Empty;
                _interruptionTriggers[characterId] = trigger;
                _stoppedAfterInterruption.Remove(characterId);
                affected++;
            }

            _duckedCharacterIds.Clear();
            if (affected == 0)
                return false;

            _activeTrigger = trigger;
            Record(BargeInMarkerStage.FadeStarted, trigger, affected);
            return true;
        }

        internal bool CancelDuck()
        {
            if (!IsDucked)
                return false;

            AudioTrackManager manager = _audioTrackManagerProvider();
            int affected = 0;
            if (manager != null)
            {
                foreach (string characterId in _duckedCharacterIds)
                {
                    if (manager.RestoreInterruptedCharacterAudio(
                            characterId,
                            DefaultRestoreSeconds))
                        affected++;
                }
            }

            Record(BargeInMarkerStage.DuckCancelled, _activeTrigger, affected);
            _duckedCharacterIds.Clear();
            if (!IsInterrupted)
                _activeTrigger = default;
            return true;
        }

        /// <summary>
        ///     A reply ended: its character stops responding, unless it has already started a newer reply.
        ///     Speech from a participant not yet bound to a character is keyed by its participant id, while its
        ///     completion names the room's character, so the completion ends a reply under either key.
        /// </summary>
        internal void ObserveTurnCompleted(CharacterTurnCompleted completion)
        {
            StopResponding(completion.CharacterId, completion.TurnId);
            StopResponding(completion.ParticipantId, completion.TurnId);
        }

        private void StopResponding(string key, string completedTurnId)
        {
            if (string.IsNullOrEmpty(key) || !_respondingTurnIds.TryGetValue(key, out string turnId)) return;
            if (!string.IsNullOrEmpty(turnId) && !string.IsNullOrEmpty(completedTurnId) &&
                !string.Equals(turnId, completedTurnId, StringComparison.Ordinal))
                return;

            _respondingTurnIds.Remove(key);
        }

        internal void ObserveCharacterSpeech(CharacterSpeechStateChanged speechEvent)
        {
            string characterId = speechEvent.CharacterId;
            if (string.IsNullOrWhiteSpace(characterId))
                return;

            // A stop is a pause until the reply completes; the character keeps responding. The window is
            // measured against this coordinator's own clock, not the event's Timestamp: a publisher-supplied
            // clock (DateTime.Now, or default when unset) would not agree with the injected _utcNow.
            if (!speechEvent.IsSpeaking)
            {
                _lastSpeechStops[characterId] = _utcNow();
                if (_interruptedUtteranceIds.ContainsKey(characterId))
                    _stoppedAfterInterruption.Add(characterId);
                return;
            }

            string replyId = ReplyId(speechEvent);
            if (_requestedInterruptionReplyIds.TryGetValue(characterId, out string requestedReply) &&
                !string.Equals(replyId, requestedReply, StringComparison.Ordinal))
                _requestedInterruptionReplyIds.Remove(characterId);
            if (_quietCaptureReplyIds.TryGetValue(characterId, out string quietReply) &&
                !string.Equals(replyId, quietReply, StringComparison.Ordinal))
            {
                // A new reply owns its own presentation. Never revive the response the PTT press cancelled.
                _audioTrackManagerProvider()?.RestoreQuietCharacterAudioAfterCapture(characterId);
                _quietCaptureReplyIds.Remove(characterId);
            }
            _respondingTurnIds[characterId] = speechEvent.TurnId ?? string.Empty;
            _lastSpeechStops.Remove(characterId);
            if (_interruptedUtteranceIds.TryGetValue(
                    characterId,
                    out string interruptedUtteranceId))
            {
                bool utteranceChanged =
                    !string.IsNullOrWhiteSpace(interruptedUtteranceId) &&
                    !string.IsNullOrWhiteSpace(replyId) &&
                    !string.Equals(replyId, interruptedUtteranceId, StringComparison.Ordinal);

                if (_stoppedAfterInterruption.Contains(characterId) || utteranceChanged)
                    Restore(characterId);
            }

            _lastUtteranceIds[characterId] = replyId;
            if (_explicitCaptureProtection && _isInterruptTarget(characterId) &&
                _audioTrackManagerProvider()?.QuietCharacterAudioForCapture(characterId, true) == true)
                _quietCaptureReplyIds[characterId] = replyId;
        }

        // A responding character's silent track is a barge-in target while it is speaking and within the window
        // after its last stop. Audible playback is a target either way.
        private bool CanInterruptSilently(string characterId) =>
            !_lastSpeechStops.TryGetValue(characterId, out DateTime stoppedAt) ||
            (_utcNow() - stoppedAt).TotalSeconds <= SilentReplyWindowSeconds;

        // The reply's turn id; the server's response id for speech events published without one.
        private static string ReplyId(CharacterSpeechStateChanged speechEvent) =>
            string.IsNullOrEmpty(speechEvent.TurnId) ? speechEvent.UtteranceId ?? string.Empty : speechEvent.TurnId;

        /// <summary>
        ///     Undoes this client's fade for the character whose server refused the interrupt
        ///     (<c>no_target</c>, <c>worker_finished</c> or a failure). The fade was committed before the
        ///     interrupt was sent, and a character the server did not stop is still talking. A success,
        ///     including a debounced duplicate, keeps the fade.
        /// </summary>
        internal bool ObserveInterruptResult(ServerCommandResultReceived result)
        {
            if (result.Succeeded || !string.Equals(result.CommandType, "interrupt-bot", StringComparison.Ordinal))
                return false;

            bool requested = _requestedInterruptionReplyIds.Remove(result.CharacterId);
            if (_interruptedUtteranceIds.ContainsKey(result.CharacterId))
            {
                Restore(result.CharacterId);
                return true;
            }
            // Smooth interruption may be off. A rejected request can release its temporary quiet
            // only after capture closes and only while the same response still owns playback.
            return requested && !_explicitCaptureProtection &&
                   _respondingTurnIds.ContainsKey(result.CharacterId) &&
                   _quietCaptureReplyIds.TryGetValue(result.CharacterId, out string quietReply) &&
                   _lastUtteranceIds.TryGetValue(result.CharacterId, out string currentReply) &&
                   string.Equals(quietReply, currentReply, StringComparison.Ordinal) &&
                   _audioTrackManagerProvider()?.RestoreQuietCharacterAudioAfterCapture(result.CharacterId) == true;
        }

        internal void Reset()
        {
            AudioTrackManager manager = _audioTrackManagerProvider();
            if (manager != null)
            {
                foreach (string characterId in _duckedCharacterIds)
                    manager.RestoreInterruptedCharacterAudio(characterId, 0f);
                foreach (string characterId in _interruptedUtteranceIds.Keys)
                    manager.RestoreInterruptedCharacterAudio(characterId, 0f);
                foreach (string characterId in _quietCaptureReplyIds.Keys)
                    manager.RestoreQuietCharacterAudioAfterCapture(characterId);
            }

            ResetForConnectionBoundary();
        }

        /// <summary>
        ///     Drops connection-scoped speech evidence without touching playback. Teardown clears
        ///     the registrations immediately afterward, so restoring here could briefly republish
        ///     an inaudible WebGL element as active.
        /// </summary>
        internal void ResetForConnectionBoundary()
        {
            _duckedCharacterIds.Clear();
            _interruptionTriggers.Clear();
            _interruptedUtteranceIds.Clear();
            _lastUtteranceIds.Clear();
            _respondingTurnIds.Clear();
            _stoppedAfterInterruption.Clear();
            _lastSpeechStops.Clear();
            _quietCaptureReplyIds.Clear();
            _requestedInterruptionReplyIds.Clear();
            _explicitCaptureProtection = false;
            _activeTrigger = default;
        }

        public void Dispose() => ResetForConnectionBoundary();

        private void Restore(string characterId)
        {
            BargeInTrigger trigger = _interruptionTriggers.TryGetValue(
                characterId,
                out BargeInTrigger interruptedTrigger)
                ? interruptedTrigger
                : _activeTrigger;
            bool restored = _audioTrackManagerProvider()?.RestoreInterruptedCharacterAudio(
                characterId,
                DefaultRestoreSeconds) ?? false;

            _interruptionTriggers.Remove(characterId);
            _interruptedUtteranceIds.Remove(characterId);
            _stoppedAfterInterruption.Remove(characterId);
            if (_explicitCaptureProtection && _isInterruptTarget(characterId) &&
                _audioTrackManagerProvider()?.QuietCharacterAudioForCapture(characterId, true) == true)
            {
                _lastUtteranceIds.TryGetValue(characterId, out string replyId);
                _quietCaptureReplyIds[characterId] = replyId ?? string.Empty;
            }
            Record(BargeInMarkerStage.PlaybackRestored, trigger, restored ? 1 : 0);
            if (!IsInterrupted && !IsDucked)
                _activeTrigger = default;
        }

        private ResolvedTurnTakingOptions ResolveOptions() =>
            _turnTakingOptionsProvider() ?? ResolvedTurnTakingOptions.DefaultHandsFree;

        private void Record(
            BargeInMarkerStage stage,
            BargeInTrigger trigger,
            int affectedStreams = 0) =>
            _markerSink?.Invoke(BargeInMarker.Create(stage, trigger, affectedStreams));
    }
}
