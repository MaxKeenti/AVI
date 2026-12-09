using System;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
// Type alias to disambiguate LiveKit types from abstraction interfaces
using TransportTrackKind = Convai.Runtime.Networking.Transport.TrackKind;
using ITrack = Convai.Runtime.Networking.Tracks.ITrack;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="IRemoteAudioTrack" /> wrapping the LiveKit WebGL RemoteTrack.
    /// </summary>
    /// <remarks>
    ///     Audio plays through browser HTML audio elements, not a Unity AudioSource, and needs a user
    ///     gesture before it starts. Playback goes through <see cref="WebGLAudioStreamFactory" />.
    /// </remarks>
    internal sealed class WebGLRemoteAudioTrack : IRemoteAudioTrack, IRemoteAudioControlTrack
    {
        #region Private Fields

        private readonly WebGLRemoteParticipant _participant;

        #endregion

        #region Constructor

        /// <summary>
        ///     Creates a new WebGL remote audio track wrapper.
        /// </summary>
        /// <param name="track">The LiveKit remote track to wrap.</param>
        /// <param name="participant">The participant who published this track.</param>
        /// <param name="trackName">The track name from the publication.</param>
        public WebGLRemoteAudioTrack(RemoteTrack track, WebGLRemoteParticipant participant, string trackName = null)
        {
            UnderlyingTrack = track ?? throw new ArgumentNullException(nameof(track));
            _participant = participant ?? throw new ArgumentNullException(nameof(participant));
            Name = trackName ?? "audio";
        }

        #endregion

        #region ITrack Properties

        /// <inheritdoc />
        public string Sid => UnderlyingTrack.Sid;

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public TransportTrackKind Kind => TransportTrackKind.Audio;

        /// <inheritdoc />
        public bool IsMuted { get; }

        /// <inheritdoc />
        /// <remarks>
        ///     On WebGL, mute change events are not currently forwarded from the underlying SDK.
        ///     This event is declared for interface compliance but will not fire.
        /// </remarks>
#pragma warning disable CS0067 // Event is never used
        public event Action<bool> MuteChanged;
#pragma warning restore CS0067

        #endregion

        #region IRemoteTrack Properties

        /// <inheritdoc />
        public IRemoteParticipant Participant => _participant;

        /// <inheritdoc />
        public bool IsSubscribed { get; private set; } = true;

        #endregion

        #region Internal Methods

        internal void SetSubscribed(bool subscribed) => IsSubscribed = subscribed;

        /// <remarks>
        ///     Enables or disables the track's publication, so the server stops or resumes sending this
        ///     character's audio, as the native track does.
        /// </remarks>
        public void SetRemoteAudioEnabled(bool enabled)
        {
            if (_participant.UnderlyingParticipant.GetTrackPublicationBySid(Sid) is RemoteTrackPublication publication)
                publication.SetEnabled(enabled);
            else
                ConvaiLogger.Warning($"No publication found for remote audio track '{Sid}'.", LogCategory.Audio);
        }

        internal RemoteTrack UnderlyingTrack { get; }

        #endregion
    }
}
