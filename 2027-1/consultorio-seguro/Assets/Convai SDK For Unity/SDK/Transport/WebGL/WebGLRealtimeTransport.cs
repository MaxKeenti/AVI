using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;
using LiveKit;
using UnityEngine;
using DataPacketKind = LiveKit.DataPacketKind;
using DisconnectReason = LiveKit.DisconnectReason;
using ILogger = Convai.Domain.Logging.ILogger;
using TransportDataPacketKind = Convai.Runtime.Networking.Transport.DataPacketKind;
using TransportDisconnectReason = Convai.Runtime.Networking.Transport.DisconnectReason;
using TransportTrackKind = Convai.Runtime.Networking.Transport.TrackKind;
using TrackKind = LiveKit.TrackKind;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="IRealtimeTransport" />.
    ///     Uses the LiveKit WebGL SDK for real-time communication.
    /// </summary>
    /// <remarks>
    ///     Key WebGL-specific behaviors:
    ///     <list type="bullet">
    ///         <item>
    ///             <description>Uses coroutines internally for reliable operation (async/await is problematic in WebGL)</description>
    ///         </item>
    ///         <item>
    ///             <description>Requires user gesture for audio playback (browser limitation)</description>
    ///         </item>
    ///         <item>
    ///             <description>Requires user gesture for microphone access (browser limitation)</description>
    ///         </item>
    ///         <item>
    ///             <description>Audio plays through browser audio elements, not Unity AudioSource</description>
    ///         </item>
    ///     </list>
    /// </remarks>
    internal class WebGLRealtimeTransport : IRealtimeTransport
    {
        private static readonly ILogger TransportLog =
            ConvaiLogger.Instance.WithSource(nameof(WebGLRealtimeTransport), LogCategory.Transport);
        private static readonly ILogger AudioLog =
            ConvaiLogger.Instance.WithSource(nameof(WebGLRealtimeTransport), LogCategory.Audio);

        #region Constructor

        /// <summary>
        ///     Creates a new WebGL transport instance.
        /// </summary>
        /// <param name="coroutineRunner">MonoBehaviour to run coroutines on. Required for WebGL async operations.</param>
        /// <param name="microphoneAllowedProvider">
        ///     Asked before the browser microphone is opened or reopened; false keeps a text-only session from
        ///     prompting the player. Null allows it.
        /// </param>
        /// <param name="microphone">
        ///     The browser microphone to drive. Null, the default, drives the connected room's own.
        /// </param>
        /// <param name="startMicrophoneRoutine">
        ///     Runs a microphone coroutine. Null, the default, starts it on <paramref name="coroutineRunner" />.
        /// </param>
        public WebGLRealtimeTransport(MonoBehaviour coroutineRunner, Func<bool> microphoneAllowedProvider = null,
            IWebGLMicrophoneControl microphone = null, Action<IEnumerator> startMicrophoneRoutine = null)
        {
            _coroutineRunner = coroutineRunner ?? throw new ArgumentNullException(nameof(coroutineRunner));
            _microphoneAllowedProvider = microphoneAllowedProvider;
            _injectedMicrophone = microphone;
            BeginMicrophoneSession(microphone ?? new WebGLLiveKitMicrophoneControl(() => null));
            _startMicrophoneRoutine = startMicrophoneRoutine;
        }

        #endregion

        #region IRealtimeTransport - Data Methods

        /// <inheritdoc />
        public Task SendDataAsync(ReadOnlyMemory<byte> payload, bool reliable = true, string topic = null,
            string[] destinationIdentities = null, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
            if (_disposed) return Task.FromException(new ObjectDisposedException(nameof(WebGLRealtimeTransport)));
            if (_room?.LocalParticipant == null)
            {
                TransportLog.Warning($"Room not connected. Cannot send data.");
                return Task.FromException(new InvalidOperationException(
                    "Room not connected. Cannot send data because no local participant is available."));
            }

            try
            {
                byte[] data = payload.ToArray();
                JSPromise promise = _room.LocalParticipant.PublishData(
                    data, WebGLDataPublishOptions.ToJson(reliable, destinationIdentities, topic));
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _dataPublications.Add(completion);
                _coroutineRunner.StartCoroutine(AwaitDataPublication(promise, completion, ct));
                return completion.Task;
            }
            catch (Exception ex)
            {
                TransportLog.Error(ex, $"Error sending data");
                return Task.FromException(ex);
            }
        }

        private IEnumerator AwaitDataPublication(JSPromise promise, TaskCompletionSource<bool> completion,
            CancellationToken ct)
        {
            while (!promise.IsDone && !ct.IsCancellationRequested && !_disposed && _room != null)
                yield return null;
            if (ct.IsCancellationRequested) completion.TrySetCanceled(ct);
            else if (!promise.IsDone || promise.IsError)
                completion.TrySetException(new InvalidOperationException("LiveKit data publication failed."));
            else completion.TrySetResult(true);
            _dataPublications.Remove(completion);
        }

        #endregion

        #region IDisposable

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (TaskCompletionSource<bool> pending in _dataPublications)
                pending.TrySetException(new ObjectDisposedException(nameof(WebGLRealtimeTransport)));
            _dataPublications.Clear();
            foreach (TaskCompletionSource<bool> pending in _microphoneCompletions)
                pending.TrySetException(new ObjectDisposedException(nameof(WebGLRealtimeTransport)));
            _microphoneCompletions.Clear();

            _isDisconnecting = true;
            CleanupRoom();
            _currentSession = null;
            IsMicrophoneEnabled = false;
            IsMicrophoneMuted = false;
            _isAudioPlaybackActive = false;

            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private Fields


        private readonly HashSet<TaskCompletionSource<bool>> _dataPublications = new();
        private Room _room;

        private WebGLRoomFacade _roomFacade;
        private TransportSessionInfo? _currentSession;
        private bool _isAudioPlaybackActive;
        private bool _isDisconnecting;
        private bool _disposed;

        // Coroutine runner for WebGL (required since we can't use async/await reliably)
        private readonly MonoBehaviour _coroutineRunner;
        private readonly Func<bool> _microphoneAllowedProvider;
        private readonly IWebGLMicrophoneControl _injectedMicrophone;
        private MicrophoneSession _microphoneSession;
        private readonly Action<IEnumerator> _startMicrophoneRoutine;
        private readonly HashSet<TaskCompletionSource<bool>> _microphoneCompletions = new();
        private readonly HashSet<IEnumerator> _microphoneRoutines = new();

        // The provider must retain this transport's runner until late browser captures are cleaned up.
        internal bool HasPendingMicrophoneOperations => _microphoneRoutines.Count != 0;

        private bool IsMicrophoneAllowed => _microphoneAllowedProvider?.Invoke() ?? true;

        // Keep pending browser work attached to its participant, even after disconnect/reconnect.
        private sealed class MicrophoneSession
        {
            internal readonly IWebGLMicrophoneControl Control;
            internal bool OperationPending;
            internal bool ReleasePending;
            internal int PolicyGeneration;

            internal MicrophoneSession(IWebGLMicrophoneControl control) => Control = control;
        }

        private void BeginMicrophoneSession(IWebGLMicrophoneControl microphone) =>
            _microphoneSession = new MicrophoneSession(microphone);

        private bool IsCurrentMicrophoneSession(MicrophoneSession session) =>
            ReferenceEquals(session, _microphoneSession) && !_disposed && !_isDisconnecting &&
            (State == TransportState.Connected || State == TransportState.Reconnecting);

        #endregion

        #region IRealtimeTransport - State Properties

        /// <inheritdoc />
        public TransportState State { get; private set; } = TransportState.Disconnected;

        /// <inheritdoc />
        public TransportSessionInfo? CurrentSession => _currentSession;

        /// <inheritdoc />
        public bool IsAudioPlaybackActive => _isAudioPlaybackActive;

        /// <inheritdoc />
        public bool IsConnected => State == TransportState.Connected;

        /// <inheritdoc />
        public IRoomFacade Room => _roomFacade;

        /// <summary>Whether this transport's own browser microphone session is open.</summary>
        public bool IsMicrophoneEnabled { get; private set; }

        /// <summary>Whether this transport's own browser microphone session is muted.</summary>
        public bool IsMicrophoneMuted { get; private set; }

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
        public event Action<TrackInfo> TrackSubscribed;

        /// <inheritdoc />
        public event Action<TrackInfo> TrackUnsubscribed;

        /// <summary>Raised when <see cref="IsMicrophoneEnabled" /> changes.</summary>
        public event Action<bool> MicrophoneEnabledChanged;

        /// <summary>Raised when <see cref="IsMicrophoneMuted" /> changes.</summary>
        public event Action<bool> MicrophoneMuteChanged;

        #endregion

        #region IRealtimeTransport - Connection Methods

        /// <inheritdoc />
        public Task<bool> ConnectAsync(string url, string token, TransportConnectOptions options = null,
            CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _coroutineRunner.StartCoroutine(ConnectCoroutine(url, token, options, tcs, ct));
            return tcs.Task;
        }

        private IEnumerator ConnectCoroutine(string url, string token, TransportConnectOptions options,
            TaskCompletionSource<bool> tcs, CancellationToken ct)
        {
            if (State != TransportState.Disconnected)
            {
                tcs.TrySetResult(false);
                yield break;
            }

            SetState(TransportState.Connecting);

            // Create LiveKit Room
            try
            {
                _room = new Room(new RoomOptions
                {
                    AdaptiveStream = options?.AdaptiveStream ?? true, Dynacast = options?.Dynacast ?? true
                });
            }
            catch (Exception ex)
            {
                TransportLog.Error(ex, $"Failed to create Room");
                SetState(TransportState.Disconnected);
                ConnectionFailed?.Invoke(new TransportError(ex.Message, TransportErrorCode.Unknown, ex));
                tcs.TrySetResult(false);
                yield break;
            }

            SubscribeToRoomEvents();

            // Connect to LiveKit
            ConnectOperation connectOp;
            try
            {
                connectOp = _room.Connect(url, token,
                    new RoomConnectOptions { AutoSubscribe = options?.AutoSubscribe ?? true });
            }
            catch (Exception ex)
            {
                TransportLog.Error(ex, $"Exception calling Connect");
                SetState(TransportState.Disconnected);
                ConnectionFailed?.Invoke(new TransportError(ex.Message, TransportErrorCode.NetworkError, ex));
                tcs.TrySetResult(false);
                yield break;
            }

            // Wait for connection (LiveKit WebGL SDK uses IsDone/IsError)
            float timeout = options?.TimeoutSeconds ?? 30f;
            float elapsed = 0f;
            while (!connectOp.IsDone)
            {
                if (ct.IsCancellationRequested)
                {
                    CleanupRoom();
                    SetState(TransportState.Disconnected);
                    tcs.TrySetCanceled(ct);
                    yield break;
                }

                elapsed += Time.deltaTime;
                if (elapsed > timeout)
                {
                    CleanupRoom();
                    SetState(TransportState.Disconnected);
                    ConnectionFailed?.Invoke(new TransportError("Connection timeout", TransportErrorCode.Timeout));
                    tcs.TrySetResult(false);
                    yield break;
                }

                yield return null;
            }

            if (connectOp.IsError)
            {
                string errorMsg = connectOp.Error?.Message ?? "Unknown error";
                TransportLog.Error($"LiveKit connection failed: {errorMsg}");
                CleanupRoom();
                SetState(TransportState.Disconnected);
                ConnectionFailed?.Invoke(new TransportError(errorMsg, TransportErrorCode.NetworkError));
                tcs.TrySetResult(false);
                yield break;
            }

            // Connection successful - create room facade wrapper
            _roomFacade = new WebGLRoomFacade(_room, _coroutineRunner);
            LocalParticipant microphoneParticipant = _room.LocalParticipant;
            BeginMicrophoneSession(_injectedMicrophone ??
                                   new WebGLLiveKitMicrophoneControl(() => microphoneParticipant));

            // Start from the browser's own answer; AudioPlaybackChanged keeps it current afterwards.
            _isAudioPlaybackActive = _room.CanPlaybackAudio;

            _currentSession = new TransportSessionInfo(
                _room.Name,
                localParticipantId: _room.LocalParticipant?.Sid,
                localParticipantIdentity: _room.LocalParticipant?.Identity,
                connectedAt: DateTime.UtcNow
            );

            SetState(TransportState.Connected);
            Connected?.Invoke(_currentSession.Value);

            TransportLog.Info($"Connected to room: {_room.Name}");
            tcs.TrySetResult(true);
        }

        /// <inheritdoc />
        public Task DisconnectAsync(TransportDisconnectReason reason = TransportDisconnectReason.ClientInitiated,
            CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _coroutineRunner.StartCoroutine(DisconnectCoroutine(reason, tcs));
            return tcs.Task;
        }

        private IEnumerator DisconnectCoroutine(TransportDisconnectReason reason, TaskCompletionSource<bool> tcs)
        {
            if (_isDisconnecting || State == TransportState.Disconnected)
            {
                tcs.TrySetResult(true);
                yield break;
            }

            _isDisconnecting = true;
            SetState(TransportState.Disconnecting);

            yield return null; // Let events settle

            // Clean up room facade first
            if (_roomFacade != null)
            {
                try
                {
                    _roomFacade.Dispose();
                }
                catch
                {
                    // Best-effort cleanup.
                }

                _roomFacade = null;
            }

            if (_room != null)
            {
                UnsubscribeFromRoomEvents();
                yield return null;

                try
                {
                    _room.Disconnect();
                }
                catch (Exception ex)
                {
                    TransportLog.Warning($"Error during Disconnect: {ex.Message}");
                }

                yield return null;
                yield return null;

                try
                {
                    _room.Dispose();
                }
                catch (Exception ex)
                {
                    TransportLog.Warning($"Error during Dispose: {ex.Message}");
                }

                _room = null;
            }

            _currentSession = null;
            IsMicrophoneEnabled = false;
            IsMicrophoneMuted = false;
            _isAudioPlaybackActive = false;
            _isDisconnecting = false;

            SetState(TransportState.Disconnected);
            Disconnected?.Invoke(reason);

            TransportLog.Info($"Disconnect complete");
            tcs.TrySetResult(true);
        }

        #endregion

        #region IRealtimeTransport - Audio Methods

        /// <inheritdoc />
        public void EnableAudio()
        {
            if (_room == null)
            {
                AudioLog.Warning($"Room not connected. Cannot enable audio.");
                return;
            }

            if (_isAudioPlaybackActive)
            {
                AudioLog.Warning($"Audio already enabled.");
                return;
            }

            // This must be called from user gesture context in browser
            JSPromise startAudio;
            try
            {
                WebGLAudioStream.ResumeTimingContext();
                startAudio = _room.StartAudio();
            }
            catch (Exception ex)
            {
                AudioLog.Error(ex, $"Failed to enable audio playback");
                return;
            }

            _isAudioPlaybackActive = true;
            AudioLog.Info($"Audio playback enabled");
            _coroutineRunner.StartCoroutine(ObserveStartAudio(startAudio));
        }

        // The browser can still refuse playback, for example without a user gesture. Report that, so the
        // next scene click tries again instead of the SDK believing audio is already on.
        private IEnumerator ObserveStartAudio(JSPromise startAudio)
        {
            while (!startAudio.IsDone) yield return null;
            if (!startAudio.IsError || _isDisconnecting || _room == null || _room.CanPlaybackAudio) yield break;

            _isAudioPlaybackActive = false;
            AudioLog.Warning($"The browser refused audio playback: {startAudio.RejectError?.Message ?? "unknown reason"}. " +
                            "A click or tap in the scene starts it.");
        }

        /// <summary>
        ///     Opens a browser microphone session on this transport and publishes it. Must be called from a user
        ///     gesture. False without opening it while the owning room is in a text-only session.
        /// </summary>
        public Task<bool> EnableMicrophoneAsync(int microphoneDeviceIndex = 0, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<bool>(ct);
            // Enabling the microphone is a getUserMedia request, and the browser answers it with a permission
            // prompt. A text-only session must not get that far.
            if (!IsMicrophoneAllowed)
            {
                AudioLog.Warning("Microphone not enabled: the session is text-only (microphone not allowed).");
                return Task.FromResult(false);
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MicrophoneSession session = _microphoneSession;
            StartMicrophoneRoutine(RunMicrophoneOperation(session,
                EnableMicrophoneCoroutine(session, session.PolicyGeneration, tcs, ct), tcs, ct), tcs);
            return tcs.Task;
        }

        private IEnumerator EnableMicrophoneCoroutine(MicrophoneSession session, int policyGeneration,
            TaskCompletionSource<bool> tcs, CancellationToken ct)
        {
            if (!session.Control.IsAvailable || !IsCurrentMicrophoneSession(session) || State != TransportState.Connected)
            {
                AudioLog.Warning($"Room not connected. Cannot enable microphone.");
                tcs.TrySetResult(false);
                yield break;
            }

            if (policyGeneration != session.PolicyGeneration || !IsMicrophoneAllowed)
            {
                tcs.TrySetResult(false);
                yield break;
            }

            if (IsMicrophoneEnabled)
            {
                tcs.TrySetResult(true);
                yield break;
            }

            // This must be called from user gesture context in browser
            IWebGLMicrophoneRequest enable = session.Control.SetEnabled(true);

            while (!enable.IsDone)
            {
                // Keep observing policy changes even if the caller canceled its wait.
                if (!IsMicrophoneAllowed && policyGeneration == session.PolicyGeneration) session.PolicyGeneration++;
                yield return null;
            }

            if (ct.IsCancellationRequested) tcs.TrySetCanceled(ct);

            if (enable.IsError)
            {
                AudioLog.Warning(enable.FailureMessage);
                tcs.TrySetResult(false);
                yield break;
            }

            // The session can become text-only while the browser is opening the microphone. One that finished
            // opening after that must not stay open, and is not reported closed before the browser let it go.
            if (ct.IsCancellationRequested || !IsCurrentMicrophoneSession(session) ||
                policyGeneration != session.PolicyGeneration || !IsMicrophoneAllowed)
            {
                IEnumerator release = ReleaseMicrophone(session, LogMicrophoneReleaseFault);
                while (release.MoveNext()) yield return release.Current;
                AudioLog.Warning("Microphone closed again: the request was canceled, its session ended, or microphone access changed.");
                tcs.TrySetResult(false);
                yield break;
            }

            IsMicrophoneEnabled = true;
            IsMicrophoneMuted = false;
            MicrophoneEnabledChanged?.Invoke(true);
            AudioLog.Info($"Microphone enabled");
            tcs.TrySetResult(true);
        }

        /// <summary>Mutes this transport's browser microphone session.</summary>
        public Task DisableMicrophoneAsync(CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MicrophoneSession session = _microphoneSession;
            StartMicrophoneRoutine(RunMicrophoneOperation(session,
                DisableMicrophoneCoroutine(session, tcs), tcs, ct), tcs);
            return tcs.Task;
        }

        private IEnumerator DisableMicrophoneCoroutine(MicrophoneSession session, TaskCompletionSource<bool> tcs)
        {
            if (!session.Control.IsAvailable || !IsCurrentMicrophoneSession(session) || !IsMicrophoneEnabled)
            {
                tcs.TrySetResult(true);
                yield break;
            }

            // Disabling mutes: the capture track stays live, so enabling again does not ask the browser for the
            // device. A session that becomes text-only releases it instead.
            IWebGLMicrophoneRequest disable = session.Control.SetEnabled(false);

            while (!disable.IsDone) yield return null;

            if (disable.IsError)
                AudioLog.Warning($"Error disabling microphone: {disable.FailureMessage}");

            if (IsCurrentMicrophoneSession(session)) MarkMicrophoneDisabled();
            tcs.TrySetResult(true);
        }

        private void MarkMicrophoneDisabled()
        {
            IsMicrophoneEnabled = false;
            if (IsMicrophoneMuted)
            {
                IsMicrophoneMuted = false;
                MicrophoneMuteChanged?.Invoke(false);
            }

            MicrophoneEnabledChanged?.Invoke(false);
            AudioLog.Info($"Microphone disabled");
        }

        /// <summary>
        ///     Releases the browser microphone of a session that became text-only: it is unpublished and its
        ///     capture track stopped, so the browser stops capturing. Completes once the browser has let it go,
        ///     and at once when there is nothing to release or the microphone has been allowed again.
        /// </summary>
        /// <remarks>
        ///     The room's own microphone and one the application enabled through this transport are the same
        ///     browser publication, so this releases either, whoever opened it.
        /// </remarks>
        internal Task CloseMicrophoneForTextOnlySessionAsync()
        {
            if (IsMicrophoneAllowed) return Task.CompletedTask;
            MicrophoneSession session = _microphoneSession;
            session.PolicyGeneration++;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            StartMicrophoneRoutine(CloseMicrophoneForTextOnlySessionCoroutine(session, tcs), tcs);
            return tcs.Task;
        }

        private IEnumerator CloseMicrophoneForTextOnlySessionCoroutine(MicrophoneSession session,
            TaskCompletionSource<bool> tcs)
        {
            Exception fault = null;
            IEnumerator release = ReleaseMicrophone(session, ex => fault = ex, onlyWhenTextOnly: true);
            while (release.MoveNext()) yield return release.Current;

            if (fault != null)
                tcs.TrySetException(fault);
            else
                tcs.TrySetResult(true);
        }

        // Every close a text-only session makes ends here. Muting is not enough for it: a muted publication
        // keeps its capture track live, so the browser is still capturing. A browser fault is handed to
        // onFault, so it cannot end the caller's coroutine with its request unanswered.
        private IEnumerator ReleaseMicrophone(MicrophoneSession session, Action<Exception> onFault,
            bool onlyWhenTextOnly = false)
        {
            using var steps = ReleaseMicrophoneSteps(session, onlyWhenTextOnly);
            while (true)
            {
                try
                {
                    if (!steps.MoveNext()) yield break;
                }
                catch (Exception ex)
                {
                    onFault(ex);
                    yield break;
                }

                yield return steps.Current;
            }
        }

        private IEnumerator<object> ReleaseMicrophoneSteps(MicrophoneSession session, bool onlyWhenTextOnly)
        {
            while (session.ReleasePending) yield return null;

            // A close that was still waiting when the microphone was allowed again must not take the one the
            // session has reopened since.
            if (onlyWhenTextOnly && (IsMicrophoneAllowed || !IsCurrentMicrophoneSession(session))) yield break;
            if (!session.Control.IsAvailable) yield break;

            session.ReleasePending = true;
            try
            {
                IWebGLMicrophoneRequest release = session.Control.Release();

                // Capture has stopped, but a new enable must wait for publication removal as well.
                while (!release.IsDone && session.Control.IsAvailable && IsCurrentMicrophoneSession(session))
                    yield return null;

                if (release.IsDone && release.IsError)
                    AudioLog.Warning($"The browser did not confirm the microphone release: {release.FailureMessage}");

                if (IsCurrentMicrophoneSession(session) && IsMicrophoneEnabled) MarkMicrophoneDisabled();
            }
            finally
            {
                session.ReleasePending = false;
            }
        }

        private IEnumerator RunMicrophoneOperation(MicrophoneSession session, IEnumerator steps,
            TaskCompletionSource<bool> completion = null, CancellationToken ct = default)
        {
            // Capture/toggle requests share one owner until their completion and any late-capture cleanup.
            // Text-only releases may still stop capture immediately while a browser prompt is pending.
            while (session.OperationPending || session.ReleasePending)
            {
                if (ct.IsCancellationRequested)
                {
                    completion?.TrySetCanceled(ct);
                    yield break;
                }

                if (!IsCurrentMicrophoneSession(session))
                {
                    completion?.TrySetResult(false);
                    yield break;
                }

                yield return null;
            }

            if (ct.IsCancellationRequested)
            {
                completion?.TrySetCanceled(ct);
                yield break;
            }

            session.OperationPending = true;
            try
            {
                while (true)
                {
                    // Cancellation answers the caller without abandoning ownership of a pending capture.
                    if (ct.IsCancellationRequested) completion?.TrySetCanceled(ct);
                    try
                    {
                        if (!steps.MoveNext()) yield break;
                    }
                    catch (Exception ex)
                    {
                        completion?.TrySetException(ex);
                        AudioLog.Warning($"The microphone operation failed: {ex.Message}");
                        yield break;
                    }

                    yield return steps.Current;
                }
            }
            finally
            {
                (steps as IDisposable)?.Dispose();
                session.OperationPending = false;
            }
        }

        private static void LogMicrophoneReleaseFault(Exception fault) =>
            AudioLog.Warning($"The microphone could not be released: {fault.Message}");

        private void StartMicrophoneRoutine(IEnumerator routine, TaskCompletionSource<bool> completion = null)
        {
            if (_disposed)
            {
                completion?.TrySetException(new ObjectDisposedException(nameof(WebGLRealtimeTransport)));
                return;
            }

            if (completion != null) _microphoneCompletions.Add(completion);
            _microphoneRoutines.Add(routine);
            IEnumerator observer = ObserveMicrophoneRoutine(routine, completion);
            try
            {
                if (_startMicrophoneRoutine != null)
                    _startMicrophoneRoutine(observer);
                else
                    _coroutineRunner.StartCoroutine(observer);
            }
            catch (Exception ex)
            {
                // Remove ownership even if a scheduler stepped the observer before throwing.
                (observer as IDisposable)?.Dispose();
                _microphoneRoutines.Remove(routine);
                if (completion != null) _microphoneCompletions.Remove(completion);
                completion?.TrySetException(ex);
                AudioLog.Warning($"The microphone observer could not start: {ex.Message}");
            }
        }

        private IEnumerator ObserveMicrophoneRoutine(IEnumerator routine, TaskCompletionSource<bool> completion)
        {
            try
            {
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally
            {
                (routine as IDisposable)?.Dispose();
                if (completion != null) _microphoneCompletions.Remove(completion);
                _microphoneRoutines.Remove(routine);
            }
        }

        /// <summary>
        ///     Mutes or unmutes this transport's browser microphone session. Unmuting is refused while the owning
        ///     room is in a text-only session.
        /// </summary>
        public void SetMicrophoneMuted(bool muted)
        {
            if (!IsMicrophoneEnabled)
            {
                AudioLog.Warning($"Microphone not enabled. Cannot set mute state.");
                return;
            }

            // In WebGL, we toggle the microphone on/off rather than true mute
            // This is because the WebGL SDK doesn't have a separate mute API.
            // Unmuting therefore opens the browser microphone again, which a text-only session may not do.
            if (!muted && !IsMicrophoneAllowed)
            {
                AudioLog.Warning("Microphone not unmuted: the session is text-only (microphone not allowed).");
                return;
            }

            MicrophoneSession session = _microphoneSession;
            StartMicrophoneRoutine(RunMicrophoneOperation(session,
                SetMicrophoneMutedCoroutine(session, session.PolicyGeneration, muted)));
        }

        private IEnumerator SetMicrophoneMutedCoroutine(MicrophoneSession session, int policyGeneration, bool muted)
        {
            if (!session.Control.IsAvailable || !IsCurrentMicrophoneSession(session) || !IsMicrophoneEnabled) yield break;
            if (!muted && (policyGeneration != session.PolicyGeneration || !IsMicrophoneAllowed)) yield break;

            IWebGLMicrophoneRequest toggle = session.Control.SetEnabled(!muted);

            while (!toggle.IsDone)
            {
                if (!muted && !IsMicrophoneAllowed && policyGeneration == session.PolicyGeneration)
                    session.PolicyGeneration++;
                yield return null;
            }

            if (toggle.IsError)
            {
                AudioLog.Warning($"Error setting microphone mute state: {toggle.FailureMessage}");
                yield break;
            }

            // The same for an unmute that finished after the session became text-only.
            if (!muted && (!IsCurrentMicrophoneSession(session) ||
                           policyGeneration != session.PolicyGeneration || !IsMicrophoneAllowed))
            {
                IEnumerator release = ReleaseMicrophone(session, LogMicrophoneReleaseFault);
                while (release.MoveNext()) yield return release.Current;
                AudioLog.Warning("Microphone closed again: the session ended or became text-only while it was unmuting.");
                yield break;
            }

            if (!IsCurrentMicrophoneSession(session)) yield break;
            IsMicrophoneMuted = muted;
            MicrophoneMuteChanged?.Invoke(muted);
            AudioLog.Info($"Microphone muted: {muted}");
        }

        /// <summary>Whether <see cref="EnableMicrophoneAsync" /> is likely to succeed.</summary>
        public bool CanEnableMicrophone()
        {
            // On WebGL, we can only enable microphone when:
            // 1. Connected to a room
            // 2. Called from user gesture context (button click, etc.)
            // We can't detect user gesture from here, so we just check connection
            return IsMicrophoneAllowed && State == TransportState.Connected && !IsMicrophoneEnabled;
        }

        /// <inheritdoc />
        public bool CanEnableAudio()
        {
            // On WebGL, audio can only be enabled from user gesture context
            return State == TransportState.Connected && !_isAudioPlaybackActive;
        }

        #endregion

        #region Room Event Handlers

        private void SubscribeToRoomEvents() => SubscribeToRoomEvents(_room);

        private void SubscribeToRoomEvents(Room room)
        {
            if (room == null) return;

            room.Reconnecting += OnRoomReconnecting;
            room.Reconnected += OnRoomReconnected;
            room.Disconnected += OnRoomDisconnected;
            room.ParticipantConnected += OnParticipantConnected;
            room.ParticipantDisconnected += OnParticipantDisconnected;
            room.DataReceived += OnDataReceived;
            room.TrackSubscribed += OnTrackSubscribed;
            room.TrackUnsubscribed += OnTrackUnsubscribed;
            room.AudioPlaybackChanged += OnAudioPlaybackChanged;
        }

        private void UnsubscribeFromRoomEvents() => UnsubscribeFromRoomEvents(_room);

        private void UnsubscribeFromRoomEvents(Room room)
        {
            if (room == null) return;

            room.Reconnecting -= OnRoomReconnecting;
            room.Reconnected -= OnRoomReconnected;
            room.Disconnected -= OnRoomDisconnected;
            room.ParticipantConnected -= OnParticipantConnected;
            room.ParticipantDisconnected -= OnParticipantDisconnected;
            room.DataReceived -= OnDataReceived;
            room.TrackSubscribed -= OnTrackSubscribed;
            room.TrackUnsubscribed -= OnTrackUnsubscribed;
            room.AudioPlaybackChanged -= OnAudioPlaybackChanged;
        }

        private void OnRoomReconnecting()
        {
            if (_isDisconnecting) return;
            SetState(TransportState.Reconnecting);
        }

        private void OnRoomReconnected()
        {
            if (_isDisconnecting) return;
            SetState(TransportState.Connected);
        }

        private void OnRoomDisconnected(DisconnectReason? reason)
        {
            if (_isDisconnecting) return;

            Room roomToCleanup = _room;
            WebGLRoomFacade roomFacadeToCleanup = _roomFacade;

            // Prevent further callbacks on the old room and allow clean reconnection.
            UnsubscribeFromRoomEvents(roomToCleanup);
            try
            {
                roomFacadeToCleanup?.Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }

            _room = null;
            _roomFacade = null;

            _currentSession = null;
            IsMicrophoneEnabled = false;
            IsMicrophoneMuted = false;
            _isAudioPlaybackActive = false;

            SetState(TransportState.Disconnected);

            TransportDisconnectReason mappedReason = WebGLDisconnectReasonMapper.Map(reason);
            Disconnected?.Invoke(mappedReason);

            // Cleanup after the callback completes to avoid disposing the room inside LiveKit event dispatch.
            _coroutineRunner.StartCoroutine(CleanupAfterDisconnect(roomToCleanup, roomFacadeToCleanup));
        }

        private IEnumerator CleanupAfterDisconnect(Room roomToCleanup, WebGLRoomFacade roomFacadeToCleanup)
        {
            yield return null;
            CleanupRoom(roomToCleanup, roomFacadeToCleanup);
        }

        private void OnParticipantConnected(RemoteParticipant participant)
        {
            if (_isDisconnecting) return;

            ParticipantConnected?.Invoke(new TransportParticipantInfo(
                participant.Sid,
                participant.Identity,
                false,
                participant.Metadata
            ));
        }

        private void OnParticipantDisconnected(RemoteParticipant participant)
        {
            if (_isDisconnecting) return;

            ParticipantDisconnected?.Invoke(new TransportParticipantInfo(
                participant.Sid,
                participant.Identity,
                false,
                participant.Metadata
            ));
        }

        private void OnDataReceived(byte[] data, RemoteParticipant participant, DataPacketKind? kind)
        {
            if (_isDisconnecting) return;

            DataReceived?.Invoke(new DataPacket(
                new ReadOnlyMemory<byte>(data),
                null, // WebGL SDK doesn't provide topic in callback
                kind == DataPacketKind.RELIABLE
                    ? TransportDataPacketKind.Reliable
                    : TransportDataPacketKind.Lossy,
                participant?.Sid
            ));
        }

        private void OnTrackSubscribed(RemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (_isDisconnecting) return;

            if (track.Kind == TrackKind.Audio)
                track.Attach();

            TrackSubscribed?.Invoke(new TrackInfo(
                track.Sid,
                participant.Sid,
                participant.Identity,
                track.Kind == TrackKind.Audio ? TransportTrackKind.Audio : TransportTrackKind.Video,
                publication.TrackName
            ));
        }

        private void OnTrackUnsubscribed(RemoteTrack track, RemoteTrackPublication publication,
            RemoteParticipant participant)
        {
            if (_isDisconnecting) return;

            TrackUnsubscribed?.Invoke(new TrackInfo(
                track.Sid,
                participant.Sid,
                participant.Identity,
                track.Kind == TrackKind.Audio ? TransportTrackKind.Audio : TransportTrackKind.Video,
                publication.TrackName
            ));
        }

        private void OnAudioPlaybackChanged(bool canPlayback)
        {
            if (_isDisconnecting) return;

            _isAudioPlaybackActive = canPlayback;
        }

        #endregion

        #region Helper Methods

        private void SetState(TransportState newState)
        {
            if (State == newState) return;
            State = newState;
            StateChanged?.Invoke(newState);
        }

        private void CleanupRoom()
        {
            CleanupRoom(_room, _roomFacade);
            _roomFacade = null;
            _room = null;
        }

        private void CleanupRoom(Room roomToCleanup, WebGLRoomFacade roomFacadeToCleanup)
        {
            if (roomFacadeToCleanup != null)
            {
                try
                {
                    roomFacadeToCleanup.Dispose();
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }

            if (roomToCleanup != null)
            {
                UnsubscribeFromRoomEvents(roomToCleanup);
                // Intentionally swallow exceptions during cleanup - room may already be in invalid state
                try { roomToCleanup.Disconnect(); }
                catch
                {
                    /* Ignored during cleanup */
                }

                try { roomToCleanup.Dispose(); }
                catch
                {
                    /* Ignored during cleanup */
                }
            }
        }

        #endregion
    }
}
