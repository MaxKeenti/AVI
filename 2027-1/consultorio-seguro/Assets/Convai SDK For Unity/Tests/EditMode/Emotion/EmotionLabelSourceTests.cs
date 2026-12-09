using Convai.Modules.Emotion.Editor;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Emotion
{
    public class EmotionLabelSourceTests
    {
        [TestCase("lerpSpeed", "How Quickly It Reacts")]
        [TestCase("moodDriftEnabled", "Mood Follows The Conversation")]
        [TestCase("contagionEnabled", "Picks Up Other Characters' Moods")]
        [TestCase("baselineIntensity", "Resting Mood Strength")]
        public void DriftedPairs_ReadTheWinningWording(string field, string expected) =>
            Assert.AreEqual(expected, EmotionConfigLabels.ForField(field));

        [TestCase("intensityOffset")]
        [TestCase("lerpSpeed")]
        [TestCase("microExpressionsEnabled")]
        [TestCase("moodDriftEnabled")]
        [TestCase("maxSimultaneousEmotions")]
        [TestCase("contagionEnabled")]
        [TestCase("baselineEmotionLabel")]
        [TestCase("baselineIntensity")]
        public void PersonalityFields_AllHaveATableEntry(string field) =>
            Assert.IsTrue(EmotionConfigLabels.HasOverride(field));

        [Test]
        public void ForField_FallsBackToTheNicifiedName() =>
            Assert.AreEqual(ObjectNames.NicifyVariableName("unlistedSetting"),
                EmotionConfigLabels.ForField("unlistedSetting"));
    }
}
