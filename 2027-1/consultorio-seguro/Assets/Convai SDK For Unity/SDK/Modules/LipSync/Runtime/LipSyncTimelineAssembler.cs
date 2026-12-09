using System;
using System.Collections.Generic;
using System.Diagnostics;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.Models.LipSync;

namespace Convai.Modules.LipSync
{
    internal enum LipSyncTimelineAssemblerAction
    {
        None,
        EmitFrames,
        WaitingForGap,
        GapRecovered,
        OwnerChanged,
        DropStaleOwner,
        HardReset,

        /// <summary>
        ///     Cancel matched the active owner but the released tail (frames up to and including
        ///     <see cref="LipSyncTimelineAssemblerResult.ValidThroughFrameIndex" />) should keep playing.
        /// </summary>
        TruncateAfter
    }

    internal readonly struct LipSyncTimelineAssemblerResult
    {
        public LipSyncTimelineAssemblerResult(
            LipSyncTimelineAssemblerAction action,
            float[][] frames,
            IReadOnlyList<string> channelNames,
            float frameRate,
            LipSyncResponseOwner owner,
            int firstFrameIndex = -1,
            int? validThroughFrameIndex = null,
            float[][] resumeFrames = null,
            int resumeFrameIndex = -1,
            int missingFrameCount = 0)
        {
            Action = action;
            Frames = frames ?? Array.Empty<float[]>();
            ChannelNames = channelNames ?? Array.Empty<string>();
            FrameRate = frameRate;
            Owner = owner;
            FirstFrameIndex = firstFrameIndex;
            ValidThroughFrameIndex = validThroughFrameIndex;
            ResumeFrames = resumeFrames ?? Array.Empty<float[]>();
            ResumeFrameIndex = resumeFrameIndex;
            MissingFrameCount = missingFrameCount;
        }

        public LipSyncTimelineAssemblerAction Action { get; }
        public float[][] Frames { get; }
        public int FrameCount => Frames.Length;
        public IReadOnlyList<string> ChannelNames { get; }
        public float FrameRate { get; }
        public LipSyncResponseOwner Owner { get; }

        /// <summary>
        ///     Absolute timeline index of <c>Frames[0]</c>, or -1 when the result carries no frames.
        /// </summary>
        public int FirstFrameIndex { get; }

        /// <summary>Set for <see cref="LipSyncTimelineAssemblerAction.TruncateAfter" /> results.</summary>
        public int? ValidThroughFrameIndex { get; }

        /// <summary>
        ///     A long recovered gap is not filled frame by frame: <see cref="Frames" /> holds the fade
        ///     to neutral, and these frames (a neutral hold, then the real frames) resume at
        ///     <see cref="ResumeFrameIndex" />. Empty when the recovery is contiguous.
        /// </summary>
        public float[][] ResumeFrames { get; }

        public int ResumeFrameIndex { get; }

        /// <summary>
        ///     For <see cref="LipSyncTimelineAssemblerAction.GapRecovered" />, how many frame indexes never
        ///     arrived. <see cref="FrameCount" /> is what was synthesized, which a long gap keeps to the fade.
        ///     0 for every other action.
        /// </summary>
        public int MissingFrameCount { get; }
    }

    internal sealed class LipSyncTimelineAssembler
    {
        private const int MaxRetiredOwners = 48;
        private const double GapTimeoutSeconds = 0.2d;
        private const double GapPlaybackDeadlineSeconds = 0.02d;
        private const double NeutralFadeSeconds = 0.1d;
        private const double MaxPendingSpanSeconds = 3d;
        private readonly SortedDictionary<int, float[]> _pending = new();
        private readonly HashSet<string> _retiredOwners = new(StringComparer.Ordinal);
        private readonly Queue<string> _retiredOwnerOrder = new();
        private readonly HashSet<int> _seenSequences = new();
        private readonly Func<double> _monotonicSeconds;

        private LipSyncResponseOwner _activeOwner;
        private int _expectedFrameIndex;
        private IReadOnlyList<string> _channelNames = Array.Empty<string>();
        private float _frameRate = 60f;
        private double _gapStartedSeconds = -1d;
        private float[] _lastEmittedFrame;
        private int _recoveredGapCount;
        private int _missingFrameCount;
        private int _longestGapFrames;
        private bool _activeOwnerStatsMatched;
        private bool _activeOwnerTurnCompleted;

        public LipSyncTimelineAssembler() : this(DefaultMonotonicSeconds)
        {
        }

        internal LipSyncTimelineAssembler(Func<double> monotonicSeconds)
        {
            _monotonicSeconds = monotonicSeconds ?? DefaultMonotonicSeconds;
        }

        public bool HasActiveOwner => _activeOwner.HasIdentity;
        public LipSyncResponseOwner ActiveOwner => _activeOwner;
        public int ExpectedFrameIndex => _expectedFrameIndex;
        public int PendingFrameCount => _pending.Count;

        /// <summary>Gaps recovered for the active owner.</summary>
        public int RecoveredGapCount => _recoveredGapCount;

        /// <summary>Frame indexes of the active owner that never arrived, summed over its recovered gaps.</summary>
        public int MissingFrameCount => _missingFrameCount;

        /// <summary>The active owner's longest recovered gap, in frames.</summary>
        public int LongestGapFrames => _longestGapFrames;

        public double GapAgeSeconds => _gapStartedSeconds < 0d
            ? 0d
            : Math.Max(0d, _monotonicSeconds() - _gapStartedSeconds);

        /// <summary>Frame rate declared by the active stream's chunks (60 before any chunk).</summary>
        public float ActiveFrameRate => _frameRate;

        public LipSyncTimelineAssemblerResult AddChunk(LipSyncPackedChunk chunk)
        {
            if (chunk == null || !chunk.IsValid || !chunk.HasTimelineMetadata)
                return Empty(LipSyncTimelineAssemblerAction.None);

            LipSyncResponseOwner owner = chunk.Owner;
            if (!owner.HasIdentity)
                return Empty(LipSyncTimelineAssemblerAction.None);
            if (IsRetired(owner))
                return Empty(LipSyncTimelineAssemblerAction.DropStaleOwner);

            bool ownerChanged = false;
            if (!HasActiveOwner)
            {
                AdoptOwner(owner, chunk);
            }
            else if (!MatchesActive(owner))
            {
                Retire(_activeOwner);
                AdoptOwner(owner, chunk);
                ownerChanged = true;
            }

            if (owner.Sequence.HasValue && !_seenSequences.Add(owner.Sequence.Value))
                return Empty(LipSyncTimelineAssemblerAction.DropStaleOwner);

            int start = chunk.StartFrameIndex.Value;
            // Frames past int.MaxValue have no index on the timeline.
            for (int i = 0; i < chunk.FrameCount && start <= int.MaxValue - i; i++)
            {
                int index = start + i;
                if (index < _expectedFrameIndex || _pending.ContainsKey(index)) continue;
                _pending.Add(index, chunk.Frames[i]);
            }

            int flushStartIndex = _expectedFrameIndex;
            float[][] emitted = FlushContiguous();
            if (emitted.Length > 0)
            {
                // Frames can still be waiting behind a later hole; keep its timer running, or that hole is
                // never recovered when no further chunk arrives.
                _gapStartedSeconds = _pending.Count > 0 ? _monotonicSeconds() : -1d;
                return new LipSyncTimelineAssemblerResult(
                    ownerChanged ? LipSyncTimelineAssemblerAction.OwnerChanged : LipSyncTimelineAssemblerAction.EmitFrames,
                    emitted,
                    _channelNames,
                    _frameRate,
                    _activeOwner,
                    flushStartIndex);
            }

            if (ownerChanged)
            {
                // The new owner's first chunk is out of order: its hole needs a grace timer now, not
                // when the owner's next chunk happens to arrive.
                if (_pending.Count > 0 && _gapStartedSeconds < 0d) _gapStartedSeconds = _monotonicSeconds();
                return Empty(LipSyncTimelineAssemblerAction.OwnerChanged);
            }

            // Every frame was late or a duplicate. Starting the timer here would leave it running with
            // nothing pending, and the next real hole would then recover with no grace at all.
            if (_pending.Count == 0)
                return Empty(LipSyncTimelineAssemblerAction.None);

            if (_gapStartedSeconds < 0d) _gapStartedSeconds = _monotonicSeconds();
            if (PendingSpanSeconds() >= MaxPendingSpanSeconds)
                return RecoverGap();

            return Empty(LipSyncTimelineAssemblerAction.WaitingForGap);
        }

        /// <summary>
        /// Resolves a permanently missing frame after the deterministic grace period. Missing
        /// indexes decay from the last emitted pose to neutral before later indexed data flushes.
        /// </summary>
        public LipSyncTimelineAssemblerResult ResolveExpiredGap(double? playbackSeconds = null)
        {
            if (_pending.Count == 0 || _gapStartedSeconds < 0d)
                return Empty(LipSyncTimelineAssemblerAction.None);

            double missingFrameSeconds = _expectedFrameIndex / (double)Math.Max(1f, _frameRate);
            bool playbackDeadlineReached = playbackSeconds.HasValue &&
                                           missingFrameSeconds - playbackSeconds.Value <=
                                           GapPlaybackDeadlineSeconds;
            if (!playbackDeadlineReached && GapAgeSeconds < GapTimeoutSeconds)
                return Empty(LipSyncTimelineAssemblerAction.None);

            return RecoverGap();
        }

        public LipSyncTimelineAssemblerResult CancelOwner(LipSyncTimelineResetRequested evt)
        {
            LipSyncResponseOwner owner = evt.Owner;
            if (!owner.HasIdentity)
                return Empty(LipSyncTimelineAssemblerAction.None);

            if (!MatchesActive(owner))
            {
                Retire(owner);
                return Empty(LipSyncTimelineAssemblerAction.DropStaleOwner);
            }

            // A cancel with valid_through_frame_index means audio through that frame was already
            // released and should keep playing; only frames after it are discarded. The owner is
            // retired either way — the turn is over and late chunks must not be re-adopted.
            int? validThroughFrameIndex = evt.ValidThroughFrameIndex ?? FinishedOwnerValidThrough();
            if (validThroughFrameIndex.HasValue)
            {
                int validThrough = validThroughFrameIndex.Value;
                LipSyncResponseOwner cancelledOwner = _activeOwner;
                float frameRate = _frameRate;
                Retire(cancelledOwner);
                ClearActive();
                return new LipSyncTimelineAssemblerResult(
                    LipSyncTimelineAssemblerAction.TruncateAfter,
                    Array.Empty<float[]>(),
                    Array.Empty<string>(),
                    frameRate,
                    cancelledOwner,
                    -1,
                    validThrough);
            }

            Retire(owner);
            ClearActive();
            return Empty(LipSyncTimelineAssemblerAction.HardReset);
        }

        /// <summary>
        ///     Records that the server's turn stats for the active owner counted every frame and reported
        ///     no interruption. See <see cref="FinishedOwnerValidThrough" />.
        /// </summary>
        public void MarkActiveOwnerStatsMatched() => _activeOwnerStatsMatched = HasActiveOwner;

        /// <summary>
        ///     Records the server's clean completion of the active owner. See <see cref="FinishedOwnerValidThrough" />.
        /// </summary>
        public void MarkActiveOwnerTurnCompleted() => _activeOwnerTurnCompleted = HasActiveOwner;

        /// <summary>
        ///     The last frame received for an active owner the server already finished cleanly, which a cancel
        ///     without valid_through_frame_index keeps; null when that cancel must hard-reset.
        /// </summary>
        /// <remarks>
        ///     The server sends such a cancel for a response that completed normally, for example when the same
        ///     character's next group line begins. Matched, uninterrupted turn stats say every frame was delivered,
        ///     and a clean turn completion is sent only once the server's audio output has drained, so the cancel
        ///     cannot cut the voice still in flight to the device; resetting faded the mouth up to 0.6 s before the
        ///     voice ended. Both are required, rather than a reason string or a speech stop: turn stats lead the end
        ///     of playout by 1.3-2.0 s on send-ahead responses, and a server interruption in that window cuts the
        ///     voice, sends its speech stop first and completes the turn as interrupted, so it still hard-resets. The
        ///     bridge records the completion only in a group conversation.
        /// </remarks>
        private int? FinishedOwnerValidThrough() =>
            _activeOwnerStatsMatched && _activeOwnerTurnCompleted && _expectedFrameIndex > 0
                ? _expectedFrameIndex - 1
                : null;

        /// <summary>Whether the given identity refers to the currently active owner (alias-set match).</summary>
        public bool IsActiveOwner(LipSyncResponseOwner owner) => MatchesActive(owner);

        internal bool IsRetiredOwner(LipSyncResponseOwner owner) => IsRetired(owner);

        /// <summary>Retires an owner that is not on stage, so its late chunks are dropped.</summary>
        internal void RetireOwner(LipSyncResponseOwner owner) => Retire(owner);

        public void Reset()
        {
            ClearActive();
            _retiredOwners.Clear();
            _retiredOwnerOrder.Clear();
        }

        public void CompleteActiveOwner()
        {
            if (HasActiveOwner) Retire(_activeOwner);
            ClearActive();
        }

        private void AdoptOwner(LipSyncResponseOwner owner, LipSyncPackedChunk chunk)
        {
            _activeOwner = owner;
            _pending.Clear();
            _seenSequences.Clear();
            _expectedFrameIndex = 0;
            _channelNames = chunk.ChannelNames ?? Array.Empty<string>();
            _frameRate = Math.Max(1f, chunk.FrameRate);
            _gapStartedSeconds = -1d;
            _lastEmittedFrame = null;
            _activeOwnerStatsMatched = false;
            _activeOwnerTurnCompleted = false;
            ClearGapCounters();
        }

        private void ClearActive()
        {
            _activeOwner = default;
            _pending.Clear();
            _seenSequences.Clear();
            _expectedFrameIndex = 0;
            _channelNames = Array.Empty<string>();
            _frameRate = 60f;
            _gapStartedSeconds = -1d;
            _lastEmittedFrame = null;
            _activeOwnerStatsMatched = false;
            _activeOwnerTurnCompleted = false;
            ClearGapCounters();
        }

        // Per owner, so the response summary describes one response rather than the session.
        private void ClearGapCounters()
        {
            _recoveredGapCount = 0;
            _missingFrameCount = 0;
            _longestGapFrames = 0;
        }

        private float[][] FlushContiguous()
        {
            var frames = new List<float[]>();
            while (_pending.TryGetValue(_expectedFrameIndex, out float[] frame))
            {
                frames.Add(frame);
                _lastEmittedFrame = frame;
                _pending.Remove(_expectedFrameIndex);
                if (_expectedFrameIndex == int.MaxValue) break;
                _expectedFrameIndex++;
            }

            return frames.Count == 0 ? Array.Empty<float[]>() : frames.ToArray();
        }

        private bool MatchesActive(LipSyncResponseOwner owner)
        {
            return _activeOwner.Matches(in owner);
        }

        private bool IsRetired(LipSyncResponseOwner owner)
        {
            return owner.HasIdentity && _retiredOwners.Contains(owner.CanonicalKey);
        }

        private void Retire(LipSyncResponseOwner owner)
        {
            string key = owner.CanonicalKey;
            if (!owner.HasIdentity || !_retiredOwners.Add(key)) return;

            _retiredOwnerOrder.Enqueue(key);
            while (_retiredOwnerOrder.Count > MaxRetiredOwners)
                _retiredOwners.Remove(_retiredOwnerOrder.Dequeue());
        }

        private LipSyncTimelineAssemblerResult RecoverGap()
        {
            int firstPendingIndex = -1;
            float[] firstPendingFrame = null;
            foreach (KeyValuePair<int, float[]> pair in _pending)
            {
                firstPendingIndex = pair.Key;
                firstPendingFrame = pair.Value;
                break;
            }

            long missingCount = (long)firstPendingIndex - _expectedFrameIndex;
            if (missingCount <= 0)
            {
                _gapStartedSeconds = -1d;
                return Empty(LipSyncTimelineAssemblerAction.None);
            }

            // Only the fade is synthesized frame by frame. A longer gap gets one neutral hold just
            // before the next real frame, so a sparse far index costs a few frames, not millions.
            int recoveryStart = _expectedFrameIndex;
            int channelCount = _lastEmittedFrame?.Length ?? firstPendingFrame?.Length ?? 0;
            int fadeFrames = Math.Max(1, (int)Math.Ceiling(_frameRate * NeutralFadeSeconds));
            bool contiguous = missingCount <= fadeFrames + 1;
            int synthesizedCount = contiguous ? (int)missingCount : fadeFrames;
            var recovered = new List<float[]>(synthesizedCount + (contiguous ? _pending.Count : 0));
            float[] sourceFrame = _lastEmittedFrame;
            for (int i = 0; i < synthesizedCount; i++)
            {
                var frame = new float[channelCount];
                if (sourceFrame != null)
                {
                    float scale = Math.Max(0f, 1f - (i + 1f) / fadeFrames);
                    for (int channel = 0; channel < channelCount; channel++)
                        frame[channel] = sourceFrame[channel] * scale;
                }

                recovered.Add(frame);
                _lastEmittedFrame = frame;
            }

            float[][] resume = Array.Empty<float[]>();
            int resumeIndex = -1;
            if (contiguous)
            {
                _expectedFrameIndex = firstPendingIndex;
                recovered.AddRange(FlushContiguous());
            }
            else
            {
                resumeIndex = firstPendingIndex - 1;
                _pending.Add(resumeIndex, new float[channelCount]);
                _expectedFrameIndex = resumeIndex;
                resume = FlushContiguous();
            }

            _gapStartedSeconds = _pending.Count > 0 ? _monotonicSeconds() : -1d;
            int hole = (int)Math.Min(missingCount, int.MaxValue);
            _recoveredGapCount++;
            _missingFrameCount = (int)Math.Min((long)_missingFrameCount + hole, int.MaxValue);
            _longestGapFrames = Math.Max(_longestGapFrames, hole);
            return new LipSyncTimelineAssemblerResult(
                LipSyncTimelineAssemblerAction.GapRecovered,
                recovered.ToArray(),
                _channelNames,
                _frameRate,
                _activeOwner,
                recoveryStart,
                resumeFrames: resume,
                resumeFrameIndex: resumeIndex,
                missingFrameCount: hole);
        }

        private double PendingSpanSeconds()
        {
            if (_pending.Count == 0 || _frameRate <= 0f) return 0d;

            int lastIndex = _expectedFrameIndex;
            foreach (int index in _pending.Keys) lastIndex = index;
            return Math.Max(0d, ((long)lastIndex - _expectedFrameIndex + 1) / _frameRate);
        }

        private static double DefaultMonotonicSeconds() =>
            Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private LipSyncTimelineAssemblerResult Empty(LipSyncTimelineAssemblerAction action) =>
            new(action, Array.Empty<float[]>(), _channelNames, _frameRate, _activeOwner);
    }
}
