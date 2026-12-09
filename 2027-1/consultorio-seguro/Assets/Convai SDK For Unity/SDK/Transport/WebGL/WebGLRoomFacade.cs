using System;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
using UnityEngine;
// Type alias to disambiguate LiveKit types from abstraction interfaces
using ConnectionQuality = Convai.Runtime.Networking.Connection.ConnectionQuality;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="IRoomFacade" /> wrapping the LiveKit WebGL Room.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Key differences from NativeRoomFacade:
    ///         <list type="bullet">
    ///             <item>
    ///                 <description>Uses coroutine-based async patterns instead of Task-based</description>
    ///             </item>
    ///             <item>
    ///                 <description>Audio plays through browser audio elements, not Unity AudioSource</description>
    ///             </item>
    ///             <item>
    ///                 <description>Requires user gesture for audio/microphone operations</description>
    ///             </item>
    ///             <item>
    ///                 <description>Some properties like Room.Sid and Room.ConnectionState are not available</description>
    ///             </item>
    ///         </list>
    ///     </para>
    /// </remarks>
    internal class WebGLRoomFacade : RoomFacadeBase<WebGLRemoteParticipant>, IDisposable
    {
        #region Constructor

        /// <summary>
        ///     Creates a new WebGL room facade wrapping a LiveKit room.
        /// </summary>
        /// <param name="room">The LiveKit room to wrap.</param>
        /// <param name="coroutineRunner">MonoBehaviour for running coroutines (used by LocalParticipant).</param>
        public WebGLRoomFacade(Room room, MonoBehaviour coroutineRunner)
        {
            UnderlyingRoom = room ?? throw new ArgumentNullException(nameof(room));
            if (coroutineRunner == null) throw new ArgumentNullException(nameof(coroutineRunner));

            // Create local participant wrapper
            if (UnderlyingRoom.LocalParticipant != null)
                _localParticipant = new WebGLLocalParticipant(UnderlyingRoom.LocalParticipant, coroutineRunner);

            // Create remote participant wrappers for existing participants. The facade is built once the
            // connect finishes, so a character's track is often already subscribed by then and its
            // TrackSubscribed event has passed: without these tracks the character's audio is never attached.
            foreach (RemoteParticipant participant in UnderlyingRoom.RemoteParticipants.Values)
            {
                var wrapper = new WebGLRemoteParticipant(participant);
                AddRemoteParticipant(wrapper, false);
                AddAlreadySubscribedTracks(participant, wrapper);
            }

            // Subscribe to room events
            SubscribeToRoomEvents();
        }

        #endregion

        #region Internal Methods

        internal Room UnderlyingRoom { get; }

        #endregion

        #region Private Fields

        private WebGLLocalParticipant _localParticipant;
        // The participant whose quality is subscribed, kept so the unsubscribe reaches the same one.
        private Participant _qualityParticipant;
        private bool _isConnected = true;
        private bool _disposed;

        #endregion

        #region IRoomFacade Properties

        /// <inheritdoc />
        /// <remarks>On WebGL, the room SID may not be directly available. Returns an empty string.</remarks>
        public override string Sid => string.Empty; // WebGL SDK doesn't expose Room.Sid

        /// <inheritdoc />
        public override string Name => UnderlyingRoom.Name;

        /// <inheritdoc />
        public override bool IsConnected => _isConnected;

        /// <inheritdoc />
        public override ILocalParticipant LocalParticipant => _localParticipant;

        #endregion

        #region Event Subscriptions

        private void SubscribeToRoomEvents()
        {
            UnderlyingRoom.ParticipantConnected += OnParticipantConnected;
            UnderlyingRoom.ParticipantDisconnected += OnParticipantDisconnected;
            UnderlyingRoom.TrackSubscribed += OnTrackSubscribed;
            UnderlyingRoom.TrackUnsubscribed += OnTrackUnsubscribed;
            UnderlyingRoom.Reconnecting += OnReconnecting;
            UnderlyingRoom.Reconnected += OnReconnected;
            UnderlyingRoom.Disconnected += OnDisconnected;

            // The browser SDK reports quality on each participant rather than on the room.
            _qualityParticipant = UnderlyingRoom.LocalParticipant;
            if (_qualityParticipant != null)
                _qualityParticipant.ConnectionQualityChanged += OnLocalConnectionQualityChanged;
        }

        internal void UnsubscribeFromRoomEvents()
        {
            UnderlyingRoom.ParticipantConnected -= OnParticipantConnected;
            UnderlyingRoom.ParticipantDisconnected -= OnParticipantDisconnected;
            UnderlyingRoom.TrackSubscribed -= OnTrackSubscribed;
            UnderlyingRoom.TrackUnsubscribed -= OnTrackUnsubscribed;
            UnderlyingRoom.Reconnecting -= OnReconnecting;
            UnderlyingRoom.Reconnected -= OnReconnected;
            UnderlyingRoom.Disconnected -= OnDisconnected;

            if (_qualityParticipant != null)
                _qualityParticipant.ConnectionQualityChanged -= OnLocalConnectionQualityChanged;
            _qualityParticipant = null;
        }

        private void OnLocalConnectionQualityChanged(LiveKit.ConnectionQuality quality)
        {
            SetLocalConnectionQuality(MapConnectionQuality(quality));
        }

        /// <summary>Maps the browser SDK's quality onto the SDK's.</summary>
        internal static ConnectionQuality MapConnectionQuality(LiveKit.ConnectionQuality quality) =>
            quality switch
            {
                LiveKit.ConnectionQuality.Excellent => ConnectionQuality.Excellent,
                LiveKit.ConnectionQuality.Good => ConnectionQuality.Good,
                LiveKit.ConnectionQuality.Poor => ConnectionQuality.Poor,
                LiveKit.ConnectionQuality.Lost => ConnectionQuality.Lost,
                _ => ConnectionQuality.Unknown
            };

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
            _localParticipant?.DetachMuteSyncs();
            _localParticipant = null;

            GC.SuppressFinalize(this);
        }

        #endregion

        #region Event Handlers

        private void OnParticipantConnected(RemoteParticipant participant)
        {
            AddRemoteParticipant(new WebGLRemoteParticipant(participant), true);
        }

        private void OnParticipantDisconnected(RemoteParticipant participant) =>
            RemoveRemoteParticipant(participant.Sid);

        private static void AddAlreadySubscribedTracks(RemoteParticipant participant, WebGLRemoteParticipant wrapper)
        {
            foreach (TrackPublication publication in participant.TrackPublications.Values)
            {
                if (!publication.IsSubscribed || publication.Track is not RemoteTrack track) continue;

                if (track.Kind == TrackKind.Audio)
                    wrapper.AddSubscribedTrack(new WebGLRemoteAudioTrack(track, wrapper, publication.TrackName));
            }
        }

        private void OnTrackSubscribed(RemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (track.Kind != TrackKind.Audio ||
                !TryGetRemoteParticipant(participant.Sid, out WebGLRemoteParticipant participantWrapper))
                return;

            var trackWrapper = new WebGLRemoteAudioTrack(track, participantWrapper, publication.TrackName);
            participantWrapper.AddSubscribedTrack(trackWrapper);
            RaiseAudioTrackSubscribed(trackWrapper, participantWrapper);
        }

        private void OnTrackUnsubscribed(RemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (!TryGetRemoteParticipant(participant.Sid, out WebGLRemoteParticipant participantWrapper))
                return;

            if (participantWrapper.RemoveSubscribedTrack(track.Sid) is IRemoteAudioTrack audioTrack)
                RaiseAudioTrackUnsubscribed(audioTrack, participantWrapper);
        }

        private void OnReconnecting() => _isConnected = false;

        private void OnReconnected() => _isConnected = true;

        private void OnDisconnected(DisconnectReason? reason) => _isConnected = false;

        #endregion
    }
}
