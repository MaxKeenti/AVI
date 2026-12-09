using Convai.Runtime.Networking.Tracks;

namespace Convai.Runtime.Networking.Transport
{
    /// <summary>
    ///     Companion of <see cref="IVideoSourceFactory" /> for a transport that runs in a browser: creates video
    ///     sources that capture a canvas of the page.
    /// </summary>
    internal interface IBrowserCanvasVideoSourceFactory
    {
        /// <summary>
        ///     Creates a video source from the visible Unity canvas, which publishes the game view, UI included.
        /// </summary>
        /// <param name="name">Optional name for the video source.</param>
        /// <param name="targetFrameRate">Desired capture frame rate.</param>
        public IVideoSource CreateFromCanvasCapture(string name = null, int targetFrameRate = 15);

        /// <summary>
        ///     Creates a video source from a canvas element of the page, in place of the visible Unity canvas.
        /// </summary>
        /// <param name="canvasElementId">The <c>id</c> of the canvas element, as <c>document.getElementById</c> finds it.</param>
        /// <param name="name">Optional name for the video source.</param>
        /// <param name="targetFrameRate">Desired capture frame rate.</param>
        /// <returns>
        ///     A video source whose <see cref="IVideoSource.StartCapture" /> throws
        ///     <see cref="System.InvalidOperationException" /> while the element cannot be captured.
        /// </returns>
        /// <exception cref="System.ArgumentException">Thrown when <paramref name="canvasElementId" /> is null or empty.</exception>
        public IVideoSource CreateFromCanvasElement(string canvasElementId, string name = null, int targetFrameRate = 15);
    }
}
