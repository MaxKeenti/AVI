using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Convai.Domain.Models;

namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Maps engine timeline snapshots to public entry timelines, reusing whatever the engine
    ///     republished unchanged.
    /// </summary>
    /// <remarks>
    ///     The engine hands back the same array instance for a half of the timeline it did not touch,
    ///     and the same turn snapshot instance for a turn it did not touch. Both are used here as the
    ///     reuse key, so an interim update maps the open turns only. Mapped entries are immutable, so a
    ///     reused entry is safe to publish again. A turn without text maps to no entry.
    /// </remarks>
    internal sealed class TranscriptTimelineMapper
    {
        private static readonly Func<TranscriptEntry, string> EntryIdOf = entry => entry.Id;

        // Two buffers swapped on every committed rebuild: the previous mapping supplies the entries
        // for turns whose snapshot the engine did not touch, and the emptied one is refilled.
        // A turn that is not visible maps to null, which is cached too.
        private Dictionary<TranscriptTurnSnapshot, TranscriptEntry> _committedModels =
            new(SnapshotReferenceComparer.Instance);
        private Dictionary<TranscriptTurnSnapshot, TranscriptEntry> _reusableModels =
            new(SnapshotReferenceComparer.Instance);

        private IReadOnlyList<TranscriptTurnSnapshot> _activeSource;
        private TranscriptEntry[] _activeMapped = Array.Empty<TranscriptEntry>();
        private TranscriptEntry[] _activeEntries = Array.Empty<TranscriptEntry>();
        private Dictionary<string, TranscriptEntry> _committedById = new(StringComparer.Ordinal);
        private IReadOnlyList<TranscriptTurnSnapshot> _committedSource;
        private TranscriptEntry[] _committedEntries = Array.Empty<TranscriptEntry>();
        private IReadOnlyDictionary<string, TranscriptEntry> _index;
        private TranscriptTimelineSnapshot _snapshot;
        private TranscriptTimeline _timeline = TranscriptTimeline.Empty;

        public TranscriptTimeline Map(TranscriptTimelineSnapshot snapshot)
        {
            if (snapshot == null) return TranscriptTimeline.Empty;
            if (ReferenceEquals(snapshot, _snapshot)) return _timeline;

            bool remapped = false;

            if (!ReferenceEquals(snapshot.CommittedTurns, _committedSource))
            {
                _committedSource = snapshot.CommittedTurns;
                MapCommittedTurns(snapshot.CommittedTurns);
                remapped = true;
            }

            if (!ReferenceEquals(snapshot.ActiveTurns, _activeSource))
            {
                MapActiveTurns(snapshot.ActiveTurns);
                _activeSource = snapshot.ActiveTurns;
                remapped = true;
            }

            if (remapped || _index == null)
                _index = new TurnOverlayIndex<TranscriptEntry>(_committedById, _activeEntries, EntryIdOf);

            _timeline = new TranscriptTimeline(snapshot.Cursor, _activeEntries, _committedEntries, _index);
            _snapshot = snapshot;
            return _timeline;
        }

        /// <summary>
        ///     Returns the entry already mapped for <paramref name="snapshot" /> when the timeline this
        ///     mapper last produced still carries that exact snapshot, so a change and the timeline it
        ///     arrived with describe one object rather than two copies. <c>null</c> when the turn is not visible.
        /// </summary>
        public TranscriptEntry MapChangedEntry(TranscriptTimelineSnapshot source, TranscriptTurnSnapshot snapshot)
        {
            if (snapshot == null) return null;

            if (ReferenceEquals(source, _snapshot) &&
                source != null &&
                source.TurnsById.TryGetValue(snapshot.TurnId, out TranscriptTurnSnapshot published) &&
                ReferenceEquals(published, snapshot))
                return _timeline.TryGetEntry(snapshot.TurnId, out TranscriptEntry mapped) ? mapped : null;

            return TranscriptModelMapper.FromSnapshot(snapshot);
        }

        // The entry the previous timeline held for this turn, so unchanged segments are reused.
        private TranscriptEntry PreviousEntry(TranscriptTurnSnapshot source) =>
            _index != null && _index.TryGetValue(source.TurnId, out TranscriptEntry entry) ? entry : null;

        private void MapCommittedTurns(IReadOnlyList<TranscriptTurnSnapshot> snapshots)
        {
            Dictionary<TranscriptTurnSnapshot, TranscriptEntry> previous = _committedModels;
            Dictionary<TranscriptTurnSnapshot, TranscriptEntry> current = _reusableModels;
            current.Clear();

            int count = snapshots?.Count ?? 0;
            var entries = new List<TranscriptEntry>(count);
            var byId = new Dictionary<string, TranscriptEntry>(count, StringComparer.Ordinal);

            for (int i = 0; i < count; i++)
            {
                TranscriptTurnSnapshot source = snapshots[i];
                if (!previous.TryGetValue(source, out TranscriptEntry entry))
                    entry = TranscriptModelMapper.FromSnapshot(source, PreviousEntry(source));

                current[source] = entry;
                if (entry == null) continue;
                entries.Add(entry);
                byId[entry.Id] = entry;
            }

            _committedEntries = entries.Count == 0 ? Array.Empty<TranscriptEntry>() : entries.ToArray();
            _committedById = byId;
            _committedModels = current;
            // This is private reuse bookkeeping, not a published timeline. Release old
            // snapshots now, including when a clear maps an empty committed history.
            previous.Clear();
            _reusableModels = previous;
        }

        private void MapActiveTurns(IReadOnlyList<TranscriptTurnSnapshot> snapshots)
        {
            int count = snapshots?.Count ?? 0;
            if (count == 0)
            {
                _activeMapped = Array.Empty<TranscriptEntry>();
                _activeEntries = Array.Empty<TranscriptEntry>();
                return;
            }

            var mapped = new TranscriptEntry[count];
            int visible = 0;
            for (int i = 0; i < count; i++)
            {
                TranscriptTurnSnapshot source = snapshots[i];
                int previousIndex = -1;
                for (int j = 0; j < (_activeSource?.Count ?? 0); j++)
                {
                    if (!ReferenceEquals(source, _activeSource[j])) continue;
                    previousIndex = j;
                    break;
                }

                mapped[i] = previousIndex >= 0
                    ? _activeMapped[previousIndex]
                    : TranscriptModelMapper.FromSnapshot(source, PreviousEntry(source));
                if (mapped[i] != null) visible++;
            }

            var entries = new TranscriptEntry[visible];
            for (int i = 0, k = 0; i < count; i++)
                if (mapped[i] != null)
                    entries[k++] = mapped[i];

            _activeMapped = mapped;
            _activeEntries = entries;
        }

        private sealed class SnapshotReferenceComparer : IEqualityComparer<TranscriptTurnSnapshot>
        {
            public static readonly SnapshotReferenceComparer Instance = new();

            public bool Equals(TranscriptTurnSnapshot x, TranscriptTurnSnapshot y) => ReferenceEquals(x, y);

            public int GetHashCode(TranscriptTurnSnapshot obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
