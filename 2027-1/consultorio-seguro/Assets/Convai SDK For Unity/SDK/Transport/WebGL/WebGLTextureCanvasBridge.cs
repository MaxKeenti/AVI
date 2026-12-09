using System;
using Unity.Collections;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     The 2D canvas elements of the page that the SDK draws a texture's pixels into, so the browser can
    ///     capture them as a video track.
    /// </summary>
    internal interface IWebGLTextureCanvasBridge
    {
        /// <summary>
        ///     Adds a hidden, opaque canvas with this <c>id</c> and size to the document. Returns its handle, or 0
        ///     when the page has no document, already has an element with the id, or gives no 2D context.
        /// </summary>
        public int CreateCanvas(string elementId, int width, int height);

        /// <summary>Gives the canvas another size. False when the handle names no canvas.</summary>
        public bool ResizeCanvas(int canvas, int width, int height);

        /// <summary>
        ///     Draws one frame: <paramref name="pixels" /> are RGBA bytes, the picture's top row first. False when
        ///     the handle names no canvas, the size is not the canvas's, or the browser refuses the pixels.
        /// </summary>
        public bool PutPixels(int canvas, NativeArray<byte> pixels, int width, int height);

        /// <summary>
        ///     Draws one frame out of the player's WebGL context: <paramref name="nativeTexture" /> names an 8-bit
        ///     RGBA texture there, its first row the picture's top row. The page reads it at once, so this is
        ///     called at the start of a frame, when the GPU has little left to do. False when the handle names
        ///     no canvas, the size is not the canvas's, or the texture cannot be read.
        /// </summary>
        public bool DrawTexture(int canvas, int nativeTexture, int width, int height);

        /// <summary>Removes the canvas from the document. A handle that names none is ignored.</summary>
        public void RemoveCanvas(int canvas);
    }

    /// <summary>The page's side of it: <c>convai-vision-canvas.jslib</c>.</summary>
    internal sealed class WebGLTextureCanvasBridge : IWebGLTextureCanvasBridge
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern int ConvaiVisionCanvas_Create(string elementId, int width, int height);

        [DllImport("__Internal")]
        private static extern int ConvaiVisionCanvas_Resize(int canvas, int width, int height);

        // The pixels stay where they are in the WebAssembly heap: the page reads them through a view.
        [DllImport("__Internal")]
        private static extern int ConvaiVisionCanvas_Put(int canvas, in byte firstPixel, int byteCount, int width, int height);

        [DllImport("__Internal")]
        private static extern int ConvaiVisionCanvas_DrawTexture(int canvas, int nativeTexture, int width, int height);

        [DllImport("__Internal")]
        private static extern void ConvaiVisionCanvas_Remove(int canvas);

        public int CreateCanvas(string elementId, int width, int height) =>
            ConvaiVisionCanvas_Create(elementId, width, height);

        public bool ResizeCanvas(int canvas, int width, int height) =>
            ConvaiVisionCanvas_Resize(canvas, width, height) != 0;

        public bool PutPixels(int canvas, NativeArray<byte> pixels, int width, int height)
        {
            if (!pixels.IsCreated || pixels.Length == 0)
                return false;

            ReadOnlySpan<byte> span = pixels.AsReadOnlySpan();
            return ConvaiVisionCanvas_Put(canvas, in span[0], span.Length, width, height) != 0;
        }

        public bool DrawTexture(int canvas, int nativeTexture, int width, int height) =>
            ConvaiVisionCanvas_DrawTexture(canvas, nativeTexture, width, height) != 0;

        public void RemoveCanvas(int canvas) => ConvaiVisionCanvas_Remove(canvas);
#else
        private const string PlayerOnly = "A page canvas is only available in WebGL player builds.";

        public int CreateCanvas(string elementId, int width, int height) =>
            throw new PlatformNotSupportedException(PlayerOnly);

        public bool ResizeCanvas(int canvas, int width, int height) =>
            throw new PlatformNotSupportedException(PlayerOnly);

        public bool PutPixels(int canvas, NativeArray<byte> pixels, int width, int height) =>
            throw new PlatformNotSupportedException(PlayerOnly);

        public bool DrawTexture(int canvas, int nativeTexture, int width, int height) =>
            throw new PlatformNotSupportedException(PlayerOnly);

        public void RemoveCanvas(int canvas)
        {
        }
#endif
    }
}
