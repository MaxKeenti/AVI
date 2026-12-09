using System;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using LiveKit;
using IRemoteTrack = Convai.Runtime.Networking.Tracks.IRemoteTrack;

#pragma warning disable CS0067

namespace Convai.Transport.Native
{
    internal sealed class NativeRemoteAudioTrack : IRemoteAudioTrack, IRemoteAudioControlTrack
    {
        private readonly NativeRemoteParticipant _participant;

        public NativeRemoteAudioTrack(RemoteAudioTrack track, NativeRemoteParticipant participant)
        {
            UnderlyingTrack = track ?? throw new ArgumentNullException(nameof(track));
            _participant = participant ?? throw new ArgumentNullException(nameof(participant));
            IsSubscribed = true;
        }

        public RemoteAudioTrack UnderlyingTrack { get; }

        public void SetRemoteAudioEnabled(bool enabled) => ((LiveKit.IRemoteTrack)UnderlyingTrack).SetEnabled(enabled);

        public string Sid => UnderlyingTrack.Sid;

        public string Name => UnderlyingTrack.Name;

        public TrackKind Kind => TrackKind.Audio;

        public bool IsMuted => UnderlyingTrack.Muted;

        public event Action<bool> MuteChanged;

        public IRemoteParticipant Participant => _participant;

        public bool IsSubscribed { get; private set; }

        internal void SetSubscribed(bool subscribed) => IsSubscribed = subscribed;
    }
}
