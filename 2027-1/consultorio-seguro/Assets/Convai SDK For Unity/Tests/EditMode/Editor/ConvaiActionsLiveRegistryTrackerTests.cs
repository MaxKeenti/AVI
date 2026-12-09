using System;
using System.Collections.Generic;
using Convai.Editor.Actions;
using NUnit.Framework;
using Entry = Convai.Editor.Actions.ConvaiActionsLiveRegistryTracker.Entry;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiActionsLiveRegistryTrackerTests
    {
        private ConvaiActionsLiveRegistryTracker _tracker;
        private readonly HashSet<string> _authored = new(StringComparer.OrdinalIgnoreCase);
        [SetUp] public void SetUp() { _tracker = new(); _authored.Clear(); }
        private void Poll(double now, params Entry[] entries) => _tracker.Update(entries, _authored, now);

        [Test]
        public void FirstPoll_ListsEveryEntryWithoutHighlight()
        {
            Poll(0, new Entry("A", false, true), new Entry("B", true, false));
            Assert.That(_tracker.Rows.Count, Is.EqualTo(2));
            Assert.That(_tracker.Rows[0].HighlightUntil, Is.Zero);
            Assert.That(_tracker.Rows[1].HighlightUntil, Is.Zero);
            Assert.That(_tracker.Rows[1].Available, Is.False);
        }

        [Test]
        public void EntryNewSinceLastPoll_IsHighlightedForTwoSeconds()
        {
            Poll(0, new Entry("A", false, true));
            Poll(1, new Entry("A", false, true), new Entry("B", false, true));
            Assert.That(_tracker.Rows[0].HighlightUntil, Is.Zero);
            Assert.That(_tracker.Rows[1].HighlightUntil, Is.EqualTo(3));
        }

        [Test]
        public void Highlight_ExpiresAfterTwoSeconds()
        {
            Poll(0, new Entry("A", false, true));
            Poll(1, new Entry("A", false, true), new Entry("B", false, true));
            Poll(3.5, new Entry("A", false, true), new Entry("B", false, true));
            Assert.That(_tracker.Rows[1].HighlightUntil, Is.Zero);
        }

        [Test]
        public void EntryGoneSinceLastPoll_StaysRemovedForTwoSeconds()
        {
            Poll(0, new Entry("A", true, true)); Poll(1);
            Assert.That(_tracker.Removed.Count, Is.EqualTo(1));
            Assert.That(_tracker.Removed[0].Name, Is.EqualTo("A"));
            Assert.That(_tracker.Removed[0].IsCharacter, Is.True);
            Assert.That(_tracker.Removed[0].Until, Is.EqualTo(3));
            Poll(3.5); Assert.That(_tracker.Removed, Is.Empty);
        }

        [Test]
        public void ObjectAndCharacterWithOneName_AreTwoRows()
        {
            Poll(0, new Entry("A", false, true), new Entry("A", true, true));
            Assert.That(_tracker.Rows.Count, Is.EqualTo(2));
        }

        [Test]
        public void NamesDifferingOnlyInCase_CollapseIntoFirstRow()
        {
            Poll(0, new Entry("A", false, false), new Entry("a", false, true));
            Assert.That(_tracker.Rows.Count, Is.EqualTo(1));
            Assert.That(_tracker.Rows[0].Available, Is.False);
        }

        [Test]
        public void Names_AreTrimmed()
        {
            Poll(0, new Entry(" A ", false, true), new Entry("A", false, true));
            Assert.That(_tracker.Rows.Count, Is.EqualTo(1));
            Assert.That(_tracker.Rows[0].Name, Is.EqualTo("A"));
        }

        [Test]
        public void IsAuthored_ComesFromTheAuthoredNames()
        {
            _authored.Add("a"); Poll(0, new Entry("A", false, true), new Entry("B", false, true));
            Assert.That(_tracker.Rows[0].IsAuthored, Is.True);
            Assert.That(_tracker.Rows[1].IsAuthored, Is.False);
        }

        [Test]
        public void Reset_ForgetsKnownEntries_SoTheNextPollHighlightsNothing()
        {
            Poll(0, new Entry("A", false, true)); Poll(1, new Entry("B", false, true));
            _tracker.Reset();
            Assert.That(_tracker.Rows, Is.Empty); Assert.That(_tracker.Removed, Is.Empty);
            Poll(2, new Entry("C", false, true));
            Assert.That(_tracker.Rows[0].HighlightUntil, Is.Zero);
        }
    }
}
