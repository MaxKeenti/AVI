using System;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using LiveKit;
using ILocalTrack = Convai.Runtime.Networking.Tracks.ILocalTrack;

namespace Convai.Transport.Native
{
    internal sealed class NativeLocalAudioTrack : ILocalAudioTrack
    {
        private readonly IAudioSource _source;

        public NativeLocalAudioTrack(LocalAudioTrack track, IAudioSource source)
        {
            UnderlyingTrack = track ?? throw new ArgumentNullException(nameof(track));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            IsPublished = true;
        }

        public LocalAudioTrack UnderlyingTrack { get; }

        public string Sid => UnderlyingTrack.Sid;

        public string Name => UnderlyingTrack.Name;

        public TrackKind Kind => TrackKind.Audio;

        public bool IsMuted => UnderlyingTrack.Muted;

        public event Action<bool> MuteChanged;

        public IAudioSource Source => _source;

        public bool IsPublished { get; private set; }

        public void SetMuted(bool muted)
        {
            ((LiveKit.ILocalTrack)UnderlyingTrack).SetMute(muted);
            MuteChanged?.Invoke(muted);
        }

        internal void MarkUnpublished() => IsPublished = false;
    }
}
