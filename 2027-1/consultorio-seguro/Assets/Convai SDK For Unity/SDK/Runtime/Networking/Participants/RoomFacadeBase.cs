using System;
using System.Collections.Generic;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Tracks;

namespace Convai.Runtime.Networking.Participants
{
    /// <summary>
    ///     Participant registry, lookups and event raising shared by the transport room facades.
    ///     Subclasses translate vendor room callbacks into the protected helpers.
    /// </summary>
    internal abstract class RoomFacadeBase<TRemote> : IRoomFacade, ILocalConnectionQualitySource
        where TRemote : class, IRemoteParticipant, IDisposable
    {
        private readonly Dictionary<string, TRemote> _remoteParticipants = new();
        private IRemoteParticipant[] _remoteParticipantsSnapshot = Array.Empty<IRemoteParticipant>();
        private bool _remoteParticipantsDirty = true;

        /// <inheritdoc />
        public abstract string Sid { get; }

        /// <inheritdoc />
        public abstract string Name { get; }

        /// <inheritdoc />
        public abstract bool IsConnected { get; }

        /// <inheritdoc />
        public abstract ILocalParticipant LocalParticipant { get; }

        /// <inheritdoc />
        public IReadOnlyList<IRemoteParticipant> RemoteParticipants
        {
            get
            {
                if (!_remoteParticipantsDirty) return _remoteParticipantsSnapshot;

                var snapshot = _remoteParticipants.Count == 0
                    ? Array.Empty<IRemoteParticipant>()
                    : new IRemoteParticipant[_remoteParticipants.Count];
                int i = 0;
                foreach (TRemote participant in _remoteParticipants.Values) snapshot[i++] = participant;

                _remoteParticipantsSnapshot = snapshot;
                _remoteParticipantsDirty = false;
                return _remoteParticipantsSnapshot;
            }
        }

        /// <inheritdoc />
        public IEnumerable<IParticipant> AllParticipants
        {
            get
            {
                ILocalParticipant local = LocalParticipant;
                if (local != null) yield return local;
                foreach (TRemote participant in _remoteParticipants.Values) yield return participant;
            }
        }

        /// <inheritdoc />
        public int RemoteParticipantCount => _remoteParticipants.Count;

        /// <inheritdoc />
        public ConnectionQuality LocalConnectionQuality { get; private set; }

        /// <inheritdoc />
        public bool TryGetParticipantBySid(string sid, out IRemoteParticipant participant)
        {
            bool found = TryGetRemoteParticipant(sid, out TRemote remote);
            participant = remote;
            return found;
        }

        /// <inheritdoc />
        public bool TryGetParticipantByIdentity(string identity, out IRemoteParticipant participant)
        {
            foreach (TRemote remote in _remoteParticipants.Values)
            {
                if (remote.Identity != identity) continue;

                participant = remote;
                return true;
            }

            participant = null;
            return false;
        }

        /// <inheritdoc />
        public event Action<IRemoteParticipant> ParticipantJoined;

        /// <inheritdoc />
        public event Action<IRemoteParticipant> ParticipantLeft;

        /// <inheritdoc />
        public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackSubscribed;

        /// <inheritdoc />
        public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackUnsubscribed;

        /// <inheritdoc />
        public event Action<ConnectionQuality> LocalConnectionQualityChanged;

        protected bool TryGetRemoteParticipant(string sid, out TRemote participant)
        {
            if (sid != null) return _remoteParticipants.TryGetValue(sid, out participant);

            participant = null;
            return false;
        }

        /// <summary>
        ///     Registers a participant, disposing any wrapper it replaces. <paramref name="announce" /> is false
        ///     while hydrating participants already in the room when the facade is built.
        /// </summary>
        protected void AddRemoteParticipant(TRemote participant, bool announce)
        {
            if (_remoteParticipants.TryGetValue(participant.Sid, out TRemote existing)) DisposeQuietly(existing);

            _remoteParticipants[participant.Sid] = participant;
            _remoteParticipantsDirty = true;
            if (announce) ParticipantJoined?.Invoke(participant);
        }

        protected void RemoveRemoteParticipant(string sid)
        {
            if (!TryGetRemoteParticipant(sid, out TRemote participant)) return;

            _remoteParticipants.Remove(sid);
            _remoteParticipantsDirty = true;
            ParticipantLeft?.Invoke(participant);
            DisposeQuietly(participant);
        }

        protected void DisposeRemoteParticipants()
        {
            foreach (TRemote participant in _remoteParticipants.Values) DisposeQuietly(participant);

            _remoteParticipants.Clear();
            _remoteParticipantsSnapshot = Array.Empty<IRemoteParticipant>();
            _remoteParticipantsDirty = false;
        }

        protected void RaiseAudioTrackSubscribed(IRemoteAudioTrack track, TRemote participant) =>
            AudioTrackSubscribed?.Invoke(track, participant);

        protected void RaiseAudioTrackUnsubscribed(IRemoteAudioTrack track, TRemote participant) =>
            AudioTrackUnsubscribed?.Invoke(track, participant);

        protected void SetLocalConnectionQuality(ConnectionQuality quality)
        {
            if (quality == LocalConnectionQuality) return;

            LocalConnectionQuality = quality;
            LocalConnectionQualityChanged?.Invoke(quality);
        }

        private static void DisposeQuietly(TRemote participant)
        {
            try
            {
                participant.Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}
