using System;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using UnityEngine;
using UnityEngine.Rendering;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="IVideoSourceFactory" /> and <see cref="IBrowserCanvasVideoSourceFactory" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A browser publishes a canvas: every source this factory makes captures one through
    ///         <c>captureStream()</c> and is published as a browser <see cref="LiveKit.MediaStreamTrack" />. That
    ///         canvas is the visible Unity canvas, a canvas element of the page that the application draws
    ///         into, or, for a Unity <see cref="RenderTexture" />, a hidden canvas that the source owns and
    ///         draws the texture's pixels into.
    ///     </para>
    /// </remarks>
    internal sealed class WebGLVideoSourceFactory : IVideoSourceFactory, IBrowserCanvasVideoSourceFactory
    {
        private readonly IWebGLCanvasCaptureBridge _canvasCaptureBridge;
        private readonly IWebGLTextureCanvasBridge _textureCanvasBridge;
        private readonly Func<IWebGLTextureReadback> _textureReadbackFactory;
        private readonly IWebGLFrameTicker _frameTicker;

        public WebGLVideoSourceFactory()
            : this(new WebGLCanvasCaptureBridge())
        {
        }

        internal WebGLVideoSourceFactory(
            IWebGLCanvasCaptureBridge canvasCaptureBridge,
            IWebGLTextureCanvasBridge textureCanvasBridge = null,
            Func<IWebGLTextureReadback> textureReadbackFactory = null,
            IWebGLFrameTicker frameTicker = null)
        {
            _canvasCaptureBridge = canvasCaptureBridge ?? throw new ArgumentNullException(nameof(canvasCaptureBridge));
            _textureCanvasBridge = textureCanvasBridge ?? new WebGLTextureCanvasBridge();
            _textureReadbackFactory = textureReadbackFactory ?? CreateTextureReadback;
            _frameTicker = frameTicker ?? new WebGLFrameTicker();
        }

        /// <inheritdoc />
        /// <remarks>
        ///     The source draws the texture into a hidden canvas of its own while it captures; see
        ///     <see cref="WebGLTextureCanvasVideoSource" />.
        /// </remarks>
        /// <exception cref="NotSupportedException">The graphics device cannot read a texture back.</exception>
        public IVideoSource CreateFromRenderTexture(RenderTexture texture, string name = null)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));

            IWebGLTextureReadback readback = _textureReadbackFactory();
            if (!readback.IsSupported)
            {
                readback.Dispose();
                throw new NotSupportedException(WebGLTextureCanvasVideoSource.UnsupportedDeviceMessage());
            }

            return new WebGLTextureCanvasVideoSource(
                _canvasCaptureBridge, _textureCanvasBridge, readback, _frameTicker, texture, name);
        }

        // The page reads a texture of a WebGL 2 context itself; any other graphics device hands its pixels over.
        private static IWebGLTextureReadback CreateTextureReadback() =>
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3
                ? new WebGLDirectTextureReadback()
                : new WebGLAsyncTextureReadback();

        /// <inheritdoc />
        public IVideoSource CreateFromCanvasCapture(string name = null, int targetFrameRate = 15) =>
            new WebGLCanvasVideoSource(_canvasCaptureBridge, targetFrameRate, name);

        /// <inheritdoc />
        public IVideoSource CreateFromCanvasElement(string canvasElementId, string name = null, int targetFrameRate = 15)
        {
            if (string.IsNullOrWhiteSpace(canvasElementId))
                throw new ArgumentException("A canvas element needs its id.", nameof(canvasElementId));

            return new WebGLCanvasVideoSource(_canvasCaptureBridge, targetFrameRate, name, canvasElementId);
        }
    }
}
