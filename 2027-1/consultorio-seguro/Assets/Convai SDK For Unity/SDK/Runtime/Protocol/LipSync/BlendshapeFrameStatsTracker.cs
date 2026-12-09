using System;
using System.Collections.Generic;
using Convai.Domain.Models.LipSync;

namespace Convai.Runtime.Protocol.LipSync
{
    /// <summary>
    ///     Bounded response-keyed frame and chunk-message counter. Removing a completed response also removes
    ///     its order node.
    /// </summary>
    internal sealed class BlendshapeFrameStatsTracker
    {
        private readonly int _capacity;
        private readonly Dictionary<string, Entry> _entries;
        private readonly LinkedList<string> _order = new();

        internal BlendshapeFrameStatsTracker(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
            _entries = new Dictionary<string, Entry>(capacity, StringComparer.Ordinal);
        }

        internal int Count => _entries.Count;
        internal int OrderCount => _order.Count;

        internal void Add(in LipSyncResponseOwner owner, int frameCount)
        {
            if (!owner.HasIdentity || frameCount <= 0) return;

            string key = owner.CanonicalKey;
            if (key.Length == 0) return;

            if (!TryFind(owner, out key, out Entry entry))
            {
                while (_entries.Count >= _capacity)
                    RemoveOldest();

                entry = new Entry(owner, _order.AddLast(key));
            }

            entry.FrameCount += frameCount;
            entry.MessageCount++;
            if (owner.Sequence is int sequence)
            {
                entry.SequencedMessageCount++;
                if (!entry.LowestSequence.HasValue || sequence < entry.LowestSequence.Value)
                    entry.LowestSequence = sequence;
                if (!entry.HighestSequence.HasValue || sequence > entry.HighestSequence.Value)
                    entry.HighestSequence = sequence;
            }

            _entries[key] = entry;
        }

        internal bool TryTake(
            in LipSyncResponseOwner owner,
            out int frameCount,
            out int messageCount,
            out int sequencedMessageCount,
            out int? lowestSequence,
            out int? highestSequence)
        {
            frameCount = 0;
            messageCount = 0;
            sequencedMessageCount = 0;
            lowestSequence = null;
            highestSequence = null;
            if (!TryFind(owner, out string key, out Entry entry)) return false;

            frameCount = entry.FrameCount;
            messageCount = entry.MessageCount;
            sequencedMessageCount = entry.SequencedMessageCount;
            lowestSequence = entry.LowestSequence;
            highestSequence = entry.HighestSequence;
            _entries.Remove(key);
            _order.Remove(entry.OrderNode);
            return true;
        }

        internal void Clear()
        {
            _entries.Clear();
            _order.Clear();
        }

        private void RemoveOldest()
        {
            LinkedListNode<string> first = _order.First;
            if (first == null) return;
            _order.RemoveFirst();
            _entries.Remove(first.Value);
        }

        private bool TryFind(in LipSyncResponseOwner owner, out string key, out Entry entry)
        {
            key = owner.CanonicalKey;
            if (key.Length == 0)
            {
                entry = default;
                return false;
            }

            if (_entries.TryGetValue(key, out entry)) return true;

            foreach (KeyValuePair<string, Entry> pair in _entries)
            {
                if (!pair.Value.Owner.Matches(owner)) continue;
                key = pair.Key;
                entry = pair.Value;
                return true;
            }

            entry = default;
            return false;
        }

        private struct Entry
        {
            internal Entry(in LipSyncResponseOwner owner, LinkedListNode<string> orderNode)
            {
                Owner = owner;
                OrderNode = orderNode;
                FrameCount = 0;
                MessageCount = 0;
                SequencedMessageCount = 0;
                LowestSequence = null;
                HighestSequence = null;
            }

            internal readonly LipSyncResponseOwner Owner;
            internal readonly LinkedListNode<string> OrderNode;
            internal int FrameCount;
            internal int MessageCount;
            internal int SequencedMessageCount;
            internal int? LowestSequence;
            internal int? HighestSequence;
        }
    }
}
