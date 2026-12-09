using System;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Focused interface for room controller event subscriptions.
    ///     Extracted from <see cref="IConvaiRoomController" /> so consumers that only
    ///     wire up event handlers (e.g. <c>RoomControllerEventBinder</c>) can depend
    ///     on this narrow contract instead of the full controller surface.
    /// </summary>
    public interface IRoomControllerEvents
    {
        /// <summary>
        ///     Raised when the room disconnects without the client asking, with the reason the transport reported.
        /// </summary>
        public event Action<DisconnectReason> OnUnexpectedRoomDisconnected;

        /// <summary>
        ///     Raised when a remote audio track is subscribed.
        ///     Parameters: (audioTrack, participantSid, characterId).
        /// </summary>
        public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed;

        /// <summary>
        ///     Raised when a remote audio track is unsubscribed.
        ///     Parameters: (participantSid, characterId).
        /// </summary>
        public event Action<string, string> OnRemoteAudioTrackUnsubscribed;
    }
}
