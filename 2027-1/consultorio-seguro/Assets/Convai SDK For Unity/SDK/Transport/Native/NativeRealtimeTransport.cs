using LogLevel = Convai.Domain.Logging.LogLevel;
using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using LiveKit;
using LiveKit.Proto;
using ILogger = Convai.Domain.Logging.ILogger;
using NativeDisconnectReason = LiveKit.Proto.DisconnectReason;
// Type aliases to disambiguate between LiveKit.Proto and Transport types
using TransportDisconnectReason = Convai.Runtime.Networking.Transport.DisconnectReason;
using TransportParticipantInfo = Convai.Runtime.Networking.Transport.TransportParticipantInfo;
using TransportTrackInfo = Convai.Runtime.Networking.Transport.TrackInfo;
using TransportTrackKind = Convai.Runtime.Networking.Transport.TrackKind;
using LKRemoteTrack = LiveKit.IRemoteTrack;
using RoomOptions = LiveKit.RoomOptions;
using TrackKind = LiveKit.Proto.TrackKind;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Native (desktop/mobile) implementation of <see cref="IRealtimeTransport" />.
    ///     Wraps the LiveKit native backend and adds audio track management.
    /// </summary>
    /// <remarks>
    ///     Key native-specific behaviors:
    ///     <list type="bullet">
    ///         <item>
    ///             <description>Uses async/await for all operations</description>
    ///         </item>
    ///         <item>
    ///             <description>Audio plays through Unity AudioSource components</description>
    ///         </item>
    ///         <item>
    ///             <description>No user gesture required for audio</description>
    ///         </item>
    ///     </list>
    /// </remarks>
    internal class NativeRealtimeTransport : IRealtimeTransport
    {
        #region Constructor

        /// <summary>
        ///     Creates a new native transport instance.
        /// </summary>
        /// <param name="backend">The underlying LiveKit room backend.</param>
        /// <param name="logger">Logger for diagnostic messages.</param>
        public NativeRealtimeTransport(LiveKitRoomBackend backend, ILogger logger)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _logger = (logger ?? throw new ArgumentNullException(nameof(logger))).WithSource("NativeTransport", LogCategory.Transport);

            // Subscribe to backend events.
            _backend.DataPacketReceived += OnDataPacketReceived;
            _backend.RoomDisconnected += OnRoomDisconnected;
            _backend.RoomReconnecting += OnRoomReconnecting;
            _backend.RoomReconnected += OnRoomReconnected;
            _backend.ParticipantConnected += OnParticipantConnected;
            _backend.ParticipantDisconnected += OnParticipantDisconnected;
            _backend.TrackSubscribed += OnTrackSubscribed;
            _backend.TrackUnsubscribed += OnTrackUnsubscribed;
        }

        #endregion

        #region IRealtimeTransport - Data Methods

        /// <inheritdoc />
        public async Task SendDataAsync(ReadOnlyMemory<byte> payload, bool reliable = true, string topic = null,
            string[] destinationIdentities = null, CancellationToken ct = default)
        {
            if (_backend.Room?.LocalParticipant == null)
            {
                _logger.Warning("Room not connected. Cannot send data.");
                throw new InvalidOperationException(
                    "Room not connected. Cannot send data because no local participant is available.");
            }

            try
            {
                await _backend.SendDataAsync(payload, reliable, topic ?? string.Empty, ct, destinationIdentities);
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                    _logger.Error($"Error sending data: {ex.Message}");
                throw;
            }
        }

        #endregion

        #region IDisposable

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _isDisconnecting = true;

            // Unsubscribe from events
            _backend.DataPacketReceived -= OnDataPacketReceived;
            _backend.RoomDisconnected -= OnRoomDisconnected;
            _backend.RoomReconnecting -= OnRoomReconnecting;
            _backend.RoomReconnected -= OnRoomReconnected;
            _backend.ParticipantConnected -= OnParticipantConnected;
            _backend.ParticipantDisconnected -= OnParticipantDisconnected;
            _backend.TrackSubscribed -= OnTrackSubscribed;
            _backend.TrackUnsubscribed -= OnTrackUnsubscribed;

            DisposeRoomFacade();
            _currentSession = null;

            GC.SuppressFinalize(this);
        }

        #endregion

        #region Helper Methods

        private void SetState(TransportState newState)
        {
            if (State == newState) return;
            State = newState;
            StateChanged?.Invoke(newState);
        }

        #endregion

        #region Private Fields

        private readonly LiveKitRoomBackend _backend;
        private readonly ILogger _logger;

        private TransportSessionInfo? _currentSession;
        private bool _isDisconnecting;
        private bool _disposed;

        #endregion

        #region IRealtimeTransport - State Properties

        /// <inheritdoc />
        public TransportState State { get; private set; } = TransportState.Disconnected;

        /// <inheritdoc />
        public TransportSessionInfo? CurrentSession => _currentSession;

        /// <inheritdoc />
        public bool IsAudioPlaybackActive => true;

        /// <inheritdoc />
        public bool IsConnected => State == TransportState.Connected;

        /// <inheritdoc />
        public IRoomFacade Room { get; private set; }

        #endregion

        #region IRealtimeTransport - Events

        /// <inheritdoc />
        public event Action<TransportSessionInfo> Connected;

        /// <inheritdoc />
        public event Action<TransportDisconnectReason> Disconnected;

        /// <inheritdoc />
        public event Action<TransportError> ConnectionFailed;

        /// <inheritdoc />
        public event Action<TransportState> StateChanged;

        /// <inheritdoc />
        public event Action<DataPacket> DataReceived;

        /// <inheritdoc />
        public event Action<TransportParticipantInfo> ParticipantConnected;

        /// <inheritdoc />
        public event Action<TransportParticipantInfo> ParticipantDisconnected;

        /// <inheritdoc />
        public event Action<TransportTrackInfo> TrackSubscribed;

        /// <inheritdoc />
        public event Action<TransportTrackInfo> TrackUnsubscribed;

        #endregion

        #region IRealtimeTransport - Connection Methods

        /// <inheritdoc />
        public async Task<bool> ConnectAsync(string url, string token, TransportConnectOptions options = null,
            CancellationToken ct = default)
        {
            if (State != TransportState.Disconnected)
            {
                _logger.Warning("Already connected or connecting");
                return false;
            }

            SetState(TransportState.Connecting);

            try
            {
                RoomOptions roomOptions = options != null
                    ? new RoomOptions
                    {
                        AutoSubscribe = options.AutoSubscribe,
                        AdaptiveStream = options.AdaptiveStream,
                        Dynacast = options.Dynacast,
                        SinglePeerConnection = options.SinglePeerConnection
                    }
                    : null;

                LiveKitConnectResult result = await _backend.ConnectAsync(url, token, roomOptions, ct);

                if (result.Success)
                {
                    _currentSession = new TransportSessionInfo(
                        result.RoomName ?? _backend.Room?.Name ?? "Unknown",
                        result.SessionId,
                        localParticipantId: _backend.Room?.LocalParticipant?.Sid,
                        localParticipantIdentity: _backend.Room?.LocalParticipant?.Identity,
                        connectedAt: DateTime.UtcNow
                    );

                    DisposeRoomFacade();
                    Room = _backend.Room != null ? new NativeRoomFacade(_backend.Room) : null;

                    SetState(TransportState.Connected);
                    Connected?.Invoke(_currentSession.Value);
                    if (_logger.IsEnabled(LogLevel.Info))
                        _logger.Info($"Connected to room: {_currentSession.Value.RoomName}");
                    return true;
                }

                SetState(TransportState.Disconnected);
                ConnectionFailed?.Invoke(new TransportError(result.ErrorMessage ?? "Connection failed",
                    TransportErrorCode.NetworkError));
                return false;
            }
            catch (OperationCanceledException)
            {
                SetState(TransportState.Disconnected);
                _logger.Warning("Connection cancelled");
                return false;
            }
            catch (Exception ex)
            {
                SetState(TransportState.Disconnected);
                ConnectionFailed?.Invoke(new TransportError(ex.Message, TransportErrorCode.Unknown, ex));
                if (_logger.IsEnabled(LogLevel.Error))
                    _logger.Error($"Connection error: {ex.Message}");
                return false;
            }
        }

        /// <inheritdoc />
        public async Task DisconnectAsync(TransportDisconnectReason reason = TransportDisconnectReason.ClientInitiated,
            CancellationToken ct = default)
        {
            if (_isDisconnecting || State == TransportState.Disconnected) return;

            _isDisconnecting = true;
            SetState(TransportState.Disconnecting);

            try
            {
                await _backend.DisconnectAsync(reason, ct);

                _currentSession = null;
                DisposeRoomFacade();
                SetState(TransportState.Disconnected);
                Disconnected?.Invoke(reason);
                _logger.Info("Disconnected");
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Warning))
                    _logger.Warning($"Error during disconnect: {ex.Message}");
                SetState(TransportState.Disconnected);
                Disconnected?.Invoke(TransportDisconnectReason.TransportError);
            }
            finally
            {
                _isDisconnecting = false;
            }
        }

        #endregion

        #region IRealtimeTransport - Audio Methods

        /// <inheritdoc />
        public void EnableAudio()
        {
            // On native platforms, audio is always enabled - this is a no-op
        }

        /// <inheritdoc />
        public bool CanEnableAudio()
        {
            // On native platforms, audio is always available
            return true;
        }

        private void DisposeRoomFacade()
        {
            if (Room == null) return;

            try
            {
                if (Room is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Warning))
                    _logger.Warning($"Error disposing room facade: {ex.Message}");
            }
            finally
            {
                Room = null;
            }
        }

        #endregion

        #region Event Handlers

        private void OnDataPacketReceived(DataPacket packet)
        {
            if (_isDisconnecting) return;
            DataReceived?.Invoke(packet);
        }

        private void OnRoomDisconnected(Room room, NativeDisconnectReason reason)
        {
            if (_isDisconnecting) return;

            _currentSession = null;
            DisposeRoomFacade();
            SetState(TransportState.Disconnected);
            Disconnected?.Invoke(NativeDisconnectReasonMapper.Map(reason));
        }

        private void OnRoomReconnecting(Room room)
        {
            if (_isDisconnecting) return;
            SetState(TransportState.Reconnecting);
        }

        private void OnRoomReconnected(Room room)
        {
            if (_isDisconnecting) return;
            SetState(TransportState.Connected);
        }

        private void OnParticipantConnected(Participant participant)
        {
            if (_isDisconnecting) return;
            ParticipantConnected?.Invoke(new TransportParticipantInfo(
                participant.Sid,
                participant.Identity,
                participant is LocalParticipant,
                participant.Metadata
            ));
        }

        private void OnParticipantDisconnected(Participant participant)
        {
            if (_isDisconnecting) return;
            ParticipantDisconnected?.Invoke(new TransportParticipantInfo(
                participant.Sid,
                participant.Identity,
                false,
                participant.Metadata
            ));
        }

        private void OnTrackSubscribed(LKRemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (_isDisconnecting) return;
            TrackSubscribed?.Invoke(new TransportTrackInfo(
                track.Sid,
                participant.Sid,
                participant.Identity,
                track.Kind == TrackKind.KindAudio ? TransportTrackKind.Audio : TransportTrackKind.Video,
                publication.Name
            ));
        }

        private void OnTrackUnsubscribed(LKRemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (_isDisconnecting) return;
            TrackUnsubscribed?.Invoke(new TransportTrackInfo(
                track.Sid,
                participant.Sid,
                participant.Identity,
                track.Kind == TrackKind.KindAudio ? TransportTrackKind.Audio : TransportTrackKind.Video,
                publication.Name
            ));
        }

        #endregion
    }
}
