using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyLanguage.Core.Gestures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     Coverage for <see cref="BodyLanguageReading" />: every constructor argument lands in
    ///     its own field, and <see cref="BodyLanguageReading.None" /> is fully at rest.
    /// </summary>
    public sealed class BodyLanguageReadingPublicationTests
    {
        [Test]
        public void Constructor_MapsEveryArgumentToItsOwnField()
        {
            var director = new HeadGestureDirector();
            director.Seed(1);
            director.TryRequest(HeadGestureKind.Tilt, 0.7f, out _);

            const float postureOpenness = 0.42f;
            const float postureLean = -0.3f;
            const float shoulderTension = 0.15f;
            const float normalizedBreathPhase = 0.6f;
            const GestureSuppression suppression = GestureSuppression.UpperBody;
            const GestureCueKind lastCue = GestureCueKind.Greeting;
            const float weightShift = -0.4f;
            const float expressiveness = 0.75f;
            const ReactionKind activeReaction = ReactionKind.SurpriseFlinch;

            var reading = new BodyLanguageReading(
                DialogueState.Speaking,
                postureOpenness,
                postureLean,
                shoulderTension,
                normalizedBreathPhase,
                suppression,
                director.IsPlaying,
                director.ActiveKind,
                lastCue,
                weightShift,
                expressiveness,
                activeReaction);

            Assert.That(reading.DialogueState, Is.EqualTo(DialogueState.Speaking));
            Assert.That(reading.PostureOpenness, Is.EqualTo(postureOpenness));
            Assert.That(reading.PostureLean, Is.EqualTo(postureLean));
            Assert.That(reading.ShoulderTension, Is.EqualTo(shoulderTension));
            Assert.That(reading.BreathPhase, Is.EqualTo(normalizedBreathPhase));
            Assert.That(reading.Suppression, Is.EqualTo(suppression));
            Assert.IsTrue(reading.HasActiveHeadGesture, "The director accepted a Tilt request — must report active.");
            Assert.That(reading.ActiveHeadGestureKind, Is.EqualTo(HeadGestureKind.Tilt));
            Assert.That(reading.LastGestureCueKind, Is.EqualTo(lastCue));
            Assert.That(reading.WeightShift, Is.EqualTo(weightShift));
            Assert.That(reading.Expressiveness, Is.EqualTo(expressiveness));
            Assert.That(reading.ActiveReaction, Is.EqualTo(activeReaction));
        }

        [Test]
        public void None_IsFullyAtRest()
        {
            BodyLanguageReading none = BodyLanguageReading.None;

            Assert.That(none.DialogueState, Is.EqualTo(DialogueState.Idle));
            Assert.That(none.PostureOpenness, Is.EqualTo(0f));
            Assert.That(none.PostureLean, Is.EqualTo(0f));
            Assert.That(none.ShoulderTension, Is.EqualTo(0f));
            Assert.That(none.BreathPhase, Is.EqualTo(0f));
            Assert.That(none.Suppression, Is.EqualTo(GestureSuppression.None));
            Assert.IsFalse(none.HasActiveHeadGesture);
            Assert.That(none.LastGestureCueKind, Is.EqualTo(GestureCueKind.None));
            Assert.That(none.WeightShift, Is.EqualTo(0f));
            Assert.That(none.Expressiveness, Is.EqualTo(0.5f));
            Assert.That(none.ActiveReaction, Is.EqualTo(ReactionKind.None));
        }
    }
}
