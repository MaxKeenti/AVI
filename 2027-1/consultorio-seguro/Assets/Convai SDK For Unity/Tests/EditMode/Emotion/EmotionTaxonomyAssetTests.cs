using Convai.Domain.Embodiment.Taxonomy;
using Convai.Modules.Emotion.Taxonomy;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Emotion
{
    [TestFixture]
    public sealed class EmotionTaxonomyAssetTests
    {
        private EmotionTaxonomyAsset _taxonomy;

        [SetUp]
        public void SetUp() => _taxonomy = EmotionTaxonomyAsset.CreateDefault();

        [TearDown]
        public void TearDown()
        {
            if (_taxonomy != null) Object.DestroyImmediate(_taxonomy);
        }

        [Test]
        public void Default_TaxonomyHasNeutral()
        {
            Assert.That(_taxonomy.Neutral, Is.Not.Null);
            Assert.That(_taxonomy.Neutral.IsNeutral, Is.True);
            Assert.That(_taxonomy.Neutral.Label, Is.EqualTo("neutral"));
        }

        [Test]
        public void TryResolve_CanonicalLabel_ReturnsDescriptor()
        {
            Assert.That(_taxonomy.TryResolve("joy", out EmotionDescriptor d), Is.True);
            Assert.That(d.Label, Is.EqualTo("joy"));
        }

        [Test]
        public void TryResolve_Alias_ResolvesToCanonical()
        {
            Assert.That(_taxonomy.TryResolve("happy", out EmotionDescriptor d), Is.True);
            Assert.That(d.Label, Is.EqualTo("joy"));
        }

        [Test]
        public void TryResolve_CommonLlmDriftAliases_ResolveToCanonical()
        {
            Assert.That(_taxonomy.TryResolve("excited", out EmotionDescriptor excited), Is.True);
            Assert.That(excited.Label, Is.EqualTo("joy"));

            Assert.That(_taxonomy.TryResolve("curious", out EmotionDescriptor curious), Is.True);
            Assert.That(curious.Label, Is.EqualTo("anticipation"));

            Assert.That(_taxonomy.TryResolve("worried", out EmotionDescriptor worried), Is.True);
            Assert.That(worried.Label, Is.EqualTo("fear"));
        }

        [Test]
        public void TryResolve_IsCaseInsensitive()
        {
            Assert.That(_taxonomy.TryResolve("ANGER", out EmotionDescriptor d), Is.True);
            Assert.That(d.Label, Is.EqualTo("anger"));
        }

        [Test]
        public void TryResolve_UnknownLabel_ReturnsFalse()
        {
            Assert.That(_taxonomy.TryResolve("nonexistent", out _), Is.False);
        }

        [Test]
        public void TryResolve_NullOrWhitespace_ReturnsFalse()
        {
            Assert.That(_taxonomy.TryResolve(null, out _), Is.False);
            Assert.That(_taxonomy.TryResolve("   ", out _), Is.False);
        }

        // Body Language posture and locomotion gait were tuned against these numbers.
        [TestCase("neutral", 0f, 0f)]
        [TestCase("joy", 0.85f, 0.55f)]
        [TestCase("trust", 0.6f, -0.2f)]
        [TestCase("fear", -0.75f, 0.7f)]
        [TestCase("surprise", 0.15f, 0.85f)]
        [TestCase("sadness", -0.7f, -0.4f)]
        [TestCase("disgust", -0.6f, 0.2f)]
        [TestCase("anger", -0.5f, 0.75f)]
        [TestCase("anticipation", 0.35f, 0.4f)]
        public void Default_BuiltInLabels_CarryTheTunedValenceAndArousal(string label, float valence, float arousal)
        {
            Assert.That(_taxonomy.TryResolve(label, out EmotionDescriptor d), Is.True);
            Assert.That(d.Dimensions.Valence, Is.EqualTo(valence).Within(1e-5f));
            Assert.That(d.Dimensions.Arousal, Is.EqualTo(arousal).Within(1e-5f));
        }
    }
}
