using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Editor;
using NUnit.Framework;

namespace Convai.Tests.EditMode.BodyAnimation
{
    public sealed class ConvaiBodyAnimationLiveLayoutTests
    {
        [TestCase(0f, 1)]
        [TestCase(133f, 1)]
        [TestCase(265f, 1)]
        [TestCase(266f, 2)]
        [TestCase(599f, 4)]
        [TestCase(661f, 4)]
        [TestCase(662f, 5)]
        [TestCase(1000f, 5)]
        public void StateColumns_RespectCellWidthsAndCollapsedMargins(float bodyWidth, int expected)
        {
            Assert.That(ConvaiBodyAnimationEditorWindow.StateColumnCount(bodyWidth, 2f, 2f), Is.EqualTo(expected));
        }

        [Test]
        public void DefaultWindow_WrapsFiveCellsAfterAccountingForPaneGuttersAndSection()
        {
            float column = ConvaiEditorFrame.BodyColumnWidth(900f - 221f, ConvaiModeBodyLayout.Readable, 15f);
            float body = ConvaiEditorSections.BodyWidth(column);

            Assert.That(ConvaiBodyAnimationEditorWindow.StateColumnCount(body, 2f, 2f), Is.EqualTo(4));
            Assert.That(ConvaiBodyAnimationEditorWindow.StateColumnCount(650f, 0f, 0f), Is.EqualTo(5));
        }
    }
}
