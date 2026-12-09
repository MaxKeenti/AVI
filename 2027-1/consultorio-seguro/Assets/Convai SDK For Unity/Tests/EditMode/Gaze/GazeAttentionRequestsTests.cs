using Convai.Modules.Gaze.Components;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    [TestFixture]
    public sealed class GazeAttentionRequestsTests
    {
        private GameObject _root;

        [SetUp]
        public void SetUp() => _root = new GameObject("GazeAttentionRequestsTestCharacter");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        [Test]
        public void RequestSustainedGaze_WorldPosition_ReturnsTrue()
        {
            _root.AddComponent<ConvaiCharacter>();
            _root.AddComponent<ConvaiGazeController>();
            var adapter = _root.AddComponent<GazeAttentionRequests>();

            bool accepted = ((Convai.Domain.Embodiment.Interfaces.IGazeCommandHandler)adapter)
                .RequestSustainedGaze(new Vector3(1f, 0f, 2f), 1f, priority: 5);

            Assert.IsTrue(accepted);
        }
    }
}
