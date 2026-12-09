using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Gaze.Components;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using Convai.Tests.Fixtures;
using Convai.Tests.Fixtures.Profiling;
using Convai.Tests.PlayMode.BodyAnimation;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Embodiment
{
    public sealed class EmbodimentProfilingTests
    {
        private static readonly string[] Scopes =
        {
            "Convai.BodyAnimation.Expression.Inputs", "Convai.BodyAnimation.Expression.CoSpeech",
            "Convai.BodyAnimation.Expression.Layers", "Convai.BodyAnimation.Expression.Directors",
            "Convai.BodyLanguage.Tick", "Convai.BodyLanguage.LateUpdate",
            "Convai.Gaze.Tick", "Convai.Gaze.LateUpdate", "Convai.Emotion.Tick"
        };

        [UnityTest]
        [Explicit("Run by hand to capture embodiment CPU and allocation numbers after changing a controller's tick.")]
        public IEnumerator PairedIdleAndSpeakingCapturesContainAllControllerBoundaries()
        {
            // The test rig lacks some bones and blendshapes and its clips are not import-set to loop.
            using var quiet = QuietConsole.HideWarnings();
            var cleanup = new List<Object>();
            try
            {
                var root = new GameObject("ProfileCharacter");
                cleanup.Add(root);
                Avatar avatar = HumanoidRigFixture.BuildAvatar(root);
                cleanup.Add(avatar);
                Assert.That(avatar, Is.Not.Null, "HumanoidRigFixture could not build a Humanoid avatar.");
                root.SetActive(false);
                root.AddComponent<Animator>().avatar = avatar;
                var context = root.AddComponent<EmbodimentContext>();
                var flow = new Flow();
                var speech = new Energy();
                context.Provide<IConversationFlowSource>(flow);
                context.Provide<ISpeechEnergyProvider>(speech);
                var animation = root.AddComponent<ConvaiBodyAnimationController>();
                BodyAnimationRuntimeSmokeTests.AssignSet(
                    animation, BodyAnimationRuntimeSmokeTests.BuildAnimationSet(cleanup), cleanup);
                root.AddComponent<ConvaiBodyLanguageController>();
                root.AddComponent<ConvaiGazeController>();
                root.AddComponent<ConvaiEmotionController>();
                root.SetActive(true);

                foreach (DialogueState state in new[] { DialogueState.Idle, DialogueState.Speaking })
                {
                    flow.State = state;
                    speech.Current = state == DialogueState.Speaking ? .6f : 0f;
                    using var capture = new AllocationByteMeasurement();
                    for (int i = 0; i < 32; i++) yield return null;
                    Assert.That(animation.IsRuntimeBuilt, Is.True);
                    yield return capture.MeasureFrames(32, Scopes);
                    Assert.That(capture.FrameMilliseconds.Sum(), Is.GreaterThan(0));
                    Assert.That(capture.ScopeMilliseconds.Keys, Is.EquivalentTo(Scopes));
                    TestContext.WriteLine($"embodiment-profile state={state} frames=32 cpu-p50-ms={Percentile(capture.FrameMilliseconds, .5):F4} cpu-p95-ms={Percentile(capture.FrameMilliseconds, .95):F4} cpu-max-ms={capture.FrameMilliseconds.Max():F4} gc-total-bytes={capture.Bytes} gc-max-bytes={capture.FrameBytes.Max()}");
                    foreach (string scope in Scopes)
                        TestContext.WriteLine($"embodiment-scope state={state} name={scope} cpu-total-ms={capture.ScopeMilliseconds[scope]:F4}");
                }
            }
            finally
            {
                foreach (Object item in cleanup) if (item != null) Object.DestroyImmediate(item);
            }
        }

        private static double Percentile(IEnumerable<double> values, double fraction)
        {
            double[] sorted = values.OrderBy(x => x).ToArray();
            return sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
        }
        private sealed class Flow : IConversationFlowSource
        {
            internal DialogueState State;
            public DialogueStateReading Current => new(State, State, 0, 0, 1);
            public event Action<DialogueStateReading> Changed { add { } remove { } }
        }
        private sealed class Energy : ISpeechEnergyProvider
        {
            public float Current { get; internal set; }
            public bool IsAvailable => true;
            public void Sample(float deltaTime) { }
        }
    }
}
