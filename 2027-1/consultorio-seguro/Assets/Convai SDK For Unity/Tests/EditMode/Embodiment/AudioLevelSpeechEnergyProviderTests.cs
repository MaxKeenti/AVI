using Convai.Runtime.Embodiment;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Embodiment
{
    public sealed class AudioLevelSpeechEnergyProviderTests
    {
        private const float Dt = 1f / 60f;

        [Test]
        public void Sample_WithoutACharacter_IsUnavailableAndReadsZero()
        {
            var provider = new AudioLevelSpeechEnergyProvider(null);

            provider.Sample(Dt);

            Assert.That(provider.IsAvailable, Is.False);
            Assert.That(provider.Current, Is.Zero);
        }

        [Test]
        public void Step_LevelNotYetSeenNearSilence_IsUnavailable()
        {
            var provider = new AudioLevelSpeechEnergyProvider(null);

            provider.Step(0.1f, 1f, measurable: true, characterSpeaking: true);

            Assert.That(provider.IsAvailable, Is.False,
                "A level never seen near silence may be a constant carrier, not the voice.");
            Assert.That(provider.Current, Is.Zero);
        }

        [Test]
        public void Step_AfterSilenceWhileNotSpeaking_FollowsTheVoiceLevel()
        {
            var provider = new AudioLevelSpeechEnergyProvider(null);

            provider.Step(0f, 1f, measurable: true, characterSpeaking: false);
            Assert.That(provider.IsAvailable, Is.True);

            for (int i = 0; i < 20; i++)
                provider.Step(0.1f, 1f, measurable: true, characterSpeaking: true);

            Assert.That(provider.Current, Is.EqualTo(0.1f * AudioLevelSpeechEnergyProvider.Gain).Within(1e-4f));
        }

        [Test]
        public void Step_DividesTheLevelByVolume()
        {
            var full = new AudioLevelSpeechEnergyProvider(null);
            var half = new AudioLevelSpeechEnergyProvider(null);
            full.Step(0f, 1f, true, false);
            half.Step(0f, 0.5f, true, false);

            for (int i = 0; i < 20; i++)
            {
                full.Step(0.1f, 1f, true, true);
                half.Step(0.05f, 0.5f, true, true);
            }

            Assert.That(half.Current, Is.EqualTo(full.Current).Within(1e-4f),
                "Turning a character down must not shrink its gestures.");
        }

        [Test]
        public void Step_SilencedOrUnmeasurable_IsUnavailableAndReadsZero()
        {
            var provider = new AudioLevelSpeechEnergyProvider(null);
            provider.Step(0f, 1f, true, false);
            provider.Step(0.1f, 1f, true, true);
            Assume.That(provider.Current, Is.GreaterThan(0f));

            provider.Step(0f, 1f, measurable: false, characterSpeaking: true);

            Assert.That(provider.IsAvailable, Is.False,
                "A muted or unmeasurable voice must read as no provider, not as silence.");
            Assert.That(provider.Current, Is.Zero);
        }

        [Test]
        public void Tick_SamplesInCognitionAtTheSpeechEnergyOrder()
        {
            IEmbodimentTickable tickable = new AudioLevelSpeechEnergyProvider(null);

            Assert.That(tickable.Phase, Is.EqualTo(EmbodimentTickPhase.Cognition));
            Assert.That(tickable.TickOrder, Is.EqualTo(EmbodimentTickOrders.SpeechEnergy));
        }
    }
}
