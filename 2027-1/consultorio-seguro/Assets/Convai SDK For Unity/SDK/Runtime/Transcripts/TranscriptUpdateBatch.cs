using System;
using System.Collections.Generic;

namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Incremental transcript update payload emitted by the room transcript engine.
    /// </summary>
    internal sealed class TranscriptUpdateBatch
    {
        public TranscriptUpdateBatch(
            TranscriptTimelineSnapshot timeline,
            IReadOnlyList<TranscriptTurnSnapshot> changedTurns,
            IReadOnlyList<string> removedTurnIds)
        {
            Timeline = timeline ?? TranscriptTimelineSnapshot.Empty;
            ChangedTurns = changedTurns ?? Array.Empty<TranscriptTurnSnapshot>();
            RemovedTurnIds = removedTurnIds ?? Array.Empty<string>();
        }

        public TranscriptTimelineSnapshot Timeline { get; }

        public long Cursor => Timeline.Cursor;

        public IReadOnlyList<TranscriptTurnSnapshot> ChangedTurns { get; }

        public IReadOnlyList<string> RemovedTurnIds { get; }
    }
}
