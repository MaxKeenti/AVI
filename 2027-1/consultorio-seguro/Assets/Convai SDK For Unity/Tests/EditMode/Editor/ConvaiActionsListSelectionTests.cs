using System.Collections.Generic;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiActionsListSelectionTests
    {
        private ConvaiActionDefinition _a, _b, _c, _d;
        private ConvaiActionsListSelection _selection;

        [SetUp]
        public void SetUp()
        {
            _a = new(); _b = new(); _c = new(); _d = new();
            _selection = new();
        }

        [Test]
        public void Select_ClearsManyAndSetsSingle()
        {
            _selection.SelectAll(new[] { _a, _b });
            _selection.Select(_c);
            Assert.That(_selection.Single, Is.SameAs(_c));
            Assert.That(_selection.Many, Is.Empty);
        }

        [Test]
        public void Toggle_FromASingle_GrowsAPairAndMakesTheNewOneSingle()
        {
            _selection.Single = _a; _selection.Toggle(_b);
            CollectionAssert.AreEqual(new[] { _a, _b }, _selection.Many);
            Assert.That(_selection.Single, Is.SameAs(_b));
        }

        [Test]
        public void Toggle_PairDownToOne_CollapsesToSingle()
        {
            _selection.SelectAll(new[] { _a, _b }); _selection.Toggle(_b);
            Assert.That(_selection.Single, Is.SameAs(_a));
            Assert.That(_selection.Many, Is.Empty);
        }

        [Test]
        public void Toggle_RemovingFromThree_MakesTheLastLeftSingle()
        {
            _selection.SelectAll(new[] { _a, _b, _c }); _selection.Toggle(_b);
            CollectionAssert.AreEqual(new[] { _a, _c }, _selection.Many);
            Assert.That(_selection.Single, Is.SameAs(_c));
        }

        [Test]
        public void Toggle_WithNothingSelected_SelectsJustThatOne()
        {
            _selection.Toggle(_a);
            Assert.That(_selection.Single, Is.SameAs(_a));
            Assert.That(_selection.Many, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SelectRange_KeepsDisplayOrderAndAnchor(bool upwards)
        {
            var anchor = upwards ? _d : _b;
            _selection.Single = anchor;
            _selection.SelectRange(upwards ? _b : _d, new[] { _a, _b, _c, _d });
            CollectionAssert.AreEqual(new[] { _b, _c, _d }, _selection.Many);
            Assert.That(_selection.Single, Is.SameAs(anchor));
        }

        [Test]
        public void SelectRange_AnchorNotVisible_SelectsTheTargetAlone()
        {
            _selection.SelectAll(new[] { _a, _b });
            _selection.SelectRange(_c, new[] { _b, _c });
            Assert.That(_selection.Single, Is.SameAs(_c));
            Assert.That(_selection.Many, Is.Empty);
        }

        [Test]
        public void SelectRange_OfOneRow_LeavesNoMany()
        {
            _selection.Single = _a; _selection.SelectRange(_a, new[] { _a, _b });
            Assert.That(_selection.Many, Is.Empty);
            Assert.That(_selection.Single, Is.SameAs(_a));
        }

        [Test]
        public void Contains_ReadsManyWhenSeveralAndSingleOtherwise()
        {
            _selection.SelectAll(new[] { _a, _b }); _selection.Single = _c;
            Assert.That(_selection.Contains(_a), Is.True);
            Assert.That(_selection.Contains(_c), Is.False);
            _selection.ClearMany();
            Assert.That(_selection.Contains(_a), Is.False);
            Assert.That(_selection.Contains(_c), Is.True);
        }

        [Test]
        public void SelectAll_MakesTheFirstSingle()
        {
            _selection.SelectAll(new[] { _b, _a });
            Assert.That(_selection.Single, Is.SameAs(_b));
            CollectionAssert.AreEqual(new[] { _b, _a }, _selection.Many);
        }

        [Test]
        public void Prune_DropsActionsNoLongerAuthored()
        {
            _selection.SelectAll(new[] { _a, _b, _c });
            _selection.Prune(new[] { _c, _a });
            CollectionAssert.AreEqual(new[] { _a, _c }, _selection.Many);
        }

        [Test]
        public void Stored_RoundTripsThroughContextKeys()
        {
            var keys = new Dictionary<string, ConvaiActionDefinition> { ["k1"] = _a, ["k2"] = _b, ["k3"] = _c };
            _selection.SelectAll(new[] { _c, _a });
            string stored = _selection.ToStored(keys);
            Assert.That(stored, Is.EqualTo("k1\nk3"));
            _selection.Restore(stored, keys);
            CollectionAssert.AreEqual(new[] { _a, _c }, _selection.Many);
        }

        [Test]
        public void Restore_SkipsUnknownKeysAndDuplicates()
        {
            _selection.Restore("missing\nb\nb\na", new Dictionary<string, ConvaiActionDefinition> { ["a"] = _a, ["b"] = _b });
            CollectionAssert.AreEqual(new[] { _b, _a }, _selection.Many);
        }

        [Test]
        public void SettingSingle_LeavesManyAlone()
        {
            _selection.SelectAll(new[] { _a, _b }); _selection.Single = _c;
            CollectionAssert.AreEqual(new[] { _a, _b }, _selection.Many);
        }
    }
}
