using Convai.Modules.Gaze.Providers;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     Player anchor labels. The camera ladder behind the anchor is covered by
    ///     <c>ConvaiPlayerViewTests</c>.
    /// </summary>
    public sealed class PlayerAnchorCameraResolveTests
    {
        private GameObject _cameraGo;

        [TearDown]
        public void TearDown()
        {
            if (_cameraGo != null)
                Object.DestroyImmediate(_cameraGo);
            _cameraGo = null;
        }

        [Test]
        public void ExplicitAnchorNames_RefreshForPublicReadsAndReplacement()
        {
            _cameraGo = new GameObject("AnchorNames");
            var provider = _cameraGo.AddComponent<PlayerAnchorTargetProvider>();
            var first = new GameObject("FirstAnchor");
            first.transform.SetParent(_cameraGo.transform);
            var second = new GameObject("SecondAnchor");
            second.transform.SetParent(_cameraGo.transform);
            provider.ExplicitAnchor = first.transform;
            Assert.That(provider.TryGetCandidate(null, out var original, true), Is.True);
            first.name = "RenamedAnchor";
            Assert.That(provider.TryGetCandidate(null, out var renamed, true), Is.True);
            Assert.That(renamed.DebugName, Is.EqualTo("RenamedAnchor"));
            Assert.That(original.DebugName, Is.EqualTo("FirstAnchor"), "Previously returned candidates keep their labels.");

            provider.ExplicitAnchor = second.transform;
            Assert.That(provider.TryGetCandidate(null, out var replacement, false), Is.True);
            Assert.That(replacement.DebugName, Is.EqualTo("SecondAnchor"));
            Object.DestroyImmediate(second);
            Assert.That(provider.GetDebugName(false), Is.EqualTo("Player"));
        }
    }
}
