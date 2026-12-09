namespace Convai.Runtime.Vision.Sources
{
    /// <summary>
    ///     A frame source that, in a WebGL player, draws its frames into a canvas element of the page.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         In a WebGL player the publisher publishes a frame source's
    ///         <see cref="IVisionFrameSource.CurrentRenderTexture" /> by drawing it into a canvas of the page. A
    ///         frame source that implements this interface has its picture in a canvas of the page already: it
    ///         is published from the canvas element it names (<c>canvas.captureStream()</c>), as a camera
    ///         track, and neither its texture nor the visible Unity canvas is ever published for it. This is how
    ///         a browser's camera, a shared tab or any other picture the page owns reaches the character: the
    ///         application's page code draws it into a canvas of its own and the source names that canvas here.
    ///     </para>
    ///     <para>
    ///         The source keeps its <see cref="IVisionFrameSource" /> contract. The publisher starts it, waits for
    ///         <see cref="IVisionFrameSource.IsCapturing" />, for <see cref="IVisionFrameSource.IsFrameReady" /> (or
    ///         <see cref="IVisionFrameSourceStatusProvider.HasUsableFrame" />) and for
    ///         <see cref="PageCanvasElementId" /> to name a canvas, and stops publishing when the source stops or
    ///         fails. As for any frame source, publishing then starts again with the session's next connection
    ///         or when the application enables publishing on the publisher again, not when the source restarts
    ///         by itself: a source that only pauses its picture should go on capturing.
    ///         <see cref="IVisionFrameSource.CurrentRenderTexture" /> is not published and may be null; a
    ///         source that has one for a preview may replace it freely, because the published picture is the
    ///         canvas.
    ///     </para>
    ///     <para>
    ///         The canvas is the application's. The page code creates it, keeps it in the document while the
    ///         source is capturing (it need not be displayed) and removes it afterwards; the publisher only
    ///         captures it, and ends its own capture when it stops publishing. Three things are the page code's
    ///         to get right:
    ///     </para>
    ///     <list type="bullet">
    ///         <item>
    ///             <description>
    ///                 Redraw the canvas at the frame rate for as long as the source is capturing, a still
    ///                 picture included: a browser sends a frame only when the canvas was drawn into.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 Keep the canvas origin-clean: a browser refuses to capture a canvas that had a picture
    ///                 from another origin drawn into it without CORS.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 Draw from a timer and not only from <c>requestAnimationFrame</c> if the picture has to
    ///                 keep moving while the tab is in the background: browsers pause animation frames there.
    ///             </description>
    ///         </item>
    ///     </list>
    ///     <para>
    ///         Outside a WebGL player the interface is ignored and the source is published from its
    ///         <see cref="IVisionFrameSource.CurrentRenderTexture" /> like any other.
    ///     </para>
    /// </remarks>
    public interface IVisionPageCanvasSource : IVisionFrameSource
    {
        /// <summary>
        ///     Gets the <c>id</c> of the canvas element the frames are drawn into, as
        ///     <c>document.getElementById</c> finds it, or null or empty while the source has no canvas.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Read once the source is capturing and has a frame, and again on every
        ///         <see cref="IVisionFrameSource.FrameReady" /> and
        ///         <see cref="IVisionFrameSourceStatusProvider.StatusChanged" />. While it is null or empty
        ///         nothing is published: the source is not ready, and the visible Unity canvas does not stand
        ///         in for it. Raise one of the two events after the id was set or changed; the publisher then
        ///         publishes that canvas, in place of the one it published before.
        ///     </para>
        ///     <para>
        ///         An element that is not in the document, is not a canvas or cannot be captured is logged once
        ///         and tried again: at once on <see cref="IVisionFrameSourceStatusProvider.StatusChanged" />, and
        ///         once a second while frames arrive. A canvas the page adds a moment late is published without
        ///         anything more to do.
        ///     </para>
        /// </remarks>
        public string PageCanvasElementId { get; }
    }
}
