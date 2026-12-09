using LogLevel = Convai.Domain.Logging.LogLevel;
using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        private async Task<Unit> StartConversationAsyncCore(CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(CharacterId))
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConfigCharacterIdMissing,
                    $"[ConvaiCharacter] [{CharacterName}] Cannot start: CharacterId is empty. " +
                    "Set the Character ID in the Inspector (find it on your Convai dashboard at https://convai.com).");
            }

            if (!IsInjected)
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    $"[ConvaiCharacter] [{_characterName}] Cannot start: dependencies not injected. " +
                    "Ensure ConvaiManager is in the scene and has run before calling StartConversationAsync().");
            }

            if (ConnectionService == null)
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    $"[ConvaiCharacter] [{_characterName}] Cannot start: ConnectionService is null");
            }

            if (SessionState == SessionState.Connected)
            {
                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug(
                    $"[{_characterName}] StartConversationAsync ignored: already connected");
                return Unit.Value;
            }

            if (SessionState == SessionState.Disconnecting)
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    $"[ConvaiCharacter] [{_characterName}] Cannot start while disconnecting");
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _enabledCts?.Token ?? CancellationToken.None);
            CancellationToken linkedToken = linkedCts.Token;

            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{_characterName}] Starting conversation...");

            IsCharacterReady = false;

            // Scheduled, not inline: the signal is completed inside _characterReadyTcsLock, and a
            // plain source would run everything awaiting StartConversationAsync — game code included —
            // right there, inside the SDK's own critical section and on whichever thread delivered the
            // ready event. Callers still resume on the thread that captured them, one dispatch later.
            TaskCompletionSource<bool> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_characterReadyTcsLock)
            {
                _characterReadyTcs?.TrySetCanceled();
                _characterReadyTcs = readyTcs;
            }

            try
            {
                linkedToken.ThrowIfCancellationRequested();

                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug($"[{_characterName}] Awaiting connection service...");
                await ConnectionService.ConnectAsync(linkedToken);

                linkedToken.ThrowIfCancellationRequested();

                if (Logger?.IsEnabled(LogLevel.Info) == true)
                    Logger?.Info(
                    $"[{_characterName}] Connection successful, waiting for character ready signal...");

                await WaitForCharacterReadyAsync(readyTcs, linkedToken);
                return Unit.Value;
            }
            catch (OperationCanceledException)
            {
                readyTcs.TrySetCanceled();
                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug($"[{_characterName}] StartConversationAsync cancelled");
                throw;
            }
            catch (Exception ex)
            {
                readyTcs.TrySetCanceled();
                if (Logger?.IsEnabled(LogLevel.Error) == true)
                    Logger?.Error($"[{_characterName}] Connection failed with exception: {ex.Message}");
                throw;
            }
            finally
            {
                lock (_characterReadyTcsLock)
                {
                    if (_characterReadyTcs == readyTcs)
                        _characterReadyTcs = null;
                }
            }
        }

        /// <summary>
        ///     Waits for the CharacterReady signal with optional timeout.
        /// </summary>
        private async Task<Unit> WaitForCharacterReadyAsync(TaskCompletionSource<bool> readyTcs,
            CancellationToken cancellationToken) =>
            await WaitForCharacterReadyInternalAsync(readyTcs, _characterReadyTimeoutSeconds, cancellationToken);

        /// <summary>
        ///     Internal implementation that waits for the CharacterReady signal with a specified timeout.
        /// </summary>
        private async Task<Unit> WaitForCharacterReadyInternalAsync(TaskCompletionSource<bool> readyTcs,
            float timeoutSeconds, CancellationToken cancellationToken)
        {
            if (IsCharacterReady)
            {
                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug($"[{_characterName}] Already character ready");
                return Unit.Value;
            }

            if (timeoutSeconds <= 0f)
            {
                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug($"[{_characterName}] Waiting indefinitely for character ready...");
                await ConvaiTimers.WithCancellation(readyTcs.Task, cancellationToken);
                return Unit.Value;
            }

            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug(
                $"[{_characterName}] Waiting for character ready (timeout: {timeoutSeconds}s)...");

            try
            {
                await ConvaiTimers.WithTimeout(readyTcs.Task, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
            }
            catch (TimeoutException)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Character ready timeout after {timeoutSeconds}s");
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionTimeout,
                    $"[ConvaiCharacter] [{_characterName}] Character ready timeout after {timeoutSeconds}s");
            }

            return Unit.Value;
        }

        private async Task<Unit> WaitForCharacterReadyAsyncCore(float? timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (IsCharacterReady) return Unit.Value;

            if (SessionState != SessionState.Connected && SessionState != SessionState.Connecting)
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    $"[ConvaiCharacter] [{_characterName}] Cannot wait for CharacterReady: not connected (state={SessionState})");
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _enabledCts?.Token ?? CancellationToken.None);

            // Scheduled for the same reason as the lifecycle-owned signal above.
            TaskCompletionSource<bool> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_characterReadyTcsLock)
            {
                if (_characterReadyTcs != null)
                    readyTcs = _characterReadyTcs;
                else
                    _characterReadyTcs = readyTcs;
            }

            try
            {
                // Observers share the lifecycle-owned ready signal, but their timeout or cancellation must not
                // clear or complete it for the connection startup and other observers.
                float timeout = timeoutSeconds ?? _characterReadyTimeoutSeconds;
                return await WaitForCharacterReadyInternalAsync(readyTcs, timeout, linkedCts.Token);
            }
            finally
            {
                lock (_characterReadyTcsLock)
                {
                    // Once the lifecycle signal itself completes, every existing observer retains its task and
                    // a later connection can safely create a fresh signal.
                    if (_characterReadyTcs == readyTcs && readyTcs.Task.IsCompleted)
                        _characterReadyTcs = null;
                }
            }
        }

        private async Task<Unit> ResetAndRetryAsyncCore(CancellationToken cancellationToken)
        {
            if (SessionState != SessionState.Error)
            {
                throw new ConvaiOperationException(
                    SessionErrorCodes.SessionInvalidState,
                    $"[ConvaiCharacter] [{_characterName}] ResetAndRetryAsync called but state is {SessionState}, not Error");
            }

            if (Logger?.IsEnabled(LogLevel.Info) == true)
                Logger?.Info($"[{_characterName}] Resetting from Error and retrying connection...");
            IsCharacterReady = false;
            await StartConversationAsync(cancellationToken);
            return Unit.Value;
        }
    }
}
