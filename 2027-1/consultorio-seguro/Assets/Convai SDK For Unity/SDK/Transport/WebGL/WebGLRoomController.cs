using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Participant;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Identity;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using ILogger = Convai.Domain.Logging.ILogger;
using LogCategory = Convai.Domain.Logging.LogCategory;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of IConvaiRoomController using IRealtimeTransport.
    ///     Provides room connection and management for WebGL platforms.
    /// </summary>
    internal sealed class WebGLRoomController : IConvaiRoomController, IRoomDetailsStateTarget
    {
        private const float AudioTrackResolutionTimeoutSeconds = 5f;
        private readonly IAgentRegistry _agentRegistry;
        private readonly MonoBehaviour _coroutineRunner;
        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly IPlayerSession _playerSession;
        private readonly ProtocolGateway _protocolGateway;

        private readonly object _stateLock = new();
        private readonly IRealtimeTransport _transport;
        private readonly ITransportConfiguration _transportConfiguration;
        private Func<string, bool> _audioSubscriptionPolicy;
        private string _characterSessionId;
        private bool _disposed;

        // The last handler created. It follows the transport until the next connection replaces it
        // or the controller is disposed.
        private RTVIHandler _latestRtviHandler;

        private bool _hasRoomDetails;
        private bool _isConnectedToRoom;
        private string _requestTraceId;
        private string _resolvedEndUserId;
        private IReadOnlyDictionary<string, object> _resolvedEndUserMetadata;
        private string _resolvedMemoryStatus;
        private string _resolvedSpeakerId;
        private string _roomName;
        private string _roomUrl;

        private string _sessionId;
        private string _targetCharacterId;
        private string _token;

        /// <summary>
        ///     Creates a new WebGLRoomController.
        /// </summary>
        /// <param name="agentRegistry">Agent registry for looking up characters.</param>
        /// <param name="playerSession">Player session information.</param>
        /// <param name="transportConfiguration">Read-only transport/session configuration.</param>
        /// <param name="scheduler">Main thread scheduler.</param>
        /// <param name="logger">Logger for diagnostics.</param>
        /// <param name="eventHub">Event hub for domain events.</param>
        /// <param name="transport">The realtime transport implementation.</param>
        /// <param name="coroutineRunner">MonoBehaviour for running coroutines (required for WebGL HTTP calls).</param>
        public WebGLRoomController(
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            ITransportConfiguration transportConfiguration,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub,
            IRealtimeTransport transport,
            MonoBehaviour coroutineRunner)
        {
            _agentRegistry = agentRegistry ?? throw new ArgumentNullException(nameof(agentRegistry));
            _playerSession = playerSession ?? throw new ArgumentNullException(nameof(playerSession));
            _transportConfiguration =
                transportConfiguration ?? throw new ArgumentNullException(nameof(transportConfiguration));
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _logger = (logger ?? throw new ArgumentNullException(nameof(logger))).WithSource(nameof(WebGLRoomController), LogCategory.Transport);
            _eventHub = eventHub;
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _coroutineRunner = coroutineRunner ?? throw new ArgumentNullException(nameof(coroutineRunner));

            _protocolGateway = new ProtocolGateway(logger: _logger);

            // Subscribe to transport events
            SubscribeToTransportEvents();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;

            UnsubscribeFromTransportEvents();
            _latestRtviHandler?.DetachFromTransport();
            _latestRtviHandler = null;
            _disposed = true;
        }

        private void SubscribeToTransportEvents()
        {
            _transport.Connected += OnTransportConnected;
            _transport.Disconnected += OnTransportDisconnected;
            _transport.ParticipantConnected += OnParticipantConnected;
            _transport.ParticipantDisconnected += OnParticipantDisconnected;
            _transport.TrackSubscribed += OnTrackSubscribed;
            _transport.TrackUnsubscribed += OnTrackUnsubscribed;
            _transport.DataReceived += OnDataReceived;
        }

        private void UnsubscribeFromTransportEvents()
        {
            _transport.Connected -= OnTransportConnected;
            _transport.Disconnected -= OnTransportDisconnected;
            _transport.ParticipantConnected -= OnParticipantConnected;
            _transport.ParticipantDisconnected -= OnParticipantDisconnected;
            _transport.TrackSubscribed -= OnTrackSubscribed;
            _transport.TrackUnsubscribed -= OnTrackUnsubscribed;
            _transport.DataReceived -= OnDataReceived;
        }

        #region IConvaiRoomController State Properties

        /// <inheritdoc />
        public bool HasRoomDetails
        {
            get
            {
                lock (_stateLock) return _hasRoomDetails;
            }
            private set
            {
                lock (_stateLock) _hasRoomDetails = value;
            }
        }


        /// <inheritdoc />
        public bool IsConnectedToRoom
        {
            get
            {
                lock (_stateLock) return _isConnectedToRoom;
            }
            private set
            {
                lock (_stateLock) _isConnectedToRoom = value;
            }
        }

        /// <inheritdoc />
        public string SessionID
        {
            get
            {
                lock (_stateLock) return _sessionId;
            }
            private set
            {
                lock (_stateLock) _sessionId = value;
            }
        }

        /// <inheritdoc />
        public string CharacterSessionID
        {
            get
            {
                lock (_stateLock) return _characterSessionId;
            }
            private set
            {
                lock (_stateLock) _characterSessionId = value;
            }
        }

        /// <inheritdoc />
        public string RoomName
        {
            get
            {
                lock (_stateLock) return _roomName;
            }
            private set
            {
                lock (_stateLock) _roomName = value;
            }
        }

        /// <inheritdoc />
        public string RoomURL
        {
            get
            {
                lock (_stateLock) return _roomUrl;
            }
            private set
            {
                lock (_stateLock) _roomUrl = value;
            }
        }

        /// <inheritdoc />
        public string Token
        {
            get
            {
                lock (_stateLock) return _token;
            }
            private set
            {
                lock (_stateLock) _token = value;
            }
        }

        /// <inheritdoc />
        public string ResolvedSpeakerId
        {
            get
            {
                lock (_stateLock) return _resolvedSpeakerId;
            }
            private set
            {
                lock (_stateLock) _resolvedSpeakerId = value;
            }
        }

        /// <inheritdoc />
        public string RequestTraceId
        {
            get
            {
                lock (_stateLock) return _requestTraceId;
            }
            private set
            {
                lock (_stateLock) _requestTraceId = value;
            }
        }

        /// <inheritdoc />
        public string ResolvedEndUserId
        {
            get
            {
                lock (_stateLock) return _resolvedEndUserId;
            }
            private set
            {
                lock (_stateLock) _resolvedEndUserId = value;
            }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata
        {
            get
            {
                lock (_stateLock) return _resolvedEndUserMetadata;
            }
            private set
            {
                lock (_stateLock) _resolvedEndUserMetadata = value;
            }
        }

        string IRoomDetailsStateTarget.Token
        {
            get => Token;
            set => Token = value;
        }

        string IRoomDetailsStateTarget.RoomName
        {
            get => RoomName;
            set => RoomName = value;
        }

        string IRoomDetailsStateTarget.RoomURL
        {
            get => RoomURL;
            set => RoomURL = value;
        }

        string IRoomDetailsStateTarget.SessionID
        {
            get => SessionID;
            set => SessionID = value;
        }

        string IRoomDetailsStateTarget.CharacterSessionID
        {
            get => CharacterSessionID;
            set => CharacterSessionID = value;
        }

        string IRoomDetailsStateTarget.ResolvedSpeakerId
        {
            get => ResolvedSpeakerId;
            set => ResolvedSpeakerId = value;
        }

        string IRoomDetailsStateTarget.RequestTraceId
        {
            get => RequestTraceId;
            set => RequestTraceId = value;
        }

        string IRoomDetailsStateTarget.ResolvedEndUserId
        {
            get => ResolvedEndUserId;
            set => ResolvedEndUserId = value;
        }

        IReadOnlyDictionary<string, object> IRoomDetailsStateTarget.ResolvedEndUserMetadata
        {
            get => ResolvedEndUserMetadata;
            set => ResolvedEndUserMetadata = value;
        }

        string IRoomDetailsStateTarget.ResolvedMemoryStatus
        {
            get
            {
                lock (_stateLock) return _resolvedMemoryStatus;
            }
            set
            {
                lock (_stateLock) _resolvedMemoryStatus = value;
            }
        }

        bool IRoomDetailsStateTarget.HasRoomDetails
        {
            get => HasRoomDetails;
            set => HasRoomDetails = value;
        }

        public RTVIHandler RTVIHandler { get; private set; }

        RTVIHandler IRoomConnectionState.RTVIHandler => RTVIHandler;

        /// <inheritdoc />
        public IRoomFacade CurrentRoom { get; private set; }

        #endregion

        #region Events

        /// <inheritdoc />
        public event Action<DisconnectReason> OnUnexpectedRoomDisconnected;

        /// <inheritdoc />
        public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed;

        /// <inheritdoc />
        public event Action<string, string> OnRemoteAudioTrackUnsubscribed;

        #endregion

        #region Transport Event Handlers

        private void OnTransportConnected(TransportSessionInfo sessionInfo)
        {
            CurrentRoom = _transport.Room;
            _roomName = sessionInfo.RoomName;
            _sessionId = sessionInfo.SessionId;
            _characterSessionId = sessionInfo.CharacterSessionId;
            IsConnectedToRoom = true;
            _logger.Info("Connected to room", LogCategory.Transport);
        }

        private void OnTransportDisconnected(DisconnectReason reason)
        {
            IsConnectedToRoom = false;
            CurrentRoom = null;
            _logger.Info("Disconnected from room.", LogCategory.Transport);

            if (reason != DisconnectReason.ClientInitiated)
                _scheduler.TryScheduleOnMainThread(() => OnUnexpectedRoomDisconnected?.Invoke(reason));
        }

        private void OnParticipantConnected(TransportParticipantInfo info)
        {
            if (string.IsNullOrEmpty(info.ParticipantId) || _agentRegistry == null) return;

            MultiCharacterRoomSession roomSession =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (roomSession != null)
            {
                CharacterRoomMembership membership = roomSession.Resolve(null, info.Identity, info.ParticipantId);
                if (membership?.Character != null)
                {
                    roomSession.BindParticipant(membership, info.ParticipantId);
                    ParticipantEventPublicationSupport.PublishConnected(
                        _eventHub,
                        _logger,
                        ParticipantInfo.ForCharacter(
                            info.ParticipantId,
                            info.Identity,
                            membership.Character.CharacterName),
                        nameof(WebGLRoomController));
                }
                else
                    ParticipantEventPublicationSupport.PublishConnected(
                        _eventHub,
                        _logger,
                        ParticipantInfo.ForRemotePlayer(info.ParticipantId, info.Identity, info.Identity),
                        nameof(WebGLRoomController));
                return;
            }

            string characterId = TryResolveCharacterId(info);
            if (string.IsNullOrEmpty(characterId)) return;

            if (_agentRegistry.TryGetCharacter(characterId, out IConvaiCharacterAgent agent))
            {
                _agentRegistry.TryGetParticipantId(characterId, out string existingParticipantId);
                if (!string.Equals(existingParticipantId, info.ParticipantId, StringComparison.OrdinalIgnoreCase))
                {
                    _agentRegistry.SetParticipantId(characterId, info.ParticipantId);

                    ParticipantEventPublicationSupport.PublishConnected(
                        _eventHub,
                        _logger,
                        ParticipantInfo.ForCharacter(info.ParticipantId, agent.CharacterId,
                            agent.CharacterName),
                        nameof(WebGLRoomController));
                }
            }
        }

        private void OnParticipantDisconnected(TransportParticipantInfo info)
        {
            if (string.IsNullOrEmpty(info.ParticipantId) || _agentRegistry == null) return;

            MultiCharacterRoomSession roomSession =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (roomSession != null)
            {
                CharacterRoomMembership membership = roomSession.Resolve(null, info.Identity, info.ParticipantId);
                ParticipantInfo participant = membership?.Character != null
                    ? ParticipantInfo.ForCharacter(
                        info.ParticipantId,
                        info.Identity,
                        membership.Character.CharacterName)
                    : ParticipantInfo.ForRemotePlayer(info.ParticipantId, info.Identity, info.Identity);
                ParticipantEventPublicationSupport.PublishDisconnected(
                    _eventHub,
                    _logger,
                    participant,
                    nameof(WebGLRoomController));
                return;
            }

            if (_agentRegistry.TryGetCharacterByParticipantId(info.ParticipantId, out IConvaiCharacterAgent agent))
            {
                ParticipantEventPublicationSupport.PublishDisconnected(
                    _eventHub,
                    _logger,
                    ParticipantInfo.ForCharacter(info.ParticipantId, agent.CharacterId, agent.CharacterName),
                    nameof(WebGLRoomController));

                _agentRegistry.SetParticipantId(agent.CharacterId, null);
            }
        }

        private void OnTrackSubscribed(TrackInfo trackInfo)
        {
            if (trackInfo.Kind != TrackKind.Audio) return;

            if (TryNotifyAudioTrackSubscribed(trackInfo))
                return;

            _coroutineRunner.StartCoroutine(NotifyAudioTrackSubscribedWhenAvailable(trackInfo));
        }

        private void OnTrackUnsubscribed(TrackInfo trackInfo)
        {
            if (trackInfo.Kind != TrackKind.Audio) return;

            string participantSid = trackInfo.ParticipantId;
            string characterId = ResolveCharacterIdFromParticipant(participantSid);

            _logger.Debug("Remote audio track unsubscribed.",
                LogCategory.Transport);

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                OnRemoteAudioTrackUnsubscribed,
                participantSid,
                characterId,
                _logger,
                nameof(WebGLRoomController),
                _scheduler.TryScheduleOnMainThread);
        }

        private IEnumerator NotifyAudioTrackSubscribedWhenAvailable(TrackInfo trackInfo)
        {
            // A track can be subscribed while the connect is still finishing, before the room facade exists.
            // Wait on the clock rather than a frame count: that window spans a variable number of frames.
            float deadline = Time.realtimeSinceStartup + AudioTrackResolutionTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (_disposed)
                    yield break;

                yield return null;

                if (TryNotifyAudioTrackSubscribed(trackInfo))
                    yield break;
            }

            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Audio))
                _logger.Warning(
                $"Timed out waiting for wrapped remote audio track. The audio still plays, but lip sync and body language will not follow this character's speech: participant='{trackInfo.ParticipantId}', trackSid='{trackInfo.TrackSid}'.",
                LogCategory.Audio);
        }

        private bool TryNotifyAudioTrackSubscribed(TrackInfo trackInfo)
        {
            string participantSid = trackInfo.ParticipantId;
            IRemoteAudioTrack audioTrack = TryResolveRemoteAudioTrack(trackInfo);
            if (audioTrack == null)
                return false;

            string participantIdentity = trackInfo.ParticipantIdentity;
            if (string.IsNullOrWhiteSpace(participantIdentity))
                participantIdentity = FindParticipant(participantSid)?.Identity;
            if (string.IsNullOrWhiteSpace(participantIdentity))
                participantIdentity = ResolveCharacterIdFromParticipant(participantSid);

            if (!(_audioSubscriptionPolicy?.Invoke(participantIdentity) ?? true))
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Audio))
                    _logger.Debug($"Remote audio disabled for participant: {participantIdentity}; disabling its track.",
                        LogCategory.Audio);
                (audioTrack as IRemoteAudioControlTrack)?.SetRemoteAudioEnabled(false);
                return true;
            }

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug(
                $"Remote audio track subscribed: participant={participantSid}, identity={participantIdentity}",
                LogCategory.Transport);

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                OnRemoteAudioTrackSubscribed,
                audioTrack,
                participantSid,
                participantIdentity,
                _logger,
                nameof(WebGLRoomController),
                _scheduler.TryScheduleOnMainThread);

            return true;
        }

        private IRemoteParticipant FindParticipant(string participantSid)
        {
            IRemoteParticipant participant = null;
            CurrentRoom?.TryGetParticipantBySid(participantSid, out participant);
            return participant;
        }

        private IRemoteAudioTrack TryResolveRemoteAudioTrack(TrackInfo trackInfo)
        {
            IRemoteParticipant participant = FindParticipant(trackInfo.ParticipantId);
            if (participant == null)
                return null;

            foreach (IRemoteAudioTrack track in participant.AudioTracks)
            {
                if (track.Sid == trackInfo.TrackSid)
                    return track;
            }

            return null;
        }

        private void OnDataReceived(DataPacket packet)
        {
            if (packet.Payload.Length == 0) return;

            try
            {
                ProtocolPacketDispatchSupport.DispatchIncoming(packet, _protocolGateway, RTVIHandler);
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                    _logger.Error($"Error processing data ({ex.GetType().Name}).", LogCategory.Transport);
            }
        }

        #endregion

        #region Connection Methods

        /// <inheritdoc />
        public async Task<RoomConnectionAttemptResult> InitializeAsync(
            RoomConnectRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            HasRoomDetails = false;
            (_agentRegistry as IMultiCharacterSessionRegistry)?.ClearMultiCharacterSession();
            RequestTraceId = null;
            ResolvedEndUserId = null;
            ResolvedEndUserMetadata = null;
            ((IRoomDetailsStateTarget)this).ResolvedMemoryStatus = null;
            ResolvedSpeakerId = null;
            _targetCharacterId = request.CharacterId;

            _logger.Info("Initializing room connection.",
                LogCategory.Transport);

            try
            {
                string credential = _transportConfiguration.ApiKey;
                bool usesAuthToken = TransportAuthenticationSupport.UsesAuthToken(_transportConfiguration);
                string authenticationHeader = TransportAuthenticationSupport.GetHeaderName(_transportConfiguration);
                _logger.Debug("Resolving room details via core-service.",
                    LogCategory.Transport);
                RoomSessionStartupPlan startupPlan = RoomConnectionRequestFactory.Create(request,
                    _transportConfiguration.VideoTrackName, _transportConfiguration.LipSyncTransportOptions,
                    _transportConfiguration.Debug);
                RoomConnectionRequest roomRequest = startupPlan.Request;
                string jsonBody = RoomConnectionRequestTransportSerializer.SerializeForTransport(
                    roomRequest,
                    ConvaiCoreApiOptions.DefaultInvocationSource,
                    ConvaiSDK.Version.ToString());

                _logger.Debug(startupPlan.FormatModeLogMessage(), LogCategory.Transport);

                _logger.Debug("Requesting room details using coroutine-backed HTTP.",
                    LogCategory.Transport);

                RoomDetails roomDetails;
                try
                {
                    roomDetails = await RunCoroutineRequestAsync<RoomDetails>(
                        tcs => _coroutineRunner.StartCoroutine(FetchRoomDetailsCoroutine(
                            request.CoreServerUrl,
                            authenticationHeader,
                            credential,
                            jsonBody,
                            tcs)),
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception restEx)
                {
                    RoomSessionStartupDecision failureDecision = RoomSessionStartupKernel.FromRequestException(
                        startupPlan,
                        restEx);
                    // The status, the service's reason and the request trace ID, as the native controller logs.
                    if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                        _logger.Error(RoomInitializationFailureLog.Describe(restEx), LogCategory.Transport);
                    _logger.Debug(failureDecision.FormatDiagnosticsLogMessage(),
                        LogCategory.Transport);
                    return RoomConnectionAttemptResult.Fail(failureDecision.FailureOutcome.Failure);
                }

                if (roomDetails == null || string.IsNullOrEmpty(roomDetails.Token))
                {
                    RoomSessionStartupDecision failureDecision = RoomSessionStartupKernel.FromInvalidRoomDetails(
                        startupPlan,
                        "Failed to get room details");
                    _logger.Debug(failureDecision.FormatDiagnosticsLogMessage(),
                        LogCategory.Transport);
                    _logger.Error("Failed to get room details", LogCategory.Transport);
                    return RoomConnectionAttemptResult.Fail(failureDecision.FailureOutcome.Failure);
                }

                RoomDetailsStateApplier.ConfigureMultiCharacterSession(_agentRegistry, roomDetails);
                RoomSessionStartupDecision acceptedDecision = RoomSessionStartupKernel.AcceptRoomDetails(
                    startupPlan,
                    roomDetails);
                _logger.Debug(acceptedDecision.FormatDiagnosticsLogMessage(),
                    LogCategory.Transport);
                RoomDetailsStateApplier.Apply(
                    this,
                    acceptedDecision.AppliedRoomDetailsState,
                    _logger,
                    "[WebGLRoomController]");

                PreparedRtviHandlerDependencies rtviHandlerDependencies =
                    RoomTransportConnectSupport.PrepareRtviHandlerDependencies(
                        _protocolGateway,
                        _transport,
                        _agentRegistry,
                        _playerSession,
                        _scheduler,
                        _logger,
                        _eventHub,
                        _transportConfiguration.LipSyncTransportOptions,
                        _targetCharacterId);
                _latestRtviHandler = rtviHandlerDependencies.CreateHandler(_latestRtviHandler);
                RTVIHandler = _latestRtviHandler;

                _logger.Debug("Connecting realtime transport.",
                    LogCategory.Transport);
                bool connected = await _transport.ConnectAsync(RoomURL, Token, null, cancellationToken);
                TransportConnectOutcome connectOutcome = RoomTransportConnectSupport.FromConnectResult(
                    connected,
                    "Transport connection failed");

                if (!connectOutcome.Connected)
                {
                    _logger.Error(connectOutcome.FormatFailureLogMessage(),
                        LogCategory.Transport);
                    return RoomConnectionAttemptResult.Fail(ConnectionFailure.Create(
                        SessionErrorCodes.TransportLivekitError,
                        connectOutcome.FailureMessage,
                        SessionErrorStage.Transport,
                        true));
                }

                _logger.Info("Connection successful. Microphone will start after user gesture.",
                    LogCategory.Transport);
                return RoomConnectionAttemptResult.Success();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller cancelled; that is not a failure. Release what the attempt joined, as the native
                // controller does, and let the cancellation reach the caller.
                await DisconnectFromRoomAsync(CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                TransportConnectOutcome connectOutcome = RoomTransportConnectSupport.FromException(
                    ex,
                    "Connection error");
                _logger.Error(connectOutcome.FormatFailureLogMessage(),
                    LogCategory.Transport);
                return RoomConnectionAttemptResult.Fail(ConnectionFailure.Create(
                    SessionErrorCodes.TransportLivekitError,
                    connectOutcome.FailureMessage,
                    SessionErrorStage.Transport,
                    true,
                    exception: ex));
            }
        }

        /// <summary>
        ///     Coroutine-based HTTP call for WebGL compatibility.
        ///     Uses UnityWebRequest which properly yields on WebGL, unlike async/await with Task.Yield().
        /// </summary>
        private IEnumerator FetchRoomDetailsCoroutine(string url, string authenticationHeader, string credential,
            string jsonBody,
            TaskCompletionSource<RoomDetails> tcs)
        {
            using (UnityWebRequest webRequest = CreateJsonPostRequest(
                       url,
                       authenticationHeader,
                       credential,
                       jsonBody))
            {
                _logger.Debug("Sending room-details request.", LogCategory.Transport);
                yield return webRequest.SendWebRequest();

                if (webRequest.result != UnityWebRequest.Result.Success)
                {
                    _logger.Error("Room-details request failed.", LogCategory.Transport);
                    tcs.TrySetException(CreateRoomDetailsRequestException(
                        webRequest.error,
                        webRequest.responseCode,
                        webRequest.downloadHandler?.text,
                        webRequest.GetResponseHeader("x-request-trace-id") ??
                        webRequest.GetResponseHeader("x-request-id")));
                    yield break;
                }

                string responseText = webRequest.downloadHandler.text;

                try
                {
                    var roomDetails = JsonConvert.DeserializeObject<RoomDetails>(responseText);
                    if (roomDetails == null)
                    {
                        tcs.TrySetException(new RoomInitializationFetchException(
                            "Failed to deserialize room details: result was null"));
                        yield break;
                    }

                    _logger.Debug("Parsed room details.",
                        LogCategory.Transport);
                    tcs.TrySetResult(roomDetails);
                }
                catch (JsonException ex)
                {
                    if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                        _logger.Error($"Failed to parse room details ({ex.GetType().Name}).",
                        LogCategory.Transport);
                    tcs.TrySetException(new RoomInitializationFetchException(
                        $"Failed to parse room details: {ex.Message}",
                        innerException: ex));
                }
            }
        }

        internal static RoomInitializationFetchException CreateRoomDetailsRequestException(
            string requestError,
            long responseCode,
            string responseBody,
            string requestTraceId = null)
        {
            string error = $"HTTP request failed: {requestError} (Code: {responseCode})";
            return new RoomInitializationFetchException(
                error,
                error,
                responseCode,
                responseBody,
                requestTraceId: requestTraceId);
        }

        private async Task<T> RunCoroutineRequestAsync<T>(
            Action<TaskCompletionSource<T>> startRequest,
            CancellationToken cancellationToken)
        {
            var tcs =
                new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            startRequest(tcs);

            using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken))) return await tcs.Task;
        }

        private static UnityWebRequest CreateJsonPostRequest(string url, string authenticationHeader,
            string credential,
            string jsonBody)
        {
            var webRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST);
            byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
            webRequest.uploadHandler = new UploadHandlerRaw(bodyRaw);
            webRequest.downloadHandler = new DownloadHandlerBuffer();
            webRequest.SetRequestHeader("Content-Type", "application/json");
            webRequest.SetRequestHeader(authenticationHeader, credential);
            webRequest.timeout = 30;
            return webRequest;
        }

        /// <inheritdoc />
        public async Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default)
        {
            _logger.Debug("Disconnecting from room...", LogCategory.Transport);

            try
            {
                await _transport.DisconnectAsync(DisconnectReason.ClientInitiated, cancellationToken);
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                    _logger.Error($"Disconnect error ({ex.GetType().Name}).", LogCategory.Transport);
            }

            IsConnectedToRoom = false;
            HasRoomDetails = false;
            (_agentRegistry as IMultiCharacterSessionRegistry)?.ClearMultiCharacterSession();
            CurrentRoom = null;
            RequestTraceId = null;
            ResolvedEndUserId = null;
            ResolvedEndUserMetadata = null;
            ((IRoomDetailsStateTarget)this).ResolvedMemoryStatus = null;
            ResolvedSpeakerId = null;
        }

        #endregion

        #region Audio Control

        /// <inheritdoc />
        public IRealtimeTransport Transport => _transport;

        /// <inheritdoc />
        public void SetAudioSubscriptionPolicy(Func<string, bool> policy) => _audioSubscriptionPolicy = policy;

        /// <inheritdoc />
        /// <remarks>
        ///     Disabling stops the server sending the character's audio and releases its playback, so
        ///     lip sync and speech tracking stop too; enabling resumes both, as on native.
        /// </remarks>
        public void ApplyRemoteAudioPreference(string characterId, bool enabled)
        {
            if (string.IsNullOrEmpty(characterId) ||
                !_agentRegistry.TryGetParticipantId(characterId, out string participantSid) ||
                string.IsNullOrEmpty(participantSid))
                return;

            IRemoteParticipant participant = FindParticipant(participantSid);
            IRemoteAudioTrack audioTrack = participant?.AudioTracks.FirstOrDefault();
            if (audioTrack is not IRemoteAudioControlTrack controllableTrack)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Audio))
                    _logger.Debug($"No remote audio track to {(enabled ? "enable" : "disable")} for character: {characterId}",
                        LogCategory.Audio);
                return;
            }

            controllableTrack.SetRemoteAudioEnabled(enabled);
            if (enabled)
                RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                    OnRemoteAudioTrackSubscribed,
                    audioTrack,
                    participantSid,
                    participant.Identity,
                    _logger,
                    nameof(WebGLRoomController),
                    _scheduler.TryScheduleOnMainThread);
            else
                RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                    OnRemoteAudioTrackUnsubscribed,
                    participantSid,
                    characterId,
                    _logger,
                    nameof(WebGLRoomController),
                    _scheduler.TryScheduleOnMainThread);
        }

        #endregion

        #region Helper Methods

        private string ResolveCharacterIdFromParticipant(string participantSid)
        {
            if (string.IsNullOrEmpty(participantSid)) return null;

            if (_agentRegistry.TryGetCharacterByParticipantId(participantSid, out IConvaiCharacterAgent agent))
                return agent.CharacterId;

            if (!string.IsNullOrEmpty(_targetCharacterId))
            {
                IReadOnlyList<IConvaiCharacterAgent> all = _agentRegistry.Characters;
                if (all != null && all.Count == 1) return _targetCharacterId;
            }

            return null;
        }

        private string TryResolveCharacterId(TransportParticipantInfo info)
        {
            if (!string.IsNullOrEmpty(info.Identity) && _agentRegistry.TryGetCharacter(info.Identity, out _))
                return info.Identity;

            string fromMetadata = TryExtractCharacterIdFromMetadata(info.Metadata);
            if (!string.IsNullOrEmpty(fromMetadata) && _agentRegistry.TryGetCharacter(fromMetadata, out _))
                return fromMetadata;

            if (!string.IsNullOrEmpty(_targetCharacterId))
            {
                IReadOnlyList<IConvaiCharacterAgent> all = _agentRegistry.Characters;
                if (all != null && all.Count == 1) return _targetCharacterId;
            }

            return null;
        }

        private static string TryExtractCharacterIdFromMetadata(string metadata)
        {
            if (string.IsNullOrWhiteSpace(metadata)) return null;

            try
            {
                JObject obj = JObject.Parse(metadata);
                JToken token = obj["characterId"] ??
                               obj["character_id"] ?? obj["convai_character_id"] ?? obj["convaiCharacterId"];
                return token?.Type == JTokenType.String ? token.Value<string>() : token?.ToString();
            }
            catch
            {
                return null;
            }
        }

        #endregion
    }
}
