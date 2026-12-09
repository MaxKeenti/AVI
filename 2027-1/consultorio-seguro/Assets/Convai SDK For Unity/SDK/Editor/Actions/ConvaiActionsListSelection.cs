using System;
using System.Collections.Generic;
using Convai.Runtime.Actions;

namespace Convai.Editor.Actions
{
    /// <summary>Single selection, range anchor and ordered multi-selection, independent of the window.</summary>
    internal sealed class ConvaiActionsListSelection
    {
        private readonly List<ConvaiActionDefinition> _many = new();
        internal ConvaiActionDefinition Single { get; set; }
        internal IReadOnlyList<ConvaiActionDefinition> Many => _many;
        internal bool HasMany => _many.Count > 1;
        internal bool Contains(ConvaiActionDefinition definition) =>
            HasMany ? IndexOf(_many, definition) >= 0 : ReferenceEquals(Single, definition);

        internal void Select(ConvaiActionDefinition definition) { _many.Clear(); Single = definition; }
        internal void ClearMany() => _many.Clear();

        internal void Toggle(ConvaiActionDefinition definition)
        {
            if (definition == null)
                return;

            // Seed with the current single selection so the first Ctrl-click grows a pair.
            if (_many.Count == 0 && Single != null &&
                !ReferenceEquals(Single, definition))
                _many.Add(Single);

            int existing = -1;
            for (int i = 0; i < _many.Count; i++)
            {
                if (ReferenceEquals(_many[i], definition))
                {
                    existing = i;
                    break;
                }
            }

            if (existing >= 0)
                _many.RemoveAt(existing);
            else
                _many.Add(definition);

            if (_many.Count == 1)
            {
                Single = _many[0];
                _many.Clear();
            }
            else if (_many.Count > 1)
            {
                Single = existing >= 0 ? _many[_many.Count - 1] : definition;
            }
        }

        internal void SelectRange(ConvaiActionDefinition target, IReadOnlyList<ConvaiActionDefinition> visible)
        {
            int anchorIndex = -1, targetIndex = -1;
            for (int i = 0; i < visible.Count; i++)
            {
                if (ReferenceEquals(visible[i], Single)) anchorIndex = i;
                if (ReferenceEquals(visible[i], target)) targetIndex = i;
            }
            if (anchorIndex < 0 || targetIndex < 0) { Select(target); return; }
            _many.Clear();
            for (int i = Math.Min(anchorIndex, targetIndex); i <= Math.Max(anchorIndex, targetIndex); i++)
                _many.Add(visible[i]);
            if (_many.Count == 1) _many.Clear();
        }

        internal void SelectAll(IReadOnlyList<ConvaiActionDefinition> definitions)
        {
            _many.Clear();
            for (int i = 0; definitions != null && i < definitions.Count; i++)
                if (definitions[i] != null) _many.Add(definitions[i]);
            Single = _many.Count > 0 ? _many[0] : null;
        }

        internal void Prune(IReadOnlyList<ConvaiActionDefinition> authored)
        {
            for (int i = _many.Count - 1; i >= 0; i--)
                if (_many[i] == null || IndexOf(authored, _many[i]) < 0) _many.RemoveAt(i);
        }

        internal string ToStored(IReadOnlyDictionary<string, ConvaiActionDefinition> byContextKey)
        {
            if (_many.Count == 0) return string.Empty;
            var keys = new List<string>(_many.Count);
            foreach (var pair in byContextKey)
                if (IndexOf(_many, pair.Value) >= 0) keys.Add(pair.Key);
            return string.Join("\n", keys);
        }

        internal void Restore(string stored, IReadOnlyDictionary<string, ConvaiActionDefinition> byContextKey)
        {
            _many.Clear();
            if (string.IsNullOrEmpty(stored)) return;
            foreach (string key in stored.Split('\n'))
                if (byContextKey.TryGetValue(key, out var definition) && IndexOf(_many, definition) < 0)
                    _many.Add(definition);
        }

        private static int IndexOf(IReadOnlyList<ConvaiActionDefinition> definitions, ConvaiActionDefinition target)
        {
            if (definitions != null)
                for (int i = 0; i < definitions.Count; i++)
                    if (ReferenceEquals(definitions[i], target)) return i;
            return -1;
        }
    }
}
