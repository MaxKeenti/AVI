using Convai.Editor.UI;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiModeEditorWindowTests
    {
        private enum TestMode { A, B, C }
        [TestCase(1, 3, 1)]
        [TestCase(3, 3, 0)]
        [TestCase(-1, 3, 0)]
        public void ShownModeIndex_KeepsVisibleModesAndFallsBackForHiddenModes(int selected, int count, int expected) =>
            Assert.That(ConvaiModeEditorWindow<TestMode>.ShownModeIndex(selected, count), Is.EqualTo(expected));
    }
}
