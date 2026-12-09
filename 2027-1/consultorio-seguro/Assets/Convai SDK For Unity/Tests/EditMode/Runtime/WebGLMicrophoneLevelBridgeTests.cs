using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of the WebGL microphone level bridge exports
    ///     (<c>Tests/EditMode/WebGL~/livekit-bridge-microphone-level.test.js</c>) against a fake Web Audio stack.
    ///     See <see cref="WebGLNodeTest" />.
    /// </summary>
    internal sealed class WebGLMicrophoneLevelBridgeTests
    {
        [Test]
        public void TheBridgeMeasuresTheNewestWindowOfTheCurrentMicrophoneTrack() =>
            WebGLNodeTest.Run("livekit-bridge-microphone-level.test.js");
    }
}
