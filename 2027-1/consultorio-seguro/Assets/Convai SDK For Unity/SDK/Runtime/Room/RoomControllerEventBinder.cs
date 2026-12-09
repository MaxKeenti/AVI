using System;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Room
{
    internal sealed class RoomControllerEventBinder : IDisposable
    {
        private readonly Action<IRemoteAudioTrack, string, string> _onRemoteAudioTrackSubscribed;
        private readonly Action<string, string> _onRemoteAudioTrackUnsubscribed;
        private readonly Action<DisconnectReason> _onUnexpectedRoomDisconnected;
        private IRoomControllerEvents _roomControllerEvents;

        public RoomControllerEventBinder(
            Action<DisconnectReason> onUnexpectedRoomDisconnected,
            Action<IRemoteAudioTrack, string, string> onRemoteAudioTrackSubscribed,
            Action<string, string> onRemoteAudioTrackUnsubscribed)
        {
            _onUnexpectedRoomDisconnected = onUnexpectedRoomDisconnected ??
                                            throw new ArgumentNullException(nameof(onUnexpectedRoomDisconnected));
            _onRemoteAudioTrackSubscribed = onRemoteAudioTrackSubscribed ??
                                            throw new ArgumentNullException(nameof(onRemoteAudioTrackSubscribed));
            _onRemoteAudioTrackUnsubscribed = onRemoteAudioTrackUnsubscribed ??
                                              throw new ArgumentNullException(nameof(onRemoteAudioTrackUnsubscribed));
        }

        public void Dispose() => Detach();

        public void Attach(IRoomControllerEvents roomControllerEvents)
        {
            if (ReferenceEquals(_roomControllerEvents, roomControllerEvents)) return;

            Detach();
            _roomControllerEvents = roomControllerEvents;
            if (_roomControllerEvents == null) return;

            _roomControllerEvents.OnUnexpectedRoomDisconnected += _onUnexpectedRoomDisconnected;
            _roomControllerEvents.OnRemoteAudioTrackSubscribed += _onRemoteAudioTrackSubscribed;
            _roomControllerEvents.OnRemoteAudioTrackUnsubscribed += _onRemoteAudioTrackUnsubscribed;
        }

        public void Detach()
        {
            if (_roomControllerEvents == null) return;

            _roomControllerEvents.OnUnexpectedRoomDisconnected -= _onUnexpectedRoomDisconnected;
            _roomControllerEvents.OnRemoteAudioTrackSubscribed -= _onRemoteAudioTrackSubscribed;
            _roomControllerEvents.OnRemoteAudioTrackUnsubscribed -= _onRemoteAudioTrackUnsubscribed;
            _roomControllerEvents = null;
        }
    }
}
