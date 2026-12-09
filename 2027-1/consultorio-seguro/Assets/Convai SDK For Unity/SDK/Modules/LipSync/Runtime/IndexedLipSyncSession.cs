using System;
using System.Collections.Generic;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Networking.Audio;

namespace Convai.Modules.LipSync
{
    internal enum IndexedLipSyncCompletionReason
    {
        None,
        AudioBoundary,
        StatsGrace,
        MissingAudioGate,
        SampleClockStall,
        CancelledTruncate,
        CancelledReset,
        Replaced,

        /// <summary>
        ///     The voice stopped, every frame the response had was shown, and either the next
        ///     response arrived or the service's own end-of-speech is already in. Nothing the
        ///     service could still send would change what the viewer sees.
        /// </summary>
        AudibleEnd,

        /// <summary>
        ///     The server's turn stats reported the response as interrupted, so its input closed
        ///     without waiting for late chunks.
        /// </summary>
        Interrupted
    }

    internal enum FutureChunkBufferResult
    {
        NotFuture,
        Buffered,
        DroppedRetired,
        DroppedInvalidOwner,
        DroppedCapacity,
        DroppedDuration
    }

    /// <summary>
    ///     Pure response-owned state for indexed lip sync. Keeps owner assembly, audio mapping,
    ///     bounded future responses, gate state, and completion watchdogs behind one reset path.
    /// </summary>
    internal sealed class IndexedLipSyncSession
    {
        private sealed class PendingResponse
        {
            public PendingResponse(LipSyncResponseOwner owner, LinkedListNode<string> orderNode)
            {
                Owner = owner;
                OrderNode = orderNode;
            }

            public LipSyncResponseOwner Owner { get; }
            public LinkedListNode<string> OrderNode { get; }
            public List<LipSyncPackedChunk> Chunks { get; } = new();
            public int FrameCount { get; set; }
        }

        private const int MaxFutureResponses = 3;
        private const double MaxFutureResponseSeconds = 3d;
        private readonly Dictionary<string, PendingResponse> _future = new(StringComparer.Ordinal);
        private readonly LinkedList<string> _futureOrder = new();
        private bool _hasIndexedStream;
        private bool _isClosing;
        private bool _gateOpen;

        public IndexedLipSyncSession(
            Func<AudioTimelineSnapshot?> readAudioTimeline,
            Func<AudioMediaTimelineSnapshot?> readAudioMediaTimeline)
        {
            Assembler = new LipSyncTimelineAssembler();
            Timeline = new ResponseAudioTimelineState(readAudioTimeline, readAudioMediaTimeline);
            Reset(clearFutureResponses: true);
        }

        public LipSyncTimelineAssembler Assembler { get; }
        public ResponseAudioTimelineState Timeline { get; }
        public bool HasIndexedStream => _hasIndexedStream;

        /// <summary>Whether at least one later response is parked behind the active one.</summary>
        public bool HasFutureResponses => _future.Count > 0;

        /// <summary>
        ///     Whether an audio-stop signal was observed while this response was active. This is
        ///     only handoff evidence once its frames are exhausted, never proof that buffered audio
        ///     ended. Retained across starts because an unowned start may belong to the next response;
        ///     cleared when a response is adopted or retired.
        /// </summary>
        public bool AudioStopObserved { get; set; }
        public bool IsClosing => _isClosing;
        public bool GateOpen => _gateOpen;
        public float StatsGraceRemaining { get; set; }
        public float CompletionWatchdogRemaining { get; set; }
        public double CompletionLastTarget { get; set; }
        public double? ClosedInputBoundarySeconds { get; set; }
        public IndexedLipSyncCompletionReason CompletionReason { get; private set; }
        public bool TerminalSummaryLogged { get; private set; }

        /// <summary>Frames of this response the engine refused because it was idle or in a timed fade.</summary>
        public int EngineRefusedFrames { get; set; }

        /// <summary>
        ///     Longest wait between chunks of this response that fed frames or were parked behind a gap;
        ///     negative before the first.
        /// </summary>
        public float MaxChunkIntervalSeconds { get; set; }

        /// <summary>
        ///     Timeline length in frames the server reported for this response in its turn stats; null until
        ///     stats that did not report an interruption arrive. Lets the summary count frames lost after the
        ///     last chunk that arrived, which the assembler cannot see as a gap.
        /// </summary>
        public int? ServerTimelineFrames { get; set; }

        /// <summary>Adopts a new active response and clears every response-scoped deadline.</summary>
        public void BeginActiveResponse()
        {
            _hasIndexedStream = true;
            _isClosing = false;
            _gateOpen = false;
            ClearCompletionState();
        }

        /// <summary>Marks an engine stream active without changing already-armed deadlines.</summary>
        public void MarkStreamActive()
        {
            _hasIndexedStream = true;
            _isClosing = false;
            _gateOpen = false;
        }

        public void OpenGate()
        {
            if (_hasIndexedStream) _gateOpen = true;
        }

        public void CloseGate() => _gateOpen = false;

        public void BeginClosing(IndexedLipSyncCompletionReason reason)
        {
            if (!_hasIndexedStream) return;

            _isClosing = true;
            CompletionReason = reason;
        }

        public void MarkTerminalSummaryLogged() => TerminalSummaryLogged = true;

        /// <summary>Clears active response state while preserving buffered future responses.</summary>
        public void RetireActiveResponse()
        {
            _hasIndexedStream = false;
            _isClosing = false;
            _gateOpen = false;
            ClearCompletionState();
        }

        public void Reset(bool clearFutureResponses)
        {
            RetireActiveResponse();

            if (!clearFutureResponses) return;

            Timeline.Reset();
            Assembler.Reset();
            _future.Clear();
            _futureOrder.Clear();
        }

        public FutureChunkBufferResult TryBufferFutureChunk(
            LipSyncPackedChunk chunk,
            out string ownerKey,
            out string droppedOwnerKey)
        {
            ownerKey = null;
            droppedOwnerKey = null;
            if (!Assembler.HasActiveOwner) return FutureChunkBufferResult.NotFuture;

            LipSyncResponseOwner owner = chunk.Owner;
            if (Assembler.ActiveOwner.Matches(in owner))
                return FutureChunkBufferResult.NotFuture;
            if (Assembler.IsRetiredOwner(owner))
                return FutureChunkBufferResult.DroppedRetired;

            if (!owner.HasIdentity) return FutureChunkBufferResult.DroppedInvalidOwner;
            ownerKey = owner.CanonicalKey;

            if (!_future.TryGetValue(ownerKey, out PendingResponse pending))
            {
                if (_future.Count >= MaxFutureResponses)
                {
                    LinkedListNode<string> oldest = _futureOrder.First;
                    if (oldest == null) return FutureChunkBufferResult.DroppedCapacity;
                    droppedOwnerKey = oldest.Value;
                    RemoveFuture(droppedOwnerKey);
                }

                LinkedListNode<string> orderNode = _futureOrder.AddLast(ownerKey);
                pending = new PendingResponse(owner, orderNode);
                _future.Add(ownerKey, pending);
            }

            int maxFrames = Math.Max(1, (int)Math.Ceiling(chunk.FrameRate * MaxFutureResponseSeconds));
            if (pending.FrameCount + chunk.FrameCount > maxFrames)
                return FutureChunkBufferResult.DroppedDuration;

            pending.Chunks.Add(chunk);
            pending.FrameCount += chunk.FrameCount;
            return droppedOwnerKey == null
                ? FutureChunkBufferResult.Buffered
                : FutureChunkBufferResult.DroppedCapacity;
        }

        public bool TryTakeFutureResponse(
            LipSyncResponseOwner owner,
            out string ownerKey,
            out IReadOnlyList<LipSyncPackedChunk> chunks,
            out int frameCount)
        {
            if (!owner.HasIdentity) DropRetiredFutureResponses();

            ownerKey = owner.HasIdentity ? owner.CanonicalKey : _futureOrder.First?.Value;
            chunks = Array.Empty<LipSyncPackedChunk>();
            frameCount = 0;
            if (ownerKey == null || !_future.TryGetValue(ownerKey, out PendingResponse pending)) return false;

            chunks = pending.Chunks;
            frameCount = pending.FrameCount;
            RemoveFuture(ownerKey);
            return true;
        }

        /// <summary>Drops a parked response, for example one the server cancelled before it started.</summary>
        public bool DropFutureResponse(LipSyncResponseOwner owner) =>
            RemoveFuture(owner.CanonicalKey);

        // Defence in depth: a parked response retired after it was parked must never take the stage.
        private void DropRetiredFutureResponses()
        {
            while (_futureOrder.First is { } oldest && Assembler.IsRetiredOwner(_future[oldest.Value].Owner))
                RemoveFuture(oldest.Value);
        }

        private bool RemoveFuture(string key)
        {
            if (key == null || !_future.TryGetValue(key, out PendingResponse pending)) return false;
            _future.Remove(key);
            _futureOrder.Remove(pending.OrderNode);
            return true;
        }

        private void ClearCompletionState()
        {
            StatsGraceRemaining = -1f;
            CompletionWatchdogRemaining = -1f;
            CompletionLastTarget = -1d;
            ClosedInputBoundarySeconds = null;
            CompletionReason = IndexedLipSyncCompletionReason.None;
            TerminalSummaryLogged = false;
            AudioStopObserved = false;
            EngineRefusedFrames = 0;
            MaxChunkIntervalSeconds = -1f;
            ServerTimelineFrames = null;
        }
    }
}
