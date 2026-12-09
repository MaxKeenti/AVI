using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>A transport that connects instantly and never raises remote events.</summary>
#pragma warning disable CS0067 // Events satisfy IRealtimeTransport; not raised in this stub.
    internal sealed class MockRealtimeTransport : IRealtimeTransport
    {
        public TransportState State { get; private set; } = TransportState.Disconnected;
        public TransportSessionInfo? CurrentSession => null;
        public bool IsAudioPlaybackActive => false;
        public bool IsConnected => State == TransportState.Connected;
        public IRoomFacade Room { get; set; }
        internal Func<ReadOnlyMemory<byte>, CancellationToken, Task> Send;

        public event Action<DataPacket> DataReceived;
        public event Action<TransportSessionInfo> Connected;
        public event Action<DisconnectReason> Disconnected;
        public event Action<TransportError> ConnectionFailed;
        public event Action<TransportState> StateChanged;
        public event Action<TransportParticipantInfo> ParticipantConnected;
        public event Action<TransportParticipantInfo> ParticipantDisconnected;
        public event Action<TrackInfo> TrackSubscribed;
        public event Action<TrackInfo> TrackUnsubscribed;

        public Task SendDataAsync(ReadOnlyMemory<byte> payload, bool reliable = true, string topic = null,
            string[] destinationIdentities = null, CancellationToken ct = default) => Send?.Invoke(payload, ct) ?? Task.CompletedTask;

        public Task<bool> ConnectAsync(string url, string token, TransportConnectOptions options = null,
            CancellationToken ct = default)
        {
            State = TransportState.Connected;
            StateChanged?.Invoke(State);
            return Task.FromResult(true);
        }

        public Task DisconnectAsync(DisconnectReason reason = DisconnectReason.ClientInitiated,
            CancellationToken ct = default)
        {
            State = TransportState.Disconnected;
            StateChanged?.Invoke(State);
            Disconnected?.Invoke(reason);
            return Task.CompletedTask;
        }

        public void EnableAudio() { }

        public bool CanEnableAudio() => true;
        public void Dispose() => State = TransportState.Disconnected;
    }
#pragma warning restore CS0067
}
