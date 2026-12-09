using System.Collections.Generic;
using Convai.Modules.BodyLanguage.Core.Pose;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     Coverage for <see cref="HandMicroSolver" />: unbound safety, bound-rig
    ///     write bounds, determinism, the static-rig no-compounding guard contract, and the
    ///     zero-alloc steady-state gate. Bound-rig cases build a <see cref="HumanoidRigFixture" />
    ///     avatar with eight finger proximal phalanges; if this Unity version refuses it, those
    ///     cases report it via <see cref="Assert.Ignore(string)" /> rather than failing.
    /// </summary>
    public sealed class HandMicroSolverTests
    {
        private readonly List<Object> _cleanup = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _cleanup.Count; i++)
                if (_cleanup[i] != null)
                    Object.DestroyImmediate(_cleanup[i]);
            _cleanup.Clear();
        }

        [Test]
        public void Unbound_TickDoesNotThrow_AndWritesNothing()
        {
            var solver = new HandMicroSolver();

            Assert.DoesNotThrow(() => solver.Tick(1.23f, 1f, 1f / 60f));
            Assert.IsFalse(solver.IsBound);
        }

        [Test]
        public void Bind_NullAnimator_Unbinds()
        {
            var solver = new HandMicroSolver();
            solver.Bind(null);

            Assert.IsFalse(solver.IsBound);
            Assert.IsFalse(solver.HasFingers);
            Assert.DoesNotThrow(() => solver.Tick(0f, 1f, 1f / 60f));
        }

        [Test]
        public void Reset_UnbindsAndRestoresGuard_WithoutThrowing()
        {
            var solver = new HandMicroSolver();
            solver.Bind(null);
            Assert.DoesNotThrow(() => solver.Reset());
            Assert.IsFalse(solver.IsBound);
        }

        [Test]
        public void BoundRig_WeightZero_BonesUntouchedAfterTick()
        {
            if (!TryBuildHumanoidRigWithHands(out Animator animator, out Transform leftHand, out Transform rightHand))
            {
                Assert.Ignore("Could not build a test Humanoid+hands avatar on this editor.");
                return;
            }

            Quaternion leftBefore = leftHand.localRotation;
            Quaternion rightBefore = rightHand.localRotation;

            var solver = new HandMicroSolver();
            solver.Bind(animator);
            Assert.IsTrue(solver.IsBound, "Both wrists must resolve on the built rig.");

            solver.Tick(10f, 0f, 1f / 60f);

            Assert.AreEqual(leftBefore, leftHand.localRotation);
            Assert.AreEqual(rightBefore, rightHand.localRotation);
        }

        [Test]
        public void BoundRig_FullWeight_WritesBoundedByMaxDegrees()
        {
            if (!TryBuildHumanoidRigWithHands(out Animator animator, out Transform leftHand, out Transform rightHand))
            {
                Assert.Ignore("Could not build a test Humanoid+hands avatar on this editor.");
                return;
            }

            var solver = new HandMicroSolver { MaxFingerCurlDegrees = 2.5f, MaxWristMicroDegrees = 2f };
            solver.Bind(animator);
            Assert.IsTrue(solver.IsBound);

            Quaternion leftBefore = leftHand.localRotation;
            Quaternion rightBefore = rightHand.localRotation;

            for (float t = 0f; t < 5f; t += 1f / 60f)
                solver.Tick(t, 1f, 1f / 60f);

            // Bound check: the wrist swing this recipe can ever produce is |sin+0.5*sin|*0.667 <=
            // 1.5*0.667 ~= 1.0 of the max, plus float slack — assert well within a generous cap.
            float leftAngle = Quaternion.Angle(leftBefore, leftHand.localRotation);
            float rightAngle = Quaternion.Angle(rightBefore, rightHand.localRotation);
            Assert.That(leftAngle, Is.LessThanOrEqualTo(solver.MaxWristMicroDegrees + 0.1f));
            Assert.That(rightAngle, Is.LessThanOrEqualTo(solver.MaxWristMicroDegrees + 0.1f));
        }

        [Test]
        public void BoundRig_Determinism_SameRigIdentityRebound_ProducesIdenticalRotationSequence()
        {
            // A fresh two-separate-GameObjects comparison would be confounded by
            // Transform.GetSiblingIndex() differing between two independently-created scene
            // roots (CreateSeed walks the parent chain including sibling index) — that is a
            // property of the test harness, not the solver. Instead, rebind the SAME rig
            // identity (same Animator/Transform chain -> same seed by construction) and replay
            // an identical time sequence from the same restored base pose (Bind's own guard
            // restore returns the bone to its pre-write rotation first).
            if (!TryBuildHumanoidRigWithHands(out Animator animator, out Transform leftHand, out _))
            {
                Assert.Ignore("Could not build a test Humanoid+hands avatar on this editor.");
                return;
            }

            var solver = new HandMicroSolver();
            solver.Bind(animator);

            var trajectoryA = new List<Quaternion>();
            for (float t = 0f; t < 1f; t += 1f / 60f)
            {
                solver.Tick(t, 1f, 1f / 60f);
                trajectoryA.Add(leftHand.localRotation);
            }

            solver.Reset();
            solver.Bind(animator);

            var trajectoryB = new List<Quaternion>();
            for (float t = 0f; t < 1f; t += 1f / 60f)
            {
                solver.Tick(t, 1f, 1f / 60f);
                trajectoryB.Add(leftHand.localRotation);
            }

            Assert.That(trajectoryB.Count, Is.EqualTo(trajectoryA.Count));
            for (int i = 0; i < trajectoryA.Count; i++)
                Assert.AreEqual(trajectoryA[i], trajectoryB[i],
                    $"Rotation at step {i} must match — the same rig identity must reseed to the same phases.");
        }

        [Test]
        public void BoundRig_StaticRig_TwoTicksWithoutExternalRepose_DoNotCompound()
        {
            if (!TryBuildHumanoidRigWithHands(out Animator animator, out Transform leftHand, out Transform rightHand))
            {
                Assert.Ignore("Could not build a test Humanoid+hands avatar on this editor.");
                return;
            }

            var solver = new HandMicroSolver();
            solver.Bind(animator);

            solver.Tick(1f, 1f, 1f / 60f);
            Quaternion leftAfterFirst = leftHand.localRotation;
            Quaternion rightAfterFirst = rightHand.localRotation;

            // Same time argument (a static-clock re-tick, mirroring a repeated frame with no
            // animator repose) — the guard must unwind to the same pre-write pose before
            // reapplying the identical delta, never integrating on top of the previous write.
            solver.Tick(1f, 1f, 1f / 60f);

            Assert.AreEqual(leftAfterFirst, leftHand.localRotation);
            Assert.AreEqual(rightAfterFirst, rightHand.localRotation);
        }

        [Test]
        public void BoundRig_ZeroAlloc_InSteadyState()
        {
            if (!TryBuildHumanoidRigWithHands(out Animator animator, out _, out _))
            {
                Assert.Ignore("Could not build a test Humanoid+hands avatar on this editor.");
                return;
            }

            var solver = new HandMicroSolver();
            solver.Bind(animator);

            const int warmup = 500;
            const int measured = 500;
            float t = 0f;
            for (int i = 0; i < warmup; i++)
            {
                solver.Tick(t, 1f, 1f / 60f);
                t += 1f / 60f;
            }

            long allocationCount = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < measured; i++)
                {
                    solver.Tick(t, 1f, 1f / 60f);
                    t += 1f / 60f;
                }
            });

            Assert.That(allocationCount, Is.EqualTo(0L),
                $"HandMicroSolver.Tick must produce zero managed allocation events in steady state; measured {allocationCount} allocation events.");
        }

        private bool TryBuildHumanoidRigWithHands(out Animator animator, out Transform leftHand, out Transform rightHand)
        {
            var root = new GameObject("HandMicroSolverTestRig");
            _cleanup.Add(root);
            Avatar avatar = HumanoidRigFixture.BuildAvatar(root, withFingers: true);

            animator = null;
            leftHand = null;
            rightHand = null;
            if (avatar == null) return false;
            _cleanup.Add(avatar);

            animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            return true;
        }
    }
}
