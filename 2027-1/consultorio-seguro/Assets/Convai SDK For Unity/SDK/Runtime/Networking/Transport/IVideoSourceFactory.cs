using UnityEngine;
using Convai.Runtime.Networking.Tracks;

namespace Convai.Runtime.Networking.Transport
{
    /// <summary>
    ///     Factory interface for creating platform-specific video sources.
    ///     Implementations are provided by platform-specific assemblies (Native, WebGL).
    /// </summary>
    public interface IVideoSourceFactory
    {
        /// <summary>
        ///     Creates a video source from a Unity RenderTexture.
        /// </summary>
        /// <param name="texture">The RenderTexture to capture frames from.</param>
        /// <param name="name">Optional name for the video source.</param>
        /// <returns>A platform-specific video source implementation.</returns>
        public IVideoSource CreateFromRenderTexture(RenderTexture texture, string name = null);
    }
}
