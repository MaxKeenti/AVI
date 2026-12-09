using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;

namespace Convai.Runtime.Core.Coordinators
{
    /// <summary>
    ///     Implementation of <see cref="IRoomConnectionCoordinator" /> for managing room connections.
    /// </summary>
    /// <remarks>
    ///     This coordinator wraps the existing connection infrastructure (ConvaiRoomController,
    ///     SessionStateMachine) and exposes a simplified interface for connection management.
    ///     Uses delegates to integrate with ConvaiRoomManager's connection methods without tight coupling.
    /// </remarks>
    internal sealed class RoomConnectionCoordinator : IRoomConnectionCoordinator, IRoomConnectionStateSource, IDisposable
    {
        private readonly IRoomConnectionRuntimeAdapter _connectionRuntimeAdapter;
        private readonly object _lock = new();
        private readonly ILogger _logger;
        private Task<RoomSession> _connectTask;
        private Task _clearFailedSessionTask;
        private RoomSession _currentSession = RoomSession.Empty;
        private bool _disposed;

        public RoomConnectionCoordinator(
            IRoomConnectionRuntimeAdapter connectionRuntimeAdapter,
            ILogger logger = null)
        {
            _connectionRuntimeAdapter = connectionRuntimeAdapter ??
                                        throw new ArgumentNullException(nameof(connectionRuntimeAdapter));
            _logger = logger.WithSource(nameof(RoomConnectionCoordinator), LogCategory.Transport);
            _connectionRuntimeAdapter.StateChanged += HandleRuntimeStateChanged;
        }

        /// <summary>
        ///     Disposes the coordinator.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connectionRuntimeAdapter.StateChanged -= HandleRuntimeStateChanged;
        }

        /// <inheritdoc />
        public SessionState CurrentState => _connectionRuntimeAdapter.CurrentState;

        /// <inheritdoc />
        public bool IsConnected => _connectionRuntimeAdapter.IsConnected;

        /// <inheritdoc />
        public RoomSession CurrentSession
        {
            get
            {
                lock (_lock)
                    return _currentSession;
            }
        }

        /// <inheritdoc />
        public event Action<SessionStateChanged> StateChanged;

        /// <inheritdoc />
        public IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options = null,
            CancellationToken ct = default) =>
            ConvaiOperation<RoomSession>.FromTask(ConnectAsyncCore(options, ct));

        /// <inheritdoc />
        public IConvaiOperation<Unit> DisconnectAsync(CancellationToken ct = default) =>
            ConvaiOperation<Unit>.FromTask(DisconnectAsyncCore(ct));

        private async Task<RoomSession> ConnectAsyncCore(RoomSessionConnectOptions options, CancellationToken ct)
        {
            if (!_connectionRuntimeAdapter.CanConnect)
            {
                _logger?.Warning("ConnectAsync rejected because the host is disabled.");
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionFailed,
                    "ConnectAsync rejected because the host is disabled.");
            }

            if (IsConnected)
                return EnsureConnectedSessionWithoutOptions(options);

            if (CurrentState == SessionState.Error)
            {
                // A failed attempt leaves the session in Error, and Error only leads back to
                // Disconnected. Closing what the failure left behind is that step; the connect then
                // starts from a clean session, which is what every Try again after a failure needs.
                // Refusing here instead meant nothing could connect again until the host rebuilt
                // its room ownership.
                //
                // Connects that overlap here (a double-tapped Try again) share one clearing, the way
                // connects from Disconnected share one attempt below, so the teardown runs once. The
                // clearing is not cancelled with any one caller: it releases what the failure left
                // behind, which every caller needs, and each caller observes its own token after it.
                Task clearing;
                lock (_lock)
                {
                    if (_clearFailedSessionTask is { IsCompleted: false })
                    {
                        clearing = _clearFailedSessionTask;
                    }
                    else
                    {
                        _logger?.Info("Clearing the failed session before connecting again.");
                        _clearFailedSessionTask = clearing = DisconnectAsyncCore(CancellationToken.None);
                    }
                }

                await clearing;
                ct.ThrowIfCancellationRequested();

                // A caller that joined the clearing can find another already connecting, which it then
                // waits for below; only a session still failed, or closing, cannot be connected.
                if (CurrentState is SessionState.Error or SessionState.Disconnecting)
                {
                    if (_logger?.IsEnabled(LogLevel.Warning) == true)
                        _logger?.Warning($"The failed session could not be cleared (state {CurrentState}).");
                    throw new ConvaiOperationException(
                        SessionErrorCodes.ConnectionFailed,
                        "ConnectAsync could not clear the failed session before connecting again.");
                }
            }

            if (CurrentState == SessionState.Disconnected)
            {
                if (!_connectionRuntimeAdapter.HasStarted)
                {
                    _logger?.Info("Waiting for host startup to complete before connect.");

                    if (!await _connectionRuntimeAdapter.WaitForStartCompletionAsync(ct))
                    {
                        _logger?.Error("Host startup did not complete before connect.");
                        throw new ConvaiOperationException(
                            SessionErrorCodes.ConnectionTimeout,
                            "Host startup did not complete before connect.");
                    }
                }

                if (!_connectionRuntimeAdapter.PrepareConnection())
                {
                    _logger?.Warning(
                        "ConnectAsync aborted because connection preparation failed.");
                    throw new ConvaiOperationException(
                        SessionErrorCodes.ConnectionFailed,
                        "ConnectAsync aborted because connection preparation failed.");
                }

                Task<RoomSession> connectTask;
                lock (_lock)
                {
                    if (_connectTask is { IsCompleted: false })
                    {
                        if (options != null)
                            throw OptionsRefused();
                        connectTask = _connectTask;
                    }
                    else
                    {
                        _connectTask = connectTask = ExecuteConnectAttemptAsync(options, ct);
                    }
                }

                return await connectTask;
            }

            if (CurrentState == SessionState.Connecting)
            {
                if (options != null)
                    throw OptionsRefused();

                _logger?.Info("ConnectAsync waiting for the active connection attempt.");

                bool connected = await _connectionRuntimeAdapter.WaitForConnectionResolutionAsync(ct);
                if (connected)
                    return EnsureConnectedSession();

                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionFailed,
                    "The active connection attempt did not resolve successfully.");
            }

            if (CurrentState == SessionState.Disconnecting)
            {
                _logger?.Warning("ConnectAsync called while disconnecting.");
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    "ConnectAsync cannot proceed while disconnecting.");
            }

            return IsConnected
                ? EnsureConnectedSessionWithoutOptions(options)
                : throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionFailed,
                    "ConnectAsync could not establish a room session.");
        }

        private RoomSession EnsureConnectedSessionWithoutOptions(RoomSessionConnectOptions options) =>
            options == null ? EnsureConnectedSession() : throw OptionsRefused();

        // Options describe a new connection. Joining one already made or under way would drop them silently.
        private ConvaiOperationException OptionsRefused()
        {
            _logger?.Warning("ConnectAsync with options refused because the room is already connecting or connected.");
            return new ConvaiOperationException(
                SessionErrorCodes.SessionInvalidState,
                "ConnectAsync with options needs a disconnected room. Disconnect first, then connect with the options.");
        }

        private async Task<RoomSession> ExecuteConnectAttemptAsync(
            RoomSessionConnectOptions options,
            CancellationToken ct)
        {
            _logger?.Debug("ConnectAsync starting...");

            try
            {
                RoomConnectionAttemptResult attemptResult =
                    await _connectionRuntimeAdapter.ConnectAsync(options, ct);

                if (attemptResult.Succeeded)
                {
                    lock (_lock)
                        _currentSession = CreateCurrentSession();

                    _logger?.Info("Connection successful.");
                    return _currentSession;
                }

                ConnectionFailure failure = attemptResult.Failure;
                if (_logger?.IsEnabled(LogLevel.Warning) == true)
                    _logger?.Warning($"Connection failed: {failure.Message}");
                throw failure.ToException();
            }
            catch (OperationCanceledException)
            {
                _logger?.Info("Connection cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error) == true)
                    _logger?.Error($"Connection error: {ex.Message}");
                throw;
            }
        }

        private async Task<Unit> DisconnectAsyncCore(CancellationToken ct)
        {
            _logger?.Debug("DisconnectAsync starting...");

            try
            {
                await _connectionRuntimeAdapter.DisconnectAsync(ct);

                lock (_lock) _currentSession = RoomSession.Empty;

                _logger?.Info("Disconnection complete.");
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error) == true)
                    _logger?.Error($"Disconnection error: {ex.Message}");
            }

            return Unit.Value;
        }

        private RoomSession CreateCurrentSession() =>
            new(
                _connectionRuntimeAdapter.CurrentSessionId ?? Guid.NewGuid().ToString("N"),
                DateTime.UtcNow);

        private RoomSession EnsureConnectedSession()
        {
            lock (_lock)
            {
                if (!_currentSession.IsValid)
                    _currentSession = CreateCurrentSession();

                return _currentSession;
            }
        }

        private void HandleRuntimeStateChanged(SessionStateChanged stateChanged) =>
            StateChanged?.Invoke(stateChanged);

        /// <summary>
        ///     Raises the StateChanged event.
        /// </summary>
        internal void OnStateChanged(SessionStateChanged stateChanged) => StateChanged?.Invoke(stateChanged);
    }
}
