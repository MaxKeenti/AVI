using System;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
using LKRemoteTrack = LiveKit.IRemoteTrack;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Native implementation of <see cref="IRoomFacade" /> wrapping LiveKit.Room.
    /// </summary>
    internal class NativeRoomFacade : RoomFacadeBase<NativeRemoteParticipant>, IDisposable
    {
        #region Constructor

        public NativeRoomFacade(Room room)
        {
            UnderlyingRoom = room ?? throw new ArgumentNullException(nameof(room));

            // Create local participant wrapper
            if (UnderlyingRoom.LocalParticipant != null)
                _localParticipant = new NativeLocalParticipant(UnderlyingRoom.LocalParticipant);

            // Create remote participant wrappers and hydrate tracks that subscribed during connect.
            foreach (RemoteParticipant participant in UnderlyingRoom.RemoteParticipants.Values)
            {
                var wrapper = new NativeRemoteParticipant(participant);
                AddRemoteParticipant(wrapper, false);
                HydrateSubscribedTracksForParticipant(wrapper, participant);
            }

            SubscribeToRoomEvents();
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                UnsubscribeFromRoomEvents();
            }
            catch
            {
                // Best-effort cleanup.
            }

            DisposeRemoteParticipants();
            _localParticipant = null;

            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private Fields

        private NativeLocalParticipant _localParticipant;
        private bool _disposed;

        #endregion

        #region IRoomFacade Properties

        /// <inheritdoc />
        public override string Sid => UnderlyingRoom.Sid;

        /// <inheritdoc />
        public override string Name => UnderlyingRoom.Name;

        /// <inheritdoc />
        public override bool IsConnected => UnderlyingRoom.IsConnected;

        /// <inheritdoc />
        public override ILocalParticipant LocalParticipant
        {
            get
            {
                if (_localParticipant == null && UnderlyingRoom.LocalParticipant != null)
                    _localParticipant = new NativeLocalParticipant(UnderlyingRoom.LocalParticipant);
                return _localParticipant;
            }
        }

        #endregion

        #region Event Handlers

        private void OnParticipantConnected(Participant participant)
        {
            if (participant is not RemoteParticipant remoteParticipant) return;

            AddRemoteParticipant(new NativeRemoteParticipant(remoteParticipant), true);
        }

        private void OnParticipantDisconnected(Participant participant)
        {
            if (participant is RemoteParticipant remoteParticipant) RemoveRemoteParticipant(remoteParticipant.Sid);
        }

        private void OnTrackSubscribed(LKRemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (!TryGetRemoteParticipant(participant.Sid, out NativeRemoteParticipant participantWrapper))
                return;

            if (TryRegisterSubscribedRemoteTrack(track, publication, participantWrapper,
                    out IRemoteAudioTrack audioTrack))
                RaiseAudioTrackSubscribed(audioTrack, participantWrapper);
        }

        private void OnTrackUnsubscribed(LKRemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (!TryGetRemoteParticipant(participant.Sid, out NativeRemoteParticipant participantWrapper))
                return;

            if (participantWrapper.RemoveSubscribedTrack(track.Sid) is IRemoteAudioTrack audioTrack)
                RaiseAudioTrackUnsubscribed(audioTrack, participantWrapper);
        }

        private void OnConnectionQualityChanged(LiveKit.Proto.ConnectionQuality quality, Participant participant)
        {
            // The room reports every participant; only the player's own link is this client's to show.
            if (participant == null || !ReferenceEquals(participant, UnderlyingRoom.LocalParticipant)) return;

            SetLocalConnectionQuality(MapConnectionQuality(quality));
        }

        /// <summary>
        ///     Maps LiveKit's quality onto the SDK's. Never seeded from <c>Participant.ConnectionQuality</c>:
        ///     its unset value is the enum's zero, <c>QualityPoor</c>, which would report a poor link before
        ///     the server had judged anything.
        /// </summary>
        internal static ConnectionQuality MapConnectionQuality(LiveKit.Proto.ConnectionQuality quality) =>
            quality switch
            {
                LiveKit.Proto.ConnectionQuality.QualityExcellent => ConnectionQuality.Excellent,
                LiveKit.Proto.ConnectionQuality.QualityGood => ConnectionQuality.Good,
                LiveKit.Proto.ConnectionQuality.QualityPoor => ConnectionQuality.Poor,
                LiveKit.Proto.ConnectionQuality.QualityLost => ConnectionQuality.Lost,
                _ => ConnectionQuality.Unknown
            };

        #endregion

        #region Event Subscriptions

        private void SubscribeToRoomEvents()
        {
            UnderlyingRoom.ParticipantConnected += OnParticipantConnected;
            UnderlyingRoom.ParticipantDisconnected += OnParticipantDisconnected;
            UnderlyingRoom.TrackSubscribed += OnTrackSubscribed;
            UnderlyingRoom.TrackUnsubscribed += OnTrackUnsubscribed;
            UnderlyingRoom.ConnectionQualityChanged += OnConnectionQualityChanged;
        }

        internal void UnsubscribeFromRoomEvents()
        {
            UnderlyingRoom.ParticipantConnected -= OnParticipantConnected;
            UnderlyingRoom.ParticipantDisconnected -= OnParticipantDisconnected;
            UnderlyingRoom.TrackSubscribed -= OnTrackSubscribed;
            UnderlyingRoom.TrackUnsubscribed -= OnTrackUnsubscribed;
            UnderlyingRoom.ConnectionQualityChanged -= OnConnectionQualityChanged;
        }

        #endregion

        #region Helper Methods

        private void HydrateSubscribedTracksForParticipant(NativeRemoteParticipant participantWrapper,
            RemoteParticipant underlyingParticipant)
        {
            foreach (RemoteTrackPublication publication in underlyingParticipant.Tracks.Values)
            {
                if (publication.Track == null) continue;

                TryRegisterSubscribedRemoteTrack(publication.Track, publication, participantWrapper, out _);
            }
        }

        private static bool TryRegisterSubscribedRemoteTrack(LKRemoteTrack track, RemoteTrackPublication publication,
            NativeRemoteParticipant participantWrapper, out IRemoteAudioTrack trackWrapper)
        {
            trackWrapper = null;

            if (publication == null || participantWrapper == null) return false;
            if (track is not RemoteAudioTrack audioTrack || participantWrapper.HasSubscribedTrack(track.Sid))
                return false;

            trackWrapper = new NativeRemoteAudioTrack(audioTrack, participantWrapper);
            participantWrapper.AddSubscribedTrack(trackWrapper);
            return true;
        }

        public Room UnderlyingRoom { get; }

        #endregion
    }
}
