using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Participants;

namespace Convai.Runtime.Networking.Transport
{
    /// <summary>Why a transport left its room. Native and WebGL transports report the same vocabulary.</summary>
    public enum DisconnectReason
    {
        /// <summary>The local side asked to disconnect.</summary>
        ClientInitiated,

        /// <summary>Another participant joined with this identity.</summary>
        DuplicateIdentity,

        /// <summary>The media server shut down.</summary>
        ServerShutdown,

        /// <summary>The server removed this participant.</summary>
        ParticipantRemoved,

        /// <summary>The room was deleted server-side.</summary>
        RoomDeleted,

        /// <summary>The join handshake failed.</summary>
        JoinFailure,

        /// <summary>Credentials were rejected.</summary>
        AuthenticationFailure,

        /// <summary>The connection or native transport failed.</summary>
        TransportError,

        /// <summary>No usable reason was reported; also the FFI panic path.</summary>
        Unknown,

        /// <summary>
        ///     The server ended the session (it sent <c>session-ending</c>, for example after an idle
        ///     timeout) and closed the room. The room is gone, so it is not rejoined.
        /// </summary>
        ServerSessionEnded
    }

    /// <summary>Represents a received transport data packet.</summary>
    public readonly struct DataPacket
    {
        public DataPacket(ReadOnlyMemory<byte> payload, string topic, DataPacketKind kind, string participantId)
        {
            Payload = payload;
            Topic = topic;
            Kind = kind;
            ParticipantId = participantId;
        }

        public ReadOnlyMemory<byte> Payload { get; }
        public string Topic { get; }
        public DataPacketKind Kind { get; }
        public string ParticipantId { get; }
    }

    /// <summary>Represents the kind of a received data packet.</summary>
    public enum DataPacketKind
    {
        Reliable,
        Lossy
    }

    /// <summary>
    ///     High-level abstraction for real-time communication transport.
    ///     Provides unified, platform-agnostic API for connection, audio playback, and data exchange.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This interface serves as the primary facade for real-time communication,
    ///         abstracting the differences between native LiveKit SDK and WebGL LiveKit SDK.
    ///     </para>
    ///     <para>
    ///         <see cref="DataReceived" /> exposes raw transport data for higher-level protocol handling,
    ///         and <see cref="IsAudioPlaybackActive" /> reports whether audio playback is active.
    ///     </para>
    /// </remarks>
    public interface IRealtimeTransport : IDisposable
    {
        #region Data Events

        /// <summary>
        ///     Raised when raw data is received from a remote participant.
        ///     Protocol-level parsing (e.g., RTVI messages) should happen at a higher layer.
        /// </summary>
        public event Action<DataPacket> DataReceived;

        #endregion

        #region Data Methods

        /// <summary>
        ///     Sends data to remote participants.
        /// </summary>
        /// <param name="payload">Data payload bytes.</param>
        /// <param name="reliable">Whether to use reliable (ordered) delivery.</param>
        /// <param name="topic">Optional topic for message routing.</param>
        /// <param name="destinationIdentities">
        ///     Specific participant identities to send to.
        ///     Null or empty sends to all participants.
        /// </param>
        /// <param name="ct">Cancellation token.</param>
        public Task SendDataAsync(
            ReadOnlyMemory<byte> payload,
            bool reliable = true,
            string topic = null,
            string[] destinationIdentities = null,
            CancellationToken ct = default);

        #endregion

        #region State Properties

        /// <summary>
        ///     Gets the current transport connection state.
        /// </summary>
        public TransportState State { get; }

        /// <summary>
        ///     Gets the current session information.
        ///     Null when not connected.
        /// </summary>
        public TransportSessionInfo? CurrentSession { get; }

        /// <summary>
        ///     Gets whether audio playback is active. False on WebGL until a user gesture has enabled it.
        /// </summary>
        public bool IsAudioPlaybackActive { get; }

        /// <summary>
        ///     Gets whether the transport is currently connected.
        /// </summary>
        public bool IsConnected { get; }

        /// <summary>
        ///     Gets the room facade providing access to participants and tracks.
        ///     Null when not connected.
        /// </summary>
        /// <remarks>
        ///     The room facade provides platform-agnostic access to:
        ///     <list type="bullet">
        ///         <item>
        ///             <description>Local participant with track publishing</description>
        ///         </item>
        ///         <item>
        ///             <description>Remote participants with subscribed tracks</description>
        ///         </item>
        ///         <item>
        ///             <description>Track subscription events</description>
        ///         </item>
        ///     </list>
        /// </remarks>
        public IRoomFacade Room { get; }

        #endregion

        #region Connection Events

        /// <summary>
        ///     Raised when successfully connected to the room.
        /// </summary>
        public event Action<TransportSessionInfo> Connected;

        /// <summary>
        ///     Raised when disconnected from the room.
        /// </summary>
        public event Action<DisconnectReason> Disconnected;

        /// <summary>
        ///     Raised when a connection attempt fails.
        /// </summary>
        public event Action<TransportError> ConnectionFailed;

        /// <summary>
        ///     Raised when the transport state changes, including <see cref="TransportState.Reconnecting" /> and
        ///     the return to <see cref="TransportState.Connected" /> after a reconnect.
        /// </summary>
        public event Action<TransportState> StateChanged;

        #endregion

        #region Participant Events

        /// <summary>
        ///     Raised when a remote participant joins the room.
        /// </summary>
        public event Action<TransportParticipantInfo> ParticipantConnected;

        /// <summary>
        ///     Raised when a remote participant leaves the room.
        /// </summary>
        public event Action<TransportParticipantInfo> ParticipantDisconnected;

        /// <summary>
        ///     Raised when a track is subscribed from a remote participant.
        /// </summary>
        public event Action<TrackInfo> TrackSubscribed;

        /// <summary>
        ///     Raised when a track subscription ends.
        /// </summary>
        public event Action<TrackInfo> TrackUnsubscribed;

        #endregion

        #region Connection Methods

        /// <summary>
        ///     Connects to the real-time transport room.
        /// </summary>
        /// <param name="url">Transport server URL (e.g., LiveKit server URL).</param>
        /// <param name="token">Authentication token for the room.</param>
        /// <param name="options">Optional connection options.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>True if connection succeeded; false otherwise.</returns>
        public Task<bool> ConnectAsync(
            string url,
            string token,
            TransportConnectOptions options = null,
            CancellationToken ct = default);

        /// <summary>
        ///     Disconnects from the transport room.
        /// </summary>
        /// <param name="reason">Reason for disconnection.</param>
        /// <param name="ct">Cancellation token.</param>
        public Task DisconnectAsync(
            DisconnectReason reason = DisconnectReason.ClientInitiated,
            CancellationToken ct = default);

        #endregion

        #region Audio Methods

        /// <summary>
        ///     Activates audio playback capability.
        ///     On WebGL, this must be called from a user gesture context (e.g., button click).
        ///     On native platforms, this is a no-op.
        /// </summary>
        public void EnableAudio();

        /// <summary>
        ///     Checks if audio playback can currently be activated.
        ///     On WebGL, returns false if not in user gesture context.
        /// </summary>
        /// <returns>True if EnableAudio is likely to succeed.</returns>
        public bool CanEnableAudio();

        #endregion
    }
}
