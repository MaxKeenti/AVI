using Convai.Editor.AI;
using Convai.Editor.Inspectors;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Embodiment
{
    internal sealed class EmbodimentPlacementTests
    {
        private GameObject _root;
        private Transform _child;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Placement Test");
            _child = new GameObject("Child").transform;
            _child.SetParent(_root.transform, false);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        [TestCase(typeof(EmbodimentContext), true)]
        [TestCase(typeof(ConvaiCharacter), true)]
        [TestCase(null, false)]
        public void CanResolve_AcceptsAContextOrACharacterAbove(System.Type parentType, bool expected)
        {
            if (parentType != null) _root.AddComponent(parentType);
            var original = _root.GetComponent<EmbodimentContext>();
            Assert.That(EmbodimentContext.CanResolve(_child), Is.EqualTo(expected));
            Assert.That(_root.GetComponent<EmbodimentContext>(), Is.EqualTo(original));
        }

        [TestCase(typeof(EmbodimentContext))]
        [TestCase(typeof(ConvaiCharacter))]
        [TestCase((System.Type)null)]
        public void CanResolve_AgreesWithTryResolve(System.Type parentType)
        {
            if (parentType != null) _root.AddComponent(parentType);
            bool expected = EmbodimentContext.CanResolve(_child);
            Assert.That(EmbodimentContext.TryResolve(_child, out _), Is.EqualTo(expected));
        }

        [Test]
        public void ScopeFinding_IsAFixableBlocker()
        {
            var row = ConvaiCharacterScopeNotice.Finding(_child, "x", "Gaze");
            Assert.That(row.Severity, Is.EqualTo(ConvaiModuleFindingSeverity.Error));
            Assert.That(row.Title, Is.EqualTo("Convai Character"));
            Assert.That(row.FixLabel, Is.EqualTo("Add Convai Character"));
            Assert.That(row.IsFixable, Is.True);
            Assert.That(row.CanLocate, Is.True);
        }
    }
}
