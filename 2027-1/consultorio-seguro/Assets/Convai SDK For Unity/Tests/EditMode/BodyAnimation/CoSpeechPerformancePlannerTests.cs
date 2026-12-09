using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyAnimation.Core.Performance;
using Convai.Modules.BodyAnimation.Data;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.BodyAnimation
{
    public sealed class CoSpeechPerformancePlannerTests
    {
        private ConvaiBodyAnimationConfig _config;

        [SetUp]
        public void SetUp() => _config = ScriptableObject.CreateInstance<ConvaiBodyAnimationConfig>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_config);

        [Test]
        public void TranscriptCue_PublishesSemanticGestureWhileSpeaking()
        {
            var planner = new CoSpeechPerformancePlanner(_config, 42);
            planner.NotifyGestureCue(GestureCueKind.Enumerate, 0.9f);
            planner.Tick(DialogueState.Speaking, 0.6f, true, 0.1f, false, default);

            CoSpeechPerformanceReading reading = planner.Current;
            Assert.That(reading.QualityTier, Is.EqualTo(CoSpeechQualityTier.Transcript));
            Assert.That(reading.HasGesture, Is.True);
            Assert.That(reading.Gesture.Kind, Is.EqualTo(GestureCueKind.Enumerate));
        }

        /// <summary>
        ///     Energy-driven accents belong to Body Language: a rising, loud line with no semantic
        ///     cue publishes no gesture.
        /// </summary>
        [Test]
        public void EnergyAlone_PublishesNoGesture()
        {
            var planner = new CoSpeechPerformancePlanner(_config, 7);

            planner.Tick(DialogueState.Speaking, 0.1f, true, 0.1f, false, default);
            planner.Tick(DialogueState.Speaking, 0.9f, true, 0.1f, false, default);
            planner.Tick(DialogueState.Speaking, 1f, true, 0.1f, false, default);

            Assert.That(planner.Current.HasGesture, Is.False);
        }

        [Test]
        public void PhrasePhase_FollowsSpeechPulses()
        {
            var planner = new CoSpeechPerformancePlanner(_config, 7);
            planner.Tick(DialogueState.Speaking, 0.5f, true, 0.3f, false, default);

            planner.Tick(DialogueState.Speaking, 0.5f, true, 0.1f, false, default);
            Assert.That(planner.Current.PhrasePhase, Is.EqualTo(CoSpeechPhrasePhase.Speaking));

            planner.Tick(DialogueState.Speaking, 0.5f, false, 0.1f, false, default);
            Assert.That(planner.Current.PhrasePhase, Is.EqualTo(CoSpeechPhrasePhase.Gap),
                "a release ends the phrase whatever the energy reads");
        }

        [Test]
        public void Interrupted_CancelsPendingSemanticRequest()
        {
            var planner = new CoSpeechPerformancePlanner(_config, 1);
            planner.NotifyGestureCue(GestureCueKind.Greeting, 0.9f);
            planner.Tick(DialogueState.Interrupted, 0f, false, 0.1f, false, default);
            planner.Tick(DialogueState.Speaking, 0.5f, true, 0.1f, false, default);
            Assert.That(planner.Current.Gesture.Kind, Is.EqualTo(GestureCueKind.None));
        }

        [Test]
        public void NormalSpeechEnd_DiscardsLateSemanticRequestBeforeNextTurn()
        {
            var planner = new CoSpeechPerformancePlanner(_config, 1);
            planner.Tick(DialogueState.Speaking, 0.4f, true, 0.1f, false, default);
            planner.NotifyGestureCue(GestureCueKind.Greeting, 0.9f);
            planner.Tick(DialogueState.Idle, 0f, false, 0.1f, false, default);
            planner.Tick(DialogueState.Speaking, 0.4f, true, 0.1f, false, default);
            Assert.That(planner.Current.Gesture.Kind, Is.EqualTo(GestureCueKind.None));
        }
    }
}
