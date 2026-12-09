using System;
using System.Globalization;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Protocol.LipSync;
using Convai.Runtime.Room;
using ILogger = Convai.Domain.Logging.ILogger;
using Unity.Profiling;

namespace Convai.Modules.LipSync
{
    /// <summary>
    ///     Bridges Convai SDK events (IEventHub) to the LipSync playback engine.
    ///     Subscribes to LipSyncPackedDataReceived, LipSyncResponseLifecycleChanged, and CharacterAudioPlaybackStateChanged.
    ///     Filters by character, feeds frames to the engine, gates playback start on actual audio signal,
    ///     and completes indexed playback at its audio boundary or after a bounded terminal stall.
    /// </summary>
    internal sealed class ConvaiLipSyncBridge : IDisposable
    {
        private static readonly ProfilerMarker TickMarker = new("Convai.LipSync.Bridge.Tick");

        private const double CompletionTailSeconds = 0.25d;
        private const float CompletionStallTimeoutSeconds = 0.5f;

        /// <summary>How long to wait after owner-matched turn stats with a frame-count mismatch before force-ending.</summary>
        private const float StatsMismatchGraceSeconds = 0.4f;

        /// <summary>
        ///     How long without a new chunk before a response's input is taken as fully delivered.
        ///     Measured cadence on a live room: chunks every 0.11–0.18 s while a response streams, and
        ///     the last chunk 1–1.9 s before the frames run out. Twice the widest gap.
        /// </summary>
        internal const float InputSettleSeconds = 0.6f;

        // When the engine last ran out of frames, so the hold before the close can be reported.
        private float _starvingHeldSeconds = -1f;

        private float _secondsSinceLastChunk = float.PositiveInfinity;

        private readonly LipSyncPlaybackEngine _engine;
        private readonly LipSyncProfileId _lockedProfile;
        private readonly ILogger _logger;
        private readonly IConvaiRoomAudioService _roomAudioService;
        private readonly IndexedLipSyncSession _session;
        private SubscriptionToken _audioPlaybackToken;
        private Func<string> _characterIdSource;
        private Func<string, bool> _matchesCharacter;
        private SubscriptionToken _dataToken;
        private bool _disposed;


        private IEventHub _eventHub;
        private bool _isAudioPlaybackActiveForCharacter;
        private bool _isCharacterSpeaking;
        private DateTime? _lastAudioPlaybackStartedUtc;
        private DateTime? _lastAudioPlaybackStoppedUtc;
        private SubscriptionToken _timelineResetToken;
        private SubscriptionToken _stopToken;
        private SubscriptionToken _turnStatsToken;
        private SubscriptionToken _responseLifecycleToken;
        private SubscriptionToken _sessionStateToken;
        private SubscriptionToken _turnCompletedToken;

        public ConvaiLipSyncBridge(
            LipSyncPlaybackEngine engine,
            LipSyncProfileId lockedProfile,
            IConvaiRoomAudioService roomAudioService = null,
            ILogger logger = null)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _lockedProfile = lockedProfile;
            _roomAudioService = roomAudioService;
            _logger = (logger ?? ConvaiLogger.Instance).WithSource(nameof(ConvaiLipSyncBridge), LogCategory.LipSync);
            _session = new IndexedLipSyncSession(
                TryReadAudioTimelineSnapshot,
                TryReadAudioMediaTimelineSnapshot);
        }

        // Read on every use: ConvaiCharacter.Configure can change the ID after Bind, and the room
        // audio service keys its sample clock by the character's current ID.
        private string CurrentCharacterId => _characterIdSource?.Invoke()?.Trim() ?? string.Empty;

        private AudioTimelineSnapshot? TryReadAudioTimelineSnapshot()
        {
            if (_roomAudioService != null &&
                _roomAudioService.TryGetCharacterAudioTimeline(CurrentCharacterId, out AudioTimelineSnapshot snapshot))
                return snapshot;

            return null;
        }

        private AudioMediaTimelineSnapshot? TryReadAudioMediaTimelineSnapshot()
        {
            if (_roomAudioService != null &&
                _roomAudioService.TryGetCharacterAudioMediaTimeline(
                    CurrentCharacterId,
                    out AudioMediaTimelineSnapshot snapshot))
                return snapshot;

            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            Unbind();
        }

        /// <summary>
        ///     Binds to the event hub and subscribes to lip sync data, speech state, and audio playback events.
        ///     Playback starts only after <see cref="CharacterAudioPlaybackStateChanged" /> reports audible playback.
        ///     Speech stop arms the completion watchdog, but speech state does not gate onset because server speech
        ///     state can lag WebGL HTML audio playback and push lip sync behind audible speech.
        ///     <paramref name="matchesCharacter" /> decides whether an event's id names the bound character;
        ///     without it the id must equal the one <paramref name="characterId" /> returns.
        ///     <paramref name="characterId" /> is read on every use, so the bridge follows a character
        ///     whose ID changes after binding.
        /// </summary>
        public void Bind(IEventHub eventHub, Func<string> characterId, Func<string, bool> matchesCharacter = null)
        {
            Unbind();
            _eventHub = eventHub;
            _characterIdSource = characterId;
            _matchesCharacter = matchesCharacter;
            ClearConnectionAudioAndSpeechState();
            _session.Reset(clearFutureResponses: true);

            if (_eventHub == null || string.IsNullOrWhiteSpace(CurrentCharacterId))
            {
                if (CanLogDebug)
                    LogDebug($"Bind skipped: eventHubNull={_eventHub == null}, characterId='{CurrentCharacterId}'.");
                return;
            }

            _dataToken = _eventHub.Subscribe<LipSyncPackedDataReceived>(OnPackedDataReceived);
            _responseLifecycleToken = _eventHub.Subscribe<LipSyncResponseLifecycleChanged>(OnResponseLifecycleChanged);
            _audioPlaybackToken = _eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(OnAudioPlaybackStateChanged);
            _turnStatsToken = _eventHub.Subscribe<BlendshapeTurnStatsReceived>(OnBlendshapeTurnStatsReceived);
            _timelineResetToken = _eventHub.Subscribe<LipSyncTimelineResetRequested>(OnTimelineResetRequested);
            _stopToken = _eventHub.Subscribe<CharacterLipSyncStopRequested>(OnStopRequested);
            _sessionStateToken = _eventHub.Subscribe<SessionStateChanged>(OnSessionStateChanged);
            _turnCompletedToken = _eventHub.Subscribe<CharacterTurnCompleted>(OnCharacterTurnCompleted);
            RestoreExistingBrowserPlaybackState();
            if (CanLogDebug)
                LogDebug($"Bound: characterId='{CurrentCharacterId}', profile='{_lockedProfile}'.");
        }

        private void RestoreExistingBrowserPlaybackState()
        {
            AudioMediaTimelineSnapshot? snapshot = TryReadAudioMediaTimelineSnapshot();
            if (!snapshot.HasValue || snapshot.Value.State != AudioTimelinePlaybackState.Playing)
                return;

            // A WebGL media element can already be playing when this character module binds.
            // Its one immediate PlaybackStarted callback may therefore have been published before
            // the subscriptions above existed. Reconcile from the per-character media source;
            // the room-wide IsAudioPlaybackActive flag is only browser permission state. An
            // underrun is not sufficient because waiting/stalled can precede the first audible
            // sample; the element will publish playing after this bridge is bound when it resumes.
            DateTime timestamp = DateTime.UtcNow;
            _isAudioPlaybackActiveForCharacter = true;
            _lastAudioPlaybackStartedUtc = timestamp;
            _session.Timeline.RecordAudioStart(timestamp);
            if (CanLogDebug)
                LogDebug("Recovered existing per-character browser playback during Bind.");
        }

        public void Unbind()
        {
            if (!string.IsNullOrWhiteSpace(CurrentCharacterId))
            {
                if (CanLogDebug)
                    LogDebug(
                        $"Unbind: characterId='{CurrentCharacterId}', state='{_engine.State}', indexed={_session.HasIndexedStream}.");
            }

            if (_eventHub != null)
            {
                if (_dataToken != default)
                {
                    _eventHub.Unsubscribe(_dataToken);
                    _dataToken = default;
                }

                if (_responseLifecycleToken != default)
                {
                    _eventHub.Unsubscribe(_responseLifecycleToken);
                    _responseLifecycleToken = default;
                }

                if (_audioPlaybackToken != default)
                {
                    _eventHub.Unsubscribe(_audioPlaybackToken);
                    _audioPlaybackToken = default;
                }

                if (_turnStatsToken != default)
                {
                    _eventHub.Unsubscribe(_turnStatsToken);
                    _turnStatsToken = default;
                }

                if (_timelineResetToken != default)
                {
                    _eventHub.Unsubscribe(_timelineResetToken);
                    _timelineResetToken = default;
                }

                if (_stopToken != default)
                {
                    _eventHub.Unsubscribe(_stopToken);
                    _stopToken = default;
                }

                if (_sessionStateToken != default)
                {
                    _eventHub.Unsubscribe(_sessionStateToken);
                    _sessionStateToken = default;
                }

                if (_turnCompletedToken != default)
                {
                    _eventHub.Unsubscribe(_turnCompletedToken);
                    _turnCompletedToken = default;
                }
            }

            _eventHub = null;
            _characterIdSource = null;
            _matchesCharacter = null;
            ClearConnectionAudioAndSpeechState();
            _session.Reset(clearFutureResponses: true);
        }

        /// <summary>
        ///     Clears the connection-scoped audio and speech flags: whether the character is
        ///     currently audible or speaking, and the timestamps derived from those signals.
        ///     Shared by <see cref="Bind" />, <see cref="Unbind" />, and <see cref="OnSessionStateChanged" />,
        ///     none of which apply to a connection that no longer exists.
        /// </summary>
        private void ClearConnectionAudioAndSpeechState()
        {
            _isAudioPlaybackActiveForCharacter = false;
            _isCharacterSpeaking = false;
            _lastAudioPlaybackStartedUtc = null;
            _lastAudioPlaybackStoppedUtc = null;
        }

        /// <summary>
        ///     Every new server pipeline starts with <see cref="SessionState.Connecting" /> and numbers
        ///     its replies from <c>&lt;session&gt;:r1</c> again. A resumed session keeps the same session
        ///     id, so ids retired in the previous connection come back; forget every response here.
        ///     The connection-scoped audio and speech flags are cleared too: the old connection's
        ///     teardown may never have published a speech-stop, so a character audible when the
        ///     connection dropped would otherwise still read as audible and speaking on the new one,
        ///     letting silent PCM bootstrap the next response early. A transport-level
        ///     <see cref="SessionState.Reconnecting" /> keeps the same pipeline, ids, and audio, so it
        ///     changes nothing. Ending the session also stops buffered animation immediately,
        ///     because remote audio teardown may not publish a playback-stopped event.
        /// </summary>
        private void OnSessionStateChanged(SessionStateChanged evt)
        {
            if (_disposed || _eventHub == null) return;
            if (evt.NewState != SessionState.Connecting && evt.NewState != SessionState.Disconnecting &&
                evt.NewState != SessionState.Disconnected && evt.NewState != SessionState.Error) return;

            if (CanLogDebug)
                LogDebug(
                    $"Session {evt.NewState}: clearing response state. state='{_engine.State}', indexed={_session.HasIndexedStream}, parked={_session.HasFutureResponses}.");
            if (_engine.State != PlaybackState.Idle) _engine.Stop();
            ClearConnectionAudioAndSpeechState();
            _session.Reset(clearFutureResponses: true);
        }

        /// <summary>
        ///     Advances bridge-side timers. Called once per frame by the runtime controller.
        ///     Ends the indexed stream when the stats-mismatch grace window expires without the
        ///     missing frames arriving (Web SDK "grace window" pattern — a lost trailing chunk must
        ///     not leave the stream open forever).
        /// </summary>
        public void Tick(float deltaTime)
        {
            using ProfilerMarker.AutoScope _ = TickMarker.Auto();

            if (_disposed) return;

            // Before the watchdogs, because this is the one that does not need a timeout: it acts on
            // evidence that is already conclusive, and leaves the timeout paths to the cases that
            // are not.
            if (_session.HasIndexedStream) _secondsSinceLastChunk += Math.Max(0f, deltaTime);
            _starvingHeldSeconds = _engine.State == PlaybackState.Starving
                ? Math.Max(0f, _starvingHeldSeconds) + Math.Max(0f, deltaTime)
                : -1f;

            TickAudibleStreamEnd();
            TickAudibleHandover();

            // Run an already-armed completion watchdog before stats can arm a new one. This keeps
            // the full no-progress timeout instead of charging the stats grace tick twice.
            TickCompletionWatchdog(deltaTime);
            TickStatsGrace(deltaTime);
            TickGapRecovery();
            TickAuthoritativeClockGate();
            CleanupCompletedIndexedStream();
        }

        /// <summary>
        ///     Closes the mouth when the voice has stopped and there is nothing left to play, and
        ///     re-opens it if the voice comes back.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         <see cref="PlaybackState.Starving" /> holds the last sampled pose — by design,
        ///         so a stream that stalls mid-word does not snap shut. But the same state is where
        ///         a response that has simply <i>ended</i> also lands on the send-ahead path, and
        ///         nothing local moved it on: the engine only reaches
        ///         <see cref="PlaybackState.FadingOut" /> once it has been told the stream ended,
        ///         and on this path that notice is derived from the service's speech-stop message.
        ///         Measured on a live turn: the voice stopped at 23:35:23.749, the service said so
        ///         at 23:35:25.241, and the mouth held its last open viseme until 23:47:50.263 in a
        ///         later turn — 2.65 s of a frozen open mouth after the character had finished
        ///         talking.
        ///     </para>
        ///     <para>
        ///         No voice and no frames is not ambiguous: there is nothing to show and nothing to
        ///         say. The fade begins there. Settling preserves the stream so that returning
        ///         frames and audio can resume it after a brief dropout.
        ///     </para>
        ///     <para>
        ///         Deliberately narrow: while audio is audible this does nothing, so a frame-delivery
        ///         hiccup during speech still holds its pose exactly as before.
        ///     </para>
        /// </remarks>
        private void TickAudibleStreamEnd()
        {
            if (!_session.HasIndexedStream) return;

            if (_engine.State != PlaybackState.Starving) return;

            // Three things say "this is the end, not a stall", and any one of them is enough:
            //  - the voice is not audible right now;
            //  - the voice stopped earlier while this response was on stage (the latch, not the
            //    live flag: a later audio start with no frames left is the next response's);
            //  - the input has settled — no chunk for InputSettleSeconds. A response streams its
            //    frames continuously (gaps ≤ 0.18 s measured live) and delivers the last of them
            //    1–1.9 s before they are due, so frames running out after the input has gone quiet
            //    is the response ending. Without this the last shape was held for as long as the
            //    audio track's silence detector took to confirm what the frames already said:
            //    0.26 s measured on a live turn, an open vowel frozen on the face and then snapped
            //    shut — the one moment a viewer is looking at the mouth.
            bool inputSettled = _secondsSinceLastChunk >= InputSettleSeconds;
            if (_isAudioPlaybackActiveForCharacter && !_session.AudioStopObserved && !inputSettled) return;

            if (CanLogDebug)
                LogDebug(
                    $"Frames ran out and the response is over: settling to rest. heldSeconds={Math.Max(0f, _starvingHeldSeconds):F3}, " +
                    $"audioActive={_isAudioPlaybackActiveForCharacter}, audioStopObserved={_session.AudioStopObserved}, inputSettled={inputSettled}, " +
                    $"buffered={_engine.BufferedDuration:F3}s, speaking={_isCharacterSpeaking}.");
            _engine.SettleToRest();
        }

        /// <summary>
        ///     Whether the active response has nothing left to show and nothing left to hear: the
        ///     voice has stopped and the engine has either run out of frames or already faded.
        /// </summary>
        /// <remarks>
        ///     This is the local truth the service's end-of-speech message merely confirms later.
        ///     Measured on a live room the confirmation arrived 1.2–1.7 s after the sound stopped, and
        ///     the response-level statistics that normally close a response never arrived at all —
        ///     so a response that waited for either could wait forever, and the next response's
        ///     frames were parked behind it until they were dropped. A stream that is still
        ///     <see cref="PlaybackState.Playing" /> or <see cref="PlaybackState.Buffering" /> is not
        ///     finished, whatever the voice is doing: a mid-word dropout keeps its frames. The voice
        ///     is remembered as ended rather than read live, because the per-character playback flag
        ///     cannot tell the next response's audio from this one's returning — and the next
        ///     response's audio can start before its frames arrive.
        /// </remarks>
        private bool IsActiveResponseAudiblyFinished()
        {
            if (!_session.HasIndexedStream || !_session.AudioStopObserved) return false;

            PlaybackState state = _engine.State;
            return state == PlaybackState.Starving ||
                   state == PlaybackState.FadingOut ||
                   state == PlaybackState.Idle;
        }

        /// <summary>
        ///     Whether a finished response may be replaced right now. Only once the engine is idle:
        ///     replacing it mid-fade would zero the output in one frame, and the whole point of the
        ///     fade is that the mouth closes rather than snaps. A next response that arrives during
        ///     the fade is parked for at most the fade's length and promoted from
        ///     <see cref="TickAudibleHandover" />.
        /// </summary>
        private bool CanHandOverNow() =>
            IsActiveResponseAudiblyFinished() && _engine.State == PlaybackState.Idle;

        /// <summary>
        ///     Retires the active response on local evidence so the next one can take the stage.
        ///     Late chunks and statistics for the retired owner are dropped as stale from here on.
        /// </summary>
        private void RetireAudiblyFinishedResponse()
        {
            if (CanLogDebug)
                LogDebug(
                    $"Retiring finished response on audible end: {OwnerSummary(_session.Assembler.ActiveOwner)}, state='{_engine.State}', buffered={_engine.BufferedDuration:F3}s.");
            LogResponseSummary(IndexedLipSyncCompletionReason.AudibleEnd);
            _session.Assembler.CompleteActiveOwner();
            if (_engine.State != PlaybackState.Idle) _engine.Stop();
            _session.RetireActiveResponse();
            _secondsSinceLastChunk = float.PositiveInfinity;
            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, "audible end: response retired");
        }

        /// <summary>
        ///     Promotes a parked response as soon as the one in front of it has audibly finished,
        ///     instead of holding it until the service confirms the turn — which on a live room came
        ///     seconds later or never, by which time the parked frames had been dropped.
        /// </summary>
        private void TickAudibleHandover()
        {
            if (!_session.HasFutureResponses || !CanHandOverNow()) return;

            RetireAudiblyFinishedResponse();
            PromoteFutureResponse(default);
        }

        /// <summary>
        ///     What this bridge can say about the response it is showing, for modules that need
        ///     to know where it ends before the sound gets there.
        /// </summary>
        internal SpeechPlaybackReading GetSpeechPlaybackReading(double playbackElapsedSeconds)
        {
            if (_disposed || !_session.HasIndexedStream) return SpeechPlaybackReading.None;

            bool finished = IsActiveResponseAudiblyFinished();
            bool settled = _secondsSinceLastChunk >= InputSettleSeconds;
            float remaining = finished ? 0f : _engine.GetRemainingSeconds(playbackElapsedSeconds);
            return new SpeechPlaybackReading(true, settled, remaining, finished);
        }

        private void TickCompletionWatchdog(float deltaTime)
        {
            if (_session.CompletionWatchdogRemaining < 0f || !_session.HasIndexedStream) return;

            // A response that never opened its audible gate must not treat later silent/zero PCM
            // progress as permission to start. Give cross-channel ordering a bounded chance to
            // deliver a real audio-start event, then discard the still-invisible response.
            if (!_session.GateOpen && !_isAudioPlaybackActiveForCharacter)
            {
                _session.CompletionWatchdogRemaining -= Math.Max(0f, deltaTime);
                if (_session.CompletionWatchdogRemaining >= 0f) return;

                ExpireCompletionWatchdog(
                    IndexedLipSyncCompletionReason.MissingAudioGate,
                    "audio never opened the response gate; discarded buffered animation without playback");
                return;
            }

            bool hasTarget = TryGetTimelineTarget(out double target);
            if (hasTarget)
            {
                if (_session.ClosedInputBoundarySeconds.HasValue &&
                    target >= _session.ClosedInputBoundarySeconds.Value)
                {
                    _session.CompletionWatchdogRemaining = -1f;
                    _session.ClosedInputBoundarySeconds = null;
                    _session.BeginClosing(IndexedLipSyncCompletionReason.AudioBoundary);
                    _engine.NotifyStreamEnd();
                    return;
                }

                // Silence inside the buffered response is still audio-timeline progress. Beyond
                // its known tail, silent PCM must no longer refresh the watchdog: native tracks
                // can keep rendering silence forever after a response has finished.
                if (target > _session.CompletionLastTarget + 1e-6d)
                {
                    _session.CompletionLastTarget = target;
                    double bufferedBoundary = _engine.TotalIngressDuration;
                    if (_isAudioPlaybackActiveForCharacter || target < bufferedBoundary + CompletionTailSeconds)
                    {
                        _session.CompletionWatchdogRemaining = CompletionStallTimeoutSeconds;
                        return;
                    }
                }
            }

            _session.CompletionWatchdogRemaining -= Math.Max(0f, deltaTime);
            if (_session.CompletionWatchdogRemaining >= 0f) return;

            // Turn stats do not always arrive (one of three replies in a captured session), and then
            // the speech-stop watchdog is what closes the response. The voice has stopped and the audio
            // has played past the last frame, so the response simply ended; it is not a stall.
            if (hasTarget && !_isAudioPlaybackActiveForCharacter &&
                target >= _engine.TotalIngressDuration)
            {
                ExpireCompletionWatchdog(
                    IndexedLipSyncCompletionReason.AudibleEnd,
                    "response ended without turn stats; the voice stopped and the audio played past the end of the animation");
                return;
            }

            ExpireCompletionWatchdog(
                IndexedLipSyncCompletionReason.SampleClockStall,
                "the audio clock stopped advancing before the end of the animation; closed the visual stream at the audio position");
        }

        private void ExpireCompletionWatchdog(IndexedLipSyncCompletionReason completionReason, string message)
        {
            _session.CompletionWatchdogRemaining = -1f;
            _session.ClosedInputBoundarySeconds = null;
            _session.BeginClosing(completionReason);
            _session.StatsGraceRemaining = -1f;
            _engine.StopSmooth();
            if (completionReason == IndexedLipSyncCompletionReason.AudibleEnd)
            {
                if (CanLogDebug)
                    LogDebug($"Completion: {message}. {SyncTimingSummary(DateTime.UtcNow)}");
                return;
            }

            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.LipSync))
                _logger.Warning($"Completion recovery: {message}. {SyncTimingSummary(DateTime.UtcNow)}",
                    LogCategory.LipSync);
        }

        private void CleanupCompletedIndexedStream()
        {
            if (!_session.HasIndexedStream || !_session.IsClosing || _engine.State != PlaybackState.Idle) return;

            LogResponseSummary(_session.CompletionReason);
            _session.Assembler.CompleteActiveOwner();
            _session.RetireActiveResponse();
            PromoteFutureResponse(default);
        }

        private void TickGapRecovery()
        {
            double? playbackSeconds = TryGetTimelineTarget(out double targetSeconds)
                ? targetSeconds
                : null;
            LipSyncTimelineAssemblerResult result = _session.Assembler.ResolveExpiredGap(playbackSeconds);
            if (result.Action != LipSyncTimelineAssemblerAction.GapRecovered || result.FrameCount == 0) return;

            if (!_session.HasIndexedStream) _session.MarkStreamActive();
            if (_engine.State == PlaybackState.Idle)
            {
                _engine.BeginStream(result.ChannelNames, result.FrameRate);
                _session.MarkStreamActive();
            }

            FeedTimelineFrames(result);
            // Debug only: the response summary reports the gaps once, at Warning, when frames went missing.
            if (CanLogDebug)
                LogDebug(
                    $"Recovered indexed gap: firstIndex={result.FirstFrameIndex}, missing={result.MissingFrameCount}, resumeIndex={result.ResumeFrameIndex}, recoveredGaps={_session.Assembler.RecoveredGapCount}.");
            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId,
                    $"gap recovered @{result.FirstFrameIndex}, missing={result.MissingFrameCount}");
        }

        private void TickAuthoritativeClockGate()
        {
            if (!_session.HasIndexedStream || _session.GateOpen || _engine.State != PlaybackState.Buffering) return;

            // Polling advances the bounded browser-onset wait. Exact analyser onset wins; if Web
            // Audio is unavailable, the lifecycle media baseline becomes authoritative after 500 ms.
            int fallbackCountBefore = _session.Timeline.BrowserFallbackCount;
            _session.Timeline.TryGetTarget(out _);
            if (_session.Timeline.BrowserFallbackCount > fallbackCountBefore)
            {
                LogDebug("browser_signal_timeout: using lifecycle browser-media baseline.");
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, "browser_signal_timeout");
            }
            if (!ShouldOpenPlaybackGate()) return;

            ResumePlaybackGate();
        }

        private void TickStatsGrace(float deltaTime)
        {
            if (_session.StatsGraceRemaining < 0f) return;

            _session.StatsGraceRemaining -= Math.Max(0f, deltaTime);
            if (_session.StatsGraceRemaining >= 0f) return;

            CloseStatsInput(IndexedLipSyncCompletionReason.StatsGrace);
        }

        /// <summary>
        ///     Ends the active response's input once turn stats say nothing more is coming: after the
        ///     late-chunk grace window, or at once when the server reports the turn was interrupted.
        /// </summary>
        private void CloseStatsInput(IndexedLipSyncCompletionReason reason)
        {
            _session.StatsGraceRemaining = -1f;
            if (!_session.HasIndexedStream) return;

            if (!_session.GateOpen && !_isAudioPlaybackActiveForCharacter)
            {
                _session.CompletionWatchdogRemaining = CompletionStallTimeoutSeconds;
                if (CanLogDebug)
                    LogDebug(
                        $"TurnStats closed a response whose audible gate never opened; armed discard watchdog. {SyncTimingSummary(DateTime.UtcNow)}");
                return;
            }

            double completionBoundary = _engine.TotalIngressDuration;
            if (_session.Timeline.IsAuthoritativeClockBound &&
                TryGetTimelineTarget(out double targetSeconds) &&
                targetSeconds < completionBoundary + CompletionTailSeconds)
            {
                // Input is closed, but the rendered-audio clock may still be advancing toward the
                // final indexed frame. Keep sampling while it advances. If it stalls before that
                // boundary, audio remains authoritative: fade the current pose instead of waiting
                // forever for a visual timestamp the audio clock can no longer reach.
                _session.CompletionLastTarget = targetSeconds;
                _session.CompletionWatchdogRemaining = CompletionStallTimeoutSeconds;
                _session.ClosedInputBoundarySeconds = completionBoundary + CompletionTailSeconds;
                LogDebug("TurnStats closed input before animation boundary: armed sample-progress watchdog.");
                return;
            }

            _session.ClosedInputBoundarySeconds = null;
            if (CanLogDebug) LogDebug($"TurnStats closed input ({reason}): notifying stream end.");
            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, $"stats closed ({reason}): end");
            _session.BeginClosing(reason);
            _engine.NotifyStreamEnd();
        }

        /// <summary>
        ///     Current position on the active response's audio timeline in seconds: native source
        ///     samples or WebGL media time once bound, otherwise the wall clock since audio start.
        ///     Valid only while an indexed stream is active and, before a sample or media clock
        ///     binds, while its audio is audible. This is the only clock lip sync plays from.
        /// </summary>
        internal bool TryGetTimelineTarget(out double targetSeconds)
        {
            targetSeconds = 0d;
            if (_disposed || !_session.HasIndexedStream)
                return false;

            if (!_session.Timeline.IsAuthoritativeClockBound && !_isAudioPlaybackActiveForCharacter)
                return false;

            return _session.Timeline.TryGetTarget(out targetSeconds);
        }

        internal bool ConsumeAuthoritativeClockDiscontinuity() =>
            _session.Timeline.ConsumeAuthoritativeDiscontinuity();

        internal AudioTimelineClockMode TimelineClockMode => _session.Timeline.ClockMode;

        private void OnAudioPlaybackStateChanged(CharacterAudioPlaybackStateChanged evt)
        {
            if (_disposed || _eventHub == null) return;

            if (!IsForThisCharacter(evt.CharacterId)) return;

            if (evt.IsPlaying)
            {
                _lastAudioPlaybackStartedUtc = evt.Timestamp;
                _session.Timeline.RecordAudioStart(evt.Timestamp);
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId,
                        $"audio start (base={_session.Timeline.TimelineBaseSeconds:F2}s)");
            }
            else
            {
                _lastAudioPlaybackStoppedUtc = evt.Timestamp;
                _session.Timeline.RecordAudioStop();
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId,
                        $"audio stop (frozen @{_session.Timeline.TimelineBaseSeconds:F2}s)");
            }

            _isAudioPlaybackActiveForCharacter = evt.IsPlaying;
            if (!evt.IsPlaying && _session.HasIndexedStream) _session.AudioStopObserved = true;
            if (CanLogDebug)
                LogDebug(
                    $"AudioPlayback: isPlaying={evt.IsPlaying}, indexed={_session.HasIndexedStream}, speaking={_isCharacterSpeaking}, gate={ShouldOpenPlaybackGate()}, state='{_engine.State}', buffered={_engine.BufferedDuration:F3}s, timelineBase={_session.Timeline.TimelineBaseSeconds:F3}s, {SyncTimingSummary(evt.Timestamp)}.");
            if (!evt.IsPlaying)
            {
                if (!_session.HasIndexedStream) return;

                // Amplitude-based stops also occur during pauses within a response. Even
                // after speech-stop or stats, keep the buffered tail until the audio timeline
                // reaches its boundary or the completion watchdog detects a real stall.
                if (_session.Timeline.IsAuthoritativeClockBound)
                {
                    LogDebug("Playback stop left the indexed stream on its authoritative audio clock.");
                    return;
                }

                LogDebug("AudioPlayback stopped while indexed stream active: pausing gate without fade.");
                _session.CloseGate();
                return;
            }

            if (!ShouldOpenPlaybackGate())
            {
                LogDebug("AudioPlayback start did not open gate: gate predicate false.");
                return;
            }

            // No stream yet (e.g. residual audio tail after an interrupted turn, or audio ahead of
            // the first chunk): opening the gate now would start playback with nothing to play.
            // The gate is re-applied when the first chunk begins a stream.
            if (!_session.HasIndexedStream || _engine.State == PlaybackState.Idle)
            {
                LogDebug("AudioPlayback start noted with no stream: gate deferred until a stream begins.");
                return;
            }

            ResumePlaybackGate();
        }

        private void OnPackedDataReceived(LipSyncPackedDataReceived evt)
        {
            if (_disposed || _eventHub == null) return;

            if (!evt.IsValid)
            {
                LogDebug("Packet ignored: event invalid.");
                return;
            }

            if (!IsForThisCharacter(evt.CharacterId))
            {
                if (CanLogDebug)
                    LogDebug($"Packet ignored: event character '{evt.CharacterId}' != bound '{CurrentCharacterId}'.");
                return;
            }

            if (evt.ProfileId != _lockedProfile)
            {
                if (CanLogDebug)
                    LogDebug($"Packet dropped: profile '{evt.ProfileId}' != locked '{_lockedProfile}'.");
                return;
            }

            LipSyncPackedChunk chunk = evt.Chunk;
            if (chunk.FrameCount <= 0)
            {
                if (CanLogDebug)
                    LogDebug($"Packet ignored: frameCount={chunk.FrameCount}, {ChunkSummary(chunk)}.");
                return;
            }

            if (CanLogDebug)
                LogDebug(
                    $"Packet: frames={chunk.FrameCount}, {ChunkSummary(chunk)}, engine='{_engine.State}', indexedActive={_session.HasIndexedStream}, audio={_isAudioPlaybackActiveForCharacter}, speaking={_isCharacterSpeaking}, buffered={_engine.BufferedDuration:F3}s, {SyncTimingSummary(evt.Timestamp)}.");

            FeedIndexedChunk(chunk);
        }

        private void FeedIndexedChunk(LipSyncPackedChunk chunk)
        {
            if (IsNextResponseChunk(chunk) && CanHandOverNow())
                RetireAudiblyFinishedResponse();

            if (TryBufferFutureChunk(chunk)) return;

            if (CanLogDebug)
                LogDebug(
                    $"Indexed add: frames={chunk.FrameCount}, {ChunkSummary(chunk)}, expectedBefore={_session.Assembler.ExpectedFrameIndex}, pendingBefore={_session.Assembler.PendingFrameCount}.");
            bool hadOwnerBefore = _session.Assembler.HasActiveOwner;
            // Read before adopting an owner clears it: a truncated tail drains with no active owner.
            bool wasClosing = _session.IsClosing;
            ResponseSummary before = CaptureResponseSummary();
            LipSyncTimelineAssemblerResult result = _session.Assembler.AddChunk(chunk);
            if (CanLogDebug)
                LogDebug(
                    $"Indexed result: action='{result.Action}', emitFrames={result.FrameCount}, firstIndex={result.FirstFrameIndex}, owner={OwnerSummary(result.Owner)}, expectedAfter={_session.Assembler.ExpectedFrameIndex}, pendingAfter={_session.Assembler.PendingFrameCount}, engine='{_engine.State}'.");

            bool ownerAdopted = result.Action == LipSyncTimelineAssemblerAction.OwnerChanged ||
                                (!hadOwnerBefore && _session.Assembler.HasActiveOwner);
            if (ownerAdopted)
            {
                // Whatever the engine still holds (a settle or cancel fade, a truncated tail) belongs
                // to an earlier response. The new owner gets a fresh stream instead of resuming it.
                if (_engine.State != PlaybackState.Idle)
                {
                    if (CanLogDebug)
                        LogDebug($"Indexed owner adopted: stopping previous engine stream from state '{_engine.State}'.");
                    _engine.Stop();
                }

                // Chunk arrival may lead audible audio by seconds. Reset ownership now, but bind
                // sample zero only at semantic/audio start below.
                _session.Timeline.OnOwnerAdopted(
                    _session.Assembler.ActiveOwner,
                    _isAudioPlaybackActiveForCharacter || _isCharacterSpeaking);
                _session.BeginActiveResponse();
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, $"owner adopted: {result.Owner.ResponseId}");
            }

            switch (result.Action)
            {
                case LipSyncTimelineAssemblerAction.DropStaleOwner:
                    LogDebug("Indexed drop: stale owner or duplicate sequence.");
                    return;
                case LipSyncTimelineAssemblerAction.WaitingForGap:
                    // The response is still streaming even though this chunk is parked behind a hole.
                    // Not counting it inflated maxChunkGap with gap waits (1.2-1.5 s in a captured
                    // session) and let the input read as settled mid-response.
                    RecordChunkInterval();
                    LogDebug("Indexed waiting: timeline gap before next contiguous frame.");
                    return;
                case LipSyncTimelineAssemblerAction.None:
                    LogDebug("Indexed no-op.");
                    return;
                case LipSyncTimelineAssemblerAction.OwnerChanged:
                    LogResponseSummary(IndexedLipSyncCompletionReason.Replaced, before);
                    break;
            }

            if (result.FrameCount <= 0)
            {
                LogDebug("Indexed result had no frames to feed.");
                return;
            }

            // The stream can still be draining after it closed (stats end, watchdog); frames that
            // arrive after that start a fresh stream rather than append to the closed one.
            if (wasClosing && _engine.State != PlaybackState.Idle)
            {
                if (CanLogDebug)
                    LogDebug($"Indexed stream was ending: stopping drained stream from state '{_engine.State}'.");
                _engine.Stop();
            }

            if (_engine.State == PlaybackState.Idle)
            {
                if (CanLogDebug)
                    LogDebug($"Indexed begin stream: fps={result.FrameRate:F1}, channels={result.ChannelNames?.Count ?? 0}.");
                _engine.BeginStream(result.ChannelNames, result.FrameRate);
                _session.MarkStreamActive();

                if (ShouldOpenPlaybackGate())
                    ResumePlaybackGate();
                else
                    LogDebug("Indexed stream buffering: gate closed.");
            }

            int refused = FeedTimelineFrames(result);
            RecordChunkInterval();
            if (CanLogDebug)
                LogDebug(
                    $"Indexed feed: frames={result.FrameCount}, firstIndex={result.FirstFrameIndex}, refused={refused}, totalIngress={_engine.TotalIngressDuration:F3}s, buffered={_engine.BufferedDuration:F3}s, state='{_engine.State}'.");
        }

        private void RecordChunkInterval()
        {
            _session.MaxChunkIntervalSeconds = _session.MaxChunkIntervalSeconds < 0f
                ? 0f
                : Math.Max(_session.MaxChunkIntervalSeconds, _secondsSinceLastChunk);
            _secondsSinceLastChunk = 0f;
        }

        /// <summary>
        ///     Feeds assembled frames at their server timeline position (start_frame_index / fps), not
        ///     at arrival order, so sampling follows the response's real timeline. Returns how many
        ///     frames the engine refused; they are also counted for the response summary.
        /// </summary>
        private int FeedTimelineFrames(in LipSyncTimelineAssemblerResult result)
        {
            float frameRate = Math.Max(1f, result.FrameRate);
            int refused = _engine.FeedFramesAt(result.Frames, result.FirstFrameIndex / (double)frameRate)
                ? 0
                : result.FrameCount;
            if (result.ResumeFrames.Length > 0 &&
                !_engine.FeedFramesAt(result.ResumeFrames, result.ResumeFrameIndex / (double)frameRate))
                refused += result.ResumeFrames.Length;

            _session.EngineRefusedFrames += refused;
            return refused;
        }

        /// <summary>Whether a chunk belongs to a response other than the active one.</summary>
        private bool IsNextResponseChunk(LipSyncPackedChunk chunk)
        {
            if (!_session.Assembler.HasActiveOwner) return false;

            LipSyncResponseOwner owner = chunk.Owner;
            return owner.HasIdentity &&
                   !_session.Assembler.ActiveOwner.Matches(in owner) &&
                   !_session.Assembler.IsRetiredOwner(owner);
        }

        private bool TryBufferFutureChunk(LipSyncPackedChunk chunk)
        {
            FutureChunkBufferResult result = _session.TryBufferFutureChunk(
                chunk,
                out string ownerKey,
                out string droppedOwnerKey);
            if (result == FutureChunkBufferResult.NotFuture) return false;

            if (droppedOwnerKey != null)
            {
                if (_logger.IsEnabled(LogLevel.Warning, LogCategory.LipSync))
                    _logger.Warning($"Future response queue full: dropped oldest buffered owner '{droppedOwnerKey}'.",
                        LogCategory.LipSync);
            }

            switch (result)
            {
                case FutureChunkBufferResult.Buffered:
                case FutureChunkBufferResult.DroppedCapacity:
                    if (CanLogDebug)
                        LogDebug($"Buffered future response '{ownerKey}'.");
                    break;
                case FutureChunkBufferResult.DroppedRetired:
                    LogDebug("Future chunk dropped: owner already retired.");
                    break;
                case FutureChunkBufferResult.DroppedDuration:
                    if (_logger.IsEnabled(LogLevel.Warning, LogCategory.LipSync))
                        _logger.Warning($"Future response '{ownerKey}' exceeded 3s buffer; dropped excess chunk.",
                            LogCategory.LipSync);
                    break;
                case FutureChunkBufferResult.DroppedInvalidOwner:
                    LogDebug("Future chunk dropped: incomplete canonical owner metadata.");
                    break;
            }

            return true;
        }

        private bool PromoteFutureResponse(LipSyncResponseOwner owner)
        {
            if (!_session.TryTakeFutureResponse(
                    owner,
                    out string selectedKey,
                    out var chunks,
                    out int frameCount))
                return false;

            if (_session.Assembler.HasActiveOwner)
                _session.Assembler.CompleteActiveOwner();
            if (_engine.State != PlaybackState.Idle)
                _engine.Stop();

            _session.Reset(clearFutureResponses: false);
            if (CanLogDebug)
                LogDebug($"Promoting buffered response '{selectedKey}' with {frameCount} frames.");

            for (int i = 0; i < chunks.Count; i++) FeedIndexedChunk(chunks[i]);
            return true;
        }

        private void OnResponseLifecycleChanged(LipSyncResponseLifecycleChanged evt)
        {
            if (_disposed || _eventHub == null) return;
            if (!IsForThisCharacter(evt.CharacterId)) return;

            HandleSpeechState(evt.IsSpeaking, evt.Owner, evt.Timestamp);
        }

        private void HandleSpeechState(bool isSpeaking, LipSyncResponseOwner owner, DateTime timestamp)
        {
            _isCharacterSpeaking = isSpeaking;
            if (isSpeaking && owner.HasIdentity)
                PromoteFutureResponse(owner);
            else if (isSpeaking)
            {
                // The service does not always say which response started. A parked response is
                // still the right one to start when the response in front of it has audibly
                // finished — waiting for a name that never comes is how it got dropped.
                if (_session.Assembler.HasActiveOwner && _session.HasFutureResponses && CanHandOverNow())
                    RetireAudiblyFinishedResponse();
                if (!_session.Assembler.HasActiveOwner)
                    PromoteFutureResponse(default(LipSyncResponseOwner));
            }
            if (CanLogDebug)
                LogDebug(
                    $"SpeechState: speaking={isSpeaking}, indexed={_session.HasIndexedStream}, audio={_isAudioPlaybackActiveForCharacter}, gate={ShouldOpenPlaybackGate()}, state='{_engine.State}', buffered={_engine.BufferedDuration:F3}s, {SyncTimingSummary(timestamp)}.");
            if (!isSpeaking)
            {
                if (!_session.HasIndexedStream) return;

                if (owner.HasIdentity &&
                    _session.Assembler.HasActiveOwner &&
                    !_session.Assembler.ActiveOwner.Matches(in owner))
                {
                    if (CanLogDebug)
                        LogDebug($"Speech stop ignored: {OwnerSummary(owner)} does not own active indexed stream.");
                    return;
                }

                // Server speech-stop closes input; it does not prove local playback ended.
                // An earlier amplitude stop may have been a pause, with audio still buffered.
                _session.CompletionLastTarget = TryGetTimelineTarget(out double target) ? target : -1d;
                _session.CompletionWatchdogRemaining = CompletionStallTimeoutSeconds;
                LogDebug("Speech stop armed sample-progress watchdog; waiting for stats, cancel, or true terminal stall.");
                return;
            }

            if (!_isAudioPlaybackActiveForCharacter)
            {
                if (owner.HasIdentity) _session.Timeline.RecordLifecycleStart(owner, timestamp);
                if (CanLogDebug)
                    LogDebug(
                        $"Speech lifecycle arrived without audible audio; sample baseline deferred. {SyncTimingSummary(timestamp)}");
            }
            else if (!owner.HasIdentity)
            {
                _session.Timeline.RecordAudioStart(timestamp);
            }
            else if (!_session.Assembler.HasActiveOwner)
            {
                _session.Timeline.RecordOwnedAudioStart(owner, timestamp);
            }
            else if (_session.Assembler.ActiveOwner.Matches(in owner))
            {
                _session.Timeline.RecordAudioStart(timestamp);
            }
            else
            {
                _session.Timeline.RecordOwnedAudioStart(owner, timestamp);
                if (CanLogDebug)
                    LogDebug($"Speech start {OwnerSummary(owner)} does not match active indexed owner; baseline buffered.");
            }

            if (!ShouldOpenPlaybackGate())
            {
                if (CanLogDebug)
                    LogDebug(
                        $"Speech start did not open gate: no current audible audio-start signal. {SyncTimingSummary(timestamp)}");
                return;
            }

            if (!_session.HasIndexedStream || _engine.State == PlaybackState.Idle)
            {
                LogDebug("Speech start noted with no stream: gate deferred until a stream begins.");
                return;
            }

            ResumePlaybackGate();
        }

        private void OnBlendshapeTurnStatsReceived(BlendshapeTurnStatsReceived evt)
        {
            if (_disposed || _eventHub == null) return;
            if (!_session.HasIndexedStream) return;
            if (!IsForThisCharacter(evt.CharacterId)) return;

            // Stats from a different (older/newer) response must not end the active stream.
            LipSyncResponseOwner statsOwner = evt.Owner;
            bool namesOwner = statsOwner.HasIdentity || statsOwner.Epoch.HasValue;
            bool ownerMatched = !namesOwner ||
                                !_session.Assembler.HasActiveOwner ||
                                _session.Assembler.IsActiveOwner(statsOwner);
            if (CanLogDebug)
                LogDebug(
                    $"TurnStats: server={evt.TotalBlendshapes}, client={evt.ReceivedBlendshapeFrames}, matches={evt.FrameCountMatches}, interrupted={evt.WasInterrupted}, ownerMatched={ownerMatched}, owner={OwnerSummary(statsOwner)}, turnMs={evt.TotalTurnDurationMs:F1}, audioMs={evt.TotalAudioDurationMs:F1}, fps={evt.Fps:F1}, state='{_engine.State}'.");
            if (!ownerMatched)
            {
                LogDebug("TurnStats ignored: stats owner does not match active stream owner.");
                return;
            }

            if (evt.WasInterrupted)
            {
                // The server cut this response short, so no late chunk is still coming: close now
                // instead of waiting out the grace window.
                LogDebug("TurnStats reported an interrupted response: closing input without a grace window.");
                CloseStatsInput(IndexedLipSyncCompletionReason.Interrupted);
                return;
            }

            // Late chunks can still land in the grace window, so the summary compares this with the
            // assembled timeline when it is logged, not now.
            _session.ServerTimelineFrames = evt.TotalBlendshapes;

            if (!evt.FrameCountMatches)
            {
                // The missing frames may still be in flight; give them a short grace window, then
                // end anyway so a lost trailing chunk cannot leave the stream open forever.
                _session.StatsGraceRemaining = StatsMismatchGraceSeconds;
                if (CanLogDebug)
                    LogDebug($"TurnStats frame counts do not match: armed {StatsMismatchGraceSeconds:F2}s grace window.");
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId,
                        $"stats mismatch: {evt.ReceivedBlendshapeFrames}/{evt.TotalBlendshapes}, grace armed");
                return;
            }

            // Only stats naming this response say it delivered every frame (see
            // LipSyncTimelineAssembler.FinishedOwnerValidThrough).
            if (namesOwner && _session.Assembler.HasActiveOwner)
                _session.Assembler.MarkActiveOwnerStatsMatched();

            // core-service does not guarantee that turn stats follow the final chunk, so even
            // matching stats keep the same late-chunk window; otherwise a long send-ahead response
            // can fade at its provisional end before its final chunk reaches Unity.
            _session.StatsGraceRemaining = StatsMismatchGraceSeconds;
            if (CanLogDebug)
                LogDebug($"TurnStats matched: armed {StatsMismatchGraceSeconds:F2}s late-chunk grace window.");
            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, "stats matched: late-chunk grace armed");
        }

        /// <summary>
        ///     Only a clean server completion naming this response says its audio drained (see
        ///     LipSyncTimelineAssembler.FinishedOwnerValidThrough). Group conversations only: there a press
        ///     stops lip sync locally, so a server cancel of a line it completed is never the player's barge-in.
        /// </summary>
        private void OnCharacterTurnCompleted(CharacterTurnCompleted evt)
        {
            if (_disposed || _eventHub == null) return;
            if (Convai.Runtime.Components.ConvaiCharacter.ActiveGroupConversation == null ||
                !IsForThisCharacter(evt.CharacterId)) return;
            // A clean group line-ended can synthesize this completion when bot-turn-completed was lost.
            if (evt.WasCutShort) return;

            if (_session.Assembler.IsActiveOwner(new LipSyncResponseOwner(evt.ResponseId, null, null)))
                _session.Assembler.MarkActiveOwnerTurnCompleted();
        }

        private void OnTimelineResetRequested(LipSyncTimelineResetRequested evt)
        {
            if (_disposed || _eventHub == null) return;
            if (!IsForThisCharacter(evt.CharacterId)) return;

            if (CanLogDebug)
                LogDebug(
                    $"TimelineReset: reason='{evt.Reason}', owner={OwnerSummary(evt.Owner)}, sequence={FormatValue(evt.Owner.Sequence)}, validThrough={evt.ValidThroughFrameIndex?.ToString() ?? "null"}, state='{_engine.State}'.");
            ResponseSummary before = CaptureResponseSummary();
            LipSyncTimelineAssemblerResult result = _session.Assembler.CancelOwner(evt);
            if (CanLogDebug)
                LogDebug($"TimelineReset result: action='{result.Action}', activeOwner={OwnerSummary(result.Owner)}.");

            // A cancel that ends what is on screen is rare and visible, so say why at Info.
            if (_logger.IsEnabled(LogLevel.Info, LogCategory.LipSync) &&
                (result.Action == LipSyncTimelineAssemblerAction.TruncateAfter ||
                 result.Action == LipSyncTimelineAssemblerAction.HardReset))
                _logger.Info(
                    $"Server cancelled the active response: reason='{evt.Reason}', owner={OwnerSummary(before.Owner)}, validThrough={FormatValue(evt.ValidThroughFrameIndex)}, keptThrough={FormatValue(result.ValidThroughFrameIndex)}, action={result.Action}.",
                    LogCategory.LipSync);

            if (result.Action == LipSyncTimelineAssemblerAction.TruncateAfter &&
                result.ValidThroughFrameIndex.HasValue)
            {
                // Audio through valid_through_frame_index (or through the last frame of a response the
                // server had already finished) was released and keeps playing; only the unreleased
                // future is discarded. The engine drains the kept tail and fades.
                float frameRate = Math.Max(1f, result.FrameRate);
                double cutoffSeconds = (result.ValidThroughFrameIndex.Value + 1) / (double)frameRate;
                _engine.TruncateAfter(cutoffSeconds);
                _session.BeginClosing(IndexedLipSyncCompletionReason.CancelledTruncate);
                _session.StatsGraceRemaining = -1f;
                _session.CompletionWatchdogRemaining = -1f;
                _session.CompletionLastTarget = -1d;
                _session.ClosedInputBoundarySeconds = null;
                LogResponseSummary(IndexedLipSyncCompletionReason.CancelledTruncate, before);
                _session.MarkTerminalSummaryLogged();
                if (CanLogDebug)
                    LogDebug(
                        $"TimelineReset truncate: keeping frames through index {result.ValidThroughFrameIndex.Value} ({cutoffSeconds:F3}s), stream marked ending.");
                if (LipSyncDriftMonitor.Enabled)
                    LipSyncDriftMonitor.RecordEvent(CurrentCharacterId,
                        $"cancel: truncate @{cutoffSeconds:F2}s ({evt.Reason})");
                return;
            }

            if (result.Action == LipSyncTimelineAssemblerAction.DropStaleOwner)
            {
                // Ahead delivery parks later replies while one plays. A cancelled parked reply must
                // leave the queue, or the next promotion picks it and then drops it as retired.
                if (_session.DropFutureResponse(evt.Owner) && CanLogDebug)
                    LogDebug($"TimelineReset dropped parked response '{evt.Owner.CanonicalKey}'.");
                return;
            }

            if (result.Action != LipSyncTimelineAssemblerAction.HardReset) return;

            LogResponseSummary(IndexedLipSyncCompletionReason.CancelledReset, before);
            _engine.StopSmooth();
            _session.Reset(clearFutureResponses: false);
            LogDebug("TimelineReset hard reset: engine fading out and indexed state cleared.");
            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, $"cancel: hard reset ({evt.Reason})");
            PromoteFutureResponse(default);
        }

        /// <summary>
        ///     A local stop names no response, so whatever is on stage is cut: its owner is retired, so its late
        ///     chunks and the server's later cancel for it find nothing to do. Responses parked behind it are dropped
        ///     and retired rather than promoted, because the line that sent them was cut off too.
        /// </summary>
        private void OnStopRequested(CharacterLipSyncStopRequested evt)
        {
            if (_disposed || _eventHub == null) return;
            if (!IsForThisCharacter(evt.CharacterId)) return;

            if (CanLogDebug)
                LogDebug(
                    $"Stop requested: owner={OwnerSummary(_session.Assembler.ActiveOwner)}, state='{_engine.State}', parked={_session.HasFutureResponses}.");
            // Reset(clearFutureResponses: true) would also forget every retired owner, letting late chunks of the
            // cut response start it again; so retire it, reset the response, and drain the parked ones by hand.
            // With no owner on stage, a parked response's next chunk would be adopted, so each is retired too.
            _session.Assembler.CompleteActiveOwner();
            _engine.StopSmooth();
            _session.Reset(clearFutureResponses: false);
            while (_session.TryTakeFutureResponse(default, out _, out var chunks, out _))
            {
                if (chunks.Count > 0)
                    _session.Assembler.RetireOwner(chunks[0].Owner);
            }

            if (LipSyncDriftMonitor.Enabled)
                LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, "local stop");
        }

        private bool IsForThisCharacter(string eventCharacterId)
        {
            string characterId = CurrentCharacterId;
            if (string.IsNullOrWhiteSpace(characterId) || string.IsNullOrWhiteSpace(eventCharacterId)) return false;

            return _matchesCharacter?.Invoke(eventCharacterId) ??
                   string.Equals(characterId, eventCharacterId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     Whether playback may start. A new indexed response requires a current audible-audio
        ///     signal. Once opened, its sample clock may keep the gate alive through natural silence
        ///     or underrun, but silent PCM must never bootstrap a response after audible audio ended.
        /// </summary>
        private bool ShouldOpenPlaybackGate()
        {
            if (_session.Timeline.IsBrowserMediaClockArmed &&
                !_session.Timeline.IsBrowserMediaClockBound)
                return false;
            if (_isAudioPlaybackActiveForCharacter) return true;
            if (!_session.GateOpen || !_session.Timeline.IsAuthoritativeClockBound) return false;

            if (_session.Timeline.IsSampleClockBound)
            {
                AudioTimelineSnapshot? sampleSnapshot = TryReadAudioTimelineSnapshot();
                return sampleSnapshot.HasValue &&
                       (sampleSnapshot.Value.State == AudioTimelinePlaybackState.Playing ||
                        sampleSnapshot.Value.State == AudioTimelinePlaybackState.Underrun);
            }

            AudioMediaTimelineSnapshot? mediaSnapshot = TryReadAudioMediaTimelineSnapshot();
            return mediaSnapshot.HasValue &&
                   (mediaSnapshot.Value.State == AudioTimelinePlaybackState.Playing ||
                    mediaSnapshot.Value.State == AudioTimelinePlaybackState.Underrun);
        }

        private void ResumePlaybackGate()
        {
            if (CanLogDebug)
                LogDebug(
                    $"Gate resume: state='{_engine.State}', indexed={_session.HasIndexedStream}, audio={_isAudioPlaybackActiveForCharacter}, speaking={_isCharacterSpeaking}, {SyncTimingSummary(DateTime.UtcNow)}.");
            if (LipSyncDriftMonitor.Enabled) LipSyncDriftMonitor.RecordEvent(CurrentCharacterId, "gate resume");
            _session.OpenGate();
            _engine.NotifyAudioPlaybackStarted();
        }

        private bool CanLogDebug => _logger.IsEnabled(LogLevel.Debug, LogCategory.LipSync);

        /// <summary>
        ///     Per-message-frequency diagnostics (per chunk / per event). [Conditional] removes the
        ///     call AND its argument evaluation from release builds, so the interpolated strings on
        ///     the hot path cost nothing in production.
        /// </summary>
        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        [System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        [System.Diagnostics.Conditional("CONVAI_DEBUG_LOGGING")]
        private void LogDebug(string message) => _logger.Debug(message, LogCategory.LipSync);

        private static string ChunkSummary(LipSyncPackedChunk chunk)
        {
            if (chunk == null) return "chunk=null";

            return
                $"profile='{chunk.ProfileId}', fps={chunk.FrameRate:F1}, owner={OwnerSummary(chunk.Owner)}, timeline=start:{FormatValue(chunk.StartFrameIndex)},seq:{FormatValue(chunk.Owner.Sequence)}";
        }

        private static string OwnerSummary(LipSyncResponseOwner owner) =>
            $"response:{FormatValue(owner.ResponseId)},turn:{FormatValue(owner.TurnId)},epoch:{FormatValue(owner.Epoch)}";

        /// <summary>What the terminal summary reports about one response, read before its state is cleared.</summary>
        private readonly struct ResponseSummary
        {
            public ResponseSummary(
                LipSyncResponseOwner owner,
                int frameCount,
                int recoveredGapCount,
                int missingFrameCount,
                int longestGapFrames,
                float frameRate,
                int refusedFrames,
                float maxChunkIntervalSeconds,
                int? serverTimelineFrames)
            {
                Owner = owner;
                FrameCount = frameCount;
                RecoveredGapCount = recoveredGapCount;
                MissingFrameCount = missingFrameCount;
                LongestGapFrames = longestGapFrames;
                FrameRate = frameRate;
                RefusedFrames = refusedFrames;
                MaxChunkIntervalSeconds = maxChunkIntervalSeconds;
                ServerTimelineFrames = serverTimelineFrames;
            }

            public LipSyncResponseOwner Owner { get; }

            /// <summary>How far the response's timeline got on the client in frames, holes included.</summary>
            public int FrameCount { get; }

            public int RecoveredGapCount { get; }
            public int MissingFrameCount { get; }
            public int LongestGapFrames { get; }
            public float FrameRate { get; }
            public int RefusedFrames { get; }
            public float MaxChunkIntervalSeconds { get; }

            /// <summary>Timeline length the server's turn stats reported; null when stats had not arrived.</summary>
            public int? ServerTimelineFrames { get; }
        }

        private ResponseSummary CaptureResponseSummary() => new(
            _session.Assembler.ActiveOwner,
            _session.Assembler.ExpectedFrameIndex,
            _session.Assembler.RecoveredGapCount,
            _session.Assembler.MissingFrameCount,
            _session.Assembler.LongestGapFrames,
            _session.Assembler.ActiveFrameRate,
            _session.EngineRefusedFrames,
            _session.MaxChunkIntervalSeconds,
            _session.ServerTimelineFrames);

        private void LogResponseSummary(IndexedLipSyncCompletionReason reason)
        {
            if (_session.TerminalSummaryLogged) return;

            LogResponseSummary(reason, CaptureResponseSummary());
            _session.MarkTerminalSummaryLogged();
        }

        /// <remarks>
        ///     timelineFrames is how far the response's timeline got on the client, holes included;
        ///     missingFrames counts the indexes that never arrived, missingTail being those after the last
        ///     chunk that arrived, and longestGap is the longest single hole. refusedFrames counts
        ///     frames the engine would not take (idle, or in a timed fade). maxChunkGap is the longest
        ///     wait between chunks of the response, including chunks parked behind a gap; one near
        ///     <see cref="InputSettleSeconds" /> means the response nearly settled mid-stream. A response
        ///     with missing frames logs once at Warning, every other response at Info.
        /// </remarks>
        private void LogResponseSummary(IndexedLipSyncCompletionReason reason, in ResponseSummary summary)
        {
            int missingTail = MissingTailFrames(reason, summary);
            int missingFrames = summary.MissingFrameCount + missingTail;
            bool framesMissing = missingFrames > 0;
            if (!_logger.IsEnabled(framesMissing ? LogLevel.Warning : LogLevel.Info, LogCategory.LipSync)) return;

            string maxChunkGap = summary.MaxChunkIntervalSeconds < 0f
                ? "none"
                : summary.MaxChunkIntervalSeconds.ToString("F3", CultureInfo.InvariantCulture) + "s";
            string longestGap =
                (summary.LongestGapFrames / (double)Math.Max(1f, summary.FrameRate)).ToString("F2", CultureInfo.InvariantCulture) + "s";
            string fields =
                $"owner={OwnerSummary(summary.Owner)}, timelineFrames={summary.FrameCount}, missingFrames={missingFrames}, missingTail={missingTail}, longestGap={longestGap}, recoveredGaps={summary.RecoveredGapCount}, refusedFrames={summary.RefusedFrames}, maxChunkGap={maxChunkGap}, clock={_session.Timeline.ClockMode}, reason={reason}.";
            if (!framesMissing)
            {
                _logger.Info($"Response complete: {fields}", LogCategory.LipSync);
                return;
            }

            string gaps = summary.RecoveredGapCount == 1 ? "1 gap" : $"{summary.RecoveredGapCount} gaps";
            string tail = missingTail == 1 ? "1 frame" : $"{missingTail} frames";
            string effect = summary.RecoveredGapCount == 0
                ? $"stopped {tail} before the end of the reply"
                : missingTail == 0
                    ? $"rested through {gaps} (longest {longestGap})"
                    : $"rested through {gaps} (longest {longestGap}) and stopped {tail} before the end of the reply";
            _logger.Warning(
                $"Response complete with missing lip sync frames: {missingFrames} of {summary.FrameCount + missingTail} timeline frames never arrived, so the mouth {effect}. The frames were lost or delayed before they reached the SDK (see the TurnStats line for this response). {fields}",
                LogCategory.LipSync);
        }

        /// <summary>
        ///     Frames the server's turn stats counted past the end of the assembled timeline. The assembler
        ///     only sees a hole when a later chunk arrives, so frames lost at the end of a reply show up only
        ///     here. Counted only when the response ran to its natural end (a cancelled, interrupted,
        ///     replaced or never-played response is short on purpose) and its chunks carried timeline
        ///     indexes: paced chunks without them never advance the assembled timeline, so the whole reply
        ///     would read as missing. Unknown, so zero, when the summary is logged before stats arrive.
        /// </summary>
        private static int MissingTailFrames(IndexedLipSyncCompletionReason reason, in ResponseSummary summary)
        {
            bool naturalEnd = reason == IndexedLipSyncCompletionReason.AudioBoundary ||
                              reason == IndexedLipSyncCompletionReason.StatsGrace ||
                              reason == IndexedLipSyncCompletionReason.AudibleEnd ||
                              reason == IndexedLipSyncCompletionReason.SampleClockStall;
            if (!naturalEnd || !summary.ServerTimelineFrames.HasValue || summary.FrameCount <= 0) return 0;

            return Math.Max(0, summary.ServerTimelineFrames.Value - summary.FrameCount);
        }

        private string SyncTimingSummary(DateTime eventTimestamp)
        {
            string sampleSummary = "sample=unavailable";
            AudioTimelineSnapshot? snapshot = TryReadAudioTimelineSnapshot();
            if (snapshot.HasValue)
            {
                AudioTimelineSnapshot value = snapshot.Value;
                sampleSummary =
                    $"sample=state:{value.State},frame:{value.AbsoluteSourceFrame},rate:{value.SampleRate},buffered:{value.BufferedFrames},rendered:{value.RenderedFrames},skipped:{value.SkippedFrames},underruns:{value.UnderrunCount}";
            }

            string mediaSummary = "media=unavailable";
            AudioMediaTimelineSnapshot? mediaSnapshot = TryReadAudioMediaTimelineSnapshot();
            if (mediaSnapshot.HasValue)
            {
                AudioMediaTimelineSnapshot value = mediaSnapshot.Value;
                mediaSummary =
                    $"media=state:{value.State},position:{value.LogicalPositionSeconds:F3},signal:{value.SignalGeneration}@{value.SignalStartPositionSeconds:F3},analyser:{value.AnalyserAvailable},stalls:{value.StallCount},replacements:{value.ElementReplacementCount},discontinuity:{value.DiscontinuityGeneration}";
            }

            return
                $"sync=audioActive:{_isAudioPlaybackActiveForCharacter},gateOpen:{_session.GateOpen},clock:{_session.Timeline.ClockMode},browserSignalTimeout:{_session.Timeline.BrowserSignalTimedOut},browserFallbacks:{_session.Timeline.BrowserFallbackCount},afterAudioStartMs:{ElapsedMilliseconds(_lastAudioPlaybackStartedUtc, eventTimestamp)},afterAudioStopMs:{ElapsedMilliseconds(_lastAudioPlaybackStoppedUtc, eventTimestamp)},{sampleSummary},{mediaSummary}";
        }

        private static string ElapsedMilliseconds(DateTime? originUtc, DateTime timestampUtc) =>
            originUtc.HasValue ? (timestampUtc - originUtc.Value).TotalMilliseconds.ToString("F1") : "none";

        private static string FormatValue(string value) => string.IsNullOrWhiteSpace(value) ? "null" : value;

        private static string FormatValue(int? value) => value.HasValue ? value.Value.ToString() : "null";
    }
}
