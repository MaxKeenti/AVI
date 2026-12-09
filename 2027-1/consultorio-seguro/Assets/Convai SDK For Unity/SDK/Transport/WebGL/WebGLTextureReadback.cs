using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Convai.Transport.WebGL
{
    /// <summary>One frame of a texture, ready to be drawn into a canvas of the page.</summary>
    internal readonly struct WebGLTextureFrame
    {
        private WebGLTextureFrame(NativeArray<byte> pixels, int nativeTexture, int width, int height, bool failed)
        {
            Pixels = pixels;
            NativeTexture = nativeTexture;
            Width = width;
            Height = height;
            Failed = failed;
        }

        /// <summary>
        ///     RGBA bytes in display encoding, the picture's top row first; valid until the next rendered frame.
        ///     Not created when the frame is a <see cref="NativeTexture" />.
        /// </summary>
        public NativeArray<byte> Pixels { get; }

        /// <summary>
        ///     The name, in the player's WebGL context, of an 8-bit RGBA texture that holds the frame in display
        ///     encoding, its first row the picture's top row; 0 when the frame is <see cref="Pixels" />.
        /// </summary>
        public int NativeTexture { get; }

        public int Width { get; }

        public int Height { get; }

        /// <summary>The GPU could not deliver this frame; there is nothing to draw.</summary>
        public bool Failed { get; }

        public static WebGLTextureFrame FromPixels(NativeArray<byte> pixels, int width, int height) =>
            new(pixels, 0, width, height, false);

        public static WebGLTextureFrame FromNativeTexture(int nativeTexture, int width, int height) =>
            new(default, nativeTexture, width, height, nativeTexture == 0);

        public static WebGLTextureFrame Lost => new(default, 0, 0, 0, true);
    }

    /// <summary>Makes a texture's pixels as they are now available for drawing into a canvas of the page.</summary>
    internal interface IWebGLTextureReadback : IDisposable
    {
        /// <summary>Whether the graphics device can deliver frames this way.</summary>
        public bool IsSupported { get; }

        /// <summary>Frames that were requested and not taken yet.</summary>
        public int Pending { get; }

        /// <summary>Asks for the texture's picture as it is now.</summary>
        public void Request(Texture texture);

        /// <summary>
        ///     Takes the oldest requested frame once it is there, in the order of the requests. Call it every
        ///     rendered frame: a frame's pixels are only kept until the next one.
        /// </summary>
        public bool TryTake(out WebGLTextureFrame frame);

        /// <summary>Forgets every frame that was requested and not taken.</summary>
        public void Clear();
    }

    /// <summary>
    ///     A copy of a texture as an 8-bit texture in the project's display encoding (sRGB in a linear colour
    ///     space project), so the bytes are what a 2D canvas expects whatever the source's format is: a linear
    ///     or half-float texture read as it is comes out dark (measured: mid grey 128 arrives as 55).
    /// </summary>
    internal sealed class WebGLDisplayCopy : IDisposable
    {
        private RenderTexture _copy;

        public RenderTexture Blit(Texture texture)
        {
            if (_copy == null || _copy.width != texture.width || _copy.height != texture.height)
            {
                Dispose();
                _copy = new RenderTexture(texture.width, texture.height, 0, RenderTextureFormat.ARGB32)
                {
                    name = "Convai Vision Display Copy",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            // Blit leaves its destination active; whatever renders next must find what it left.
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(texture, _copy);
            RenderTexture.active = previous;
            return _copy;
        }

        public void Dispose()
        {
            if (_copy == null) return;

            _copy.Release();
            if (UnityEngine.Application.isPlaying)
                Object.Destroy(_copy);
            else
                Object.DestroyImmediate(_copy);
            _copy = null;
        }
    }

    /// <summary>
    ///     The frame is the display copy itself, to be read by the page straight out of the player's WebGL
    ///     context (<see cref="IWebGLTextureCanvasBridge.DrawTexture" />) in the frame it was asked for. Used with
    ///     the WebGL 2 graphics device.
    /// </summary>
    /// <remarks>
    ///     Measured in Chrome at 1280 x 720 and 15 frames a second, per drawn frame of main-thread time: about
    ///     2 ms this way, about 7 ms through <see cref="AsyncGPUReadback" />, whose result the browser hands over
    ///     with a slow copy. With the GPU as the bottleneck both wait for it alike.
    /// </remarks>
    internal sealed class WebGLDirectTextureReadback : IWebGLTextureReadback
    {
        private readonly WebGLDisplayCopy _copy = new();
        private RenderTexture _requested;

        public bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;

        public int Pending => _requested != null ? 1 : 0;

        public void Request(Texture texture)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));

            _requested = _copy.Blit(texture);
        }

        public bool TryTake(out WebGLTextureFrame frame)
        {
            frame = default;
            RenderTexture requested = _requested;
            if (requested == null)
                return false;

            _requested = null;
            frame = WebGLTextureFrame.FromNativeTexture(
                (int)requested.GetNativeTexturePtr(), requested.width, requested.height);
            return true;
        }

        public void Clear() => _requested = null;

        public void Dispose()
        {
            Clear();
            _copy.Dispose();
        }
    }

    /// <summary>
    ///     <see cref="AsyncGPUReadback" /> of the display copy: the frame's pixels arrive in the WebAssembly heap
    ///     some rendered frames later. Used where the page cannot read the player's textures itself (a
    ///     graphics device other than WebGL 2).
    /// </summary>
    internal sealed class WebGLAsyncTextureReadback : IWebGLTextureReadback
    {
        private readonly WebGLDisplayCopy _copy = new();
        private readonly Queue<AsyncGPUReadbackRequest> _requests = new();

        public bool IsSupported => SystemInfo.supportsAsyncGPUReadback;

        public int Pending => _requests.Count;

        public void Request(Texture texture)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));

            _requests.Enqueue(AsyncGPUReadback.Request(_copy.Blit(texture), 0, TextureFormat.RGBA32));
        }

        public bool TryTake(out WebGLTextureFrame frame)
        {
            frame = default;
            if (_requests.Count == 0 || !_requests.Peek().done)
                return false;

            AsyncGPUReadbackRequest request = _requests.Dequeue();
            frame = request.hasError
                ? WebGLTextureFrame.Lost
                : WebGLTextureFrame.FromPixels(request.GetData<byte>(), request.width, request.height);
            return true;
        }

        public void Clear() => _requests.Clear();

        public void Dispose()
        {
            Clear();
            _copy.Dispose();
        }
    }
}
