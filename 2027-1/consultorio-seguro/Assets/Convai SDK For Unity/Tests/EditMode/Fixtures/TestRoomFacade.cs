using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Models;
using Convai.Domain.Types;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;

namespace Convai.Tests.EditMode.Fixtures
{
    internal sealed class TestRoomFacade : IRoomFacade, ILocalConnectionQualitySource
    {
        private readonly List<IRemoteParticipant> _remoteParticipants;

        public TestRoomFacade(string sid, params IRemoteParticipant[] remoteParticipants)
        {
            Sid = sid;
            Name = sid;
            _remoteParticipants = new List<IRemoteParticipant>(remoteParticipants);
        }

        public string Sid { get; }
        public string Name { get; }
        public bool IsConnected => true;
        public ILocalParticipant LocalParticipant { get; set; }
        public IReadOnlyList<IRemoteParticipant> RemoteParticipants => _remoteParticipants;
        public IEnumerable<IParticipant> AllParticipants => _remoteParticipants;
        public int RemoteParticipantCount => _remoteParticipants.Count;

        public event Action<IRemoteParticipant> ParticipantJoined;
        public event Action<IRemoteParticipant> ParticipantLeft;
        public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackSubscribed;
        public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackUnsubscribed;
        public event Action<ConnectionQuality> LocalConnectionQualityChanged;

        public ConnectionQuality LocalConnectionQuality { get; set; }

        public void RaiseLocalConnectionQuality(ConnectionQuality quality)
        {
            LocalConnectionQuality = quality;
            LocalConnectionQualityChanged?.Invoke(quality);
        }

        public bool TryGetParticipantBySid(string sid, out IRemoteParticipant participant)
        {
            participant = _remoteParticipants.Find(candidate => candidate.Sid == sid);
            return participant != null;
        }

        public bool TryGetParticipantByIdentity(string identity, out IRemoteParticipant participant)
        {
            participant = _remoteParticipants.Find(candidate => candidate.Identity == identity);
            return participant != null;
        }

        public void RaiseAudioTrackSubscribed(IRemoteAudioTrack track, IRemoteParticipant participant) =>
            AudioTrackSubscribed?.Invoke(track, participant);
    }

    internal sealed class TestRemoteParticipant : IRemoteParticipant
    {
        private readonly List<IRemoteAudioTrack> _audioTracks = new();
        private readonly List<IRemoteTrack> _subscribedTracks = new();

        public TestRemoteParticipant(string sid, string identity)
        {
            Sid = sid;
            Identity = identity;
        }

        public string Sid { get; }
        public string Identity { get; }
        public string Name => Identity;
        public ParticipantMetadata Metadata => default;
        public IReadOnlyList<TrackPublicationInfo> TrackPublications => Array.Empty<TrackPublicationInfo>();
        public IReadOnlyList<IRemoteTrack> SubscribedTracks => _subscribedTracks;
        public IEnumerable<IRemoteAudioTrack> AudioTracks => _audioTracks;

        public event Action<IRemoteTrack, TrackPublicationInfo> TrackSubscribed;
        public event Action<IRemoteTrack, TrackPublicationInfo> TrackUnsubscribed;
        public event Action<TrackPublicationInfo, bool> TrackMuteChanged;

        public void SetAudioTracks(params IRemoteAudioTrack[] tracks)
        {
            _audioTracks.Clear();
            _subscribedTracks.Clear();
            _audioTracks.AddRange(tracks);
            _subscribedTracks.AddRange(tracks);
        }
    }

    internal sealed class TestLocalParticipant : ILocalParticipant
    {
        public TestLocalParticipant(string sid) => Sid = sid;

        public string Sid { get; }
        public string Identity => "human:local";
        public string Name => "Local";
        public ParticipantMetadata Metadata => default;
        public IReadOnlyList<ILocalTrack> LocalTracks => Array.Empty<ILocalTrack>();

        public event Action<ILocalTrack> TrackPublished { add { } remove { } }
        public event Action<ILocalTrack> TrackUnpublished { add { } remove { } }

        public Task<ILocalAudioTrack> PublishAudioTrackAsync(IAudioSource source,
            AudioPublishOptions options = default, CancellationToken ct = default) =>
            Task.FromResult<ILocalAudioTrack>(null);

        public Task<ILocalVideoTrack> PublishVideoTrackAsync(IVideoSource source,
            VideoPublishOptions options = default, CancellationToken ct = default) =>
            Task.FromResult<ILocalVideoTrack>(null);

        public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default) => Task.CompletedTask;

        public void SetAudioMuted(bool muted) { }

        public void SetVideoMuted(bool muted) { }
    }
}
