using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Tracks;
using Convai.Tests.EditMode.Fixtures;
using Convai.Transport.WebGL;
using LiveKit;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     A WebGL player publishes a Unity texture by drawing its pixels into a hidden canvas of the page that
    ///     the video source owns. The page, the GPU readback and the frame loop are faked here; the player's
    ///     own run is what shows the pixels.
    /// </summary>
    [TestFixture]
    public class WebGLTextureCanvasVideoSourceTests
    {
        private const int FrameRate = 15;

        private sealed class FakeCaptureBridge : IWebGLCanvasCaptureBridge
        {
            public bool Refuses { get; set; }
            public List<(int FrameRate, string ElementId)> Captures { get; } = new();
            public List<MediaStreamTrack> StoppedTracks { get; } = new();

            public MediaStreamTrack CaptureVideoTrack(int targetFrameRate, string canvasElementId = null)
            {
                Captures.Add((targetFrameRate, canvasElementId));
                return Refuses ? null : CreateTrack();
            }

            public void StopVideoTrack(MediaStreamTrack track) => StoppedTracks.Add(track);
        }

        private sealed class FakeCanvasBridge : IWebGLTextureCanvasBridge
        {
            private int _nextHandle = 7;

            public bool GivesNoCanvas { get; set; }
            public bool RefusesPixels { get; set; }
            public List<(string ElementId, int Width, int Height)> Created { get; } = new();
            public List<(int Canvas, int Width, int Height)> Resized { get; } = new();
            public List<(int Canvas, byte Stamp, int Width, int Height)> Puts { get; } = new();
            public List<(int Canvas, int NativeTexture, int Width, int Height)> Draws { get; } = new();
            public List<int> Removed { get; } = new();
            public int LastHandle { get; private set; }

            public int CreateCanvas(string elementId, int width, int height)
            {
                Created.Add((elementId, width, height));
                if (GivesNoCanvas) return 0;

                LastHandle = _nextHandle++;
                return LastHandle;
            }

            public bool ResizeCanvas(int canvas, int width, int height)
            {
                Resized.Add((canvas, width, height));
                return true;
            }

            public bool PutPixels(int canvas, NativeArray<byte> pixels, int width, int height)
            {
                Puts.Add((canvas, pixels[0], width, height));
                return !RefusesPixels;
            }

            public bool DrawTexture(int canvas, int nativeTexture, int width, int height)
            {
                Draws.Add((canvas, nativeTexture, width, height));
                return !RefusesPixels;
            }

            public void RemoveCanvas(int canvas) => Removed.Add(canvas);
        }

        // The GPU's side: a frame arrives when the test says so, in the order it was asked for.
        private sealed class FakeReadback : IWebGLTextureReadback
        {
            private readonly Queue<(byte Stamp, int Width, int Height, bool Arrived, bool Failed)> _requests = new();
            private readonly List<NativeArray<byte>> _pixels = new();
            private byte _nextStamp = 1;

            public bool IsSupported { get; set; } = true;

            // The page reads the frame out of the WebGL context itself: it is there at once, as a texture.
            public bool DeliversTexturesAtOnce { get; set; }
            public int Pending => _requests.Count;
            public int RequestCount { get; private set; }
            public int ClearCount { get; private set; }
            public int DisposeCount { get; private set; }

            public void Request(Texture texture)
            {
                RequestCount++;
                _requests.Enqueue((_nextStamp++, texture.width, texture.height, DeliversTexturesAtOnce, false));
            }

            public void Arrive(int count = int.MaxValue, bool failed = false)
            {
                var requests = _requests.ToArray();
                _requests.Clear();
                for (int i = 0; i < requests.Length; i++)
                {
                    var request = requests[i];
                    if (i < count) request = (request.Stamp, request.Width, request.Height, true, failed);
                    _requests.Enqueue(request);
                }
            }

            public bool TryTake(out WebGLTextureFrame frame)
            {
                frame = default;
                if (_requests.Count == 0 || !_requests.Peek().Arrived)
                    return false;

                var request = _requests.Dequeue();
                if (request.Failed)
                {
                    frame = WebGLTextureFrame.Lost;
                    return true;
                }

                if (DeliversTexturesAtOnce)
                {
                    frame = WebGLTextureFrame.FromNativeTexture(1000 + request.Stamp, request.Width, request.Height);
                    return true;
                }

                var pixels = new NativeArray<byte>(request.Width * request.Height * 4, Allocator.Persistent);
                pixels[0] = request.Stamp;
                _pixels.Add(pixels);
                frame = WebGLTextureFrame.FromPixels(pixels, request.Width, request.Height);
                return true;
            }

            public void Clear()
            {
                ClearCount++;
                _requests.Clear();
            }

            public void Dispose() => DisposeCount++;

            public void ReleasePixels()
            {
                foreach (NativeArray<byte> pixels in _pixels)
                    pixels.Dispose();
                _pixels.Clear();
            }
        }

        private sealed class FakeTicker : IWebGLFrameTicker
        {
            private Action _onFrame;

            public int StartCount { get; private set; }
            public int StopCount { get; private set; }

            // What a frame that was already on its way calls, after the ticking was stopped.
            public Action LastOnFrame { get; private set; }

            public IDisposable Start(Action onFrame)
            {
                StartCount++;
                _onFrame = onFrame;
                LastOnFrame = onFrame;
                return new Ticking(this);
            }

            public void Tick() => _onFrame?.Invoke();

            private sealed class Ticking : IDisposable
            {
                private readonly FakeTicker _ticker;

                public Ticking(FakeTicker ticker) => _ticker = ticker;

                public void Dispose()
                {
                    _ticker.StopCount++;
                    _ticker._onFrame = null;
                }
            }
        }

        private FakeCaptureBridge _capture;
        private FakeCanvasBridge _canvas;
        private FakeReadback _readback;
        private FakeTicker _ticker;
        private TestLogSink _log;
        private RenderTexture _texture;
        private RenderTexture _largerTexture;
        private float _now;

        [SetUp]
        public void SetUp()
        {
            _capture = new FakeCaptureBridge();
            _canvas = new FakeCanvasBridge();
            _readback = new FakeReadback();
            _ticker = new FakeTicker();
            _log = new TestLogSink();
            ConvaiLogger.RegisterSink(_log);
            // Never created on the GPU: only their size is read.
            _texture = new RenderTexture(8, 4, 0, RenderTextureFormat.ARGB32);
            _largerTexture = new RenderTexture(16, 8, 0, RenderTextureFormat.ARGB32);
            _now = 100f;
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiLogger.UnregisterSink(_log);
            _readback.ReleasePixels();
            UnityEngine.Object.DestroyImmediate(_texture);
            UnityEngine.Object.DestroyImmediate(_largerTexture);
        }

        private WebGLTextureCanvasVideoSource CreateSource() =>
            new(_capture, _canvas, _readback, _ticker, _texture, "vision", () => _now) { TargetFrameRate = FrameRate };

        // Rendered frames at 60 a second.
        private void RunFrames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _now += 1f / 60f;
                _ticker.Tick();
            }
        }

        [Test]
        public void StartCapture_MakesACanvasOfTheTexturesSize_AndCapturesThatElementAtTheFrameRate()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();

            source.StartCapture();

            Assert.That(_canvas.Created, Has.Count.EqualTo(1));
            Assert.That((_canvas.Created[0].Width, _canvas.Created[0].Height), Is.EqualTo((8, 4)));
            Assert.That(_canvas.Created[0].ElementId, Does.StartWith("convai-vision-canvas-"));
            Assert.That(_capture.Captures, Is.EqualTo(new[] { (FrameRate, _canvas.Created[0].ElementId) }),
                "the canvas this source made is the one that is captured, and nothing else");
            Assert.That(source.CanvasElementId, Is.EqualTo(_canvas.Created[0].ElementId));
            Assert.That(source.IsCapturing, Is.True);
            Assert.That(source.MediaStreamTrack, Is.Not.Null);
            Assert.That((source.Width, source.Height), Is.EqualTo((8, 4)));
            Assert.That(_ticker.StartCount, Is.EqualTo(1));
            source.Dispose();
        }

        [Test]
        public void TwoSources_NameDifferentCanvasElements()
        {
            WebGLTextureCanvasVideoSource first = CreateSource();
            WebGLTextureCanvasVideoSource second = CreateSource();

            first.StartCapture();
            second.StartCapture();

            Assert.That(second.CanvasElementId, Is.Not.EqualTo(first.CanvasElementId));
            first.Dispose();
            second.Dispose();
        }

        [Test]
        public void StartCapture_WithoutAsyncReadback_Throws_SaysWhatToDo_AndTouchesNoPage()
        {
            _readback.IsSupported = false;
            WebGLTextureCanvasVideoSource source = CreateSource();

            var exception = Assert.Throws<InvalidOperationException>(() => source.StartCapture());

            Assert.That(exception.Message, Does.Contain("supportsAsyncGPUReadback").And.Contain("Game View")
                .And.Contain("SetWebGLPublishSource(VisionWebGLPublishSource.GameView)"),
                "why, and both ways out: the inspector's and the one from code");
            Assert.That(_canvas.Created, Is.Empty);
            Assert.That(_capture.Captures, Is.Empty);
            Assert.That(source.IsCapturing, Is.False);
            source.Dispose();
        }

        [Test]
        public void StartCapture_WhenThePageGivesNoCanvas_Throws_AndCapturesNothing()
        {
            _canvas.GivesNoCanvas = true;
            WebGLTextureCanvasVideoSource source = CreateSource();

            var exception = Assert.Throws<InvalidOperationException>(() => source.StartCapture());

            Assert.That(exception.Message, Does.Contain("8x4"));
            Assert.That(_capture.Captures, Is.Empty);
            Assert.That(_ticker.StartCount, Is.Zero);
            Assert.That(source.IsCapturing, Is.False);
            source.Dispose();
        }

        [Test]
        public void StartCapture_WhenTheCanvasCannotBeCaptured_Throws_AndRemovesTheCanvasItMade()
        {
            _capture.Refuses = true;
            WebGLTextureCanvasVideoSource source = CreateSource();

            Assert.Throws<InvalidOperationException>(() => source.StartCapture());

            Assert.That(_canvas.Removed, Is.EqualTo(new[] { _canvas.LastHandle }));
            Assert.That(_ticker.StartCount, Is.Zero);
            Assert.That(source.IsCapturing, Is.False);
            Assert.That(source.CanvasElementId, Is.Null);
            source.Dispose();
            Assert.That(_canvas.Removed, Has.Count.EqualTo(1), "and not a second time");
        }

        [Test]
        public void StopCapture_StopsTicking_StopsTheTrack_AndRemovesTheCanvas_Once()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            MediaStreamTrack track = source.MediaStreamTrack;

            source.StopCapture();
            source.StopCapture();
            source.Dispose();

            Assert.That(_ticker.StopCount, Is.EqualTo(1));
            Assert.That(_capture.StoppedTracks, Is.EqualTo(new[] { track }));
            Assert.That(_canvas.Removed, Is.EqualTo(new[] { _canvas.LastHandle }));
            Assert.That(source.IsCapturing, Is.False);
            Assert.That(source.MediaStreamTrack, Is.Null);
            Assert.That(_readback.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void ASourceThatWasStopped_CapturesAgain_WithACanvasOfItsOwn()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            string firstElement = source.CanvasElementId;
            source.StopCapture();

            source.StartCapture();

            Assert.That(_canvas.Created, Has.Count.EqualTo(2));
            Assert.That(source.CanvasElementId, Is.Not.EqualTo(firstElement));
            Assert.That(_ticker.StartCount, Is.EqualTo(2));
            source.Dispose();
            Assert.That(_canvas.Removed, Has.Count.EqualTo(2));
        }

        [Test]
        public void WhileCapturing_OneFrameIsAskedForPerFrameInterval_NotPerRenderedFrame()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();

            for (int i = 0; i < 120; i++)
            {
                RunFrames(1);
                _readback.Arrive();
            }

            Assert.That(_readback.RequestCount, Is.InRange(2 * FrameRate - 1, 2 * FrameRate + 1),
                "two seconds of rendered frames at 60 a second");
            source.Dispose();
        }

        [Test]
        public void NoMoreThanFourFrames_AreOnTheirWayBackAtOnce()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();

            RunFrames(120);

            Assert.That(_readback.RequestCount, Is.EqualTo(WebGLTextureCanvasVideoSource.MaxReadbacksInFlight));
            Assert.That(WebGLTextureCanvasVideoSource.MaxReadbacksInFlight, Is.EqualTo(4));

            _readback.Arrive(1);
            RunFrames(8);

            Assert.That(_readback.RequestCount, Is.EqualTo(5), "a frame that arrived makes room for the next");
            source.Dispose();
        }

        [Test]
        public void ArrivedFrames_AreDrawnIntoTheSourcesCanvas_InTheOrderTheyWereAskedFor()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            RunFrames(12);
            Assert.That(_readback.Pending, Is.GreaterThanOrEqualTo(2));

            _readback.Arrive(2);
            RunFrames(1);

            Assert.That(_canvas.Puts, Is.EqualTo(new[]
            {
                (_canvas.LastHandle, (byte)1, 8, 4),
                (_canvas.LastHandle, (byte)2, 8, 4)
            }));
            source.Dispose();
        }

        [Test]
        public void AFrameThatNeedsNoWaiting_IsDrawnInTheFrameThatAskedForIt_StraightFromItsTexture()
        {
            _readback.DeliversTexturesAtOnce = true;
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();

            RunFrames(1);

            Assert.That(_canvas.Draws, Is.EqualTo(new[] { (_canvas.LastHandle, 1001, 8, 4) }),
                "asked for and drawn in one frame: the page reads the texture itself");
            Assert.That(_canvas.Puts, Is.Empty, "no pixels were handed over");
            Assert.That(_readback.Pending, Is.Zero);

            for (int i = 0; i < 119; i++) RunFrames(1);

            Assert.That(_canvas.Draws.Count, Is.InRange(2 * FrameRate - 1, 2 * FrameRate + 1),
                "two seconds of rendered frames at 60 a second");
            Assert.That(_canvas.Draws.Select(draw => draw.NativeTexture), Is.Ordered);
            source.Dispose();
        }

        [Test]
        public void ATextureThePageCannotRead_IsReportedAsALostFrame()
        {
            _readback.DeliversTexturesAtOnce = true;
            _canvas.RefusesPixels = true;
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();

            RunFrames(30);

            Assert.That(_canvas.Draws, Is.Not.Empty);
            Assert.That(LostFrameWarnings(), Is.EqualTo(1));
            source.Dispose();
        }

        [Test]
        public void AFrameStillOnItsWayBack_WhenCaptureStops_IsForgotten_AndNeverDrawn()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            RunFrames(8);
            Assert.That(_readback.Pending, Is.GreaterThan(0));

            source.StopCapture();

            Assert.That(_readback.ClearCount, Is.EqualTo(1));
            Assert.That(_readback.Pending, Is.Zero);

            // A readback that kept its frames, and a tick that was already under way.
            _readback.Request(_texture);
            _readback.Arrive();
            _ticker.LastOnFrame();

            Assert.That(_canvas.Puts, Is.Empty, "the canvas is gone: nothing is drawn after the stop");
            source.Dispose();
        }

        [Test]
        public void WhenTheTextureChangesItsSize_TheCanvasFollows_AndAFrameOfTheOldSizeIsNotDrawn()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            RunFrames(1);
            Assert.That(_readback.Pending, Is.EqualTo(1), "a frame of 8x4 is on its way");

            source.SetTexture(_largerTexture);
            RunFrames(6);

            Assert.That(_canvas.Resized, Is.EqualTo(new[] { (_canvas.LastHandle, 16, 8) }));
            Assert.That((source.Width, source.Height), Is.EqualTo((16, 8)));

            _readback.Arrive();
            RunFrames(1);

            Assert.That(_canvas.Puts.Select(put => (put.Width, put.Height)), Is.EqualTo(new[] { (16, 8) }),
                "the 8x4 frame has no canvas of its size any more");
            Assert.That(_canvas.Created, Has.Count.EqualTo(1), "the same canvas, so the same track");
            source.Dispose();
        }

        [Test]
        public void FramesThatCannotBeDrawn_AreReportedOnce_AndAgainOnlyAfterOneThatCould()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();

            RunFrames(12);
            _readback.Arrive(failed: true);
            RunFrames(12);
            _readback.Arrive(failed: true);
            RunFrames(1);
            Assert.That(LostFrameWarnings(), Is.EqualTo(1), "the GPU delivered none of several frames: one warning");

            RunFrames(12);
            _readback.Arrive();
            RunFrames(1);
            Assert.That(_canvas.Puts, Is.Not.Empty);

            _canvas.RefusesPixels = true;
            RunFrames(12);
            _readback.Arrive();
            RunFrames(1);
            Assert.That(LostFrameWarnings(), Is.EqualTo(2), "the page refused the pixels after a frame that was drawn");
            source.Dispose();
        }

        [Test]
        public void ADestroyedTexture_AsksForNoFrames_AndStartingWithOneThrows()
        {
            WebGLTextureCanvasVideoSource source = CreateSource();
            source.StartCapture();
            UnityEngine.Object.DestroyImmediate(_texture);

            RunFrames(30);

            Assert.That(_readback.RequestCount, Is.Zero);
            Assert.That((source.Width, source.Height), Is.EqualTo((0, 0)));
            source.StopCapture();
            Assert.Throws<InvalidOperationException>(() => source.StartCapture());
            source.Dispose();
        }

        [Test]
        public void Factory_CreateFromRenderTexture_MakesASourceThatDrawsTheTextureIntoItsOwnCanvas()
        {
            var factory = new WebGLVideoSourceFactory(_capture, _canvas, () => _readback, _ticker);

            IVideoSource source = factory.CreateFromRenderTexture(_texture, "vision");

            Assert.That(source, Is.InstanceOf<WebGLTextureCanvasVideoSource>());
            Assert.That(source, Is.InstanceOf<ITextureVideoSource>(), "so the publish frame rate reaches it");
            Assert.That(source, Is.InstanceOf<IWebGLMediaStreamTrackSource>(), "so the participant can publish its track");
            Assert.That(source.Name, Is.EqualTo("vision"));
            Assert.That(((ITextureVideoSource)source).SourceTexture, Is.SameAs(_texture));
            Assert.That(source.IsCapturing, Is.False);
            Assert.That(_canvas.Created, Is.Empty, "nothing is added to the page before capture starts");
            source.Dispose();
        }

        [Test]
        public void Factory_CreateFromRenderTexture_OnADeviceThatCannotReadATextureBack_Refuses_AndKeepsNothing()
        {
            _readback.IsSupported = false;
            var factory = new WebGLVideoSourceFactory(_capture, _canvas, () => _readback, _ticker);

            // Refused before a source exists: the publisher reports this in one line, not as a failed capture.
            var exception = Assert.Throws<NotSupportedException>(() => factory.CreateFromRenderTexture(_texture, "vision"));

            Assert.That(exception.Message, Is.EqualTo(WebGLTextureCanvasVideoSource.UnsupportedDeviceMessage()));
            Assert.That(exception.Message, Does.Contain("Game View"));
            Assert.That(_readback.DisposeCount, Is.EqualTo(1));
            Assert.That(_canvas.Created, Is.Empty);
        }

        [Test]
        public void Factory_CreateFromRenderTexture_WithoutATexture_Throws()
        {
            var factory = new WebGLVideoSourceFactory(_capture, _canvas, () => _readback, _ticker);

            Assert.Throws<ArgumentNullException>(() => factory.CreateFromRenderTexture(null));
        }

        [Test]
        public void TheSourceOfAPageOrUnityCanvas_HasTheSameTrackContract()
        {
            Assert.That(typeof(IWebGLMediaStreamTrackSource).IsAssignableFrom(typeof(WebGLCanvasVideoSource)), Is.True);
        }

        private int LostFrameWarnings() => _log.Entries.Count(entry =>
            entry.Level == Convai.Domain.Logging.LogLevel.Warning && entry.Message.Contains("Could not read a frame"));

#pragma warning disable SYSLIB0050
        private static MediaStreamTrack CreateTrack() =>
            (MediaStreamTrack)FormatterServices.GetUninitializedObject(typeof(MediaStreamTrack));
#pragma warning restore SYSLIB0050
    }
}
