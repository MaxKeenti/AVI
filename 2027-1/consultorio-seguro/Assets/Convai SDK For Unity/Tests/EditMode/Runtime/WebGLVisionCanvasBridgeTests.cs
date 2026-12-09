using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of the canvas that a WebGL player draws a published texture into
    ///     (<c>Tests/EditMode/WebGL~/convai-vision-canvas.test.js</c>) against a fake document.
    ///     See <see cref="WebGLNodeTest" />.
    /// </summary>
    internal sealed class WebGLVisionCanvasBridgeTests
    {
        [Test]
        public void TheCanvasIsHiddenAndOpaque_TakesFramesOfItsOwnSize_AndIsRemoved() =>
            WebGLNodeTest.RunAgainst("convai-vision-canvas.jslib", "convai-vision-canvas.test.js");
    }
}
