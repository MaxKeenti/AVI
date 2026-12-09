using System;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Networking.Audio;

namespace Convai.Modules.LipSync
{
    /// <summary>
    ///     Response-owned audio timeline state for the send-ahead lip sync path.
    ///     The turn's visual timeline is start_frame_index/fps; the audio position within the turn is
    ///     read from the native sample clock or the browser media clock, with a wall clock since the
    ///     audio-start event until one of them binds.
    ///     Pure C# — the snapshot sources and clock are injected for testability.
    /// </summary>
    internal sealed class ResponseAudioTimelineState
    {
        private static readonly TimeSpan BrowserSignalWait = TimeSpan.FromMilliseconds(500);

        /// <summary>
        ///     How long a running analyser that hears silence may keep waiting for the response's
        ///     voice. Measured in a WebGL build, the voice reached the browser 633 ms after the
        ///     lifecycle packet, past <see cref="BrowserSignalWait" />.
        /// </summary>
        private static readonly TimeSpan BrowserSilentOnsetWait = TimeSpan.FromSeconds(2);
        private const double RecentBrowserSignalSeconds = 0.5d;

        private readonly Func<AudioTimelineSnapshot?> _sampleSnapshotProvider;
        private readonly Func<AudioMediaTimelineSnapshot?> _mediaSnapshotProvider;
        private readonly Func<DateTime> _utcNow;

        private DateTime? _audioStartUtc;
        private double _timelineBaseSeconds;
        private bool _sampleClockBound;
        private long _sampleBaselineFrame;
        private long _lastSampleFrame;
        private int _sampleRate;
        private int _sampleFormatGeneration;
        private int _sampleSignalGeneration;
        private int _lastDiscontinuityGeneration;
        private bool _sampleDiscontinuityPending;
        private bool _mediaClockArmed;
        private bool _mediaClockBound;
        private bool _mediaClockFallback;
        private bool _mediaFallbackAwaitsOnset;
        private double _mediaBaselineSeconds;
        private double _mediaLifecycleBaselineSeconds;
        private double _lastMediaPositionSeconds;
        private int _mediaArmedSignalGeneration;
        private int _mediaSignalGeneration;
        private int _claimedMediaSignalGeneration;
        private int _lastMediaDiscontinuityGeneration;
        private DateTime _mediaArmedUtc;
        private bool _mediaDiscontinuityPending;
        private bool _mediaAnalyserAvailable;
        private int _mediaStallCount;
        private int _mediaElementReplacementCount;
        private LipSyncResponseOwner _pendingAudioOwner;
        private bool _hasPendingSampleBaseline;
        private long _pendingSampleBaselineFrame;
        private int _pendingSampleRate;
        private int _pendingSampleFormatGeneration;
        private int _pendingSignalGeneration;
        private int _pendingDiscontinuityGeneration;
        private bool _hasPendingMediaCapability;
        private bool _hasPendingExactMediaBaseline;
        private double _pendingMediaBaselineSeconds;
        private double _pendingMediaLifecycleBaselineSeconds;
        private int _pendingMediaSignalGeneration;
        private int _pendingMediaDiscontinuityGeneration;
        private bool _pendingMediaAnalyserAvailable;
        private DateTime? _pendingAudioStartUtc;

        /// <param name="utcNow">Clock override for tests; defaults to <see cref="DateTime.UtcNow" />.</param>
        public ResponseAudioTimelineState(
            Func<AudioTimelineSnapshot?> sampleSnapshotProvider,
            Func<AudioMediaTimelineSnapshot?> mediaSnapshotProvider,
            Func<DateTime> utcNow = null)
        {
            _sampleSnapshotProvider = sampleSnapshotProvider;
            _mediaSnapshotProvider = mediaSnapshotProvider;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Turn timeline position (seconds) where the current playback signal started.</summary>
        public double TimelineBaseSeconds => _timelineBaseSeconds;
        public bool IsSampleClockBound => _sampleClockBound;
        public bool IsBrowserMediaClockBound => _mediaClockBound;
        public bool IsAuthoritativeClockBound => _sampleClockBound || _mediaClockBound;
        public bool IsBrowserMediaClockArmed => _mediaClockArmed;
        public bool BrowserAnalyserAvailable => _mediaAnalyserAvailable;
        public bool BrowserSignalTimedOut { get; private set; }
        public int BrowserFallbackCount { get; private set; }
        public int BrowserStallCount => _mediaStallCount;
        public int BrowserElementReplacementCount => _mediaElementReplacementCount;
        public AudioTimelineClockMode ClockMode => _sampleClockBound
            ? AudioTimelineClockMode.SampleLocked
            : _mediaClockBound
                ? _mediaClockFallback
                    ? AudioTimelineClockMode.BrowserMediaFallback
                    : AudioTimelineClockMode.BrowserMediaLocked
                : AudioTimelineClockMode.WallClock;

        public void Reset()
        {
            _audioStartUtc = null;
            _timelineBaseSeconds = 0d;
            _sampleClockBound = false;
            _sampleBaselineFrame = 0;
            _lastSampleFrame = 0;
            _sampleRate = 0;
            _sampleFormatGeneration = 0;
            _sampleSignalGeneration = 0;
            _lastDiscontinuityGeneration = 0;
            _sampleDiscontinuityPending = false;
            ResetMediaClock();
            BrowserFallbackCount = 0;
            ClearPendingAudioStart();
        }

        /// <summary>A new playback signal began: the turn clock restarts from zero at this instant.</summary>
        public void RecordAudioStart(DateTime timestampUtc)
        {
            CapturePendingAudioBaseline(timestampUtc);
            // Repeated browser "playing" events after a stall or natural speech pause belong to
            // the same response. Once armed/bound, they must not select a later signal generation
            // as a new response zero.
            if (_sampleClockBound || _mediaClockArmed || _mediaClockBound) return;
            if (TryBindSampleClock()) return;
            if (TryArmOrBindMediaClock(timestampUtc)) return;

            _audioStartUtc = timestampUtc;
        }

        /// <summary>
        ///     Records response ownership without treating a data-channel lifecycle event as proof
        ///     that audible audio has started. The next real audio-start event captures the baseline.
        /// </summary>
        public void RecordLifecycleStart(LipSyncResponseOwner owner, DateTime timestampUtc)
        {
            if (!owner.HasIdentity) return;

            _pendingAudioOwner = owner;
            _pendingAudioStartUtc = timestampUtc;
            _hasPendingSampleBaseline = false;
            CapturePendingMediaBaseline(timestampUtc);
        }

        /// <summary>
        ///     Captures an owner-scoped source baseline even when response audio starts before its
        ///     first animation chunk arrives. Owner adoption consumes this baseline exactly once.
        /// </summary>
        public void RecordOwnedAudioStart(LipSyncResponseOwner owner, DateTime timestampUtc)
        {
            if (!owner.HasIdentity)
            {
                RecordAudioStart(timestampUtc);
                return;
            }

            RecordLifecycleStart(owner, timestampUtc);
            CapturePendingAudioBaseline(timestampUtc);
        }

        /// <summary>
        ///     Playback signal ended: freeze the turn position where audio actually halted so a
        ///     mid-turn gap resumes from there instead of drifting through the silence.
        /// </summary>
        public void RecordAudioStop()
        {
            // Amplitude silence is not a sample-clock stop. Zero PCM remains part of the response,
            // while a true underrun naturally freezes AbsoluteSourceFrame.
            if (_sampleClockBound || _mediaClockArmed || _mediaClockBound) return;

            if (!_audioStartUtc.HasValue) return;

            _timelineBaseSeconds += WallClockSecondsSinceAudioStart();
            _audioStartUtc = null;
        }

        /// <summary>
        ///     Re-bases the turn timeline when a new response owner is adopted. If audio from the
        ///     previous turn is still audible (no signal gap between turns), the current position
        ///     becomes the new turn's zero.
        /// </summary>
        public void OnOwnerAdopted(LipSyncResponseOwner activeOwner, bool audioActive)
        {
            bool ownsPendingAudio = _pendingAudioOwner.Matches(in activeOwner);
            bool usePendingSamples = ownsPendingAudio && _hasPendingSampleBaseline;
            bool usePendingMedia = ownsPendingAudio && !usePendingSamples && _hasPendingMediaCapability;
            DateTime? pendingStartUtc = ownsPendingAudio ? _pendingAudioStartUtc : null;

            _timelineBaseSeconds = 0d;
            _audioStartUtc = null;
            _sampleClockBound = false;
            _sampleBaselineFrame = 0;
            _lastSampleFrame = 0;
            _sampleRate = 0;
            _sampleFormatGeneration = 0;
            _sampleSignalGeneration = 0;
            _lastDiscontinuityGeneration = 0;
            _sampleDiscontinuityPending = false;
            ResetActiveMediaClock();

            if (usePendingSamples)
            {
                _sampleClockBound = true;
                _sampleBaselineFrame = _pendingSampleBaselineFrame;
                _lastSampleFrame = _pendingSampleBaselineFrame;
                _sampleRate = _pendingSampleRate;
                _sampleFormatGeneration = _pendingSampleFormatGeneration;
                _sampleSignalGeneration = _pendingSignalGeneration;
                _lastDiscontinuityGeneration = _pendingDiscontinuityGeneration;
            }
            else if (usePendingMedia)
            {
                if (_hasPendingExactMediaBaseline)
                {
                    BindMediaClock(
                        _pendingMediaBaselineSeconds,
                        _pendingMediaSignalGeneration,
                        _pendingMediaDiscontinuityGeneration,
                        fallback: false);
                }
                else
                {
                    ArmMediaClock(
                        _pendingMediaLifecycleBaselineSeconds,
                        _pendingMediaSignalGeneration,
                        pendingStartUtc.GetValueOrDefault(_utcNow()),
                        _pendingMediaDiscontinuityGeneration,
                        _pendingMediaAnalyserAvailable);
                }
            }
            else if (pendingStartUtc.HasValue)
            {
                if (!TryArmOrBindMediaClock(pendingStartUtc.Value))
                    _audioStartUtc = pendingStartUtc.Value;
            }
            else if (audioActive)
            {
                RecordAudioStart(_utcNow());
            }

            if (ownsPendingAudio) ClearPendingAudioStart();
        }

        /// <summary>
        ///     Current position on the active turn's audio timeline in seconds, measured from the
        ///     audio actually rendered to the device. Valid only while a playback signal is active.
        /// </summary>
        public bool TryGetTarget(out double targetSeconds)
        {
            targetSeconds = 0d;
            if (_sampleClockBound && TryGetSampleSnapshot(out AudioTimelineSnapshot snapshot))
            {
                if (snapshot.FormatGeneration != _sampleFormatGeneration || snapshot.SampleRate != _sampleRate)
                {
                    if (_sampleRate > 0)
                        _timelineBaseSeconds += Math.Max(0d,
                            (_lastSampleFrame - _sampleBaselineFrame) / (double)_sampleRate);

                    _sampleBaselineFrame = snapshot.AbsoluteSourceFrame;
                    _sampleFormatGeneration = snapshot.FormatGeneration;
                    _sampleRate = snapshot.SampleRate;
                    _sampleSignalGeneration = snapshot.SignalGeneration;
                    _lastDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
                }

                if (snapshot.DiscontinuityGeneration != _lastDiscontinuityGeneration)
                {
                    _sampleDiscontinuityPending = true;
                    _lastDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
                }

                _lastSampleFrame = snapshot.AbsoluteSourceFrame;
                targetSeconds = _timelineBaseSeconds + Math.Max(0d,
                    (snapshot.AbsoluteSourceFrame - _sampleBaselineFrame) / (double)_sampleRate);
                return snapshot.State != AudioTimelinePlaybackState.Disposed;
            }

            if ((_mediaClockArmed || _mediaClockBound) && TryGetMediaTarget(out targetSeconds))
                return true;

            if (!_audioStartUtc.HasValue) return false;

            targetSeconds = _timelineBaseSeconds + WallClockSecondsSinceAudioStart();
            return true;
        }

        /// <summary>
        /// Returns true once when the native audio source jumps over discarded samples. The visual
        /// engine uses this edge to blend into the new pose instead of exposing an abrupt mouth snap.
        /// </summary>
        public bool ConsumeSampleDiscontinuity()
        {
            if (!_sampleDiscontinuityPending) return false;

            _sampleDiscontinuityPending = false;
            return true;
        }

        /// <summary>Returns true once when either authoritative playback clock reports a jump.</summary>
        public bool ConsumeAuthoritativeDiscontinuity()
        {
            if (ConsumeSampleDiscontinuity()) return true;
            if (!_mediaDiscontinuityPending) return false;

            _mediaDiscontinuityPending = false;
            return true;
        }

        /// <summary>Wall-clock seconds since the audio-start event, used until an authoritative clock binds.</summary>
        private double WallClockSecondsSinceAudioStart()
        {
            if (!_audioStartUtc.HasValue) return 0d;

            return Math.Max(0d, (_utcNow() - _audioStartUtc.Value).TotalSeconds);
        }

        private bool TryBindSampleClock()
        {
            if (!TryGetSampleSnapshot(out AudioTimelineSnapshot snapshot)) return false;

            _sampleClockBound = true;
            _sampleBaselineFrame = SelectSampleBaseline(snapshot);
            _lastSampleFrame = snapshot.AbsoluteSourceFrame;
            _sampleRate = snapshot.SampleRate;
            _sampleFormatGeneration = snapshot.FormatGeneration;
            _sampleSignalGeneration = snapshot.SignalGeneration;
            _lastDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
            _sampleDiscontinuityPending = false;
            _audioStartUtc = null;
            return true;
        }

        private bool TryArmOrBindMediaClock(DateTime timestampUtc)
        {
            if (!TryGetMediaSnapshot(out AudioMediaTimelineSnapshot snapshot)) return false;

            UpdateMediaDiagnostics(snapshot);
            if (IsResponseOnset(snapshot))
            {
                BindMediaClock(
                    snapshot.SignalStartPositionSeconds,
                    snapshot.SignalGeneration,
                    snapshot.DiscontinuityGeneration,
                    fallback: false);
                return true;
            }

            ArmMediaClock(
                snapshot.LogicalPositionSeconds,
                snapshot.SignalGeneration,
                timestampUtc,
                snapshot.DiscontinuityGeneration,
                snapshot.AnalyserAvailable);
            return true;
        }

        private void ArmMediaClock(
            double lifecycleBaselineSeconds,
            int signalGeneration,
            DateTime timestampUtc,
            int discontinuityGeneration,
            bool analyserAvailable)
        {
            _mediaClockArmed = true;
            _mediaClockBound = false;
            _mediaClockFallback = false;
            _mediaLifecycleBaselineSeconds = Math.Max(0d, lifecycleBaselineSeconds);
            _mediaArmedSignalGeneration = Math.Max(0, signalGeneration);
            _lastMediaDiscontinuityGeneration = Math.Max(0, discontinuityGeneration);
            _mediaArmedUtc = timestampUtc;
            _mediaAnalyserAvailable = analyserAvailable;
            BrowserSignalTimedOut = false;
            _audioStartUtc = null;
        }

        private void BindMediaClock(
            double baselineSeconds,
            int signalGeneration,
            int discontinuityGeneration,
            bool fallback)
        {
            _mediaClockArmed = false;
            _mediaClockBound = true;
            _mediaClockFallback = fallback;
            _mediaFallbackAwaitsOnset = false;
            _mediaBaselineSeconds = Math.Max(0d, baselineSeconds);
            _lastMediaPositionSeconds = Math.Max(_mediaBaselineSeconds, _lastMediaPositionSeconds);
            _mediaSignalGeneration = Math.Max(0, signalGeneration);
            _claimedMediaSignalGeneration = Math.Max(_claimedMediaSignalGeneration, _mediaSignalGeneration);
            _lastMediaDiscontinuityGeneration = Math.Max(0, discontinuityGeneration);
            _mediaDiscontinuityPending = false;
            _audioStartUtc = null;
        }

        private bool TryGetMediaTarget(out double targetSeconds)
        {
            targetSeconds = 0d;
            if (!TryGetMediaSnapshot(out AudioMediaTimelineSnapshot snapshot))
            {
                if (!_mediaClockBound) return false;
                targetSeconds = _timelineBaseSeconds +
                                Math.Max(0d, _lastMediaPositionSeconds - _mediaBaselineSeconds);
                return true;
            }

            UpdateMediaDiagnostics(snapshot);
            if (_mediaClockArmed)
            {
                bool isNextSignal = snapshot.HasSignalStart &&
                                    (snapshot.SignalGeneration > _mediaArmedSignalGeneration ||
                                     IsResponseOnset(snapshot));
                if (isNextSignal)
                {
                    BindMediaClock(
                        snapshot.SignalStartPositionSeconds,
                        snapshot.SignalGeneration,
                        snapshot.DiscontinuityGeneration,
                        fallback: false);
                }
                else if (IsFallbackDue(snapshot))
                {
                    BrowserSignalTimedOut = true;
                    BrowserFallbackCount++;
                    BindMediaClock(
                        _mediaLifecycleBaselineSeconds,
                        snapshot.SignalGeneration,
                        snapshot.DiscontinuityGeneration,
                        fallback: true);
                    // Silence at the fallback means this response's voice has not been heard yet,
                    // so its onset, when it comes, is a better zero than the lifecycle guess.
                    _mediaFallbackAwaitsOnset = AwaitsAudibleOnset(snapshot);
                }
                else
                {
                    return false;
                }
            }
            else if (_mediaFallbackAwaitsOnset &&
                     snapshot.HasSignalStart &&
                     snapshot.SignalGeneration > _mediaSignalGeneration)
            {
                BindMediaClock(
                    snapshot.SignalStartPositionSeconds,
                    snapshot.SignalGeneration,
                    snapshot.DiscontinuityGeneration,
                    fallback: false);
                _mediaDiscontinuityPending = true;
            }

            // Everything heard while this response owns the clock is its speech, a sentence after a
            // pause of 500 ms or more included, so none of it can be the next response's onset.
            _claimedMediaSignalGeneration = Math.Max(_claimedMediaSignalGeneration, snapshot.SignalGeneration);

            if (snapshot.DiscontinuityGeneration != _lastMediaDiscontinuityGeneration)
            {
                _mediaDiscontinuityPending = true;
                _lastMediaDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
            }

            _lastMediaPositionSeconds = Math.Max(_lastMediaPositionSeconds, snapshot.LogicalPositionSeconds);
            targetSeconds = _timelineBaseSeconds +
                            Math.Max(0d, _lastMediaPositionSeconds - _mediaBaselineSeconds);
            return snapshot.State != AudioTimelinePlaybackState.Disposed;
        }

        private void UpdateMediaDiagnostics(in AudioMediaTimelineSnapshot snapshot)
        {
            _mediaAnalyserAvailable = snapshot.AnalyserAvailable;
            _mediaStallCount = snapshot.StallCount;
            _mediaElementReplacementCount = snapshot.ElementReplacementCount;
        }

        private void CapturePendingMediaBaseline(DateTime timestampUtc)
        {
            _hasPendingMediaCapability = false;
            _hasPendingExactMediaBaseline = false;
            if (!TryGetMediaSnapshot(out AudioMediaTimelineSnapshot snapshot)) return;

            _hasPendingMediaCapability = true;
            _pendingMediaLifecycleBaselineSeconds = snapshot.LogicalPositionSeconds;
            _pendingMediaSignalGeneration = snapshot.SignalGeneration;
            _pendingMediaDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
            _pendingMediaAnalyserAvailable = snapshot.AnalyserAvailable;
            if (IsResponseOnset(snapshot))
            {
                _hasPendingExactMediaBaseline = true;
                _pendingMediaBaselineSeconds = snapshot.SignalStartPositionSeconds;
            }

            _pendingAudioStartUtc = timestampUtc;
        }

        /// <summary>
        ///     Whether the armed clock should stop waiting for a measured onset. Without an analyser,
        ///     or while the voice is still sounding from before (back-to-back speech has no onset of
        ///     its own), that is <see cref="BrowserSignalWait" />. A running analyser that hears
        ///     silence waits up to <see cref="BrowserSilentOnsetWait" />: falling back sooner starts
        ///     the mouth in the silence ahead of the voice.
        /// </summary>
        private bool IsFallbackDue(in AudioMediaTimelineSnapshot snapshot)
        {
            TimeSpan waited = _utcNow() - _mediaArmedUtc;
            if (waited < BrowserSignalWait) return false;
            if (!AwaitsAudibleOnset(snapshot)) return true;

            return waited >= BrowserSilentOnsetWait;
        }

        private static bool AwaitsAudibleOnset(in AudioMediaTimelineSnapshot snapshot) =>
            snapshot.AnalyserAvailable && !snapshot.SignalActive;

        /// <summary>
        ///     Whether the snapshot's signal is this response's onset: one that began moments ago, or
        ///     a voice that is still sounding and that no earlier response has claimed. The second
        ///     is the voice arriving before its lifecycle packet (0.62 s measured in a WebGL build);
        ///     the native sample clock binds that onset too. A claimed signal is back-to-back speech
        ///     from the previous response, which has no onset of its own.
        /// </summary>
        private bool IsResponseOnset(in AudioMediaTimelineSnapshot snapshot) =>
            IsRecentSignal(snapshot) ||
            (snapshot.SignalActive &&
             snapshot.HasSignalStart &&
             snapshot.SignalGeneration > _claimedMediaSignalGeneration &&
             snapshot.LogicalPositionSeconds >= snapshot.SignalStartPositionSeconds);

        private static bool IsRecentSignal(in AudioMediaTimelineSnapshot snapshot) =>
            snapshot.HasSignalStart &&
            snapshot.LogicalPositionSeconds >= snapshot.SignalStartPositionSeconds &&
            snapshot.LogicalPositionSeconds - snapshot.SignalStartPositionSeconds <= RecentBrowserSignalSeconds;

        private bool TryGetMediaSnapshot(out AudioMediaTimelineSnapshot snapshot)
        {
            AudioMediaTimelineSnapshot? value = _mediaSnapshotProvider?.Invoke();
            if (value.HasValue && value.Value.IsValid)
            {
                snapshot = value.Value;
                // A new stream after a reconnect counts its generations from 1 again; the old
                // stream's claims say nothing about it.
                if (snapshot.SignalGeneration < _claimedMediaSignalGeneration)
                    _claimedMediaSignalGeneration = 0;
                return true;
            }

            snapshot = default;
            return false;
        }

        private void ResetActiveMediaClock()
        {
            _mediaClockArmed = false;
            _mediaClockBound = false;
            _mediaClockFallback = false;
            _mediaFallbackAwaitsOnset = false;
            _mediaBaselineSeconds = 0d;
            _mediaLifecycleBaselineSeconds = 0d;
            _lastMediaPositionSeconds = 0d;
            _mediaArmedSignalGeneration = 0;
            _mediaSignalGeneration = 0;
            _lastMediaDiscontinuityGeneration = 0;
            _mediaArmedUtc = default;
            _mediaDiscontinuityPending = false;
            _mediaAnalyserAvailable = false;
            _mediaStallCount = 0;
            _mediaElementReplacementCount = 0;
            BrowserSignalTimedOut = false;
        }

        private void ResetMediaClock()
        {
            ResetActiveMediaClock();
            // The bridge resets the timeline when it binds, unbinds or leaves the indexed stream. A
            // signal already heard then is earlier audio, not the onset of a response still to come.
            // An interrupted response's tail needs no claim here: it was heard while that response
            // owned the clock, and TryGetMediaTarget claimed it then.
            _claimedMediaSignalGeneration = TryGetMediaSnapshot(out AudioMediaTimelineSnapshot snapshot)
                ? Math.Max(0, snapshot.SignalGeneration)
                : 0;
            _hasPendingMediaCapability = false;
            _hasPendingExactMediaBaseline = false;
            _pendingMediaBaselineSeconds = 0d;
            _pendingMediaLifecycleBaselineSeconds = 0d;
            _pendingMediaSignalGeneration = 0;
            _pendingMediaDiscontinuityGeneration = 0;
            _pendingMediaAnalyserAvailable = false;
        }

        private void ClearPendingAudioStart()
        {
            _pendingAudioOwner = default;
            _hasPendingSampleBaseline = false;
            _pendingSampleBaselineFrame = 0;
            _pendingSampleRate = 0;
            _pendingSampleFormatGeneration = 0;
            _pendingSignalGeneration = 0;
            _pendingDiscontinuityGeneration = 0;
            _hasPendingMediaCapability = false;
            _hasPendingExactMediaBaseline = false;
            _pendingMediaBaselineSeconds = 0d;
            _pendingMediaLifecycleBaselineSeconds = 0d;
            _pendingMediaSignalGeneration = 0;
            _pendingMediaDiscontinuityGeneration = 0;
            _pendingMediaAnalyserAvailable = false;
            _pendingAudioStartUtc = null;
        }

        private void CapturePendingAudioBaseline(DateTime timestampUtc)
        {
            if (!_pendingAudioOwner.HasIdentity) return;

            _pendingAudioStartUtc = timestampUtc;
            CapturePendingMediaBaseline(timestampUtc);
            _hasPendingSampleBaseline = false;
            if (_sampleClockBound && _sampleRate > 0)
            {
                // Audio may begin before its data-channel lifecycle packet. Preserve the baseline
                // captured by the real audio-start event instead of rebasing to lifecycle arrival.
                _hasPendingSampleBaseline = true;
                _pendingSampleBaselineFrame = _sampleBaselineFrame;
                _pendingSampleRate = _sampleRate;
                _pendingSampleFormatGeneration = _sampleFormatGeneration;
                _pendingSignalGeneration = _sampleSignalGeneration;
                _pendingDiscontinuityGeneration = _lastDiscontinuityGeneration;
                return;
            }

            if (!TryGetSampleSnapshot(out AudioTimelineSnapshot snapshot)) return;

            _hasPendingSampleBaseline = true;
            _pendingSampleBaselineFrame = SelectSampleBaseline(snapshot);
            _pendingSampleRate = snapshot.SampleRate;
            _pendingSampleFormatGeneration = snapshot.FormatGeneration;
            _pendingSignalGeneration = snapshot.SignalGeneration;
            _pendingDiscontinuityGeneration = snapshot.DiscontinuityGeneration;
        }

        private bool TryGetSampleSnapshot(out AudioTimelineSnapshot snapshot)
        {
            AudioTimelineSnapshot? value = _sampleSnapshotProvider?.Invoke();
            if (value.HasValue && value.Value.IsValid)
            {
                snapshot = value.Value;
                return true;
            }

            snapshot = default;
            return false;
        }

        private static long SelectSampleBaseline(in AudioTimelineSnapshot snapshot) =>
            snapshot.HasSignalStart
                ? Math.Min(snapshot.SignalStartAbsoluteSourceFrame, snapshot.AbsoluteSourceFrame)
                : snapshot.AbsoluteSourceFrame;
    }
}
