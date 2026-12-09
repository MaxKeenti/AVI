using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyLanguage.Core;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Core.Policy;
using UnityEditor;
using Convai.Modules.BodyLanguage.Core.Behaviors;
using Convai.Modules.BodyLanguage.Core.Diagnostics;
using Convai.Modules.BodyLanguage.Core.Pose;
using Convai.Modules.BodyLanguage.Data;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyLanguage
{
    public sealed class BodyLanguageFramePipelineTests
    {
        private const float Dt = 1f / 60f;
        private ConvaiBodyLanguageProfile _profile;

        private sealed class Sources : IBodyLanguageFrameSources, ISpeechPulseSource, IConversationalMotionBudget
        {
            public DialogueState Dialogue = DialogueState.Idle;
            public List<string> Observations;
            public Action OnConfigure;
            public Action OnState;
            public EmotionStateFrame EmotionFrame = EmotionStateFrame.Neutral;
            public Action OnReport;
            public GestureSuppression Suppression;
            public float Occupancy;
            public IConversationalMotionBudget Budget;
            public DialogueState State { get { Observations?.Add("state"); OnState?.Invoke(); return Dialogue; } }
            public EmotionStateFrame Emotion { get { Observations?.Add("emotion"); return EmotionFrame; } }
            public IExertionSource Exertion { get { Observations?.Add("exertion"); return null; } }
            public IConversationalMotionBudget MotionBudget { get { Observations?.Add("budget"); return Budget ?? this; } }
            public IGazeSource Gaze { get { Observations?.Add("gaze"); return null; } }
            public ICoSpeechPerformanceSource CoSpeech { get { Observations?.Add("co-speech"); return null; } }
            public SpeechPulse Pulse { get; set; }
            public int PulseFrame => Time.frameCount;
            public bool IsActive => true;
            public void Configure(SpeechPulseAnalyzerConfig config) { Observations?.Add("configure"); OnConfigure?.Invoke(); }
            public float UpperBodyOccupancy01 => Occupancy;
            public GestureSuppression HardSuppression => Suppression;
            public void ReportConversationalIntensity(float intensity) { Observations?.Add("report"); OnReport?.Invoke(); }
        }

        [SetUp]
        public void SetUp() => _profile = ConvaiBodyLanguageProfile.CreateDefault();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_profile);

        private static BodyLanguageFramePipeline Pipeline()
        {
            var pipeline = new BodyLanguageFramePipeline(new ProceduralArmGestureSolver());
            var seeds = new BodyLanguageSeeds
            {
                Breath = 12345, Gesticulation = 1111, Fidget = 4242,
                Listening = 24242, Stance = 575757, Sway = 919191, MacroCycle = 31337
            };
            pipeline.Initialize(in seeds, null);
            return pipeline;
        }

        private BodyLanguagePose Step(BodyLanguageFramePipeline pipeline, Sources sources, float time = 0f, ConvaiBodyLanguageProfile profile = null)
        {
            var frame = new BodyLanguageCognitionFrame
            {
                Profile = profile ?? _profile, DeltaTime = Dt, Time = time,
                Sources = sources, SpeechPulse = sources,
                SpeechEnergy = new FakeSpeechEnergyProvider { Current = 0.5f }
            };
            pipeline.BeginCognition(in frame);
            pipeline.CompleteCognition(in frame);
            var poseFrame = new BodyLanguagePoseFrame
            {
                Profile = profile ?? _profile, DeltaTime = Dt, CameraLodScale = 1f,
                AnimatedTorsoLocalRotation = Quaternion.identity, HasAnimatedPoseSample = true,
                HasHeadChain = true
            };
            BodyLanguagePose pose = pipeline.Solve(in poseFrame);
            pipeline.CompletePose(GestureSuppression.None, Dt);
            return pose;
        }

        private BodyLanguageSnapshot Snapshot(BodyLanguageFramePipeline pipeline)
        {
            var snapshot = new BodyLanguageSnapshot();
            pipeline.CaptureSnapshot(snapshot, _profile);
            return snapshot;
        }


        [Test]
        public void FirstSpeechProvisionRunsAfterPostureAndBeforeBreathing()
        {
            var root = new GameObject("SpeechProvisionOrder");
            try
            {
                var context = root.AddComponent<EmbodimentContext>();
                var observations = new List<string>();
                var sources = new Sources { Observations = observations };
                Sources created = null;
                var frame = new BodyLanguageCognitionFrame
                {
                    Profile = _profile, DeltaTime = Dt, Sources = sources
                };
                Assert.That(context.SpeechPulseSource, Is.Null);
                ConvaiBodyLanguageController.TickCognition(Pipeline(), frame, context, owner =>
                {
                    observations.Add("ensure");
                    created = new Sources { Observations = observations };
                    owner.Provide<ISpeechEnergyProvider>(new FakeSpeechEnergyProvider { Current = 0.5f });
                    owner.Provide<ISpeechPulseSource>(created);
                });
                Assert.That(context.SpeechPulseSource, Is.SameAs(created));
                Assert.That(observations, Is.EqualTo(new[]
                {
                    "state", "emotion", "ensure", "configure", "exertion", "budget", "report", "gaze", "co-speech"
                }));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void BreathAndFidgetUsePreviousMacroEnergyWhileSwayUsesFreshEnergyAndArousal()
        {
            BodyLanguageFramePipeline pipeline = Pipeline();
            var sources = new Sources();
            var breathing = new BreathingDirector();
            var fidget = new FidgetDirector();
            fidget.Seed(4242);
            var emotion = new EmotionBodyModulator();
            float previousEnergy = 0f;
            bool sawFidget = false;
            for (int i = 0; i < 2400; i++)
            {
                if (i == 300) sources.EmotionFrame = EmotionFrames.Scored(("anger", 0.8f));
                BodyLanguagePose pose = Step(pipeline, sources, i * Dt);
                BodyLanguageSnapshot snapshot = Snapshot(pipeline);
                EmotionStateFrame currentEmotion = sources.EmotionFrame;
                emotion.Tick(_profile, in currentEmotion);
                BodyLanguageStatePolicy policy = snapshot.ActivePolicy;
                breathing.Tick(in policy, emotion, _profile.PostureTargetSlewSeconds, Dt,
                    0.5f, false, 1f + 0.12f * previousEnergy, 1f, 1f);
                fidget.Tick(DialogueState.Idle, policy.FidgetsEnabled, policy.FidgetRate,
                    GestureSuppression.None, snapshot.ListeningStillnessFactor, Dt,
                    _profile.FidgetGapSeconds * (1f - 0.15f * previousEnergy) * (1.15f - 0.3f * emotion.Arousal01),
                    _profile.FidgetEaseSeconds, _profile.FidgetHoldSeconds);
                Assert.That(snapshot.BreathDepth, Is.EqualTo(breathing.Depth), $"Breath frame {i}");
                Assert.That(snapshot.FidgetWeightShift, Is.EqualTo(fidget.WeightShiftValue), $"Fidget frame {i}");
                Assert.That(snapshot.ArousalLevel, Is.EqualTo(emotion.Arousal01), $"Arousal frame {i}");
                float amplitude = _profile.MaxSwayDegrees * (1f + 0.15f * snapshot.MacroCycleEnergy) *
                    (0.85f + 0.3f * emotion.Arousal01);
                float sway = snapshot.SwaySagittal * amplitude * snapshot.MasterWeight;
                Assert.That(pose.Spine.x, Is.EqualTo(snapshot.BreathAppliedSagittalDegrees + sway), $"Sway frame {i}");
                sawFidget |= fidget.WeightShiftValue != 0f;
                previousEnergy = snapshot.MacroCycleEnergy;
            }
            Assert.That(previousEnergy, Is.Not.Zero);
            Assert.That(sawFidget, Is.True, "The schedule must actually leave its gap.");
        }

        [Test]
        public void NewExpressivenessIsResolvedBeforeStateObservationAndAffectsThisPose()
        {
            BodyLanguageFramePipeline changed = Pipeline(), control = Pipeline();
            var sources = new Sources();
            Step(changed, sources); Step(control, sources);
            changed.Expressiveness = 1f;
            sources.OnState = () => Assert.That(Snapshot(changed).AmplitudeGain,
                Is.EqualTo(ExpressivenessCurves.AmplitudeGain(1f)));
            BodyLanguagePose actual = Step(changed, sources, Dt);
            sources.OnState = null;
            BodyLanguagePose natural = Step(control, sources, Dt);
            Assert.That(actual.MaxFingerCurlDegrees, Is.GreaterThan(natural.MaxFingerCurlDegrees));
            Assert.That(actual.Spine.x, Is.Not.EqualTo(natural.Spine.x));
        }

        [Test]
        public void SolveUsesTheStateJustCommittedByCognition()
        {
            BodyLanguageFramePipeline speaking = Pipeline(), idle = Pipeline();
            var sources = new Sources();
            for (int i = 0; i < 180; i++) { Step(speaking, sources); Step(idle, sources); }
            sources.Dialogue = DialogueState.Speaking;
            BodyLanguagePose changed = Step(speaking, sources);
            sources.Dialogue = DialogueState.Idle;
            BodyLanguagePose held = Step(idle, sources);
            Assert.That(changed.HandMicroWeight, Is.LessThan(held.HandMicroWeight));
            Assert.That(speaking.Current.DialogueState, Is.EqualTo(DialogueState.Speaking));
        }

        [Test]
        public void NodHandleSettlesBeforeTheBudgetObservesTheFinishingTick()
        {
            BodyLanguageFramePipeline pipeline = Pipeline();
            Assert.That(pipeline.RequestHeadGesture(HeadGestureKind.Nod, 1f, out int id), Is.True);
            var handle = new HeadGestureHandle(null, id, HeadGestureKind.Nod);
            pipeline.Track(handle);
            bool observedCompletion = false;
            var sources = new Sources();
            sources.OnReport = () =>
            {
                if (Snapshot(pipeline).HeadGestureIsPlaying) return;
                Assert.That(handle.IsActive, Is.False);
                Assert.That(handle.Completion.IsCompleted, Is.True);
                observedCompletion = true;
            };
            for (int i = 0; i < 240 && !observedCompletion; i++) Step(pipeline, sources, i * Dt);
            Assert.That(observedCompletion, Is.True);
        }

        [Test]
        public void InterruptedEntryClearsAnAlreadyActivePosturePulse()
        {
            BodyLanguageFramePipeline pipeline = Pipeline();
            var sources = new Sources { Dialogue = DialogueState.Speaking };
            for (int i = 0; i < 120; i++) Step(pipeline, sources, i * Dt);
            var cue = new GestureCue(GestureCueKind.Emphatic, 1f);
            var frame = new BodyLanguageCognitionFrame { Profile = _profile, Sources = sources };
            pipeline.TryEmitGestureCue(in cue, in frame);
            for (int i = 0; i < 3; i++) Step(pipeline, sources);
            Assert.That(Snapshot(pipeline).GesticulationPosturePulseValue, Is.GreaterThan(0f));
            sources.Dialogue = DialogueState.Interrupted;
            Step(pipeline, sources);
            Assert.That(Snapshot(pipeline).GesticulationPosturePulseValue, Is.Zero);
        }

        [Test, Category("Architecture")]
        public void BallisticShoulderContributionsAreSubmittedSeparatelyInOrder()
        {
            // This is an explicit composition contract. With only two finite contributions
            // and a zero accumulator, a numeric golden cannot distinguish pre-summing them.
            string path = System.IO.Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot,
                "SDK", "Modules", "BodyLanguage", "Components",
                "ConvaiBodyLanguageController.cs");
            string source = Convai.Tests.EditMode.Architecture.PackageFiles.ReadAllText(path);
            var calls = System.Text.RegularExpressions.Regex.Matches(source,
                @"_poseCompositor\.AddShoulderLiftBallistic\(\s*([^;]+?)\s*\);");
            Assert.That(calls.Count, Is.EqualTo(2));
            Assert.That(calls[0].Groups[1].Value, Is.EqualTo("pose.ShoulderShrug"));
            Assert.That(calls[1].Groups[1].Value, Is.EqualTo("pose.ShoulderFlinch"));
        }

        [Test]
        public void SpeechConfigurationCanReplaceTheBudgetBeforeThisFramesSuppressionRead()
        {
            BodyLanguageFramePipeline pipeline = Pipeline();
            var observations = new List<string>();
            var replacement = new Sources { Observations = observations };
            var sources = new Sources { Observations = observations, Suppression = GestureSuppression.FullBody };
            sources.OnConfigure = () => sources.Budget = replacement;
            Step(pipeline, sources);

            Assert.That(pipeline.MasterWeight, Is.GreaterThan(0f),
                "The replacement budget is unsuppressed; an earlier captured budget would keep the pose at zero.");
            Assert.That(observations, Is.EqualTo(new[]
            {
                "state", "emotion", "configure", "exertion", "budget", "report", "gaze", "co-speech"
            }));
        }

        [Test]
        public void InterruptionHoldsThePreviousPolicyAndStartsCatchBreathInTheSameTick()
        {
            BodyLanguageFramePipeline pipeline = Pipeline(), control = Pipeline();
            var sources = new Sources { Dialogue = DialogueState.Listening };
            var controlProfile = Object.Instantiate(_profile);
            var serialized = new SerializedObject(controlProfile);
            serialized.FindProperty("enableCatchBreath").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Step(pipeline, sources);
            Step(control, sources, profile: controlProfile);
            BodyLanguageSnapshot before = Snapshot(pipeline);
            sources.Dialogue = DialogueState.Interrupted;
            Step(pipeline, sources, Dt);
            Step(control, sources, Dt, controlProfile);
            BodyLanguageSnapshot interrupted = Snapshot(pipeline);
            Object.DestroyImmediate(controlProfile);

            Assert.That(interrupted.BreathDepth, Is.GreaterThan(Snapshot(control).BreathDepth),
                "Catch breath must already advance in the interrupting tick, not merely be armed.");
            Assert.That(interrupted.ActivePolicy.PostureOpennessBias, Is.EqualTo(before.ActivePolicy.PostureOpennessBias));
            Assert.That(interrupted.ActivePolicy.SagittalLeanBias, Is.EqualTo(before.ActivePolicy.SagittalLeanBias));
            Assert.That(pipeline.ActiveBreathEvent, Is.EqualTo(BreathEventKind.CatchBreath));
            Assert.That(pipeline.Current.DialogueState, Is.EqualTo(DialogueState.Interrupted));
        }

        [Test]
        public void SpeechGapArmsAfterBreathingAndChangesTheFollowingTicksDepth()
        {
            BodyLanguageFramePipeline released = Pipeline(), control = Pipeline();
            var releaseSource = new Sources { Dialogue = DialogueState.Speaking };
            var controlSource = new Sources { Dialogue = DialogueState.Speaking };
            for (int i = 0; i < 240; i++)
            {
                Step(released, releaseSource, i * Dt);
                Step(control, controlSource, i * Dt);
            }
            releaseSource.Pulse = new SpeechPulse(SpeechPulseKind.Release, 1f, 240 * Dt);
            Step(released, releaseSource, 240 * Dt);
            Step(control, controlSource, 240 * Dt);
            Assert.That(released.ActiveBreathEvent, Is.EqualTo(BreathEventKind.SpeechGapInhale));
            Assert.That(Snapshot(released).BreathDepth, Is.EqualTo(Snapshot(control).BreathDepth),
                "The release is observed after this tick's breathing advance.");

            releaseSource.Pulse = default;
            Step(released, releaseSource, 241 * Dt);
            Step(control, controlSource, 241 * Dt);
            Assert.That(Snapshot(released).BreathDepth, Is.GreaterThan(Snapshot(control).BreathDepth));
        }

        [Test]
        public void FullBodySuppressionFadesEveryPoseLaneAndRebindingRestartsTheMasterFade()
        {
            BodyLanguageFramePipeline pipeline = Pipeline();
            var sources = new Sources();
            for (int i = 0; i < 180; i++) Step(pipeline, sources, i * Dt);
            Assert.That(pipeline.MasterWeight, Is.EqualTo(1f));
            sources.Suppression = GestureSuppression.FullBody;
            BodyLanguagePose pose = default;
            for (int i = 180; i < 360; i++) pose = Step(pipeline, sources, i * Dt);
            Assert.That(pipeline.MasterWeight, Is.EqualTo(0f));
            Assert.That(pose.Pelvis, Is.EqualTo(Vector3.zero));
            Assert.That(pose.Spine, Is.EqualTo(Vector2.zero));
            Assert.That(pose.ShoulderLift, Is.EqualTo(0f));
            Assert.That(pose.HandMicroWeight, Is.EqualTo(0f));

            sources.Suppression = GestureSuppression.None;
            for (int i = 360; i < 540; i++) Step(pipeline, sources, i * Dt);
            Assert.That(pipeline.MasterWeight, Is.EqualTo(1f));
            pipeline.RebindPose();
            Assert.That(pipeline.MasterWeight, Is.EqualTo(0f));
            Step(pipeline, sources, 540 * Dt);
            Assert.That(pipeline.MasterWeight, Is.GreaterThan(0f).And.LessThan(1f));
        }
    }
}
