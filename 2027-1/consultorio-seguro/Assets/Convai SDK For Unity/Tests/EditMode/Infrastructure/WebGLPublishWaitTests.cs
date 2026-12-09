using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Convai.Transport.WebGL;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     A cancelled WebGL publication goes on in the browser, so the track it ends with must be unpublished
    ///     and must never reach the caller that gave up on it.
    /// </summary>
    /// <remarks>
    ///     This is the wait <c>WebGLLocalParticipant</c> runs for a canvas track, with the browser's promise and
    ///     the room replaced by the test. What the bundled LiveKit client does with such a publication is tested
    ///     in <c>WebGLCancelledPublishLibraryTests</c>.
    /// </remarks>
    [TestFixture]
    public sealed class WebGLPublishWaitTests
    {
        private CancellationTokenSource _cts;
        private bool? _outcome;
        private List<bool> _settled;
        private int _cancelledCalls;
        private int _retiredPublications;
        private IEnumerator _wait;

        [SetUp]
        public void SetUp()
        {
            _cts = new CancellationTokenSource();
            _outcome = null;
            _settled = new List<bool>();
            _cancelledCalls = 0;
            _retiredPublications = 0;
            _wait = WebGLPublishWait.Run(
                () => _outcome,
                _cts.Token,
                published => _settled.Add(published),
                () => _cancelledCalls++,
                () => _retiredPublications++);
        }

        [TearDown]
        public void TearDown() => _cts.Dispose();

        // One frame of the player loop; false once the wait has ended.
        private bool Frame() => _wait.MoveNext();

        [Test]
        public void APublicationTheBrowserCompletes_IsHandedToTheCaller_AndLeftPublished()
        {
            Assert.That(Frame(), Is.True, "the browser is still publishing");
            Assert.That(Frame(), Is.True);
            Assert.That(_settled, Is.Empty, "nothing to hand over yet");

            _outcome = true;

            Assert.That(Frame(), Is.False);
            Assert.That(_settled, Is.EqualTo(new[] { true }), "handed over once, as published");
            Assert.That(_cancelledCalls, Is.Zero);
            Assert.That(_retiredPublications, Is.Zero, "the caller owns the track");
        }

        [Test]
        public void APublicationTheBrowserRefuses_IsReportedToTheCaller_WithNothingToUnpublish()
        {
            Frame();
            _outcome = false;

            Assert.That(Frame(), Is.False);
            Assert.That(_settled, Is.EqualTo(new[] { false }), "reported once, as refused");
            Assert.That(_cancelledCalls, Is.Zero);
            Assert.That(_retiredPublications, Is.Zero);
        }

        [Test]
        public void ACancelledCaller_IsAnsweredAtOnce_AndTheWaitGoesOn()
        {
            Frame();
            _cts.Cancel();

            Assert.That(Frame(), Is.True, "the browser is still publishing, so the wait is not over");
            Assert.That(_cancelledCalls, Is.EqualTo(1), "the caller is not kept waiting for the browser");

            Assert.That(Frame(), Is.True);
            Assert.That(Frame(), Is.True);
            Assert.That(_cancelledCalls, Is.EqualTo(1), "answered once");
            Assert.That(_retiredPublications, Is.Zero, "nothing is published yet");
        }

        [Test]
        public void ATrackTheBrowserPublishesAfterTheCallerCancelled_IsUnpublished_AndNeverHandedToTheCaller()
        {
            Frame();
            _cts.Cancel();
            Frame();
            Frame();

            _outcome = true;

            Assert.That(Frame(), Is.False);
            Assert.That(_retiredPublications, Is.EqualTo(1), "no one else would unpublish it");
            Assert.That(_settled, Is.Empty, "the caller gave up: it gets no track and announces none");
            Assert.That(_cancelledCalls, Is.EqualTo(1));
        }

        [Test]
        public void APublicationTheBrowserRefusesAfterTheCallerCancelled_LeavesNothingToUnpublish()
        {
            Frame();
            _cts.Cancel();
            Frame();

            _outcome = false;

            Assert.That(Frame(), Is.False);
            Assert.That(_retiredPublications, Is.Zero);
            Assert.That(_settled, Is.Empty, "the caller was already answered");
        }

        [Test]
        public void APublicationThatCompletesOnThePollThatWouldFindTheCancel_IsTheCallers()
        {
            Frame();
            _cts.Cancel();
            _outcome = true;

            Assert.That(Frame(), Is.False);
            Assert.That(_settled, Is.EqualTo(new[] { true }), "the caller gets its track and unpublishes it itself");
            Assert.That(_cancelledCalls, Is.Zero);
            Assert.That(_retiredPublications, Is.Zero);
        }
    }
}
