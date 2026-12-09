using System.Collections;
using Convai.Modules.Gaze.Components;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.PlayMode.Gaze
{
    /// <summary>
    ///     A rig whose head bone's local +Z is not the character's visual forward is a content
    ///     problem, not broken code. The facing check itself is
    ///     <c>GazeSetupService.InspectFacing</c>, covered in EditMode; this pins that the runtime
    ///     solve survives such a rig.
    /// </summary>
    public sealed class GazeForwardAxisTests
    {
        private GazeRigTestHarness _rig;
        private QuietConsole _quiet;

        // The test rig has no blendshapes, so binding warns about them by design.
        [SetUp]
        public void SetUp() => _quiet = QuietConsole.HideWarnings();

        [TearDown]
        public void TearDown()
        {
            _rig?.Dispose();
            _quiet?.Dispose();
        }

        [UnityTest]
        public IEnumerator MisOrientedHead_StillDoesNotThrow()
        {
            _rig = GazeRigTestHarness.Build(headForwardLocalRotation: Quaternion.Euler(0f, 90f, 0f));

            Vector3 target = _rig.Head.position + new Vector3(2f, 0f, 1f);
            _rig.Gaze.GazeAt(target, new GazeOptions { Engagement = 1f, AllowBodyTurn = false });
            yield return GazeRigTestHarness.RunForSimulatedSeconds(2f);

            // The aim will be wrong — that is the content problem. What must not happen is the
            // solver throwing, NaN-ing the pose, or spinning the head without bound.
            Vector2 head = _rig.Gaze.CaptureSnapshot().HeadAngles;
            Assert.IsFalse(float.IsNaN(head.x) || float.IsNaN(head.y),
                "A mis-oriented rig must not produce NaN angles.");
            Assert.That(Mathf.Abs(head.x), Is.LessThanOrEqualTo(_rig.Profile.MaxHeadYawDegrees + 1f),
                "Even with a wrong forward axis the authored yaw limit must hold.");
        }
    }
}
