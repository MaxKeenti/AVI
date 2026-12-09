using System;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Core.Behaviors;
using Convai.Modules.Gaze.Core.Policy;
using Convai.Modules.Gaze.Core.Shift;
using Convai.Modules.Gaze.Core.Targeting;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Editor;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    public sealed class GazeFramePipelineTests
    {
        private const float Dt = 1f / 60f;
        private ConvaiGazeProfile _profile;

        private sealed class Sources : IGazeExpressionSources, IHeadGestureChannel
        {
            public DialogueState DialogueState { get; set; }
            public ISpeechEnergyProvider SpeechEnergy { get; } = new FakeSpeechEnergyProvider { Current = 0.6f };
            public bool CharacterHeard => SpeechActive;
            public bool HasSpeechActivitySignal => true;
            public bool SpeechActive { get; set; }
            public bool FocusActive { get; set; }
            public GazeFocusFidelity FocusFidelity => GazeFocusFidelity.Exact;
            public bool TranscriptPending;
            public bool FinalTranscriptBlinkPending { get; set; }
            public BlinkDirector Blink { get; } = new();
            public GazeAversionBias AversionBias => GazeAversionBias.CognitiveDefault;
            public float ProxemicAversionFloor => 0.4f;
            public bool PlayerPauseCue { get; set; }
            public bool ExternalGesture;
            public Action ObserveChannel;

            public IHeadGestureChannel HeadGestureChannel
            {
                get
                {
                    ObserveChannel?.Invoke();
                    return this;
                }
            }

            public bool TryConsumeTranscript(DialogueState state, out int wordCount)
            {
                wordCount = 30;
                bool pending = TranscriptPending;
                TranscriptPending = false;
                return pending;
            }

            public void RegisterConsumer(object consumer) { }
            public void UnregisterConsumer(object consumer) { }
            public bool TryGetOffset(out HeadGestureOffset offset)
            {
                offset = ExternalGesture ? new HeadGestureOffset(2f, 1f, 0.5f, 1f) : HeadGestureOffset.None;
                return ExternalGesture;
            }
        }

        [SetUp]
        public void SetUp() => _profile = ConvaiGazeProfile.CreateDefault();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_profile);

        [Test]
        public void AversionAdvancesBeforeTheExternalHeadChannelIsObserved()
        {
            var pipeline = new GazeFramePipeline();
            pipeline.ConfigureMovement(_profile);
            var random = new DeterministicEmbodimentRandom(12345u);
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            var sources = new Sources { DialogueState = DialogueState.Listening };
            Vector2 observed = default;
            sources.ObserveChannel = () => observed = pipeline.Current.AversionOffset;
            int movingFrames = 0;

            for (int i = 0; i < 1200; i++)
            {
                Vector2 previous = pipeline.Current.AversionOffset;
                GazeDirective directive = EngagedDirective(i);
                pipeline.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                Vector2 current = pipeline.Current.AversionOffset;
                Assert.That(observed.x, Is.EqualTo(current.x));
                Assert.That(observed.y, Is.EqualTo(current.y));
                if (current != previous) movingFrames++;
            }

            Assert.That(movingFrames, Is.GreaterThan(0), "The ordering check must observe an advancing aversion.");
        }

        [Test]
        public void TravelPathHandOffContinuesTheShiftOnTheNewPlayerGeneration()
        {
            var handOff = new GazeFramePipeline();
            var continuing = new GazeFramePipeline();
            GazeDirective directive = EngagedDirective(0);
            directive.Kind = GazeTargetKind.TravelPath;
            GazeShiftFrame frame = ShiftFrame(directive);
            GazeShiftPlan previous = default;
            for (int i = 0; i < 60; i++)
            {
                previous = handOff.PlanShift(in frame);
                Assert.That(previous, Is.EqualTo(continuing.PlanShift(in frame)));
            }

            Assert.That(previous.Depth, Is.GreaterThan(GazeLadderDepth.Eyes));
            Assert.That(previous.HeadRecruitment, Is.GreaterThan(0f));
            GazeShiftPlan expected = continuing.PlanShift(in frame);
            frame.Directive.Kind = GazeTargetKind.Player;
            frame.Directive.GenerationId++;
            GazeShiftPlan actual = handOff.PlanShift(in frame);

            // Head recruitment includes the shift-age onset gate. Restarting that clock or
            // the depth on the hand-off cannot reproduce this continuing plan.
            Assert.That(actual.HeadRecruitment, Is.EqualTo(expected.HeadRecruitment));
            Assert.That(actual.Depth, Is.EqualTo(expected.Depth));
            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void PlayerPauseStartsTheNodInTheTickThatConsumesTheCue()
        {
            SetProfileFloat("acknowledgeNodProbability", 1f);
            SetProfileFloat("listeningNodIntervalMin", 10f);
            SetProfileFloat("listeningNodIntervalMax", 10f);
            var cued = new GazeFramePipeline();
            var control = new GazeFramePipeline();
            var sources = new Sources { DialogueState = DialogueState.Listening };
            var controlSources = new Sources { DialogueState = DialogueState.Listening };
            var random = new DeterministicEmbodimentRandom(12345u);
            var controlRandom = random;
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            var controlTurnRandom = turnRandom;
            GazeDirective directive = EngagedDirective(0);
            directive.AversionMode = GazeAversionMode.None;
            var controlDirective = directive;
            for (int i = 0; i < 130; i++)
            {
                cued.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                    ref controlRandom, ref controlTurnRandom);
            }

            Assert.That(cued.Current.IsNodding, Is.False);
            Assert.That(control.Current.IsNodding, Is.False);
            sources.PlayerPauseCue = true;
            cued.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
            control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                ref controlRandom, ref controlTurnRandom);

            Assert.That(cued.Current.NodStarted, Is.True);
            Assert.That(control.Current.NodStarted, Is.False);
            Assert.That(sources.PlayerPauseCue, Is.False);
            cued.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
            Assert.That(cued.Current.NodStarted, Is.False, "The cue is consumed only once.");
            Assert.That(cued.Current.HeadGestureOffset.y, Is.LessThan(0f));
        }

        [Test]
        public void FinalTranscriptRaisesTheBlinkClusterBeforeItsPulseIsCleared()
        {
            var cued = new GazeFramePipeline();
            var control = new GazeFramePipeline();
            var sources = new Sources
            {
                DialogueState = DialogueState.Speaking, SpeechActive = true,
                TranscriptPending = true, FinalTranscriptBlinkPending = true
            };
            var controlSources = new Sources { DialogueState = DialogueState.Speaking, SpeechActive = true };
            var random = new DeterministicEmbodimentRandom(12345u);
            var controlRandom = random;
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            var controlTurnRandom = turnRandom;
            GazeDirective directive = EngagedDirective(0);
            var controlDirective = directive;

            cued.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
            control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                ref controlRandom, ref controlTurnRandom);

            Assert.That(sources.Blink.ClusterWindowActive, Is.True);
            Assert.That(controlSources.Blink.ClusterWindowActive, Is.False);
            Assert.That(sources.TranscriptPending, Is.False);
            Assert.That(sources.FinalTranscriptBlinkPending, Is.False);
        }

        [Test]
        public void ForcedPlanningBeatConsumesOnlyTheTurnTakingRandomStream()
        {
            SetProfileFloat("planningBreakProbability", 1f);
            var planned = new GazeFramePipeline();
            var control = new GazeFramePipeline();
            var sources = new Sources { DialogueState = DialogueState.Thinking };
            var controlSources = new Sources { DialogueState = DialogueState.Thinking };
            var random = new DeterministicEmbodimentRandom(12345u);
            var controlRandom = random;
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            var controlTurnRandom = turnRandom;
            GazeDirective directive = EngagedDirective(0);
            directive.AversionMode = GazeAversionMode.None;
            var controlDirective = directive;
            for (int i = 0; i < 30; i++)
            {
                planned.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                    ref controlRandom, ref controlTurnRandom);
            }

            Assert.That(random, Is.EqualTo(controlRandom));
            Assert.That(turnRandom, Is.EqualTo(controlTurnRandom));
            sources.DialogueState = controlSources.DialogueState = DialogueState.Speaking;
            sources.SpeechActive = controlSources.SpeechActive = true;
            sources.TranscriptPending = true;
            int forcedFrames = 0;
            for (int i = 0; i < 20; i++)
            {
                planned.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                    ref controlRandom, ref controlTurnRandom);
                Assert.That(random, Is.EqualTo(controlRandom), "A forced beat must leave the ordinary stream alone.");
                if (planned.Current.IsAverting) forcedFrames++;
            }

            Assert.That(forcedFrames, Is.GreaterThan(0));
            Assert.That(control.Current.IsAverting, Is.False);
            Assert.That(turnRandom, Is.Not.EqualTo(controlTurnRandom));
        }

        [Test]
        public void YieldPinRaisesSettledEngagementBeforeTheShiftIsPlanned()
        {
            var yielding = new GazeFramePipeline();
            var control = new GazeFramePipeline();
            var sources = new Sources { DialogueState = DialogueState.Speaking, SpeechActive = true };
            var controlSources = new Sources { DialogueState = DialogueState.Speaking, SpeechActive = true };
            var random = new DeterministicEmbodimentRandom(12345u);
            var controlRandom = random;
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            var controlTurnRandom = turnRandom;
            GazeDirective directive = EngagedDirective(0);
            var controlDirective = directive;
            for (int i = 0; i < 60; i++)
            {
                yielding.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                    ref controlRandom, ref controlTurnRandom);
                GazeShiftFrame prior = ShiftFrame(directive);
                yielding.PlanShift(in prior);
                control.PlanShift(in prior);
            }

            sources.DialogueState = controlSources.DialogueState = DialogueState.Listening;
            sources.SpeechActive = controlSources.SpeechActive = false;
            directive.Engagement = directive.SettledEngagement = 0.2f;
            yielding.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
            control.PrepareExpression(_profile, Dt, controlSources, ref controlDirective,
                ref controlRandom, ref controlTurnRandom);
            GazeShiftFrame actualFrame = ShiftFrame(directive);
            GazeShiftFrame controlFrame = ShiftFrame(controlDirective);
            GazeShiftPlan actual = yielding.PlanShift(in actualFrame);
            GazeShiftPlan expected = control.PlanShift(in controlFrame);

            Assert.That(yielding.Current.YieldEngagementPinActive, Is.True);
            Assert.That(directive.Engagement, Is.EqualTo(1f));
            Assert.That(directive.SettledEngagement, Is.EqualTo(1f));
            Assert.That(expected.Head.sqrMagnitude, Is.GreaterThan(0f));
            Assert.That(actual, Is.EqualTo(expected));
        }

        private GazeShiftFrame ShiftFrame(GazeDirective directive) => new()
        {
            Profile = _profile, Directive = directive,
            Measurement = new GazeShiftMeasurement(75f, 10f, 0f, 0f),
            HasShift = true, HasTorso = true, DeltaTime = Dt
        };

        private void SetProfileFloat(string name, float value)
        {
            var serialized = new SerializedObject(_profile);
            GazeProfileSerializedPaths.Find(serialized, name).floatValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [Test]
        public void ExpressionDecisionsAndShiftPlanningAllocateNothing()
        {
            var pipeline = new GazeFramePipeline();
            pipeline.ConfigureMovement(_profile);
            var sources = new Sources();
            var random = new DeterministicEmbodimentRandom(12345u);
            var turnRandom = new DeterministicEmbodimentRandom(6789u);
            int avertingFrames = 0, externalFrames = 0, plannedFrames = 0;

            void Tick(int i)
            {
                int phase = i % 900;
                sources.DialogueState = phase < 300 ? DialogueState.Listening
                    : phase < 400 ? DialogueState.Thinking
                    : phase < 700 ? DialogueState.Speaking
                    : phase < 750 ? DialogueState.Interrupted : DialogueState.Settling;
                sources.SpeechActive = phase >= 400 && phase < 680;
                sources.TranscriptPending = phase == 400;
                sources.FinalTranscriptBlinkPending = sources.TranscriptPending;
                sources.PlayerPauseCue = phase == 100;
                sources.FocusActive = phase >= 800;
                sources.ExternalGesture = phase >= 200 && phase < 240;
                GazeDirective directive = EngagedDirective(i);
                pipeline.PrepareExpression(_profile, Dt, sources, ref directive, ref random, ref turnRandom);
                var frame = new GazeShiftFrame
                {
                    Profile = _profile,
                    Directive = directive,
                    Measurement = new GazeShiftMeasurement(45f, 10f, 0f, 0f),
                    HasShift = true,
                    HasTorso = true,
                    DeltaTime = Dt,
                    AchievedEyeEccentricity = 6f,
                    AchievedHeadYaw = 12f
                };
                GazeShiftPlan plan = pipeline.PlanShift(in frame);
                GazeExpressionReading reading = pipeline.Current;
                if (reading.IsAverting) avertingFrames++;
                if (reading.ExternalHeadGestureActive) externalFrames++;
                if (plan.Head.sqrMagnitude > 0f) plannedFrames++;
            }

            for (int i = 0; i < 2000; i++) Tick(i);
            avertingFrames = externalFrames = plannedFrames = 0;
            long allocations = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 2000; i++) Tick(i);
            });

            Assert.That(allocations, Is.EqualTo(0L));
            Assert.That(avertingFrames, Is.GreaterThan(0));
            Assert.That(externalFrames, Is.GreaterThan(0));
            Assert.That(plannedFrames, Is.GreaterThan(0));
        }

        private static GazeDirective EngagedDirective(int frame) => new()
        {
            Kind = GazeTargetKind.Player,
            Nature = GazeLookNature.Attention,
            Engagement = 1f,
            SettledEngagement = 1f,
            HeadContribution = 1f,
            AllowBodyTurn = true,
            AversionMode = GazeAversionMode.Cognitive,
            AversionStrength = 1f,
            TargetCommitment = 1f,
            GenerationId = frame / 300
        };
    }
}
