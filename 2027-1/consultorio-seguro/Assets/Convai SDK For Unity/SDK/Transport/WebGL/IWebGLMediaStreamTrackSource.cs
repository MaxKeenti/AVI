using Convai.Runtime.Networking.Tracks;
using LiveKit;

namespace Convai.Transport.WebGL
{
    /// <summary>A video source whose picture is a browser <see cref="LiveKit.MediaStreamTrack" /> while it captures.</summary>
    internal interface IWebGLMediaStreamTrackSource : IVideoSource
    {
        /// <summary>The captured track; null while the source is not capturing.</summary>
        public MediaStreamTrack MediaStreamTrack { get; }
    }
}
