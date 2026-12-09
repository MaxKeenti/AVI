namespace Convai.Runtime.Vision.Publishing
{
    /// <summary>
    ///     Selects the picture a WebGL player publishes as visual context. Other platforms always publish the
    ///     frame source.
    /// </summary>
    public enum VisionWebGLPublishSource
    {
        /// <summary>
        ///     The frame source's picture, as on other platforms: a camera's view without the UI drawn on the
        ///     screen. Without a frame source the game view is published.
        /// </summary>
        FrameSource = 0,

        /// <summary>
        ///     The whole game view as the browser shows it, UI included. A frame source's texture is not
        ///     published and the source is not started; a frame source that implements
        ///     <see cref="Sources.IVisionPageCanvasSource" /> is still published from its page canvas.
        /// </summary>
        GameView = 1
    }
}
