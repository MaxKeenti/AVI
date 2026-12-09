using System;
using System.Threading;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Room;

namespace Convai.Runtime.Core.Coordinators
{
    /// <summary>
    ///     Coordinates room connection lifecycle including connect, disconnect, and reconnection.
    ///     Extracted from ConvaiRoomManager to enable focused testing and clear responsibility boundaries.
    /// </summary>
    /// <remarks>
    ///     This coordinator owns all connection state transitions and retry logic.
    ///     It delegates actual transport operations to injected dependencies.
    /// </remarks>
    public interface IRoomConnectionCoordinator
    {
        #region State

        /// <summary>
        ///     Current session connection state.
        /// </summary>
        public SessionState CurrentState { get; }

        /// <summary>
        ///     Whether the session is currently connected (Connected or Reconnecting states).
        /// </summary>
        public bool IsConnected { get; }

        /// <summary>
        ///     The current active session, or <see cref="RoomSession.Empty" /> if not connected.
        /// </summary>
        public RoomSession CurrentSession { get; }

        #endregion

        #region Basic Connection

        /// <summary>
        ///     Initiates a connection to the Convai backend.
        /// </summary>
        /// <param name="options">
        ///     Options for this connect, or null for the room's configuration. A connect without options joins an
        ///     attempt in flight or returns the connected session; one with options is refused unless the room is
        ///     disconnected or failed.
        /// </param>
        /// <param name="ct">Cancellation token for the operation.</param>
        /// <returns>Operation resolving with the established session.</returns>
        /// <exception cref="OperationCanceledException">If the operation is cancelled.</exception>
        public IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options = null,
            CancellationToken ct = default);

        /// <summary>
        ///     Gracefully disconnects from the current session.
        /// </summary>
        /// <param name="ct">Cancellation token for the operation.</param>
        /// <returns>Operation completing when disconnection is complete.</returns>
        public IConvaiOperation<Unit> DisconnectAsync(CancellationToken ct = default);

        #endregion
    }

    /// <summary>The coordinator's session state changes, heard only by the room manager that owns it.</summary>
    internal interface IRoomConnectionStateSource
    {
        /// <summary>Fired when the session state changes.</summary>
        public event Action<SessionStateChanged> StateChanged;
    }
}
