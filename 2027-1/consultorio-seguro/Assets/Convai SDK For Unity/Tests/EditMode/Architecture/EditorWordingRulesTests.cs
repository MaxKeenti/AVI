using System.Collections.Generic;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    public class EditorWordingRulesTests
    {
        [TestCase("Settings unavailable", "'unavailable' is not capitalised")]
        [TestCase("Minimum local relevance (%)", "'local' is not capitalised")]
        [TestCase("NEEDS WORK", "all capitals")]
        [TestCase("No suggestions match this search.", "full stop")]
        [TestCase("Variant Crossfade Seconds", "write the suffix (s)")]
        [TestCase("Timeout (Seconds)", "write the suffix (s)")]
        public void TitleCase_RejectsIncorrectLabels(string text, string reason) =>
            Assert.That(EditorWordingRules.TitleCaseProblem(text), Does.Contain(reason));

        [TestCase("Ready Timeout (s)")]
        [TestCase("Read-Only — Part Of The Convai SDK")]
        [TestCase("\0 to Fix")]
        [TestCase("Nothing to Fix")]
        [TestCase("Prepare iOS For Recording")]
        [TestCase("Seconds")]
        [TestCase("Fade In Seconds Override")]
        public void TitleCase_AcceptsLabelsWithUnitsNamesAndCounts(string text) =>
            Assert.That(EditorWordingRules.TitleCaseProblem(text), Is.Null);

        private static readonly HashSet<string> ProperNouns = new() { "Convai Character", "Convai", "NavMesh" };

        [TestCase("Generated Content Record", "capitalised")]
        [TestCase("Teach your Convai Character what it can do.", "full stop")]
        public void SentenceCase_RejectsHeadlinesAndFullStops(string text, string reason) =>
            Assert.That(EditorWordingRules.SentenceCaseProblem(text, ProperNouns, 0), Does.Contain(reason));

        [TestCase("Teach your Convai Character what it can do")]
        [TestCase("Presets swapped by ID")]
        [TestCase("Eye & head contact")]
        [TestCase("Turn scene objects into reviewed Convai world objects")]
        public void SentenceCase_AcceptsTitlesAcronymsAndNames(string text) =>
            Assert.That(EditorWordingRules.SentenceCaseProblem(text, ProperNouns, 0), Is.Null);

        [Test]
        public void SentenceCase_LimitsAnInspectorSubtitleToFiveWords()
        {
            Assert.That(EditorWordingRules.SentenceCaseProblem("Walks the character on a NavMesh", ProperNouns, 5), Does.Contain("6 words"));
            Assert.That(EditorWordingRules.SentenceCaseProblem("Walks on a NavMesh", ProperNouns, 5), Is.Null);
        }
    }
}
