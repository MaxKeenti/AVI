using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of what a cancelled WebGL canvas publication relies on in the bundled
    ///     LiveKit web client: the browser still publishes the track, and unpublishing by its capture track
    ///     takes it out of the room.
    /// </summary>
    /// <remarks>
    ///     <c>livekit-client.jspre</c> only executes in a WebGL player, so the test is JavaScript
    ///     (<c>Tests/EditMode/WebGL~/livekit-client-cancelled-publish.test.js</c>) run under Node.js against
    ///     the bundle itself with a fake capture track and a fake engine. It does not run the C# that makes the
    ///     calls; that wait is tested in <c>WebGLPublishWaitTests</c>.
    /// </remarks>
    internal sealed class WebGLCancelledPublishLibraryTests
    {
        [Test]
        public void ATrackPublishedAfterItsCaptureStopped_StaysPublished_UntilItIsUnpublishedByItsCaptureTrack() =>
            WebGLNodeTest.RunAgainst("livekit-client.jspre", "livekit-client-cancelled-publish.test.js");
    }
}
