using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Participant;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Unity.Profiling;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Room controller over <see cref="IRealtimeTransport" />. It fetches room details from the connect endpoint,
    ///     connects the transport, and takes participant and audio-track events from the transport's
    ///     <see cref="IRoomFacade" />. Room name and session ids come only from the room details.
    /// </summary>
    internal sealed class TransportRoomController : IConvaiRoomController, IRoomDetailsStateTarget
    {
        // The synchronous stretches of a connect, named so a first-connect hitch shows which one it is.
        private static readonly ProfilerMarker AcceptRoomDetailsMarker = new("Convai.RoomConnect.AcceptRoomDetails");
        private static readonly ProfilerMarker ApplyRoomDetailsMarker = new("Convai.RoomConnect.ApplyRoomDetails");
        private static readonly ProfilerMarker PrepareRtviHandlerMarker = new("Convai.RoomConnect.PrepareRtviHandler");
        private static readonly ProfilerMarker TransportConnectedMarker = new("Convai.RoomConnect.TransportConnected");

        private readonly IAgentRegistry _agentRegistry;
        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly IPlayerSession _playerSession;
        private readonly ProtocolGateway _protocolGateway;

        // Guards the public state, read from the main thread, EventHub threads and async continuations.
        private readonly object _stateLock = new();

        private readonly IRealtimeTransport _transport;
        private readonly ITransportConfiguration _transportConfiguration;

        // Sids already handled, so replaying the facade after a reconnect does not repeat them.
        private readonly HashSet<string> _handledAudioTrackSids = new(StringComparer.Ordinal);
        private readonly HashSet<string> _handledParticipantSids = new(StringComparer.Ordinal);

        private IRoomFacade _attachedRoom;
        private Func<string, bool> _audioSubscriptionPolicy;
        private string _characterSessionId;
        private string _connectedCharacterId;
        private IRoomFacade _currentRoom;
        private bool _disposed;
        private bool _hasRoomDetails;
        private bool _isConnectedToRoom;

        // The last handler created. It still follows the transport after RTVIHandler is cleared,
        // until the next connection replaces it or the controller is disposed.
        private RTVIHandler _latestRtviHandler;

        private bool _reconnecting;
        private string _requestTraceId;
        private string _resolvedEndUserId;
        private IReadOnlyDictionary<string, object> _resolvedEndUserMetadata;
        private string _resolvedMemoryStatus;
        private string _resolvedSpeakerId;
        private string _roomName;
        private string _roomUrl;
        private string _sessionId;
        private string _token;

        public TransportRoomController(
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            ITransportConfiguration transportConfiguration,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub,
            IRealtimeTransport transport)
        {
            _agentRegistry = agentRegistry ?? throw new ArgumentNullException(nameof(agentRegistry));
            _playerSession = playerSession ?? throw new ArgumentNullException(nameof(playerSession));
            _transportConfiguration =
                transportConfiguration ?? throw new ArgumentNullException(nameof(transportConfiguration));
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _logger = (logger ?? throw new ArgumentNullException(nameof(logger)))
                .WithSource(nameof(TransportRoomController), LogCategory.Transport);
            _eventHub = eventHub;
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));

            _transport.StateChanged += HandleTransportStateChanged;
            _transport.ConnectionFailed += HandleConnectionFailed;
            _transport.DataReceived += HandleDataReceived;
            _transport.Disconnected += HandleTransportDisconnected;

            _protocolGateway = new ProtocolGateway(logger: _logger);
        }

        #region State

        /// <inheritdoc />
        public IRealtimeTransport Transport => _transport;

        /// <inheritdoc />
        public IRoomFacade CurrentRoom
        {
            get
            {
                lock (_stateLock) return _currentRoom;
            }
            private set
            {
                lock (_stateLock) _currentRoom = value;
            }
        }

        public RTVIHandler RTVIHandler { get; private set; }

        RTVIHandler IRoomConnectionState.RTVIHandler => RTVIHandler;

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

        #endregion

        #region Events

        /// <inheritdoc />
        public event Action<DisconnectReason> OnUnexpectedRoomDisconnected;

        /// <inheritdoc />
        public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed;

        /// <inheritdoc />
        public event Action<string, string> OnRemoteAudioTrackUnsubscribed;

        #endregion

        #region Connection

        /// <inheritdoc />
        public async Task<RoomConnectionAttemptResult> InitializeAsync(
            RoomConnectRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();
            HasRoomDetails = false;
            (_agentRegistry as IMultiCharacterSessionRegistry)?.ClearMultiCharacterSession();
            _connectedCharacterId = request.CharacterId ?? string.Empty;

            RoomSessionStartupPlan startupPlan = RoomConnectionRequestFactory.Create(request,
                _transportConfiguration.VideoTrackName, _transportConfiguration.LipSyncTransportOptions,
                _transportConfiguration.Debug);

            _logger.Debug(startupPlan.FormatModeLogMessage(), LogCategory.Transport);

            try
            {
                // Resumes on the captured context, so the facade attach and track replay run on the main thread.
                RoomConnectionAttemptResult attemptResult = await ConnectAsync(startupPlan, cancellationToken);
                if (!attemptResult.Succeeded)
                {
                    ResetSessionState();
                    if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                        _logger.Error($"Failed to connect to the Convai room: {attemptResult.Failure.Message}",
                            LogCategory.Transport);
                    return attemptResult;
                }

                IsConnectedToRoom = true;
                _logger.Info("Connected to the Convai room.", LogCategory.Transport);
                return attemptResult;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await DisconnectFromRoomAsync(CancellationToken.None);
                throw;
            }
        }

        private async Task<RoomConnectionAttemptResult> ConnectAsync(
            RoomSessionStartupPlan startupPlan, CancellationToken cancellationToken)
        {
            (bool success, RoomDetails details, Exception error) =
                await TryGetRoomDetailsAsync(startupPlan, cancellationToken);
            if (!success)
            {
                RoomSessionStartupDecision failureDecision =
                    RoomSessionStartupKernel.FromRequestException(startupPlan, error);
                _logger.Debug(failureDecision.FormatDiagnosticsLogMessage(), LogCategory.Transport);
                _logger.Error(RoomInitializationFailureLog.Describe(error), LogCategory.Transport);
                return RoomConnectionAttemptResult.Fail(failureDecision.FailureOutcome.Failure);
            }

            if (details == null || string.IsNullOrEmpty(details.Token))
            {
                RoomSessionStartupDecision invalidDecision =
                    RoomSessionStartupKernel.FromInvalidRoomDetails(startupPlan, "Failed to get room details");
                _logger.Debug(invalidDecision.FormatDiagnosticsLogMessage(), LogCategory.Transport);
                return RoomConnectionAttemptResult.Fail(invalidDecision.FailureOutcome.Failure);
            }

            RoomSessionStartupDecision acceptedDecision;
            using (AcceptRoomDetailsMarker.Auto())
            {
                RoomDetailsStateApplier.ConfigureMultiCharacterSession(_agentRegistry, details);
                acceptedDecision = RoomSessionStartupKernel.AcceptRoomDetails(startupPlan, details);
                _logger.Debug(acceptedDecision.FormatDiagnosticsLogMessage(), LogCategory.Transport);
            }

            using (ApplyRoomDetailsMarker.Auto())
                RoomDetailsStateApplier.Apply(this, acceptedDecision.AppliedRoomDetailsState, _logger);

            using (PrepareRtviHandlerMarker.Auto())
            {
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
                        _connectedCharacterId);
                _latestRtviHandler = rtviHandlerDependencies.CreateHandler(_latestRtviHandler);
                RTVIHandler = _latestRtviHandler;
            }

            TransportConnectOutcome connectOutcome = await ConnectTransportAsync(cancellationToken);
            if (!connectOutcome.Connected)
            {
                return RoomConnectionAttemptResult.Fail(ConnectionFailure.Create(
                    SessionErrorCodes.TransportLivekitError,
                    connectOutcome.FailureMessage,
                    SessionErrorStage.Transport,
                    true));
            }

            using (TransportConnectedMarker.Auto())
                AttachToRoom(_transport.Room);
            return RoomConnectionAttemptResult.Success();
        }

        private async Task<(bool success, RoomDetails details, Exception error)> TryGetRoomDetailsAsync(
            RoomSessionStartupPlan startupPlan, CancellationToken cancellationToken)
        {
            try
            {
                string credential = _transportConfiguration.ApiKey;
                bool usesAuthToken = TransportAuthenticationSupport.UsesAuthToken(_transportConfiguration);
                ConvaiCoreApiOptions options =
                    ConvaiRestOptionsFactory.CreateCoreApiOptions(startupPlan.ConnectUrl, credential, usesAuthToken);
                using var client = new ConvaiCoreApiClient(options);
                RoomDetails details = await client.ConnectAsync(startupPlan.Request, cancellationToken)
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                return (true, details, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (ConvaiApiException ex)
            {
                return (false, null, RoomInitializationFetchException.FromApiException(ex));
            }
            catch (Exception ex)
            {
                return (false, null, ex);
            }
        }

        private async Task<TransportConnectOutcome> ConnectTransportAsync(CancellationToken cancellationToken)
        {
            _logger.Debug("Connecting the realtime transport.", LogCategory.Transport);

            try
            {
                var transportOptions = new TransportConnectOptions { AutoSubscribe = true };
                bool connected = await _transport.ConnectAsync(RoomURL, Token, transportOptions, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                TransportConnectOutcome connectOutcome = RoomTransportConnectSupport.FromConnectResult(
                    connected,
                    "Failed to connect via transport: Connection returned false");
                if (!connectOutcome.Connected)
                    _logger.Error(connectOutcome.FailureLogMessage, LogCategory.Transport);
                return connectOutcome;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                TransportConnectOutcome connectOutcome = RoomTransportConnectSupport.FromException(
                    ex,
                    "Failed to connect via transport");
                _logger.Error(connectOutcome.FailureLogMessage, LogCategory.Transport);
                return connectOutcome;
            }
        }

        /// <summary>Disconnects and waits for the transport to finish its cleanup.</summary>
        public async Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default)
        {
            _logger.Debug("Disconnecting from room...", LogCategory.Transport);
            DetachFromRoom();

            try
            {
                await _transport.DisconnectAsync(DisconnectReason.ClientInitiated, cancellationToken);
            }
            finally
            {
                ResetSessionState();
            }

            _logger.Info("Disconnected from room", LogCategory.Transport);
        }

        /// <summary>
        ///     Clears everything one connection owns. Explicit disconnect, unsolicited disconnect and a failed
        ///     connect attempt all end here.
        /// </summary>
        private void ResetSessionState()
        {
            DetachFromRoom();
            CurrentRoom = null;
            RTVIHandler = null;
            Token = null;
            RoomName = null;
            RoomURL = null;
            SessionID = null;
            CharacterSessionID = null;
            ResolvedSpeakerId = null;
            RequestTraceId = null;
            ResolvedEndUserId = null;
            ResolvedEndUserMetadata = null;
            ((IRoomDetailsStateTarget)this).ResolvedMemoryStatus = null;
            HasRoomDetails = false;
            IsConnectedToRoom = false;
            _reconnecting = false;
            _agentRegistry.ClearTransportBindings();
            (_agentRegistry as IMultiCharacterSessionRegistry)?.ClearMultiCharacterSession();
        }

        #endregion

        #region Transport Events

        private void HandleTransportStateChanged(TransportState state)
        {
            IsConnectedToRoom = state == TransportState.Connected;
            if (state == TransportState.Reconnecting)
            {
                _reconnecting = true;
                _logger.Debug("Room reconnecting.", LogCategory.Transport);
                return;
            }

            if (state != TransportState.Connected || !_reconnecting) return;

            _reconnecting = false;
            _logger.Debug("Room reconnected.", LogCategory.Transport);
            if (_attachedRoom != null) AttachToRoom(_transport.Room);
        }

        private void HandleConnectionFailed(TransportError error)
        {
            if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                _logger.Error($"Transport connection failed ({error.GetType().Name}).", LogCategory.Transport);
        }

        private void HandleTransportDisconnected(DisconnectReason reason)
        {
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug($"Transport disconnected with reason: {reason}", LogCategory.Transport);

            if (reason == DisconnectReason.ClientInitiated) return;

            ResetSessionState();
            OnUnexpectedRoomDisconnected?.Invoke(reason);
        }

        private void HandleDataReceived(DataPacket packet)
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

        #region Room Facade

        /// <summary>
        ///     Follows <paramref name="room" /> and replays the participants and audio tracks it already holds, since
        ///     the facade hydrates them before the transport's connect returns.
        /// </summary>
        private void AttachToRoom(IRoomFacade room)
        {
            if (room == null)
            {
                DetachFromRoom();
                return;
            }

            if (!ReferenceEquals(_attachedRoom, room))
            {
                DetachFromRoom();
                room.ParticipantJoined += HandleParticipantJoined;
                room.ParticipantLeft += HandleParticipantLeft;
                room.AudioTrackSubscribed += HandleAudioTrackSubscribed;
                room.AudioTrackUnsubscribed += HandleAudioTrackUnsubscribed;
                _attachedRoom = room;
                CurrentRoom = room;
            }

            foreach (IRemoteParticipant participant in room.RemoteParticipants.ToArray())
            {
                HandleParticipantJoined(participant);
                foreach (IRemoteAudioTrack audioTrack in participant.AudioTracks.ToArray())
                    HandleAudioTrackSubscribed(audioTrack, participant);
            }
        }

        private void DetachFromRoom()
        {
            if (_attachedRoom != null)
            {
                _attachedRoom.ParticipantJoined -= HandleParticipantJoined;
                _attachedRoom.ParticipantLeft -= HandleParticipantLeft;
                _attachedRoom.AudioTrackSubscribed -= HandleAudioTrackSubscribed;
                _attachedRoom.AudioTrackUnsubscribed -= HandleAudioTrackUnsubscribed;
            }

            _attachedRoom = null;
            _handledParticipantSids.Clear();
            _handledAudioTrackSids.Clear();
        }

        private void HandleParticipantJoined(IRemoteParticipant participant)
        {
            if (participant == null || string.IsNullOrEmpty(participant.Sid) ||
                !_handledParticipantSids.Add(participant.Sid))
                return;

            string sid = participant.Sid;
            string identity = participant.Identity;
            MultiCharacterRoomSession roomSession =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (roomSession != null)
            {
                CharacterRoomMembership membership = roomSession.Resolve(null, identity, sid);
                if (membership?.Character != null) roomSession.BindParticipant(membership, sid);
                ParticipantEventPublicationSupport.PublishConnected(_eventHub, _logger,
                    DescribeRosterParticipant(membership, sid, identity), nameof(TransportRoomController));
                return;
            }

            // Only an identity match binds here; the bot of a rosterless room is bound when it reports ready.
            if (!_agentRegistry.TryGetCharacterByParticipantId(sid, out _) &&
                !string.IsNullOrEmpty(identity) &&
                _agentRegistry.TryGetCharacter(identity, out IConvaiCharacterAgent identityMatch) &&
                identityMatch != null)
            {
                _agentRegistry.SetParticipantId(identityMatch.CharacterId, sid);
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug($"Mapped participant {sid} to character {identityMatch.CharacterId} by identity.",
                        LogCategory.Character);
            }

            ParticipantEventPublicationSupport.PublishConnected(_eventHub, _logger,
                DescribeRosterlessParticipant(sid, identity), nameof(TransportRoomController));
        }

        private void HandleParticipantLeft(IRemoteParticipant participant)
        {
            if (participant == null || string.IsNullOrEmpty(participant.Sid)) return;

            string sid = participant.Sid;
            string identity = participant.Identity;
            _handledParticipantSids.Remove(sid);
            MultiCharacterRoomSession roomSession =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (roomSession != null)
            {
                ParticipantEventPublicationSupport.PublishDisconnected(_eventHub, _logger,
                    DescribeRosterParticipant(roomSession.Resolve(null, identity, sid), sid, identity),
                    nameof(TransportRoomController));
                return;
            }

            ParticipantInfo info = DescribeRosterlessParticipant(sid, identity);
            if (_agentRegistry.TryGetCharacterByParticipantId(sid, out IConvaiCharacterAgent bound) && bound != null)
                _agentRegistry.SetParticipantId(bound.CharacterId, null);

            ParticipantEventPublicationSupport.PublishDisconnected(_eventHub, _logger, info,
                nameof(TransportRoomController));
        }

        private static ParticipantInfo DescribeRosterParticipant(
            CharacterRoomMembership membership, string sid, string identity) =>
            membership?.Character != null
                ? ParticipantInfo.ForCharacter(sid, identity, membership.Character.CharacterName)
                : ParticipantInfo.ForRemotePlayer(sid, identity, identity);

        /// <summary>
        ///     A rosterless participant is a character when it is bound by sid, matches a character by identity, or
        ///     falls to the connected character through <see cref="ProtocolCharacterResolver" />, the same rule
        ///     <see cref="RTVIHandler" /> uses for its messages.
        /// </summary>
        private ParticipantInfo DescribeRosterlessParticipant(string sid, string identity)
        {
            IConvaiCharacterAgent agent = null;
            bool attributed =
                (_agentRegistry.TryGetCharacterByParticipantId(sid, out agent) && agent != null) ||
                (!string.IsNullOrEmpty(identity) && _agentRegistry.TryGetCharacter(identity, out agent) &&
                 agent != null) ||
                ProtocolCharacterResolver.TryGetConnectedCharacter(_agentRegistry, _connectedCharacterId, out agent);
            return attributed
                ? ParticipantInfo.ForCharacter(sid, identity, agent.CharacterName)
                : ParticipantInfo.ForRemotePlayer(sid, identity, identity);
        }

        private void HandleAudioTrackSubscribed(IRemoteAudioTrack audioTrack, IRemoteParticipant participant)
        {
            if (audioTrack == null || participant == null || string.IsNullOrEmpty(audioTrack.Sid) ||
                !_handledAudioTrackSids.Add(audioTrack.Sid))
                return;

            if (!(_audioSubscriptionPolicy?.Invoke(participant.Identity) ?? true))
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Audio))
                    _logger.Debug($"Remote audio disabled for participant: {participant.Identity}; disabling its track.",
                        LogCategory.Audio);
                (audioTrack as IRemoteAudioControlTrack)?.SetRemoteAudioEnabled(false);
                return;
            }

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                OnRemoteAudioTrackSubscribed,
                audioTrack,
                participant.Sid,
                participant.Identity,
                _logger,
                nameof(TransportRoomController));
        }

        private void HandleAudioTrackUnsubscribed(IRemoteAudioTrack audioTrack, IRemoteParticipant participant)
        {
            if (audioTrack != null && !string.IsNullOrEmpty(audioTrack.Sid))
                _handledAudioTrackSids.Remove(audioTrack.Sid);

            string sid = participant?.Sid;
            string characterId = ProtocolCharacterResolver.TryResolve(_agentRegistry, sid, out IConvaiCharacterAgent agent)
                ? agent.CharacterId
                : null;
            RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                OnRemoteAudioTrackUnsubscribed,
                sid,
                characterId,
                _logger,
                nameof(TransportRoomController));
        }

        #endregion

        #region Audio Control

        /// <inheritdoc />
        public void SetAudioSubscriptionPolicy(Func<string, bool> policy) => _audioSubscriptionPolicy = policy;

        /// <inheritdoc />
        /// <remarks>
        ///     Disabling stops the server sending the character's audio and releases its playback, so lip sync and
        ///     speech tracking stop too; enabling resumes both.
        /// </remarks>
        public void ApplyRemoteAudioPreference(string characterId, bool enabled)
        {
            if (string.IsNullOrEmpty(characterId) ||
                !_agentRegistry.TryGetParticipantId(characterId, out string participantSid) ||
                string.IsNullOrEmpty(participantSid))
                return;

            IRemoteParticipant participant = null;
            CurrentRoom?.TryGetParticipantBySid(participantSid, out participant);
            IRemoteAudioTrack audioTrack = participant?.AudioTracks.FirstOrDefault();
            if (audioTrack is not IRemoteAudioControlTrack controllableTrack)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Audio))
                    _logger.Debug(
                        $"No remote audio track to {(enabled ? "enable" : "disable")} for character: {characterId}",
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
                    nameof(TransportRoomController));
            else
                RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                    OnRemoteAudioTrackUnsubscribed,
                    participantSid,
                    characterId,
                    _logger,
                    nameof(TransportRoomController));
        }

        #endregion

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;

            _transport.StateChanged -= HandleTransportStateChanged;
            _transport.ConnectionFailed -= HandleConnectionFailed;
            _transport.DataReceived -= HandleDataReceived;
            _transport.Disconnected -= HandleTransportDisconnected;
            DetachFromRoom();
            _latestRtviHandler?.DetachFromTransport();
            _latestRtviHandler = null;
            _disposed = true;
        }

        #region IRoomDetailsStateTarget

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

        #endregion
    }
}
