using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using UnityEngine;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Native (LiveKit) implementation of <see cref="IVideoSourceFactory" />.
    ///     Creates video sources that wrap LiveKit's TextureVideoSource.
    /// </summary>
    internal sealed class NativeVideoSourceFactory : IVideoSourceFactory
    {
        private const int DefaultFrameRate = 30;

        /// <inheritdoc />
        public IVideoSource CreateFromRenderTexture(RenderTexture texture, string name = null) =>
            new NativeTextureVideoSource(texture, DefaultFrameRate, name);
    }
}
