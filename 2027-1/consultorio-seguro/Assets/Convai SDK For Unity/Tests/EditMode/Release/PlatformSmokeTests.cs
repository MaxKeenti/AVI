using System.IO;
using Convai.Transport.Native;
using Convai.Transport.WebGL;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Release
{
    [Category("Release")]
    public sealed class PlatformSmokeTests
    {
        [Test]
        public void NativeTransportProvider_DoesNotRequireUserGestureForAudio()
        {
            Assert.IsFalse(NativeTransportProvider.Instance.Capabilities.RequiresUserGestureForAudio);
        }

        [Test]
        public void WebGLTransportProvider_RequiresUserGestureForAudio()
        {
            Assert.IsTrue(WebGLTransportProvider.Instance.Capabilities.RequiresUserGestureForAudio);
        }

        [Test]
        public void WebGLBridge_DoesNotReferenceBuildTimeLibraryObjectAtRuntime()
        {
            string bridgePath =
                Convai.Editor.ConvaiSdkLocation.AssetRoot + "Plugins/client-sdk-unity-web/Runtime/Plugins/livekit-bridge.jslib";
            string bridgeSource = File.ReadAllText(bridgePath);

            Assert.That(
                bridgeSource,
                Does.Not.Contain("NativeLib."),
                "Emscripten discards the NativeLib object after merging the .jslib; runtime code must call emitted functions.");
        }
    }
}
