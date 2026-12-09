using System;
using Convai.Editor.UI;
using Convai.Runtime.Components;
using Convai.Modules.Gaze.Components;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiEditorVocabularyTests
    {
        [TestCase(-3, "Nothing to Fix")]
        [TestCase(0, "Nothing to Fix")]
        [TestCase(1, "1 to Fix")]
        [TestCase(12, "12 to Fix")]
        public void ToFix_SaysACountOfProblemsOneWay(int count, string expected) =>
            Assert.AreEqual(expected, ConvaiEditorChips.ToFix(count));

        [Test]
        public void InText_ReadsAMenuPathTheWayASentenceNamesIt()
        {
            Assert.AreEqual("Convai > Home", ConvaiEditorMenu.InText(ConvaiEditorMenu.Home));
            Assert.AreEqual("GameObject > Convai > Add Required Components", ConvaiEditorMenu.InText(ConvaiEditorMenu.AddRequiredComponents));
            Assert.AreEqual("Convai > Platform Support > Download Native Libraries (All Platforms)",
                ConvaiEditorMenu.InText(ConvaiEditorMenu.DownloadNativeLibrariesAllPlatforms));
        }

        [Test]
        public void AddComponentPath_ReadsTheComponentsOwnMenu()
        {
            Assert.AreEqual("Add Component > Convai > Convai Character", ConvaiEditorMenu.AddComponentPath(typeof(ConvaiCharacter)));
            Assert.AreEqual("Add Component > Convai > Embodiment > Gaze", ConvaiEditorMenu.AddComponentPath(typeof(ConvaiGazeController)));
            Assert.Throws<ArgumentException>(() => ConvaiEditorMenu.AddComponentPath(typeof(Unlisted)));
        }

        private sealed class Unlisted : MonoBehaviour { }

        [Test]
        public void SettingsPage_IsTheOneNameOfTheSettingsPage()
        {
            Assert.AreEqual("Project Settings > Convai SDK", ConvaiEditorMenu.SettingsPage);
            Assert.AreEqual("Project Settings > Convai SDK > Credentials", ConvaiEditorMenu.SettingsPageCredentials);
        }

        [TestCase("Talk Fade In Seconds", "Talk Fade In (s)")]
        [TestCase("Max Distance Meters", "Max Distance (m)")]
        [TestCase("Cone Angle Degrees", "Cone Angle (°)")]
        [TestCase("Max Dilation Percent", "Max Dilation (%)")]
        [TestCase("Start Wait Timeout Ms", "Start Wait Timeout (ms)")]
        [TestCase("Image Size Pixels", "Image Size (px)")]
        [TestCase("Distance Metres", "Distance (m)")]
        [TestCase("Seconds", "Seconds")]
        [TestCase("Fade In Seconds Override", "Fade In Seconds Override")]
        [TestCase("Walk Speed", "Walk Speed")]
        [TestCase("Ready Timeout (s)", "Ready Timeout (s)")]
        public void WithUnitSuffix_ChangesOnlyATrailingUnitWord(string input, string expected) =>
            Assert.AreEqual(expected, ConvaiEditorUnits.WithUnitSuffix(input));

        [Test]
        public void EverySuffix_IsShortAndInParentheses()
        {
            foreach (string suffix in ConvaiEditorUnits.Suffixes)
                StringAssert.IsMatch(@"^\([^ ()]{1,3}\)$", suffix);
        }
    }
}
