using System;
using System.Collections.Generic;

namespace Convai.Editor.Actions
{
    /// <summary>Registry rows and short-lived additions/removals between polls, independent of Unity.</summary>
    internal sealed class ConvaiActionsLiveRegistryTracker
    {
        internal const double HighlightSeconds = 2d;
        internal readonly struct Entry
        {
            internal readonly string Name;
            internal readonly bool IsCharacter, Available;
            internal Entry(string name, bool isCharacter, bool available)
            { Name = name; IsCharacter = isCharacter; Available = available; }
        }

        internal sealed class Row
        {
            internal string Name { get; }
            internal bool IsCharacter { get; }
            internal bool IsAuthored { get; }
            internal bool Available { get; }
            internal double HighlightUntil { get; }
            internal Row(string name, bool isCharacter, bool isAuthored, bool available, double highlightUntil)
            { Name = name; IsCharacter = isCharacter; IsAuthored = isAuthored; Available = available; HighlightUntil = highlightUntil; }
        }

        internal sealed class RemovedRow
        {
            internal string Name { get; }
            internal bool IsCharacter { get; }
            internal double Until { get; }
            internal RemovedRow(string name, bool isCharacter, double until)
            { Name = name; IsCharacter = isCharacter; Until = until; }
        }

        private readonly struct Key : IEquatable<Key>
        {
            internal readonly string Name;
            internal readonly bool IsCharacter;
            internal Key(string name, bool isCharacter) { Name = name.Trim(); IsCharacter = isCharacter; }
            public bool Equals(Key other) => IsCharacter == other.IsCharacter && StringComparer.OrdinalIgnoreCase.Equals(Name, other.Name);
            public override bool Equals(object obj) => obj is Key other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(IsCharacter, StringComparer.OrdinalIgnoreCase.GetHashCode(Name));
        }

        private readonly List<Row> _rows = new();
        private readonly List<RemovedRow> _removed = new();
        private readonly Dictionary<Key, double> _highlightUntil = new();
        private HashSet<Key> _known = new(), _spare = new();
        internal IReadOnlyList<Row> Rows => _rows;
        internal IReadOnlyList<RemovedRow> Removed => _removed;

        internal void Update(IReadOnlyList<Entry> entries, ICollection<string> authoredNames, double now)
        {
            bool wasPrimed = _known.Count > 0;
            _spare.Clear(); _rows.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                Entry entry = entries[i];
                if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                var key = new Key(entry.Name, entry.IsCharacter);
                if (!_spare.Add(key)) continue;
                if (wasPrimed && !_known.Contains(key)) _highlightUntil[key] = now + HighlightSeconds;
                _highlightUntil.TryGetValue(key, out double until);
                if (until > 0d && now > until) { _highlightUntil.Remove(key); until = 0d; }
                _rows.Add(new Row(key.Name, key.IsCharacter, authoredNames.Contains(key.Name), entry.Available, until));
            }
            foreach (Key key in _known)
                if (!_spare.Contains(key)) _removed.Add(new RemovedRow(key.Name, key.IsCharacter, now + HighlightSeconds));
            for (int i = _removed.Count - 1; i >= 0; i--)
                if (now > _removed[i].Until) _removed.RemoveAt(i);
            (_known, _spare) = (_spare, _known);
        }

        internal void Reset()
        {
            _rows.Clear(); _removed.Clear(); _highlightUntil.Clear(); _known.Clear(); _spare.Clear();
        }
    }
}
