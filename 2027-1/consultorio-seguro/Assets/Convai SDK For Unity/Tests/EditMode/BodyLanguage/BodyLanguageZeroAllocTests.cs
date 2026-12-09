using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyLanguage.Core;
using Convai.Modules.BodyLanguage.Core.Policy;
using Convai.Modules.BodyLanguage.Core.Pose;
using Convai.Modules.BodyLanguage.Data;
using Convai.Runtime.Embodiment;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    /// Exercises the production cognition and pose pipeline with neutral and held active
    /// emotion frames. Both warmed measurement batches must allocate zero managed objects.
    /// The bound hand/arm writers run after solving with the controller's suppression gate.
    /// </summary>
    public sealed class BodyLanguageZeroAllocTests
    {
        private const float Dt = 1f / 60f;
        private const int WarmupIterations = 2000;
        private const int MeasuredIterations = 2000;

        private SpeechPulseAnalyzer _analyzer;
        private BodyLanguageFramePipeline _pipeline;
        private HandMicroSolver _handMicroSolver;
        private ProceduralArmGestureSolver _armSolver;
        private ConvaiBodyLanguageProfile _profile;
        private EmotionStateFrame _emotion;
        private GameObject _rig;
        private Avatar _avatar;
        private int _fallbackFrames, _activeArmFrames, _suppressedArmFrames, _freeArmFrames;
        private int _sequence;
        private readonly FakeSpeechEnergyProvider _energy = new();
        private readonly FrameSignals _signals = new();

        private sealed class FrameSignals : IBodyLanguageFrameSources, ISpeechPulseSource, IConversationalMotionBudget, IGazeSource, ICoSpeechPerformanceSource
        {
            public EmotionStateFrame CurrentFrame { get; set; }
            public DialogueState State { get; set; }
            public EmotionStateFrame Emotion => CurrentFrame;
            public IExertionSource Exertion => null;
            public IConversationalMotionBudget MotionBudget => this;
            public IGazeSource Gaze => this;
            public ICoSpeechPerformanceSource CoSpeech => this;
            public GestureSuppression HardSuppression { get; set; }
            public float UpperBodyOccupancy01 { get; set; }
            public void ReportConversationalIntensity(float value) { }
            public GazeReading GazeReading;
            public CoSpeechPerformanceReading Performance;
            GazeReading IGazeSource.Current => GazeReading;
            CoSpeechPerformanceReading ICoSpeechPerformanceSource.Current => Performance;
            public SpeechPulse Pulse { get; set; }
            public int PulseFrame => Time.frameCount;
            public bool IsActive => true;
            public void Configure(SpeechPulseAnalyzerConfig config) { }
        }

        [SetUp]
        public void SetUp()
        {
            _analyzer = new SpeechPulseAnalyzer();
            _handMicroSolver = new HandMicroSolver();
            _armSolver = new ProceduralArmGestureSolver();
            _rig = new GameObject("BodyLanguageAllocationRig");
            _avatar = HumanoidRigFixture.BuildAvatar(_rig, withFingers: true);
            Assert.That(_avatar, Is.Not.Null, "The allocation gate requires bound arm and finger chains.");
            Animator animator = _rig.AddComponent<Animator>();
            animator.avatar = _avatar;
            _handMicroSolver.Bind(animator);
            _armSolver.Bind(animator);
            Assert.That(_armSolver.HasArmChain, Is.True);
            _fallbackFrames = _activeArmFrames = _suppressedArmFrames = _freeArmFrames = _sequence = 0;
            _pipeline = new BodyLanguageFramePipeline(_armSolver);
            var seeds = new BodyLanguageSeeds
            {
                Breath = 12345, Gesticulation = 1111, Fidget = 4242,
                Listening = 24242, Stance = 575757, Sway = 919191, MacroCycle = 31337
            };
            _pipeline.Initialize(in seeds, null);
            _profile = ConvaiBodyLanguageProfile.CreateDefault();
            _emotion = EmotionStateFrame.Neutral;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_rig);
            Object.DestroyImmediate(_avatar);
            Object.DestroyImmediate(_profile);
        }

        private void RunOneTick(int i)
        {
            _energy.Current = 0.5f + 0.5f * Mathf.Sin(i * 0.13f);
            _analyzer.Step(_energy.Current, Dt, out SpeechPulse pulse);
            _signals.Pulse = pulse;
            _signals.CurrentFrame = _emotion;
            // Drive one real policy per frame. The previous hand copy selected a second,
            // independent Listening policy and omitted macro-cycle/exertion breathing inputs.
            DialogueState state = i % 5 == 0 ? DialogueState.Listening
                : i % 8 == 0 ? DialogueState.Speaking : DialogueState.Idle;
            _signals.State = state;
            _signals.HardSuppression = i % 300 < 100 ? GestureSuppression.None
                : i % 300 < 200 ? GestureSuppression.UpperBody : GestureSuppression.FullBody;
            _signals.UpperBodyOccupancy01 = (i % 100) / 100f;
            _signals.GazeReading = new GazeReading(GazeTargetKind.None, null, Vector3.forward, 1f, i % 120 < 60, 0);
            var request = new CoSpeechGestureRequest(++_sequence, GestureCueKind.Emphatic, 1f, 1f,
                0.2f, 0.15f, 0.05f, 0.3f);
            _signals.Performance = new CoSpeechPerformanceReading(1, true, _energy.Current, 0.5f,
                CoSpeechPhrasePhase.Speaking, CoSpeechQualityTier.EnergyOnly, in request);
            var frame = new BodyLanguageCognitionFrame
            {
                Profile = _profile, DeltaTime = Dt, Time = i * Dt,
                Sources = _signals, SpeechEnergy = _energy, SpeechPulse = _signals
            };
            if (i % 130 == 0)
                _pipeline.TriggerReaction(_profile, ReactionKind.SurpriseFlinch, 0.5f);
            if (i % 90 == 0)
                _pipeline.RequestHeadGesture(HeadGestureKind.Nod, 1f, out _);
            _pipeline.BeginCognition(in frame);
            _pipeline.CompleteCognition(in frame);

            var poseFrame = new BodyLanguagePoseFrame
            {
                Profile = _profile, DeltaTime = Dt, CameraLodScale = 1f,
                AnimatedTorsoLocalRotation = Quaternion.identity, HasAnimatedPoseSample = true, HasHeadChain = true
            };
            BodyLanguagePose pose = _pipeline.Solve(in poseFrame);
            if (pose.HasHeadGesture) _fallbackFrames++;
            if (_armSolver.IsActive) _activeArmFrames++;
            GestureSuppression handSuppression = _signals.MotionBudget.HardSuppression;
            if (handSuppression == GestureSuppression.None) _freeArmFrames++;
            else _suppressedArmFrames++;
            // Keep the same writer order and separate budget gate as the controller.
            _handMicroSolver.MaxFingerCurlDegrees = pose.MaxFingerCurlDegrees;
            _handMicroSolver.MaxWristMicroDegrees = pose.MaxWristMicroDegrees;
            _armSolver.AmplitudeScale = pose.ArmAmplitudeScale;
            _handMicroSolver.Tick(i * Dt, _armSolver.IsActive ? 0f : pose.HandMicroWeight, Dt);
            _armSolver.Tick(Dt, handSuppression == GestureSuppression.None ? _pipeline.MasterWeight : 0f);
            _pipeline.CompletePose(GestureSuppression.None, Dt);
        }

        [Test]
        public void FullCognitionAndSolverPath_AllocatesNothingInSteadyState()
        {
            _emotion = EmotionStateFrame.Neutral;

            AssertSteadyStateAllocatesNothing("with a neutral emotion frame");
        }

        [Test]
        public void FullCognitionAndSolverPath_AllocatesNothingWhileHoldingAnActiveEmotion()
        {
            // One frame held across every tick. The modulator's identity cache must keep this
            // allocation-free.
            _emotion = EmotionFrames.Scored(("joy", 0.7f), ("anger", 0.3f));

            AssertSteadyStateAllocatesNothing("while holding an active blended emotion");
        }

        private void AssertSteadyStateAllocatesNothing(string scenario)
        {
            for (int i = 0; i < WarmupIterations; i++)
                RunOneTick(i);

            // Both measured batches must remain allocation-free after the explicit warm-up.
            // Count only the measured batches, so the coverage checks below speak for the frames the gate covers.
            _fallbackFrames = _activeArmFrames = _suppressedArmFrames = _freeArmFrames = 0;
            long allocationCount = MeasureAllocationCount(WarmupIterations);

            Assert.That(_fallbackFrames, Is.GreaterThan(0));
            Assert.That(_activeArmFrames, Is.GreaterThan(0));
            Assert.That(_suppressedArmFrames, Is.GreaterThan(0));
            Assert.That(_freeArmFrames, Is.GreaterThan(0));
            Assert.That(allocationCount, Is.EqualTo(0L),
                $"The full Cognition-path POCO set plus solver updates must produce zero managed " +
                $"allocation events in steady state {scenario}; measured {allocationCount} allocation events over {MeasuredIterations} ticks.");
        }

        private long MeasureAllocationCount(int startIndex)
        {
            long allocationCount = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < MeasuredIterations; i++)
                    RunOneTick(startIndex + i);
            });

            return allocationCount;
        }
    }
}
