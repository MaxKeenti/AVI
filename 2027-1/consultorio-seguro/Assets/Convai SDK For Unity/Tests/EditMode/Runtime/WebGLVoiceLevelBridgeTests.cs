using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of the WebGL voice level bridge export
    ///     (<c>Tests/EditMode/WebGL~/livekit-bridge-voice-level.test.js</c>). See
    ///     <see cref="WebGLNodeTest" />.
    /// </summary>
    internal sealed class WebGLVoiceLevelBridgeTests
    {
        [Test]
        public void TheBridgeMeasuresTheNewestWindowOfTheVoiceAtTheGainItPlays() =>
            WebGLNodeTest.Run("livekit-bridge-voice-level.test.js");
    }
}
