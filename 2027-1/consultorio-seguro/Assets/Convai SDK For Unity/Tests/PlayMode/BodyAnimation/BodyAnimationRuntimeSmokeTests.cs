using System.Collections;
using System.Collections.Generic;
using System;
using System.Reflection;
using Convai.Modules.BodyAnimation;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Embodiment;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.BodyAnimation
{
    /// <summary>
    ///     End-to-end PlayMode smoke test for <see cref="ConvaiBodyAnimationController" />:
    ///     build → tick → teardown → rebuild on a real, code-built Humanoid rig (no imported
    ///     avatar asset). Also covers the "no Humanoid avatar" inert path, which must degrade
    ///     gracefully without throwing.
    /// </summary>
    /// <remarks>
    ///     <see cref="ConvaiBodyAnimationController.BuildRuntime" /> hard-requires
    ///     <c>_animator.avatar.isValid &amp;&amp; _animator.avatar.isHuman</c>. This suite builds
    ///     its rig with <see cref="HumanoidRigFixture" /> so the real controller can be exercised
    ///     without an imported avatar asset. If the current Unity version refuses that avatar, the
    ///     avatar-dependent tests report it via <see cref="Assert.Ignore(string)" /> rather than
    ///     failing.
    /// </remarks>
    public sealed class BodyAnimationRuntimeSmokeTests
    {
        private readonly List<Object> _cleanup = new();
        private QuietConsole _quiet;

        // The rig warns by design: code-built clips are not import-set to loop, and some inputs are deliberately bad.
        [SetUp]
        public void SetUp() => _quiet = QuietConsole.HideWarnings();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _cleanup.Count; i++)
            {
                if (_cleanup[i] != null)
                    Object.DestroyImmediate(_cleanup[i]);
            }
            _cleanup.Clear();
            _quiet?.Dispose();
        }

        [UnityTest]
        public IEnumerator Controller_BuildsTicksAndTearsDown()
        {
            var root = new GameObject("SmokeCharacter");
            Avatar avatar = HumanoidRigFixture.BuildAvatar(root);
            if (avatar == null)
            {
                Object.DestroyImmediate(root);
                Assert.Ignore(
                    "Procedural Humanoid avatar could not be validated on this Unity version. " +
                    "Skipping the real-rig build/tick/teardown smoke test.");
                yield break;
            }

            _cleanup.Add(avatar);
            _cleanup.Add(root);

            // Build the whole rig while inactive so no component's OnEnable fires until every
            // dependency (animator avatar, animation set) is wired up.
            root.SetActive(false);

            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = true;

            var context = root.AddComponent<EmbodimentContext>();
            var controller = root.AddComponent<ConvaiBodyAnimationController>();

            ConvaiBodyAnimationSet set = BuildAnimationSet(_cleanup);
            AssignSet(controller, set, _cleanup);

            int readyCount = 0;
            bool builtWhenReady = false;
            BodyAnimationActionHandle actionFromReady = null;
            controller.RuntimeReady += () =>
            {
                readyCount++;
                builtWhenReady = controller.IsRuntimeBuilt;
                actionFromReady = controller.PlayAction("missing-smoke-action");
            };

            root.SetActive(true);

            for (int i = 0; i < 5; i++) yield return null;

            Assert.That(readyCount, Is.EqualTo(1), "The actual build must announce readiness once.");
            Assert.That(builtWhenReady, Is.True, "RuntimeReady must follow runtime initialization.");
            Assert.That(actionFromReady, Is.Not.Null);
            Assert.That(actionFromReady.FailureReason, Is.EqualTo("unknown action"),
                "PlayAction from RuntimeReady must reach action lookup, not the deferred/not-built path.");

            Assert.IsTrue(controller.IsRuntimeBuilt,
                "A Humanoid Animator + valid animation set must build the runtime.");
            Assert.NotNull(context.CoSpeechPerformanceSource,
                "A built Body Animation runtime must publish its optional co-speech source.");
            Assert.That(animator.applyRootMotion, Is.False,
                "Body Animation owns root motion while its graph is active.");

            BodyAnimationSnapshot snapshot = controller.CaptureSnapshot();
            Assert.AreEqual(6, snapshot.Layers.Count,
                "Expected all mixer ports: Locomotion, Talk, Action, Pointing, Moving Talk and Talk Beat.");
            Assert.AreEqual("Idle", snapshot.Layers[0].State,
                "The Locomotion layer must settle on the Idle state once built.");

            // Disable → runtime tears down.
            controller.enabled = false;
            yield return null;
            Assert.IsFalse(controller.IsRuntimeBuilt,
                "Disabling the controller must tear down the runtime.");
            Assert.IsNull(context.CoSpeechPerformanceSource,
                "Disabling must unregister the co-speech source without leaving a stale owner.");
            Assert.That(animator.applyRootMotion, Is.True,
                "Disabling must restore the Animator's original Apply Root Motion value.");

            // Re-enable → runtime rebuilds cleanly (also folds in the teardown-then-rebuild
            // no-throw coverage that a dedicated PlayableGraph leak test would otherwise need).
            Assert.DoesNotThrow(() => controller.enabled = true);
            for (int i = 0; i < 5; i++) yield return null;

            Assert.IsTrue(controller.IsRuntimeBuilt, "Re-enabling must rebuild the runtime.");
            Assert.That(readyCount, Is.EqualTo(2), "A rebuild must announce readiness once again.");
            Assert.That(builtWhenReady, Is.True);
            Assert.That(actionFromReady.FailureReason, Is.EqualTo("unknown action"));
            Assert.NotNull(context.CoSpeechPerformanceSource);
            snapshot = controller.CaptureSnapshot();
            Assert.AreEqual(6, snapshot.Layers.Count);
            Assert.AreEqual("Idle", snapshot.Layers[0].State);
            int baselinePlayableCount = snapshot.GraphPlayableCount;

            ConvaiBodyAnimationSet replacement = BuildAnimationSet(_cleanup);
            SetPrivateField(replacement, "_displayName", "Smoke Replacement");
            controller.SetAnimationSet(replacement);
            float handoffDeadline = Time.realtimeSinceStartup + 2f;
            do
            {
                yield return null;
                snapshot = controller.CaptureSnapshot();
            } while (snapshot.GraphPlayableCount != baselinePlayableCount &&
                     Time.realtimeSinceStartup < handoffDeadline);
            Assert.AreEqual("Smoke Replacement", snapshot.SetName,
                "A safe Set swap must complete through the in-graph root handoff.");
            Assert.AreEqual(6, snapshot.Layers.Count);
            Assert.AreEqual(baselinePlayableCount, snapshot.GraphPlayableCount,
                "A completed Set handoff must retire the old subgraph without playable growth.");

            controller.enabled = false;
            yield return null;

            // Destroying the whole rig (and therefore the controller) must not throw during
            // OnDestroy teardown.
            Assert.DoesNotThrow(() => Object.DestroyImmediate(root));
            _cleanup.Remove(root);
        }

        [UnityTest]
        public IEnumerator TwentyFiveCharacter_SteadyStateManualTick_AllocatesZeroBytes()
        {
            var template = new GameObject("BodyAnimationSoakTemplate");
            Avatar avatar = HumanoidRigFixture.BuildAvatar(template);
            if (avatar == null)
            {
                Object.DestroyImmediate(template);
                Assert.Ignore("Procedural Humanoid avatar unavailable on this Unity version.");
                yield break;
            }

            _cleanup.Add(avatar);
            template.SetActive(false);
            var roots = new GameObject[25];
            var controllers = new ConvaiBodyAnimationController[25];
            ConvaiBodyAnimationSet set = BuildAnimationSet(_cleanup);
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject root = i == 0 ? template : Object.Instantiate(template);
                root.name = $"BodyAnimationSoak_{i:00}";
                _cleanup.Add(root);
                roots[i] = root;
            }

            for (int i = 0; i < roots.Length; i++)
            {
                GameObject root = roots[i];
                Animator animator = root.AddComponent<Animator>();
                animator.avatar = avatar;
                root.AddComponent<EmbodimentContext>();
                var controller = root.AddComponent<ConvaiBodyAnimationController>();
                AssignSet(controller, set, _cleanup);
                controllers[i] = controller;
                root.SetActive(true);
            }

            for (int i = 0; i < 10; i++) yield return null;
            for (int i = 0; i < controllers.Length; i++)
                Assert.That(controllers[i].IsRuntimeBuilt, Is.True, $"Controller {i} did not build.");

            for (int frame = 0; frame < 30; frame++)
                for (int i = 0; i < controllers.Length; i++)
                    ((IEmbodimentTickable)controllers[i]).EmbodimentTick(1f / 60f);

            GC.Collect();
            long allocated = AllocationCounter.Measure(() =>
            {
                for (int frame = 0; frame < 300; frame++)
                    for (int i = 0; i < controllers.Length; i++)
                        ((IEmbodimentTickable)controllers[i]).EmbodimentTick(1f / 60f);
            });

            Assert.That(allocated, Is.Zero,
                "The complete 25-character Body Animation steady-state tick must produce zero managed allocation events.");
        }

        [UnityTest]
        public IEnumerator Controller_NoAvatar_StaysInertWithoutThrowing()
        {
            var root = new GameObject("NoAvatarCharacter");
            _cleanup.Add(root);

            root.SetActive(false);

            root.AddComponent<Animator>(); // no avatar assigned
            root.AddComponent<EmbodimentContext>();
            var controller = root.AddComponent<ConvaiBodyAnimationController>();

            ConvaiBodyAnimationSet set = BuildAnimationSet(_cleanup);
            AssignSet(controller, set, _cleanup);

            Assert.DoesNotThrow(() => root.SetActive(true));

            for (int i = 0; i < 3; i++) yield return null;

            Assert.That(_quiet.Contains(LogType.Warning, "needs a valid Humanoid avatar"), Is.True,
                "The inert path must still tell the user why body animation stays off.");

            Assert.IsFalse(controller.IsRuntimeBuilt,
                "Without a valid Humanoid avatar the controller must stay inert, never throw.");

            Assert.DoesNotThrow(() => controller.enabled = false);
            yield return null;

            Assert.DoesNotThrow(() => Object.DestroyImmediate(root));
            _cleanup.Remove(root);
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Assigns <paramref name="set" /> through a profile, the controller's content store.</summary>
        internal static void AssignSet(
            ConvaiBodyAnimationController controller, ConvaiBodyAnimationSet set, List<Object> cleanup)
        {
            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            cleanup.Add(profile);
            profile.Initialize(set, null);
            SetPrivateField(controller, "profile", profile);
        }

        internal static ConvaiBodyAnimationSet BuildAnimationSet(List<Object> cleanup)
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            set.name = "SmokeAnimationSet";
            cleanup.Add(set);

            var idleClip = new AnimationClip { name = "SmokeIdle", wrapMode = WrapMode.Loop };
            idleClip.SetCurve("", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0f, 0f, 1f, 0f));
            cleanup.Add(idleClip);

            var talkClip = new AnimationClip { name = "SmokeTalk", wrapMode = WrapMode.Loop };
            talkClip.SetCurve("", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0f, 0f, 0.8f, 0f));
            cleanup.Add(talkClip);

            var idleEntry = new IdleEntry();
            idleEntry.Initialize(idleClip);

            var talkEntry = new TalkEntry();
            talkEntry.Initialize(talkClip);

            var upperBodyMask = new AvatarMask();
            upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.Root, false);
            upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftLeg, false);
            upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightLeg, false);
            cleanup.Add(upperBodyMask);

            set.InitializeContent(
                "Smoke Set",
                new List<IdleEntry> { idleEntry },
                new List<TalkEntry> { talkEntry },
                null,
                upperBodyMask);

            return set;
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"Missing field {fieldName} on {target.GetType().Name}.");
            field.SetValue(target, value);
        }
    }
}
