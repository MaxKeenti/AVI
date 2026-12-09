using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of what a text-only session's microphone release relies on in the bundled
    ///     LiveKit web client: muting leaves the browser capturing, and unpublishing with stop ends it.
    /// </summary>
    /// <remarks>
    ///     <c>livekit-client.jspre</c> only executes in a WebGL player, so the test is JavaScript
    ///     (<c>Tests/EditMode/WebGL~/livekit-client-microphone-release.test.js</c>) run under Node.js against
    ///     the bundle itself with a fake capture track. It does not run the C# that makes the calls; that
    ///     order is tested in <c>WebGLTransportMicrophoneReleaseTests</c>.
    /// </remarks>
    internal sealed class WebGLMicrophoneReleaseLibraryTests
    {
        [Test]
        public void UnpublishingWithStopEndsTheCaptureThatMutingLeavesLive() =>
            WebGLNodeTest.RunAgainst("livekit-client.jspre", "livekit-client-microphone-release.test.js");
    }
}
