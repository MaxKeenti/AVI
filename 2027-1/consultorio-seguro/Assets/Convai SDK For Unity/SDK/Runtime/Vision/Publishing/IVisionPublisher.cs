using Convai.Runtime.Vision.Sources;

namespace Convai.Runtime.Vision.Publishing
{
    /// <summary>
    ///     Contract for the component that publishes video to the room.
    /// </summary>
    /// <remarks>
    ///     Lets the runtime find the active publisher among its modules without referencing the Vision module
    ///     assembly. Implemented by ConvaiVisionPublisher in Convai.Modules.Vision.
    /// </remarks>
    public interface IVisionPublisher
    {
        /// <summary>
        ///     Gets the configured video track name used for publishing.
        /// </summary>
        public string VideoTrackName { get; }

        /// <summary>
        ///     Gets the frame source the publisher publishes, or null before one is resolved.
        /// </summary>
        public IVisionFrameSource FrameSource { get; }
    }
}
