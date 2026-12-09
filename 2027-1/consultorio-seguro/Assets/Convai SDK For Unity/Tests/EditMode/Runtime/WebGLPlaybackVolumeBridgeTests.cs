using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of the WebGL playback volume bridge export
    ///     (<c>Tests/EditMode/WebGL~/livekit-bridge-playback-volume.test.js</c>). See
    ///     <see cref="WebGLNodeTest" />.
    /// </summary>
    internal sealed class WebGLPlaybackVolumeBridgeTests
    {
        [Test]
        public void TheBridgeSetsTheVolumeTheBargeInEnvelopeScalesAndRestoresTo() =>
            WebGLNodeTest.Run("livekit-bridge-playback-volume.test.js");
    }
}
