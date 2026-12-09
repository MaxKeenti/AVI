using Convai.Modules.Gaze.Core.Solvers;
using Convai.Runtime.Embodiment.ProceduralPose;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     A rig without authored axes measures gaze in the frame built from its root's +Z/+Y.
    ///     These pin that frame to the root Transform's own direction math, so default rigs aim
    ///     exactly as they did when the solver measured against the Transform directly.
    /// </summary>
    public sealed class GazeReferenceFrameParityTests
    {
        private const float AngleTolerance = 1e-3f;

        private static readonly Vector3[] RootEulers =
        {
            Vector3.zero,
            new(0f, 90f, 0f),
            new(0f, -137f, 0f),
            new(12f, 33f, -8f),
            new(-70f, 210f, 45f)
        };

        private static readonly Vector3[] RootScales =
        {
            Vector3.one,
            new(2f, 0.5f, 3f),
            new(-1f, 1f, 1f)
        };

        private static readonly float[] Yaws = { -80f, -35f, 0f, 20f, 75f };
        private static readonly float[] Pitches = { -60f, -15f, 0f, 25f, 55f };

        [Test]
        public void DefaultFrame_MatchesRootTransformMath_OnRotatedAndScaledRoots()
        {
            var host = new GameObject("ParityRoot");
            var chain = new GazeChainCalibration();
            try
            {
                Transform root = host.transform;
                chain.BindManual(root, null, null, null, null, null, null);
                Assert.IsFalse(chain.HasAuthoredAxes);

                foreach (Vector3 euler in RootEulers)
                foreach (Vector3 scale in RootScales)
                {
                    root.SetPositionAndRotation(new Vector3(1f, 2f, -3f), Quaternion.Euler(euler));
                    root.localScale = scale;
                    GazeReferenceFrame frame = chain.GetGazeReferenceFrame();
                    Assert.IsTrue(frame.IsValid);
                    Assert.That(AngleBetween(frame.Right, root.right), Is.LessThan(AngleTolerance));
                    Assert.That(AngleBetween(frame.Up, root.up), Is.LessThan(AngleTolerance));
                    Assert.That(AngleBetween(frame.Forward, root.forward), Is.LessThan(AngleTolerance));

                    foreach (float yaw in Yaws)
                    foreach (float pitch in Pitches)
                        AssertParity(root, frame, yaw, pitch);
                }
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        private static void AssertParity(Transform root, in GazeReferenceFrame frame, float yaw, float pitch)
        {
            string at = $"yaw {yaw}, pitch {pitch}, root {root.eulerAngles}, scale {root.localScale}";

            Vector3 expectedDirection = root.TransformDirection(LocalDirection(yaw, pitch));
            Vector3 direction = GazeSolverMath.DirectionFromYawPitch(frame, yaw, pitch);
            Assert.That(AngleBetween(direction, expectedDirection), Is.LessThan(AngleTolerance), at);

            Quaternion expectedSwing = ProceduralPoseMath.AimSwing(root.right, root.up, yaw, pitch);
            Quaternion swing = GazeSolverMath.AimSwing(frame, yaw, pitch);
            Assert.That(AngleBetween(swing, expectedSwing), Is.LessThan(AngleTolerance), at);

            DecomposeInRoot(root, expectedDirection, out float expectedYaw, out float expectedPitch);
            Assert.IsTrue(GazeSolverMath.TryGetDirectionYawPitch(frame, expectedDirection, out float dirYaw, out float dirPitch), at);
            Assert.That(Mathf.DeltaAngle(dirYaw, expectedYaw), Is.EqualTo(0f).Within(AngleTolerance), at);
            Assert.That(dirPitch, Is.EqualTo(expectedPitch).Within(AngleTolerance), at);

            Vector3 from = root.position + new Vector3(0.2f, 1.6f, -0.1f);
            Vector3 target = from + expectedDirection * 2.5f;
            Assert.IsTrue(GazeSolverMath.TryGetYawPitch(frame, from, target, out float pointYaw, out float pointPitch), at);
            Assert.That(Mathf.DeltaAngle(pointYaw, expectedYaw), Is.EqualTo(0f).Within(AngleTolerance), at);
            Assert.That(pointPitch, Is.EqualTo(expectedPitch).Within(AngleTolerance), at);
        }

        // Vector3.Angle and Quaternion.Angle use acos, which cannot resolve angles below ~0.03 degrees in float.
        private static float AngleBetween(Vector3 a, Vector3 b) =>
            Mathf.Atan2(Vector3.Cross(a, b).magnitude, Vector3.Dot(a, b)) * Mathf.Rad2Deg;

        private static float AngleBetween(Quaternion a, Quaternion b)
        {
            Quaternion delta = Quaternion.Inverse(a) * b;
            return 2f * Mathf.Atan2(new Vector3(delta.x, delta.y, delta.z).magnitude, Mathf.Abs(delta.w)) * Mathf.Rad2Deg;
        }

        private static Vector3 LocalDirection(float yaw, float pitch)
        {
            float yawRad = yaw * Mathf.Deg2Rad;
            float pitchRad = pitch * Mathf.Deg2Rad;
            float cosPitch = Mathf.Cos(pitchRad);
            return new Vector3(Mathf.Sin(yawRad) * cosPitch, Mathf.Sin(pitchRad), Mathf.Cos(yawRad) * cosPitch);
        }

        private static void DecomposeInRoot(Transform root, Vector3 worldDirection, out float yaw, out float pitch)
        {
            Vector3 local = root.InverseTransformDirection(worldDirection.normalized);
            yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
        }
    }
}
