using System;
using LiveKit;
using UnityEngine;

namespace Convai.Transport.WebGL
{
    internal sealed class WebGLCanvasVideoSource : IWebGLMediaStreamTrackSource
    {
        private readonly IWebGLCanvasCaptureBridge _captureBridge;
        private readonly string _canvasElementId;
        private readonly int _targetFrameRate;
        private bool _disposed;

        /// <param name="canvasElementId">
        ///     The <c>id</c> of a canvas element of the page to capture; null or empty captures the visible Unity
        ///     canvas.
        /// </param>
        public WebGLCanvasVideoSource(IWebGLCanvasCaptureBridge captureBridge, int targetFrameRate = 15,
            string name = null, string canvasElementId = null)
        {
            _captureBridge = captureBridge ?? throw new ArgumentNullException(nameof(captureBridge));
            _targetFrameRate = Mathf.Max(1, targetFrameRate);
            _canvasElementId = string.IsNullOrWhiteSpace(canvasElementId) ? null : canvasElementId;
            Name = string.IsNullOrWhiteSpace(name) ? "unity-scene" : name;
        }

        public MediaStreamTrack MediaStreamTrack { get; private set; }

        public string Name { get; }

        public bool IsCapturing { get; private set; }

        // The Unity canvas is the screen. A canvas element is the page's and its size is not read: 0, not known.
        public int Width => _canvasElementId == null ? Mathf.Max(Screen.width, 1) : 0;

        public int Height => _canvasElementId == null ? Mathf.Max(Screen.height, 1) : 0;

        public void StartCapture()
        {
            ThrowIfDisposed();

            if (IsCapturing) return;

            MediaStreamTrack = _captureBridge.CaptureVideoTrack(_targetFrameRate, _canvasElementId);
            IsCapturing = MediaStreamTrack != null;

            if (!IsCapturing)
            {
                throw new InvalidOperationException(_canvasElementId == null
                    ? "Failed to capture the Unity WebGL canvas as a MediaStreamTrack."
                    : $"Failed to capture the canvas element '{_canvasElementId}' as a MediaStreamTrack.");
            }
        }

        public void StopCapture()
        {
            if (!IsCapturing) return;

            _captureBridge.StopVideoTrack(MediaStreamTrack);
            MediaStreamTrack = null;
            IsCapturing = false;
        }

        public void Dispose()
        {
            if (_disposed) return;

            StopCapture();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebGLCanvasVideoSource));
        }
    }
}
