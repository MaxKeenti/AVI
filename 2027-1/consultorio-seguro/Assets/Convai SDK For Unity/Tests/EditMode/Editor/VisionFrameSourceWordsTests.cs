using System;
using System.Text.RegularExpressions;
using Convai.Editor.Vision;
using Convai.Runtime.Vision.Sources;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public class VisionFrameSourceWordsTests
    {
        [Test]
        public void EveryState_HasATitleCaseWord()
        {
            foreach (VisionSourceState state in Enum.GetValues(typeof(VisionSourceState)))
                AssertReadable(ConvaiVisionBaseEditor.StateWord(state));
            Assert.AreEqual("Awaiting Permission", ConvaiVisionBaseEditor.StateWord(VisionSourceState.AwaitingPermission));
        }

        [Test]
        public void EveryErrorKind_HasATitleCaseWord()
        {
            foreach (VisionSourceErrorKind kind in Enum.GetValues(typeof(VisionSourceErrorKind)))
                AssertReadable(ConvaiVisionBaseEditor.ErrorWord(kind));
            Assert.AreEqual("Timed Out", ConvaiVisionBaseEditor.ErrorWord(VisionSourceErrorKind.Timeout));
            Assert.AreEqual("Permission Denied", ConvaiVisionBaseEditor.ErrorWord(VisionSourceErrorKind.PermissionDenied));
        }

        private static void AssertReadable(string word)
        {
            Assert.IsNotEmpty(word);
            Assert.IsTrue(char.IsUpper(word[0]));
            Assert.IsFalse(Regex.IsMatch(word, "[a-z][A-Z]"), word);
        }
    }
}
