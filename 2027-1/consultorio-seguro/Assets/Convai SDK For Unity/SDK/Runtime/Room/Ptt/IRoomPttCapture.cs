using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Tracks;

namespace Convai.Runtime.Room
{
    // What the room's tracked microphone can do. Push-to-talk reads it at each press and again at each release.
    internal enum CaptureDrainMode
    {
        // No microphone is tracked. A press starts listening.
        Untracked,
        // A tracked microphone that cannot drain. It stays published; a release waits the release tail, then mutes.
        ReleaseTail,
        // A tracked microphone that reports when its last samples reached the sender. A release drains it, and it
        // is then unpublished.
        SenderDrain
    }

    // The capture capabilities used by push-to-talk, supplied by the existing room audio adapter.
    internal interface IRoomPttCapture
    {
        CaptureDrainMode CaptureDrain { get; }
        IMicrophoneAudioProcessing MicrophoneProcessing { get; }
        void RefreshMicrophoneEchoSuppression();
        Task StopAndDrainCaptureAsync(CancellationToken ct);
    }
}
