using System;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
using UnityEngine;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     Publishes a Unity texture from a WebGL player: its pixels are drawn into a hidden 2D canvas of the
    ///     page that this source owns, and the browser captures that canvas.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The canvas is made by <see cref="StartCapture" /> and removed by <see cref="StopCapture" />; while
    ///         the source captures, one frame is drawn at most every 1 / <see cref="TargetFrameRate" /> seconds,
    ///         at the start of a rendered frame. A browser cannot capture a texture, and a WebGL player has one
    ///         drawing context, so the pixels have to cross the CPU; how they do is the
    ///         <see cref="IWebGLTextureReadback" /> this source is given.
    ///     </para>
    ///     <para>
    ///         The texture is expected as <c>IVisionFrameSource.CurrentRenderTexture</c> documents it: its first
    ///         row is the picture's top row. Alpha is ignored, as a video encoder ignores it.
    ///     </para>
    /// </remarks>
    internal sealed class WebGLTextureCanvasVideoSource : ITextureVideoSource, IWebGLMediaStreamTrackSource
    {
        /// <summary>
        ///     Frames that may be on their way back from the GPU at once. An asynchronous readback arrives about
        ///     four rendered frames after it was asked for, so one at a time cannot keep 15 frames a second
        ///     (measured).
        /// </summary>
        internal const int MaxReadbacksInFlight = 4;

        private const string CanvasElementIdPrefix = "convai-vision-canvas-";

        private static int s_canvasCount;

        private readonly IWebGLCanvasCaptureBridge _captureBridge;
        private readonly IWebGLTextureCanvasBridge _canvasBridge;
        private readonly IWebGLTextureReadback _readback;
        private readonly IWebGLFrameTicker _ticker;
        private readonly Func<float> _clock;
        private int _targetFrameRate = 15;
        private int _canvas;
        private int _canvasWidth;
        private int _canvasHeight;
        private IDisposable _ticking;
        private float _nextRequestTime;
        private bool _reportedLostFrame;
        private bool _disposed;

        public WebGLTextureCanvasVideoSource(
            IWebGLCanvasCaptureBridge captureBridge,
            IWebGLTextureCanvasBridge canvasBridge,
            IWebGLTextureReadback readback,
            IWebGLFrameTicker ticker,
            Texture texture,
            string name = null,
            Func<float> clock = null)
        {
            _captureBridge = captureBridge ?? throw new ArgumentNullException(nameof(captureBridge));
            _canvasBridge = canvasBridge ?? throw new ArgumentNullException(nameof(canvasBridge));
            _readback = readback ?? throw new ArgumentNullException(nameof(readback));
            _ticker = ticker ?? throw new ArgumentNullException(nameof(ticker));
            SourceTexture = texture != null ? texture : throw new ArgumentNullException(nameof(texture));
            _clock = clock != null ? clock : () => Time.unscaledTime;
            Name = string.IsNullOrWhiteSpace(name) ? "unity-scene" : name;
        }

        /// <inheritdoc />
        public MediaStreamTrack MediaStreamTrack { get; private set; }

        /// <summary>The <c>id</c> of this source's canvas element; null while it is not capturing.</summary>
        internal string CanvasElementId { get; private set; }

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public bool IsCapturing { get; private set; }

        /// <inheritdoc />
        public int Width => SourceTexture != null ? SourceTexture.width : 0;

        /// <inheritdoc />
        public int Height => SourceTexture != null ? SourceTexture.height : 0;

        /// <inheritdoc />
        public Texture SourceTexture { get; private set; }

        /// <inheritdoc />
        public int TargetFrameRate
        {
            get => _targetFrameRate;
            set => _targetFrameRate = Mathf.Max(1, value);
        }

        /// <inheritdoc />
        public void SetTexture(Texture texture) =>
            SourceTexture = texture != null ? texture : throw new ArgumentNullException(nameof(texture));

        /// <inheritdoc />
        public void StartCapture()
        {
            ThrowIfDisposed();

            if (IsCapturing) return;

            Texture texture = SourceTexture;
            if (texture == null)
                throw new InvalidOperationException("The frame source's texture was destroyed before it could be published.");

            if (!_readback.IsSupported)
                throw new InvalidOperationException(UnsupportedDeviceMessage());

            string elementId = CanvasElementIdPrefix + ++s_canvasCount;
            int canvas = _canvasBridge.CreateCanvas(elementId, texture.width, texture.height);
            if (canvas == 0)
            {
                throw new InvalidOperationException(
                    $"Could not add the hidden canvas '{elementId}' ({texture.width}x{texture.height}) to the page: " +
                    "the page has no body yet, already has an element with that id, or the browser gave no 2D " +
                    "context. The frame source's texture is not published.");
            }

            MediaStreamTrack track = null;
            try
            {
                track = _captureBridge.CaptureVideoTrack(_targetFrameRate, elementId);
                if (track == null)
                {
                    throw new InvalidOperationException(
                        $"The browser returned no video track for the canvas '{elementId}' (canvas.captureStream). " +
                        "The frame source's texture is not published.");
                }

                _canvas = canvas;
                _canvasWidth = texture.width;
                _canvasHeight = texture.height;
                _nextRequestTime = _clock();
                _reportedLostFrame = false;
                MediaStreamTrack = track;
                CanvasElementId = elementId;
                IsCapturing = true;
                _ticking = _ticker.Start(OnFrame);
            }
            catch
            {
                // Nothing of a capture that did not start is left on the page.
                IsCapturing = false;
                MediaStreamTrack = null;
                CanvasElementId = null;
                _canvas = 0;
                try
                {
                    if (track != null) _captureBridge.StopVideoTrack(track);
                }
                finally
                {
                    _canvasBridge.RemoveCanvas(canvas);
                }

                throw;
            }
        }

        /// <inheritdoc />
        public void StopCapture()
        {
            if (!IsCapturing) return;

            IsCapturing = false;
            MediaStreamTrack track = MediaStreamTrack;
            int canvas = _canvas;
            MediaStreamTrack = null;
            CanvasElementId = null;
            _canvas = 0;
            try
            {
                _ticking?.Dispose();
                _ticking = null;
                // A frame still on its way back has no canvas to land in.
                _readback.Clear();
                _captureBridge.StopVideoTrack(track);
            }
            finally
            {
                _canvasBridge.RemoveCanvas(canvas);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            try
            {
                StopCapture();
            }
            finally
            {
                _readback.Dispose();
                GC.SuppressFinalize(this);
            }
        }

        private void OnFrame()
        {
            if (!IsCapturing) return;

            RequestFrameWhenDue();

            // After the request: a frame that needs no waiting is drawn in the frame that asked for it.
            while (_readback.TryTake(out WebGLTextureFrame frame))
            {
                // Asked for before the texture changed its size: the canvas has the new one.
                if (!frame.Failed && (frame.Width != _canvasWidth || frame.Height != _canvasHeight))
                    continue;

                ReportLostFrameOnce(!frame.Failed && Draw(frame));
            }
        }

        private void RequestFrameWhenDue()
        {
            Texture texture = SourceTexture;
            if (texture == null) return;

            float now = _clock();
            if (now < _nextRequestTime) return;

            // The cadence is kept while frames are on time, and starts again after a pause.
            _nextRequestTime += 1f / _targetFrameRate;
            if (_nextRequestTime < now) _nextRequestTime = now + 1f / _targetFrameRate;

            if (_readback.Pending >= MaxReadbacksInFlight) return;

            if (texture.width != _canvasWidth || texture.height != _canvasHeight)
            {
                if (!_canvasBridge.ResizeCanvas(_canvas, texture.width, texture.height))
                {
                    ReportLostFrameOnce(false);
                    return;
                }

                _canvasWidth = texture.width;
                _canvasHeight = texture.height;
            }

            _readback.Request(texture);
        }

        private bool Draw(WebGLTextureFrame frame) =>
            frame.NativeTexture != 0
                ? _canvasBridge.DrawTexture(_canvas, frame.NativeTexture, frame.Width, frame.Height)
                : _canvasBridge.PutPixels(_canvas, frame.Pixels, frame.Width, frame.Height);

        // A frame that is not drawn leaves the published picture as it was: said when it starts, not per frame.
        private void ReportLostFrameOnce(bool drawn)
        {
            if (drawn)
            {
                _reportedLostFrame = false;
                return;
            }

            if (_reportedLostFrame) return;

            _reportedLostFrame = true;
            ConvaiLogger.Warning(
                $"Could not read a frame of the frame source's texture or draw it into the canvas '{CanvasElementId}'. " +
                "The character keeps seeing the last frame until a frame is drawn again. If this does not " +
                "recover, the browser may have lost its WebGL context.",
                LogCategory.Vision);
        }

        /// <summary>What a developer is told when the graphics device cannot hand a texture's pixels over.</summary>
        internal static string UnsupportedDeviceMessage() =>
            $"A frame source's texture cannot be published on this graphics device ({SystemInfo.graphicsDeviceType}): " +
            "it cannot read a texture back (SystemInfo.supportsAsyncGPUReadback is false). Publish the game view " +
            "instead: set WebGL Publishes to Game View on the ConvaiVisionPublisher, or call " +
            "SetWebGLPublishSource(VisionWebGLPublishSource.GameView).";

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebGLTextureCanvasVideoSource));
        }
    }
}
