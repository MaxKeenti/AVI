using Convai.Editor.UI;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Presentation
{
    internal class ConvaiEditorBodyColumnTests
    {
        [TestCase(200f, 160f)]
        [TestCase(500f, 225f)]
        [TestCase(1000f, 300f)]
        public void LabelColumnWidth_ClampsAndScales(float column, float expected) =>
            Assert.That(ConvaiEditorFrame.LabelColumnWidth(column), Is.EqualTo(expected));

        [TestCase(1000f, ConvaiModeBodyLayout.Readable, 15f, 760f)]
        [TestCase(1000f, ConvaiModeBodyLayout.FullWidth, 15f, 957f)]
        [TestCase(900f, ConvaiModeBodyLayout.Panes, 15f, 900f)]
        [TestCase(10f, ConvaiModeBodyLayout.Readable, 15f, 0f)]
        public void BodyColumnWidth_ReservesTheCorrectSpace(float area, ConvaiModeBodyLayout layout,
            float scrollbar, float expected) =>
            Assert.That(ConvaiEditorFrame.BodyColumnWidth(area, layout, scrollbar), Is.EqualTo(expected));
    }
}
