using System;
using System.Runtime.Serialization;
using Convai.Transport.WebGL;
using LiveKit;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class WebGLCanvasVideoSourceTests
    {
        private sealed class TestCanvasCaptureBridge : IWebGLCanvasCaptureBridge
        {
            public MediaStreamTrack TrackToReturn { get; set; }
            public int CaptureCallCount { get; private set; }
            public int StopCallCount { get; private set; }
            public MediaStreamTrack LastStoppedTrack { get; private set; }

            public string LastCanvasElementId { get; private set; }

            public MediaStreamTrack CaptureVideoTrack(int targetFrameRate, string canvasElementId = null)
            {
                CaptureCallCount++;
                LastCanvasElementId = canvasElementId;
                return TrackToReturn;
            }

            public void StopVideoTrack(MediaStreamTrack track)
            {
                StopCallCount++;
                LastStoppedTrack = track;
            }
        }

        [Test]
        public void StartCapture_WhenBridgeReturnsTrack_BeginsCapturing()
        {
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = CreateTrack() };
            WebGLCanvasVideoSource source = new(bridge, 15, "webgl-scene");

            source.StartCapture();

            Assert.IsTrue(source.IsCapturing);
            Assert.AreEqual(1, bridge.CaptureCallCount);
            Assert.That(source.MediaStreamTrack, Is.Not.Null);
            source.Dispose();
        }

        [Test]
        public void StopCapture_WhenCapturing_StopsBridgeTrack()
        {
            MediaStreamTrack track = CreateTrack();
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = track };
            WebGLCanvasVideoSource source = new(bridge, 15, "webgl-scene");
            source.StartCapture();

            source.StopCapture();

            Assert.IsFalse(source.IsCapturing);
            Assert.AreEqual(1, bridge.StopCallCount);
            Assert.AreSame(track, bridge.LastStoppedTrack);
            Assert.That(source.MediaStreamTrack, Is.Null);
            source.Dispose();
        }

        [Test]
        public void StartCapture_WhenBridgeReturnsNull_ThrowsClearError()
        {
            TestCanvasCaptureBridge bridge = new();
            WebGLCanvasVideoSource source = new(bridge, 15, "webgl-scene");

            var ex = Assert.Throws<InvalidOperationException>(() => source.StartCapture());

            Assert.That(ex.Message, Does.Contain("Unity WebGL canvas"));
            source.Dispose();
        }

        [Test]
        public void Dispose_WhenCapturing_StopsTrackOnce()
        {
            MediaStreamTrack track = CreateTrack();
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = track };
            WebGLCanvasVideoSource source = new(bridge, 15, "webgl-scene");
            source.StartCapture();

            source.Dispose();
            source.Dispose();

            Assert.AreEqual(1, bridge.StopCallCount);
            Assert.AreSame(track, bridge.LastStoppedTrack);
        }

        [Test]
        public void StartCapture_WithoutACanvasElement_CapturesTheUnityCanvas()
        {
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = CreateTrack() };
            WebGLCanvasVideoSource source = new(bridge, 15, "webgl-scene");

            source.StartCapture();

            Assert.That(bridge.LastCanvasElementId, Is.Null);
            Assert.That(source.Width, Is.GreaterThan(0), "the Unity canvas is the screen");
            source.Dispose();
        }

        [Test]
        public void StartCapture_ForACanvasElement_CapturesThatElement()
        {
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = CreateTrack() };
            WebGLCanvasVideoSource source = new(bridge, 15, "vision", "vision-canvas");

            source.StartCapture();

            Assert.IsTrue(source.IsCapturing);
            Assert.That(bridge.LastCanvasElementId, Is.EqualTo("vision-canvas"));
            Assert.That(source.Width, Is.Zero, "the page owns the element: its size is not known here");
            Assert.That(source.Height, Is.Zero);
            source.Dispose();
        }

        [Test]
        public void StartCapture_ForACanvasElementTheBridgeCannotCapture_NamesTheElement()
        {
            TestCanvasCaptureBridge bridge = new();
            WebGLCanvasVideoSource source = new(bridge, 15, "vision", "vision-canvas");

            var ex = Assert.Throws<InvalidOperationException>(() => source.StartCapture());

            Assert.That(ex.Message, Does.Contain("'vision-canvas'"));
            source.Dispose();
        }

        [Test]
        public void Factory_CreateFromCanvasElement_CapturesTheNamedElement()
        {
            TestCanvasCaptureBridge bridge = new() { TrackToReturn = CreateTrack() };
            var factory = new WebGLVideoSourceFactory(bridge);

            Convai.Runtime.Networking.Tracks.IVideoSource source = factory.CreateFromCanvasElement("vision-canvas", "vision", 12);
            source.StartCapture();

            Assert.That(source, Is.InstanceOf<WebGLCanvasVideoSource>());
            Assert.That(source.Name, Is.EqualTo("vision"));
            Assert.That(bridge.LastCanvasElementId, Is.EqualTo("vision-canvas"));
            source.Dispose();
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        public void Factory_CreateFromCanvasElement_WithoutAnId_Throws(string canvasElementId)
        {
            var factory = new WebGLVideoSourceFactory(new TestCanvasCaptureBridge());

            Assert.Throws<ArgumentException>(() => factory.CreateFromCanvasElement(canvasElementId));
        }

#pragma warning disable SYSLIB0050
        private static MediaStreamTrack CreateTrack() =>
            (MediaStreamTrack)FormatterServices.GetUninitializedObject(typeof(MediaStreamTrack));
#pragma warning restore SYSLIB0050
    }
}
