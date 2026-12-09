using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>A room controller that exposes an <see cref="RTVIHandler" /> and a settable connection state.</summary>
    internal sealed class TestRoomController : IConvaiRoomController
    {
        public TestRoomController(RTVIHandler handler) => RTVIHandler = handler;

        public Func<RoomConnectRequest, CancellationToken, Task<RoomConnectionAttemptResult>> InitializeHandler { get; set; }
        public Func<CancellationToken, Task> DisconnectHandler { get; set; }

        /// <summary>The stored session id each initialize was given, in call order.</summary>
        public List<string> StoredSessionIds { get; } = new();
        public List<string> CharacterIds { get; } = new();

        public bool HasRoomDetails => true;
        public bool IsConnectedToRoom { get; set; } = true;
        public string SessionID => "session";
        public string CharacterSessionID => null;
        public string RoomName => "room";
        public string RoomURL => null;
        public string Token => null;
        public string ResolvedSpeakerId => null;
        public string RequestTraceId => null;
        public string ResolvedEndUserId => null;
        public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
        public RTVIHandler RTVIHandler { get; }
        RTVIHandler IRoomConnectionState.RTVIHandler => RTVIHandler;
        public Convai.Runtime.Networking.Transport.IRealtimeTransport Transport => null;
        public IRoomFacade CurrentRoom => null;
        public event Action<Convai.Runtime.Networking.Transport.DisconnectReason>
            OnUnexpectedRoomDisconnected;
        internal void RaiseUnexpectedDisconnect(Convai.Runtime.Networking.Transport.DisconnectReason reason) =>
            OnUnexpectedRoomDisconnected?.Invoke(reason);
        public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
        public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }
        public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions, CancellationToken cancellationToken = default)
        {
            StoredSessionIds.Add(joinOptions.StoredSessionId);
            CharacterIds.Add(joinOptions.CharacterId);
            return InitializeHandler?.Invoke(joinOptions, cancellationToken) ?? throw new NotSupportedException();
        }
        public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) =>
            DisconnectHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
        public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
        public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
        public void Dispose() { }
    }
}
