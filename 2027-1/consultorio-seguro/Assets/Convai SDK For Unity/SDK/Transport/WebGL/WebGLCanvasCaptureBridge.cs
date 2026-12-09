using LiveKit;

namespace Convai.Transport.WebGL
{
    internal interface IWebGLCanvasCaptureBridge
    {
        /// <summary>Captures the visible Unity canvas, or the canvas element with <paramref name="canvasElementId" />.</summary>
        public MediaStreamTrack CaptureVideoTrack(int targetFrameRate, string canvasElementId = null);
        public void StopVideoTrack(MediaStreamTrack track);
    }

    internal sealed class WebGLCanvasCaptureBridge : IWebGLCanvasCaptureBridge
    {
        public MediaStreamTrack CaptureVideoTrack(int targetFrameRate, string canvasElementId = null) =>
            UnityCanvasCaptureInterop.CaptureVideoTrack(targetFrameRate, canvasElementId);

        public void StopVideoTrack(MediaStreamTrack track) => UnityCanvasCaptureInterop.StopVideoTrack(track);
    }
}
