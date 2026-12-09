using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CoreApi;
using Convai.Domain.DomainEvents;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol.LipSync;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Convai.Domain.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Profiling;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Bridges RTVI (Real-Time Voice Inference) protocol messages to Character/player systems
    ///     while keeping transport concerns abstracted.
    /// </summary>
    internal sealed class RTVIHandler
    {
        private readonly IAgentRegistry _agentRegistry;
        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;

        private readonly ProtocolGateway _gateway;
        private readonly CharacterResponseState _characterResponseState;
        // Saved room choice and the speech setting sent to each roster seat.
        private volatile bool _ttsEnabled = true;
        private volatile bool _ttsChoiceSet;
        private MultiCharacterRoomSession _ttsSession;
        private readonly object _ttsChoiceLock = new();
        private long _ttsSendSequence;
        private long _ttsCommittedChoiceSequence;
        private int _pendingTtsChoices;
        private bool _ttsReplayPending;
        private bool _ttsDetached;
        private readonly ConcurrentDictionary<string, (long Sequence, bool Enabled)> _seatTtsEnabled = new(StringComparer.Ordinal);

        private void ObserveTtsSession()
        {
            lock (_ttsChoiceLock)
            {
                if (_ttsDetached) return;
                MultiCharacterRoomSession session = (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
                if (ReferenceEquals(session, _ttsSession)) return;
                if (_ttsSession != null) _ttsSession.InteractionTargetChanged -= ApplySavedTtsChoice;
                _ttsSession = session;
                _seatTtsEnabled.Clear();
                if (_ttsSession != null) _ttsSession.InteractionTargetChanged += ApplySavedTtsChoice;
            }
        }

        private void ApplySavedTtsChoice(CharacterRoomMembership previous, CharacterRoomMembership current)
        {
            lock (_ttsChoiceLock)
            {
                if (_ttsDetached || string.IsNullOrWhiteSpace(current?.ParticipantIdentity)) return;
                if (_pendingTtsChoices != 0)
                {
                    _ttsReplayPending = true;
                    return;
                }
                if (!_ttsChoiceSet) return;
                var toggle = new RTVITtsToggle(_ttsEnabled);
                if (TryPrepare(toggle, out byte[] bytes))
                    SendPreparedCore(toggle, bytes, new[] { current.ParticipantIdentity }, replayTtsChoice: true);
            }
        }

        private bool IsTtsEnabledFor(string participantId)
        {
            MultiCharacterRoomSession session = (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (session == null) return _ttsEnabled;
            CharacterRoomMembership seat = session.Resolve(null, participantId, participantId);
            return seat == null || !_seatTtsEnabled.TryGetValue(seat.ParticipantIdentity, out var choice) || choice.Enabled;
        }

        private void CompleteTtsSend(RTVITtsToggle toggle, long sequence, bool replay, bool succeeded,
            string defaultSeat, string[] destinations)
        {
            bool replayPending = false;
            lock (_ttsChoiceLock)
            {
                if (succeeded)
                {
                    if (!replay && sequence > _ttsCommittedChoiceSequence)
                    {
                        _ttsCommittedChoiceSequence = sequence;
                        _ttsEnabled = toggle.Enabled;
                        _ttsChoiceSet = true;
                    }
                    void RecordSeat(string identity) => _seatTtsEnabled.AddOrUpdate(identity,
                        (sequence, toggle.Enabled), (_, prior) => sequence > prior.Sequence ? (sequence, toggle.Enabled) : prior);
                    if (defaultSeat != null) RecordSeat(defaultSeat);
                    if (destinations != null)
                        foreach (string identity in destinations) RecordSeat(identity);
                }
                if (!replay)
                {
                    _pendingTtsChoices--;
                    if (_pendingTtsChoices == 0 && _ttsReplayPending)
                    {
                        _ttsReplayPending = false;
                        replayPending = true;
                    }
                }
            }
            // A switch or ready signal may precede the first toggle's send completion. Reconcile
            // the current target after the explicit sends settle, using the newest successful choice.
            if (replayPending)
            {
                MultiCharacterRoomSession session = _ttsSession;
                ApplySavedTtsChoice(null, session?.FindByMembershipId(session.ActiveMembershipId));
            }
        }

        private readonly LipSyncProtocolIngress _lipSyncIngress;
        private readonly ILogger _logger;
        private readonly PlayerConversationInput _playerConversationInput;
        private readonly IRealtimeTransport _transport;
        internal PttCommitTracker PttCommits { get; private set; }
        private ServerCommandTracker _commands;
        internal event Action PttSessionInvalidated;

        internal string ResolvePttParticipant(string characterId = null)
        {
            if (!string.IsNullOrEmpty(characterId) && _agentRegistry.TryGetParticipantId(characterId, out string participant))
                return participant;
            return string.IsNullOrEmpty(characterId) ? ResolveParticipantId(null) : null;
        }

        internal async Task SendPttControlAsync(RTVISendMessageBase message, string participantId, CancellationToken ct)
        {
            IRemoteParticipant participant = FindRemoteParticipant(_transport.Room, participantId);
            if (string.IsNullOrWhiteSpace(participant?.Identity))
                throw new InvalidOperationException("Push To Talk target participant is unavailable.");
            await SendDataAsync(message, ct, new[] { participant.Identity });
        }

        internal void ResetPttRequests()
        {
            PttCommits?.Dispose();
            PttCommits = new PttCommitTracker((id, participant, ct) =>
                SendPttControlAsync(new RTVIForceUserStoppedSpeaking(id), participant, ct));
        }

        internal void BeginPttTurn(string participantId) => _characterResponseState.BeginPttTurn(participantId);

        internal (string OpenTurnId, bool Speaking, string[] ToolCalls)? PttServerAnswer(string participantId) =>
            _characterResponseState.PttServerAnswer(participantId);

        // Commands still waiting for an answer get none from a connection that closed.
        private void ResetCommandTracking()
        {
            _commands?.Dispose();
            _commands = new ServerCommandTracker(
                (milliseconds, cancellationToken) =>
                    (CommandAnswerDelay ?? ConvaiTimers.Delay)(milliseconds, cancellationToken),
                message =>
                {
                    if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                        _logger.Warning(message, LogCategory.Transport);
                });
        }

        /// <summary>Replaces the wait for a command's answer in tests; null waits in real time.</summary>
        internal Func<int, CancellationToken, Task> CommandAnswerDelay { get; set; }

        /// <summary>The running group conversation's press and mute state; null outside a group conversation.</summary>
        internal IGroupConversationGate GroupConversationGate { get; set; }

        // The participant whose user-started-speaking a group conversation press window let in and no stop has
        // ended yet. Its stop is the player's even after the window: the server can send it after the press's
        // player-utterance, by which time an invited member's pair may have arrived.
        private string _groupPlayerSpeechParticipantId;

        /// <summary>Replaces the wait for a typed line's echo in tests; null waits in real time.</summary>
        internal Func<int, CancellationToken, Task> TypedTextEchoDelay { get; set; }

        /// <summary>
        ///     Waits for the server's answer to a command just sent to a character; see
        ///     <see cref="ServerCommandTracker.Track" />. <paramref name="resend" /> runs on the main thread, where
        ///     the room's connection and routing state live. Cancelling <paramref name="cancellationToken" /> drops the
        ///     wait, for a command that could not be sent.
        /// </summary>
        internal Task<ServerCommandResult> TrackCommand(string commandType, string participantId, string characterId,
            string key, Func<bool> resend, CancellationToken cancellationToken = default) =>
            _commands.Track(commandType, participantId, characterId, key,
                resend == null ? null : () => OnMainThread(resend), cancellationToken: cancellationToken);

        // Completes with the action's result, or false when it cannot run.
        private Task<bool> OnMainThread(Func<bool> action)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool dispatched = _scheduler.TryScheduleOnMainThread(() =>
            {
                try
                {
                    done.TrySetResult(action());
                }
                catch (Exception ex)
                {
                    if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                        _logger.Warning($"Could not send a command again: error={ex.GetType().Name}.",
                            LogCategory.Transport);
                    done.TrySetResult(false);
                }
            });
            if (!dispatched) done.TrySetResult(false);
            return done.Task;
        }

        /// <summary>
        ///     Keeps a repeated server refusal to one Warning per character and reason every
        ///     <see cref="ServerCommandWarningIntervalSeconds" />: in a multi-character room each idle
        ///     character answers a broadcast interrupt with <c>no_target</c>.
        /// </summary>
        private readonly RepeatedMessageThrottle _serverCommandWarningThrottle =
            new(ServerCommandWarningIntervalSeconds);

        /// <summary>
        ///     Drops a room-level notice repeated within <see cref="NoticeDedupeSeconds" />. core-service
        ///     pushes idle and session-ending notices both upstream and downstream, and in a
        ///     multi-character room each character's pipeline can send its own copy.
        /// </summary>
        private readonly RepeatedMessageThrottle _noticeDedupe = new(NoticeDedupeSeconds);

        private const double NoticeDedupeSeconds = 2d;

        private bool _protocolVersionChecked;

        private const double ServerCommandWarningIntervalSeconds = 30d;

        /// <summary>
        ///     Initializes a new instance of the <see cref="RTVIHandler" /> class and registers inbound protocol handlers.
        /// </summary>
        /// <param name="gateway">Protocol gateway used to dispatch inbound messages.</param>
        /// <param name="transport">Realtime transport used to send outbound data packets.</param>
        /// <param name="agentRegistry">Agent registry used to resolve participants to characters.</param>
        /// <param name="playerSession">Player session used for player transcription callbacks.</param>
        /// <param name="scheduler">Scheduler used to marshal callbacks to the main thread.</param>
        /// <param name="logger">Logger.</param>
        /// <param name="eventHub">Optional event hub used for publishing domain events.</param>
        /// <param name="lipSyncTransportOptions">Lip sync transport options negotiated for this room session.</param>
        /// <param name="connectedCharacterId">
        ///     The Character ID the room's connect request named. A room without a roster attributes senders it cannot
        ///     place to this character.
        /// </param>
        internal RTVIHandler(
            ProtocolGateway gateway,
            IRealtimeTransport transport,
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub = null,
            LipSyncTransportOptions lipSyncTransportOptions = default,
            string connectedCharacterId = null)
            : this(gateway, transport, agentRegistry, playerSession, scheduler, logger, eventHub,
                lipSyncTransportOptions, null, connectedCharacterId: () => connectedCharacterId)
        {
        }

        private readonly Func<string> _connectedCharacterId;

        // Senders already reported as unattributed, so each is logged once.
        private readonly HashSet<string> _unattributedSenders = new(StringComparer.Ordinal);

        /// <summary>
        ///     Counts the player speech starts this connection inferred where the server's own signal was missing.
        ///     Reply closures and synthesized speech stops are counted on <see cref="CharacterResponses" />.
        /// </summary>
        internal LifecycleRepairs LifecycleRepairs { get; }
        internal CharacterResponseState CharacterResponses => _characterResponseState;

        /// <summary>
        ///     Constructor with the clock used for the interruption window and the delay a reply waits for its next
        ///     tool-call round; tests pass their own, and the connected character as they register it.
        /// </summary>
        internal RTVIHandler(
            ProtocolGateway gateway,
            IRealtimeTransport transport,
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub,
            LipSyncTransportOptions lipSyncTransportOptions,
            Func<DateTime> utcNow,
            Func<int, CancellationToken, Task> delay = null,
            Func<string> connectedCharacterId = null)
        {
            _connectedCharacterId = connectedCharacterId ?? (() => null);
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _agentRegistry = agentRegistry ?? throw new ArgumentNullException(nameof(agentRegistry));
            if (playerSession == null) throw new ArgumentNullException(nameof(playerSession));
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _logger = (logger ?? throw new ArgumentNullException(nameof(logger))).WithSource(nameof(RTVIHandler), LogCategory.Transport);
            _eventHub = eventHub;
            LifecycleRepairs = new LifecycleRepairs(_logger);

            _playerConversationInput = new PlayerConversationInput(playerSession, scheduler, eventHub, _logger, utcNow,
                (milliseconds, cancellationToken) =>
                    (TypedTextEchoDelay ?? ConvaiTimers.Delay)(milliseconds, cancellationToken),
                LifecycleRepairs);
            _characterResponseState = new CharacterResponseState(scheduler, eventHub, _logger,
                ResolveCharacterInfo, IsSilencedByGroupConversation, () => GroupConversationGate != null,
                _playerConversationInput, utcNow, delay);
            _lipSyncIngress = new LipSyncProtocolIngress(
                agentRegistry,
                eventHub,
                _logger,
                lipSyncTransportOptions,
                _connectedCharacterId);

            ResetPttRequests();
            ResetCommandTracking();
            _transport.StateChanged += HandleTransportStateChanged;
            RegisterInboundHandlers();
            _gateway.SenderResolver = ResolveSender;
        }

        /// <summary>
        ///     Stops following the transport's state. The transport outlives this handler, because a room
        ///     controller makes a new handler for every connection, so the controller calls this when it
        ///     replaces or releases the handler. Safe to call more than once.
        /// </summary>
        internal void DetachFromTransport()
        {
            _transport.StateChanged -= HandleTransportStateChanged;
            _playerConversationInput.CancelTypedTextTimers();
            _characterResponseState.Dispose();
            lock (_ttsChoiceLock)
            {
                _ttsDetached = true;
                if (_ttsSession != null) _ttsSession.InteractionTargetChanged -= ApplySavedTtsChoice;
                _ttsSession = null;
            }
        }

        private void HandleTransportStateChanged(TransportState state)
        {
            if (state is TransportState.Disconnected or TransportState.Reconnecting)
            {
                PttSessionInvalidated?.Invoke();
                ResetPttRequests();
            }

            // A reconnect keeps the agents and their replies going; a disconnect retires every wait for a
            // reply's next tool-call round, ends every open reply, and ends every command still waiting for
            // an answer.
            if (state == TransportState.Disconnected)
            {
                _characterResponseState.Disconnect();
                ResetCommandTracking();
            }
        }

        /// <summary>LiveKit refuses a data packet larger than this many bytes.</summary>
        internal const int MaxDataMessageBytes = 15360;

        private static readonly ProfilerMarker SerializeOutboundMarker = new("Convai.RTVI.SerializeOutbound");

        /// <summary>
        ///     Serializes and sends an outbound message over the transport data channel without waiting.
        /// </summary>
        /// <param name="data">Message to serialize to JSON.</param>
        /// <param name="destinationIdentities">Participant identities to address; null or empty sends to everyone.</param>
        /// <returns>
        ///     False when there is nothing to send, the message cannot be serialized, or it is over
        ///     LiveKit's <see cref="MaxDataMessageBytes" />-byte limit. A later transport failure is logged.
        /// </returns>
        internal bool SendData(RTVISendMessageBase data, string[] destinationIdentities = null)
        {
            if (!TryPrepare(data, out byte[] bytes)) return false;

            SendPrepared(data, bytes, destinationIdentities);
            return true;
        }

        /// <summary>
        ///     Serializes an outbound message once, so a later re-send carries the same bytes. False, and logged, when
        ///     there is nothing to send, it cannot be serialized, or it is over <see cref="MaxDataMessageBytes" />.
        /// </summary>
        internal bool TryPrepare(RTVISendMessageBase data, out byte[] bytes)
        {
            bytes = null;
            if (data == null) return false;

            try
            {
                return TrySerialize(data, out bytes);
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                    _logger.Warning(
                        $"Refused to send RTVI data that could not be serialized: type={DescribeMessageType(data)}, " +
                        $"error={ex.GetType().Name}.",
                        LogCategory.Transport);
                return false;
            }
        }

        /// <summary>Sends bytes from <see cref="TryPrepare" /> without waiting; a transport failure is logged.</summary>
        internal void SendPrepared(RTVISendMessageBase data, byte[] bytes, string[] destinationIdentities) =>
            SendPreparedCore(data, bytes, destinationIdentities, replayTtsChoice: false);

        /// <summary>
        ///     Sends bytes from <see cref="TryPrepare" />, completing once the transport has accepted them; a transport
        ///     failure faults the task.
        /// </summary>
        internal Task SendPreparedAsync(RTVISendMessageBase data, byte[] bytes, string[] destinationIdentities,
            CancellationToken cancellationToken) =>
            SendSerializedAsync(data, bytes, destinationIdentities, cancellationToken);

        private void SendPreparedCore(RTVISendMessageBase data, byte[] bytes, string[] destinationIdentities,
            bool replayTtsChoice) =>
            SendSerializedAsync(data, bytes, destinationIdentities, CancellationToken.None, replayTtsChoice)
                .Forget("Sending outbound data");

        /// <summary>
        ///     Serializes and sends an outbound message, completing only after the transport has
        ///     accepted it. Canonical commands await this path so a send failure faults their
        ///     registered response immediately instead of masquerading as a missing acknowledgement.
        /// </summary>
        /// <exception cref="InvalidOperationException">The message is over LiveKit's data limit.</exception>
        internal async Task SendDataAsync(RTVISendMessageBase data, CancellationToken cancellationToken = default,
            string[] destinationIdentities = null)
        {
            if (data == null) return;
            if (!TrySerialize(data, out byte[] bytes))
                throw new InvalidOperationException(
                    $"RTVI message over LiveKit's {MaxDataMessageBytes}-byte data limit: " +
                    $"type={DescribeMessageType(data)}, payloadBytes={bytes.Length}.");

            await SendSerializedAsync(data, bytes, destinationIdentities, cancellationToken);
        }

        private bool TrySerialize(RTVISendMessageBase data, out byte[] bytes)
        {
            using (SerializeOutboundMarker.Auto())
                bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data));
            if (bytes.Length <= MaxDataMessageBytes) return true;

            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                _logger.Warning(
                    $"Refused to send RTVI data over LiveKit's {MaxDataMessageBytes}-byte limit: " +
                    $"type={DescribeMessageType(data)}, payloadBytes={bytes.Length}.",
                    LogCategory.Transport);
            return false;
        }

        private async Task SendSerializedAsync(RTVISendMessageBase data, byte[] bytes, string[] destinationIdentities,
            CancellationToken cancellationToken, bool replayTtsChoice = false)
        {
            // First: the echo of a typed line can arrive before its send completes, and a line that fails anywhere on
            // the way out is marked failed.
            var userTextMessage = data as RTVIUserTextMessage;
            if (userTextMessage != null)
                _playerConversationInput.RegisterTypedText(userTextMessage.MessageId, userTextMessage.Text);
            try
            {
                ObserveTtsSession();
                MultiCharacterRoomSession ttsSession = _ttsSession;
                string ttsSeat = destinationIdentities == null || destinationIdentities.Length == 0
                    ? ttsSession?.FindByMembershipId(ttsSession.ActiveMembershipId)?.ParticipantIdentity
                    : null;
                var ttsToggle = data as RTVITtsToggle;
                long ttsSequence = 0;
                if (ttsToggle != null)
                {
                    lock (_ttsChoiceLock)
                    {
                        ttsSequence = ++_ttsSendSequence;
                        if (!replayTtsChoice) _pendingTtsChoices++;
                    }
                }
                // Before the send: the server's stop for the interrupted reply can arrive before the send completes.
                // A group conversation press cuts off every member's line, and the press has silenced them all.
                Action undoInterrupt = data switch
                {
                    RTVIInterruptBot => _characterResponseState.ObserveLocalInterrupt(IsInterruptTarget,
                        awaitsAnswer: true),
                    RTVIPlayerSpeechStart => _characterResponseState.ObserveLocalInterrupt(_ => true),
                    _ => null
                };
                bool succeeded = false;
                try
                {
                    await _transport.SendDataAsync(bytes, destinationIdentities: destinationIdentities,
                        ct: cancellationToken);
                    succeeded = true;
                }
                catch
                {
                    // The server never got the interrupt or press, so the reply must not close at its next pause.
                    undoInterrupt?.Invoke();
                    throw;
                }
                finally
                {
                    if (ttsToggle != null)
                        CompleteTtsSend(ttsToggle, ttsSequence, replayTtsChoice, succeeded, ttsSeat,
                            destinationIdentities);
                }
            }
            catch (Exception) when (userTextMessage != null)
            {
                // The server never got the typed line, so no echo will come.
                _playerConversationInput.FailTypedText(userTextMessage.MessageId);
                throw;
            }

            _eventHub?.Publish(OutboundRtviMessageSent.Create(data.Type, data.Id));

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug(BuildOutboundLogMessage(data, bytes.Length), LogCategory.Transport);
        }

        internal static string BuildOutboundLogMessage(RTVISendMessageBase data, int payloadBytes) =>
            $"Sent RTVI data: type={DescribeMessageType(data)}, payloadBytes={payloadBytes}.";

        private static string DescribeMessageType(RTVISendMessageBase data) =>
            string.IsNullOrWhiteSpace(data?.Type) ? data?.GetType().Name ?? "unknown" : data.Type;

        /// <summary>
        ///     In a multi-character room <c>interrupt-bot</c> goes to the conversation target's seat, and only that
        ///     character stops; with no target, or a target seat this client does not know, none does. Without a roster
        ///     every open reply counts.
        /// </summary>
        private bool IsInterruptTarget(string participantId)
        {
            MultiCharacterRoomSession session =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (session == null) return true;
            CharacterRoomMembership target = session.FindByMembershipId(session.ActiveMembershipId);
            return target != null && string.Equals(session.Resolve(null, participantId, participantId)?.MembershipId,
                target.MembershipId, StringComparison.Ordinal);
        }

        /// <summary>
        ///     Whether a transcript is another player's: the server sends every player's transcripts to every client,
        ///     naming the speaker's transport participant. Only an id that is not this client's own and names a remote
        ///     participant the transport knows is another player's. An empty or unknown id stays the local player's,
        ///     so a local id this client has not caught up with, early in a connection or after a reconnect, never
        ///     takes the player's own speech away.
        /// </summary>
        private bool IsAnotherPlayer(string speakerParticipantId)
        {
            if (string.IsNullOrEmpty(speakerParticipantId)) return false;
            IRoomFacade room = _transport.Room;
            return room != null &&
                   !string.Equals(speakerParticipantId, room.LocalParticipant?.Sid, StringComparison.Ordinal) &&
                   room.TryGetParticipantBySid(speakerParticipantId, out _);
        }

        private void PublishRemotePlayerTranscript(string participantId, string speakerId, string speakerName,
            string text, TranscriptionPhase phase)
        {
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                _logger.Debug($"Another player's transcription: phase={phase}, length={text?.Length ?? 0}",
                    LogCategory.Player);
            _eventHub?.Publish(RemotePlayerTranscriptReceived.Create(participantId, speakerId, speakerName, text,
                phase));
        }

        /// <summary>
        ///     Whether a user-started/stopped-speaking is a group conversation's announcement of an invited line
        ///     rather than the player: it came outside a press window and, for a stop, ends no speech the window let
        ///     in from that participant. Such a pair must not reach the player's speech cycle.
        /// </summary>
        private bool IsGroupConversationInvitedLineSpeech(bool started, string participantId)
        {
            IGroupConversationGate group = GroupConversationGate;
            if (group == null) return false;

            if (group.IsPressWindowOpen() ||
                (!started && string.Equals(participantId, _groupPlayerSpeechParticipantId, StringComparison.Ordinal)))
            {
                _groupPlayerSpeechParticipantId = started ? participantId : null;
                return false;
            }

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                _logger.Debug(
                    $"Dropped user-{(started ? "started" : "stopped")}-speaking outside a group conversation press: " +
                    "it announces a line the server invited.", LogCategory.Player);
            return true;
        }

        /// <summary>
        ///     Attempts to detect and handle a raw LipSync server message from a protocol packet,
        ///     bypassing the normal JSON-deserialization gateway path for performance.
        /// </summary>
        /// <param name="packet">The raw protocol packet to inspect.</param>
        /// <returns>
        ///     <c>true</c> if the packet was identified as a LipSync message (handled or dropped); <c>false</c> if it should
        ///     be processed normally.
        /// </returns>
        public bool TryHandleLipSyncServerMessage(in ProtocolPacket packet) =>
            _lipSyncIngress.TryHandlePacket(packet);

        // Each type declares where its fields sit. Pipecat's own messages and room control events keep them in
        // data; Convai's server messages and the bot lifecycle messages keep them beside type, and core-service
        // puts only room attribution in their data. A server-message reaches here already unwrapped.
        private void RegisterInboundHandlers()
        {
            const ProtocolFieldLocation inData = ProtocolFieldLocation.Data;
            const ProtocolFieldLocation besideType = ProtocolFieldLocation.BesideType;

            _gateway.RegisterHandler(RtviMessageTypes.UserStartedSpeaking, inData, message =>
            {
                string participantId = ResolveParticipantId(message.Packet.ParticipantId);
                if (IsGroupConversationInvitedLineSpeech(true, participantId)) return;
                _characterResponseState.HandlePlayerSpeech(participantId, started: true);
            });
            _gateway.RegisterHandler<UserTranscriptionPayload>(RtviMessageTypes.UserTranscription, inData, message =>
            {
                UserTranscriptionPayload payload = message.Payload;
                if (IsAnotherPlayer(payload?.UserId))
                    PublishRemotePlayerTranscript(payload.UserId, null, null, payload.Text,
                        payload.IsFinal ? TranscriptionPhase.AsrFinal : TranscriptionPhase.Interim);
                else
                    _playerConversationInput.HandleTranscription(payload);
            });
            _gateway.RegisterHandler(RtviMessageTypes.UserStoppedSpeaking, inData, message =>
            {
                string participantId = ResolveParticipantId(message.Packet.ParticipantId);
                if (IsGroupConversationInvitedLineSpeech(false, participantId)) return;
                _characterResponseState.HandlePlayerSpeech(participantId, started: false);
            });

            _gateway.RegisterHandler(RtviMessageTypes.BotLlmStarted, inData,
                message => HandleCharacterLlmStarted(message.Packet.ParticipantId));
            _gateway.RegisterHandler(RtviMessageTypes.BotLlmStopped, inData,
                message => HandleCharacterLlmStopped(message.Packet.ParticipantId));

            // A reply's tool calls. The deprecated llm-function-call is not handled: servers send
            // llm-function-call-in-progress in its place.
            _gateway.RegisterHandler<LlmFunctionCallPayload>(RtviMessageTypes.LlmFunctionCallStarted, inData,
                message => HandleCharacterToolCall(message, CharacterToolCallStage.Started));
            _gateway.RegisterHandler<LlmFunctionCallPayload>(RtviMessageTypes.LlmFunctionCallInProgress, inData,
                message => HandleCharacterToolCall(message, CharacterToolCallStage.InProgress));
            _gateway.RegisterHandler<LlmFunctionCallPayload>(RtviMessageTypes.LlmFunctionCallStopped, inData,
                message => HandleCharacterToolCall(message, CharacterToolCallStage.Stopped));
            _gateway.RegisterHandler<BotTranscriptionPayload>(RtviMessageTypes.BotLlmText, inData,
                message => HandleCharacterTranscription(
                    message,
                    TranscriptSegmentSourceKind.BotLlmPreview,
                    TranscriptLifecycle.Streaming));
            _gateway.RegisterHandler<BotTranscriptionPayload>(RtviMessageTypes.BotOutput, inData,
                message => HandleCharacterTranscription(
                    message,
                    TranscriptSegmentSourceKind.BotOutput,
                    TranscriptLifecycle.Stable));
            _gateway.RegisterHandler<BotTranscriptionPayload>(RtviMessageTypes.BotTranscription, inData,
                message => HandleCharacterSentenceEnd(message));

            _gateway.RegisterHandler<SpeechLifecyclePayload>(RtviMessageTypes.BotStartedSpeaking, besideType,
                message => HandleCharacterStartedSpeaking(message.Packet.ParticipantId, message.Payload));
            _gateway.RegisterHandler<SpeechLifecyclePayload>(RtviMessageTypes.BotStoppedSpeaking, besideType,
                message => HandleCharacterStoppedSpeaking(message.Packet.ParticipantId, message.Payload));
            _gateway.RegisterHandler<SpeechLifecyclePayload>(RtviMessageTypes.BotTurnCompleted, besideType,
                message => HandleCharacterTurnCompleted(message.Packet.ParticipantId, message.Payload));

            _gateway.RegisterHandler(RtviMessageTypes.BotReady, inData, HandleCharacterReady);
            _gateway.RegisterHandler<CharacterStatusPayload>(RtviMessageTypes.CharacterStatus, inData,
                message => HandleCharacterStatus(message.Payload, message.Packet.ParticipantId));
            _gateway.RegisterHandler<CharacterRemovedPayload>(RtviMessageTypes.CharacterRemoved, inData,
                message => HandleCharacterRemoved(message.Payload));
            _gateway.RegisterHandler<PipelineErrorPayload>(RtviMessageTypes.Error, inData, HandlePipelineError);
            _gateway.RegisterHandler(RtviMessageTypes.Metrics, inData, HandleMetrics);

            foreach (KeyValuePair<string, Func<JObject, GroupConversationEventPayload>> roomEvent in
                     GroupConversationMessageTypes.RoomEvents)
                _gateway.RegisterHandler(roomEvent.Key, inData, message => HandleGroupConversationEvent(roomEvent.Key,
                    roomEvent.Value, message.Fields as JObject, message.Packet.ParticipantId));

            _gateway.RegisterHandler(RtviMessageTypes.BlendshapeTurnStats, besideType, HandleLipSyncServerMessage);
            _gateway.RegisterHandler(RtviMessageTypes.NeurosyncBlendshapesCancel, besideType,
                HandleLipSyncServerMessage);

            _gateway.RegisterHandler<ServerResponsePayload>(RtviMessageTypes.ServerResponse, besideType,
                message => HandleServerResponse(message.Payload, message.Packet.ParticipantId));
            _gateway.RegisterHandler(RtviMessageTypes.ActionResponse, besideType,
                message => PublishActionResponse(message.Packet.ParticipantId, (JObject)message.Fields));
            _gateway.RegisterHandler<SessionEndingPayload>(RtviMessageTypes.SessionEnding, besideType,
                message => HandleSessionEnding(message.Payload, message.Packet.ParticipantId));
            _gateway.RegisterHandler<FinalUserTranscriptionPayload>(RtviMessageTypes.FinalUserTranscription, besideType,
                HandleFinalUserTranscription);
            _gateway.RegisterHandler<BehaviorTreeResponsePayload>(RtviMessageTypes.BehaviorTreeResponse, besideType, HandleBehaviorTreeResponse);
            _gateway.RegisterHandler<RTVIBotEmotionMessage>(RtviMessageTypes.BotEmotion, besideType,
                message => HandleCharacterEmotion(message.Packet.ParticipantId, message.Payload));
            _gateway.RegisterHandler<UsageLimitReachedPayload>(RtviMessageTypes.UsageLimitReached, besideType, HandleUsageLimitReached);
            _gateway.RegisterHandler<UserIdleWarningPayload>(RtviMessageTypes.UserIdleWarning, besideType, HandleUserIdleWarning);
            _gateway.RegisterHandler<LlmNoResponsePayload>(RtviMessageTypes.LlmNoResponse, besideType, HandleLlmNoResponse);
            _gateway.RegisterHandler<LlmFunctionCallPayload>(RtviMessageTypes.McpToolHeartbeat, besideType,
                message => HandleCharacterToolCall(message, CharacterToolCallStage.Heartbeat));
            _gateway.RegisterHandler<InteractionCreatedPayload>(RtviMessageTypes.InteractionCreated, besideType, HandleInteractionCreated);
            _gateway.RegisterHandler(RtviMessageTypes.VadSttStarted, besideType, _ =>
            {
                _logger.Info("Backend VAD STT started listening.", LogCategory.Player);
                _eventHub?.Publish(VadSttStateChanged.Started());
            });
            _gateway.RegisterHandler(RtviMessageTypes.VadSttStopped, besideType, _ =>
            {
                _logger.Info("Backend VAD STT stopped listening.", LogCategory.Player);
                _eventHub?.Publish(VadSttStateChanged.Stopped());
            });
            _gateway.RegisterHandler<ModerationResponsePayload>(RtviMessageTypes.ModerationResponse, besideType, HandleModerationResponse);
            _gateway.RegisterHandler(RtviMessageTypes.TurnTrace, besideType, HandleServerDiagnostic);
            _gateway.RegisterHandler(RtviMessageTypes.ServerLog, besideType, HandleServerDiagnostic);
            _gateway.RegisterHandler(RtviMessageTypes.UsageUpdate, besideType, HandleServerDiagnostic);
        }

        /// <summary>
        ///     Publishes a group conversation room event, from whichever participant relayed it. Duplicates are
        ///     published too: the group conversation session drops a <c>seq</c> it has seen. A payload that does not
        ///     parse is dropped with a warning.
        /// </summary>
        private void HandleGroupConversationEvent(string type, Func<JObject, GroupConversationEventPayload> parse,
            JObject fields, string participantId)
        {
            GroupConversationEventPayload payload;
            try
            {
                payload = parse(fields);
            }
            catch (Exception ex)
            {
                // The exception's message can quote the payload, which can hold spoken text.
                if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                    _logger.Warning($"Dropped a malformed {type} event: error={ex.GetType().Name}.",
                        LogCategory.Transport);
                return;
            }

            string expectedRoom = (_agentRegistry as IMultiCharacterSessionRegistry)
                ?.CurrentMultiCharacterSession?.RoomSessionId;
            // An event without a room id is kept, as the session keeps it.
            if (!string.IsNullOrEmpty(expectedRoom) && !string.IsNullOrEmpty(payload.RoomSessionId) &&
                !string.Equals(expectedRoom, payload.RoomSessionId, StringComparison.Ordinal))
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                    _logger.Debug($"Dropped a {type} event of another room: seq={payload.Seq}.",
                        LogCategory.Transport);
                return;
            }

            _eventHub?.Publish(GroupConversationEventReceived.Create(type, payload.Seq, payload.RoomSessionId,
                participantId, payload));

            // Protocol line evidence is independent of the session's sequence filtering and inferred lines.
            // Observe it after the entire raw dispatch, including listeners that reenter the handler.
            switch (payload)
            {
                case ConversationLineStartedPayload started:
                    ObserveConversationLineStarted(started);
                    break;
                case ConversationLineEndedPayload ended:
                    ObserveConversationLineEnded(ended);
                    break;
                // The server resolved the press: a press speech its user-stopped-speaking never ended is over.
                // On the main thread, the publish runs the session's Ingest inline (MainThread delivery), which
                // closes the window when this answers the newest press. This read-back depends on inline delivery;
                // queued ingestion can leave the window open. Read the current gate afterwards because a
                // PlayerUtterance listener may have opened another press or replaced the session.
                case PlayerUtterancePayload utterance when GroupConversationGate is { } group &&
                                                           !group.IsPressWindowOpen() &&
                                                           group.IsNewestPress(utterance.PressId):
                    _groupPlayerSpeechParticipantId = null;
                    _playerConversationInput.EndSpeechOnServerTurnEvidence(requireFinal: false);
                    break;
            }
        }

        // A member's new line: its first text opens a new reply even when the reply's bot-llm-started was lost.
        private void ObserveConversationLineStarted(ConversationLineStartedPayload started) =>
            _characterResponseState.ObserveConversationLineStarted(ParticipantOfMember(started.MembershipId), started);

        // A member's line ended: its reply closes after a short grace if its own bot-turn-completed never comes.
        private void ObserveConversationLineEnded(ConversationLineEndedPayload ended) =>
            _characterResponseState.ObserveConversationLineEnded(ParticipantOfMember(ended.MembershipId), ended);

        // The participant a roster member speaks through, keyed as its own messages are; null when no seat matches.
        private string ParticipantOfMember(string membershipId)
        {
            if (string.IsNullOrEmpty(membershipId)) return null;
            CharacterRoomMembership member = (_agentRegistry as IMultiCharacterSessionRegistry)
                ?.CurrentMultiCharacterSession?.FindByMembershipId(membershipId);
            if (member == null) return null;
            string participantId = string.IsNullOrWhiteSpace(member.ParticipantId)
                ? member.ParticipantIdentity
                : member.ParticipantId;
            return string.IsNullOrWhiteSpace(participantId) ? null : participantId;
        }

        private void HandleMetrics(ProtocolMessage message)
        {
            if (message.Fields is not JObject payload) return;

            string participantId = message.Packet.ParticipantId ?? string.Empty;
            _eventHub?.Publish(RtviMetricsReceived.Create(payload["ttfb"], payload["processing"], payload["custom"],
                ResolveCharacterId(participantId), participantId));
        }

        private void HandleCharacterLlmStarted(string participantId) =>
            _characterResponseState.HandleLlmStarted(ResolveParticipantId(participantId));

        private void HandleCharacterLlmStopped(string sender)
        {
            string participantId = ResolveParticipantId(sender);
            _logger.Debug($"Character LLM stopped for participant: {participantId}", LogCategory.Character);
            _characterResponseState.HandleLlmStopped(participantId, IsTtsEnabledFor(participantId));
        }

        private void HandleCharacterToolCall(ProtocolMessage<LlmFunctionCallPayload> message,
            CharacterToolCallStage stage)
        {
            LlmFunctionCallPayload payload = message.Payload ?? new LlmFunctionCallPayload();
            _characterResponseState.HandleToolCall(ResolveParticipantId(message.Packet.ParticipantId), stage,
                payload.ToolCallId ?? string.Empty, payload.FunctionName, ToJson(payload.Arguments),
                ToJson(payload.Result), payload.Cancelled);
        }

        private static string ToJson(JToken token) =>
            token == null || token.Type == JTokenType.Null ? string.Empty : token.ToString(Formatting.None);

        private void HandleCharacterStartedSpeaking(string sender, SpeechLifecyclePayload payload)
        {
            string participantId = ResolveParticipantId(sender);
            _characterResponseState.HandleSpeechStarted(participantId, ReadSpeechOwner(payload));
        }

        private void HandleCharacterStoppedSpeaking(string sender, SpeechLifecyclePayload payload)
        {
            string participantId = ResolveParticipantId(sender);
            _characterResponseState.HandleSpeechStopped(participantId, ReadSpeechOwner(payload));
        }

        private static LipSyncResponseOwner ReadSpeechOwner(SpeechLifecyclePayload payload) =>
            new(payload?.ResponseId, payload?.NeurosyncTurnId, payload?.Epoch, payload?.Sequence);

        private void HandleCharacterTurnCompleted(string participantId, SpeechLifecyclePayload payload)
        {
            if (payload == null)
            {
                _logger.Warning("Received bot-turn-completed with null payload.", LogCategory.Character);
                return;
            }
            _characterResponseState.HandleTurnCompleted(ResolveParticipantId(participantId), payload);
        }

        private void HandleCharacterEmotion(string sender, RTVIBotEmotionMessage payload)
        {
            if (payload == null)
            {
                _logger.Warning("Received bot-emotion with null payload.", LogCategory.Character);
                return;
            }

            string participantId = ResolveParticipantId(sender);
            // The server sends no reply id with an emotion: it belongs to the character's current reply.
            string turnId = _characterResponseState.ResolveReplyForEffect(participantId, out bool replyCutShort);
            if (replyCutShort)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug(
                        $"Dropped bot-emotion for a reply cut short (interrupted or aborted): participant={participantId}, turnId={turnId}",
                        LogCategory.Character);
                return;
            }

            string characterId = ResolveCharacterId(participantId);
            if (GroupConversationGate?.IsSuppressed(characterId) == true)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                    _logger.Debug(
                        $"Dropped bot-emotion of a line a push-to-talk press cut off: characterId={characterId}",
                        LogCategory.Character);
                return;
            }

            string emotion = payload.Emotion ?? "neutral";
            // Backend always sends scale 1-3 (default 2). Guard against a missing/0 scale so it
            // falls back to mid intensity instead of clamping down to subtle (1) downstream.
            int intensity = payload.Scale > 0 ? payload.Scale : 2;

            if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                _logger.Info(
                $"Character emotion received for participant {participantId}: {emotion} (intensity: {intensity})",
                LogCategory.Character);

            if (_eventHub == null)
            {
                _logger.Debug("EventHub is null - skipping CharacterEmotionChanged publish",
                    LogCategory.Events);
                return;
            }

            var emotionEvent = new CharacterEmotionChanged(characterId, emotion, intensity, DateTime.UtcNow, turnId);
            _eventHub.Publish(emotionEvent);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                $"Published CharacterEmotionChanged: characterId={characterId}, emotion={emotion}, intensity={intensity}, turnId={turnId}",
                LogCategory.Events);
        }

        private void HandleCharacterTranscription(
            ProtocolMessage<BotTranscriptionPayload> message,
            TranscriptSegmentSourceKind sourceKind,
            TranscriptLifecycle lifecycle)
        {
            string participantId = ResolveParticipantId(message.Packet.ParticipantId);
            BotTranscriptionPayload payload = message.Payload;
            if (payload == null) return;

            string text = payload.Text ?? string.Empty;

            LogCharacterTranscription("Received", participantId, sourceKind, lifecycle, text.Length,
                LogCategory.Character);

            if (_eventHub == null)
            {
                _logger.Warning("EventHub is null - cannot publish CharacterTranscriptReceived event!",
                    LogCategory.Events);
                return;
            }

            (string characterId, string characterName) = ResolveCharacterInfo(participantId);
            if (string.IsNullOrWhiteSpace(characterId) && string.IsNullOrWhiteSpace(participantId))
            {
                _logger.Warning(
                    "Dropping CharacterTranscriptReceived publish: unable to resolve characterId or participantId.",
                    LogCategory.Character);
                return;
            }

            _characterResponseState.HandleTranscript(participantId, characterId, characterName, payload,
                sourceKind, lifecycle, message.Envelope.Id, ResolveSpokenProgress(payload));

            LogCharacterTranscription("Published CharacterTranscriptReceived", participantId, sourceKind, lifecycle,
                text.Length, LogCategory.Events);
        }

        // The server sends every reply as bot-llm-text first, then repeats it as bot-transcription cut at
        // sentence ends, with a buffer that keeps a reply's unfinished end and puts it in front of the next
        // reply. The transcript is built from bot-llm-text alone; bot-transcription only tells that the server
        // saw a sentence end, which is where a spoken line can end.
        private void HandleCharacterSentenceEnd(ProtocolMessage<BotTranscriptionPayload> message)
        {
            string participantId = ResolveParticipantId(message.Packet.ParticipantId);
            if (message.Payload == null) return;

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Used bot-transcription as a sentence end: participant={participantId}, length={message.Payload.Text?.Length ?? 0}",
                    LogCategory.Character);
            _characterResponseState.HandleSentenceEnd(participantId);
        }

        // Checked at every publish, so captions stop and resume with the character's audio.
        private bool IsSilencedByGroupConversation(string characterId, int lineCount)
        {
            if (GroupConversationGate?.IsSuppressed(characterId) != true) return false;
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                    $"Dropped {lineCount} spoken line(s) of a character a push-to-talk press silenced: characterId={characterId}",
                    LogCategory.Events);
            return true;
        }

        // Voices that report word timings resend each bot-output segment once per spoken word, split at
        // that word. The split rides next to the text instead of replacing it, so lifecycle and identity keep
        // coming from the text alone; the room transcript reads it only for how much of a reply was spoken.
        private static TranscriptSpokenProgress? ResolveSpokenProgress(BotTranscriptionPayload payload)
        {
            if (payload.SpokenStatus == null && payload.SpokenProgress == null) return null;

            return new TranscriptSpokenProgress(
                ParseSpokenStatus(payload.SpokenStatus),
                payload.SpokenProgress?.AccumulatedText,
                payload.SpokenProgress?.RemainingText);
        }

        private static TranscriptSpokenStatus ParseSpokenStatus(string status) =>
            status switch
            {
                "new" => TranscriptSpokenStatus.New,
                "in-progress" => TranscriptSpokenStatus.InProgress,
                "completed" => TranscriptSpokenStatus.Completed,
                _ => TranscriptSpokenStatus.Unknown
            };

        private void LogCharacterTranscription(string action, string participantId,
            TranscriptSegmentSourceKind sourceKind, TranscriptLifecycle lifecycle, int textLength, LogCategory category)
        {
            if (!_logger.IsEnabled(LogLevel.Debug, category)) return;

            // Constant names: enum ToString allocates on this per-segment path.
            _logger.Debug(
                $"{action} character transcription: source={TranscriptDiagnosticNames.Source(sourceKind)}, lifecycle={TranscriptDiagnosticNames.Lifecycle(lifecycle)}, participant={participantId}, length={textLength}",
                category);
        }

        private void HandleLipSyncServerMessage(ProtocolMessage message) =>
            _lipSyncIngress.TryHandleServerMessage(message.Envelope.Type, (JObject)message.Fields,
                message.Packet.ParticipantId);

        private void HandleBehaviorTreeResponse(ProtocolMessage<BehaviorTreeResponsePayload> message)
        {
            BehaviorTreeResponsePayload data = message.Payload;
            if (data == null || string.IsNullOrEmpty(data.NarrativeSectionId)) return;

            string participantId = message.Packet.ParticipantId ?? string.Empty;

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                    $"Behavior tree response received - Section: {data.NarrativeSectionId}, " +
                    $"BT Code: {(string.IsNullOrEmpty(data.BtCode) ? "None" : "Present")}, " +
                    $"BT Constants: {(string.IsNullOrEmpty(data.BtConstants) ? "None" : "Present")}",
                    LogCategory.Character);

            string characterId = ResolveCharacterId(participantId);

            if (_eventHub == null) return;
            _eventHub.Publish(NarrativeSectionChanged.Create(
                data.NarrativeSectionId,
                characterId,
                participantId,
                data.BtCode,
                data.BtConstants));
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Events))
                _logger.Debug(
                    $"Published NarrativeSectionChanged: section={data.NarrativeSectionId}, characterId={characterId}",
                    LogCategory.Events);
        }

        // The cascade pipeline sends it as a server-message, OpenAI Realtime on its own: both carry the fields
        // beside type.
        private void HandleFinalUserTranscription(ProtocolMessage<FinalUserTranscriptionPayload> message)
        {
            FinalUserTranscriptionPayload data = message.Payload;
            if (IsAnotherPlayer(data?.ParticipantId))
                PublishRemotePlayerTranscript(data.ParticipantId, data.SpeakerId, data.SpeakerName,
                    data.Text, TranscriptionPhase.ProcessedFinal);
            else
                _playerConversationInput.HandleProcessedFinal(data);
        }

        private void HandleUsageLimitReached(ProtocolMessage<UsageLimitReachedPayload> message)
        {
            UsageLimitReachedPayload data = message.Payload;
            if (data == null ||
                IsDuplicateNotice(RtviMessageTypes.UsageLimitReached, data.QuotaType ?? string.Empty))
                return;

            string participantId = message.Packet.ParticipantId ?? string.Empty;
            string characterId = ResolveCharacterId(participantId);
            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                _logger.Warning($"Usage limit reached: {data.QuotaType} - {data.Message}",
                    LogCategory.Transport);
            _eventHub?.Publish(UsageLimitReached.Create(
                data.QuotaType ?? "unknown",
                data.Message ?? string.Empty,
                characterId,
                participantId));
            _eventHub?.Publish(SessionError.Create(
                SessionErrorCodes.ServerUsageLimitReached,
                $"Usage limit reached ({data.QuotaType}): {data.Message}",
                isRecoverable: false,
                characterId: characterId,
                participantId: participantId)
                .WithTurnId(_characterResponseState.OpenReplyTurnId(ResolveParticipantId(participantId))));
        }

        private void HandleUserIdleWarning(ProtocolMessage<UserIdleWarningPayload> message)
        {
            UserIdleWarningPayload data = message.Payload;
            if (data == null ||
                IsDuplicateNotice(RtviMessageTypes.UserIdleWarning, data.RemainingSeconds.ToString()))
                return;

            string participantId = message.Packet.ParticipantId ?? string.Empty;
            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                _logger.Warning(
                    $"User idle warning: remaining_seconds={data.RemainingSeconds}, message={data.Message}",
                    LogCategory.Transport);
            _eventHub?.Publish(UserIdleWarningReceived.Create(
                data.RemainingSeconds,
                data.Message ?? string.Empty,
                ResolveCharacterId(participantId),
                participantId));
        }

        private void HandleLlmNoResponse(ProtocolMessage<LlmNoResponsePayload> message)
        {
            string participantId = ResolveParticipantId(message.Packet.ParticipantId);
            _characterResponseState.HandleNoResponse(participantId, ResolveCharacterId(participantId),
                message.Payload?.Reason ?? string.Empty);
        }

        private void HandleInteractionCreated(ProtocolMessage<InteractionCreatedPayload> message)
        {
            InteractionCreatedPayload data = message.Payload;
            if (data == null) return;

            string participantId = ResolveParticipantId(message.Packet.ParticipantId);
            string characterId = ResolveCharacterId(participantId);
            string interactionId = data.InteractionId ?? string.Empty;
            string characterSessionId = data.CharacterSessionId ?? string.Empty;

            if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                _logger.Info(
                    $"Interaction created. characterId={characterId}, participantId={participantId}, interactionId={interactionId}, characterSessionId={LogRedaction.ShortId(characterSessionId)}",
                    LogCategory.Character);
            _eventHub?.Publish(InteractionCreated.Create(
                characterId,
                participantId,
                interactionId,
                characterSessionId));
        }

        private void HandleModerationResponse(ProtocolMessage<ModerationResponsePayload> message)
        {
            ModerationResponsePayload data = message.Payload;
            if (data == null) return;

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug(
                    $"Moderation response: flagged={data.Result}, reason={data.Reason}",
                    LogCategory.Transport);
            string participantId = message.Packet.ParticipantId ?? string.Empty;
            _eventHub?.Publish(ModerationResponseReceived.Create(
                data.Result,
                data.UserInput ?? string.Empty,
                data.Reason ?? string.Empty,
                ResolveCharacterId(participantId),
                participantId));
        }

        private void HandleServerDiagnostic(ProtocolMessage message)
        {
            var fields = (JObject)message.Fields;
            string type = message.Envelope.Type;
            string participantId = message.Packet.ParticipantId ?? string.Empty;
            string characterId = ResolveCharacterId(participantId);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug(
                    $"Server diagnostic received: type={type}, characterId={characterId}, " +
                    $"fields={fields.Count}",
                    LogCategory.Transport);
            _eventHub?.Publish(ServerDiagnosticReceived.Create(type, characterId, participantId, fields));
        }

        private void HandleSessionEnding(SessionEndingPayload payload, string participantId)
        {
            string safeParticipantId = participantId ?? string.Empty;
            if (IsDuplicateNotice("session-ending", safeParticipantId)) return;

            string characterId = ResolveCharacterId(safeParticipantId);
            string reason = payload.Reason ?? string.Empty;
            bool reconnectable = payload.Reconnectable;
            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                _logger.Warning(
                    $"The server is ending the session: reason={ProtocolGateway.DescribeType(reason, allowUnderscore: true)}, " +
                    $"reconnectable={reconnectable}, characterId={characterId}",
                    LogCategory.Transport);
            _eventHub?.Publish(SessionEndingReceived.Create(
                characterId,
                safeParticipantId,
                reason,
                reconnectable,
                payload.Message));
        }

        private bool IsDuplicateNotice(string type, string key)
        {
            if (_noticeDedupe.ShouldSay($"{type}|{key}", RepeatedMessageThrottle.ElapsedSeconds, out _))
                return false;

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug($"Dropped a repeated {type} notice.", LogCategory.Transport);
            return true;
        }

        private void PublishActionResponse(string participantId, JObject payload)
        {
            string safeParticipantId = participantId ?? string.Empty;
            string characterId = ResolveCharacterId(safeParticipantId);
            // The server sends no reply id with actions: they belong to the character's current reply.
            string turnId = _characterResponseState.ResolveReplyForEffect(
                ResolveParticipantId(safeParticipantId), out bool replyCutShort);
            if (replyCutShort)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Actions))
                    _logger.Debug(
                        $"[Actions] Dropped an action batch for a reply cut short (interrupted or aborted): characterId='{characterId}', turnId={turnId}",
                        LogCategory.Actions);
                return;
            }

            // Actions already running are untouched; only a batch that arrives while the press mutes it is dropped.
            if (GroupConversationGate?.IsSuppressed(characterId) == true)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Actions))
                    _logger.Debug(
                        $"[Actions] Dropped an action batch of a line a push-to-talk press cut off: characterId='{characterId}'",
                        LogCategory.Actions);
                return;
            }

            if (!TryAttribute(safeParticipantId, out IConvaiCharacterAgent agent) ||
                agent is not IConvaiActionIngress ingress)
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Actions))
                    _logger.Debug(
                        $"[Actions] Dropped an action batch from a participant no Convai Character answers for: participantId='{safeParticipantId}'",
                        LogCategory.Actions);
                return;
            }

            IReadOnlyList<ConvaiActionCommand> actions = ingress.ActionIntake.ReadPacket(payload, safeParticipantId);
            _eventHub?.Publish(CharacterActionReceived.Create(characterId, actions, turnId));
        }

        /// <summary>
        ///     Says how many times a fault repeated while it was being kept quiet, or nothing at all
        ///     when it did not.
        /// </summary>
        /// <remarks>
        ///     The count is the part that makes a throttled line honest: without it, one line reads
        ///     as one occurrence, and "it happened once" and "it happened on all forty turns" are the
        ///     same sentence — which is the difference between a fluke and the thing to fix next.
        /// </remarks>
        private static string DescribeSuppressedRepeats(int suppressed) =>
            suppressed > 0
                ? $" (and {suppressed} more like it in the last " +
                  $"{ServerCommandWarningIntervalSeconds:F0}s)"
                : string.Empty;

        private void HandleServerResponse(ServerResponsePayload payload, string participantId = null)
        {
            if (payload == null) return;

            string commandType = payload.EventType ?? string.Empty;
            JObject extras = payload.Extras ?? new JObject();

            switch (commandType)
            {
                case "interaction-target":
                    HandleInteractionTargetResponse(payload, extras);
                    break;
                case "character-roster-update":
                    HandleCharacterRosterUpdateResponse(payload, extras);
                    break;
            }

            PttCommitResult acceptedCommit = PublishServerCommandResult(commandType, payload, extras, participantId);
            if (acceptedCommit != null && acceptedCommit.Status != PttCommitStatus.Failed &&
                GroupConversationGate is { } group && group.IsNewestPress(acceptedCommit.ReleaseId))
            {
                group.CloseSpeechWindow(acceptedCommit.ReleaseId);
                if (!group.IsPressWindowOpen())
                {
                    _groupPlayerSpeechParticipantId = null;
                    _playerConversationInput.EndSpeechOnServerTurnEvidence(requireFinal: false);
                }
            }
        }

        /// <summary>
        ///     Publishes every server-response as one <see cref="ServerCommandResultReceived" />, after the
        ///     typed routes, and says so at Warning when the server refused a command or accepted a
        ///     narrative trigger without answering it. Returns the push-to-talk release the answer settled, if any.
        /// </summary>
        private PttCommitResult PublishServerCommandResult(string commandType, ServerResponsePayload payload,
            JObject extras, string participantId)
        {
            string safeParticipantId = participantId ?? string.Empty;
            ServerCommandResultReceived result = ServerCommandResultReceived.Create(
                commandType,
                payload.Status,
                payload.Message,
                extras,
                ResolveAnswerCharacterId(commandType, extras, safeParticipantId),
                safeParticipantId);

            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug(
                    $"Server response: command={ProtocolGateway.DescribeType(result.CommandType, allowUnderscore: true)}, " +
                    $"status={ProtocolGateway.DescribeType(result.Status)}, " +
                    $"reason={ProtocolGateway.DescribeType(result.Reason, allowUnderscore: true)}, " +
                    $"characterId={result.CharacterId}",
                    LogCategory.Transport);

            string problem = DescribeServerCommandProblem(result);
            if (problem != null && _logger.IsEnabled(LogLevel.Warning, LogCategory.Transport) &&
                _serverCommandWarningThrottle.ShouldSay(
                    $"{result.CharacterId}|{problem}", RepeatedMessageThrottle.ElapsedSeconds, out int suppressed))
                _logger.Warning(
                    $"{problem} (characterId={result.CharacterId}){DescribeSuppressedRepeats(suppressed)}",
                    LogCategory.Transport);

            // A stop answer no tracked command claims is a push-to-talk release's.
            PttCommitResult acceptedCommit = null;
            if (!_commands.Receive(result) && result.CommandType == "force-user-stopped-speaking")
                acceptedCommit = PttCommits.Receive(new ServerCommandResult(result.CommandType,
                    result.Succeeded ? ServerCommandStatus.Succeeded : ServerCommandStatus.Failed, result.Reason,
                    result.CharacterId, result.ParticipantId, result.RawExtras));
            // A refusal keeps the reply going, so the local interrupt's mark must not close it at its next pause; an
            // answer either way ends a stop's or a held reply's wait for it. In a single-character room an answer
            // without a sender is that character's. A reply held for its next tool-call round waits for it again.
            if (result.CommandType == "interrupt-bot")
            {
                string answering = ResolveParticipantId(result.ParticipantId);
                _characterResponseState.HandleInterruptAnswer(answering, refused: !result.Succeeded);
            }
            _eventHub?.Publish(result);
            return acceptedCommit;
        }

        /// <summary>
        ///     Names what went wrong with a command, or returns null when it did what was asked. Only the
        ///     command type, the server's reason codes and trigger names are used: the server's message and
        ///     extras can repeat what the player typed.
        /// </summary>
        private static string DescribeServerCommandProblem(ServerCommandResultReceived result)
        {
            if (!result.Succeeded)
            {
                // Interim answer: the commit tracker retries until the previous capture finalizes.
                if (result.CommandType == "force-user-stopped-speaking" &&
                    result.Reason == "stt_finalization_pending")
                    return null;
                string safeCommandType = ProtocolGateway.DescribeType(result.CommandType, allowUnderscore: true);
                string safeReason = result.Reason.Length > 0
                    ? ProtocolGateway.DescribeType(result.Reason, allowUnderscore: true)
                    : "none";
                return $"Server rejected {safeCommandType}: reason={safeReason}";
            }

            if (result.CommandType != "trigger-message") return null;

            // core-service trigger-message: a downgraded trigger is accepted but not answered (character
            // busy, player speaking); one that produced no context answers with trigger_name only.
            // trigger_name is developer-supplied via InvokeTrigger(string) and unvalidated on both
            // client and server, so it is bounded before it reaches a log line.
            string trigger = TruncateForLog(result.TriggerName ?? string.Empty);
            if (result.Downgraded == true)
                return $"Narrative trigger '{trigger}' was accepted but not answered: " +
                       $"reason={TruncateForLog(result.DowngradeReason ?? "none")}";
            return result.RequestedRunLlm == null
                ? $"Narrative trigger '{trigger}' produced no context, so the character will not respond"
                : null;
        }

        /// <summary>Bounds a value of unvalidated origin before it reaches a log line.</summary>
        private static string TruncateForLog(string value, int maxLength = 64) =>
            value.Length <= maxLength ? value : value.Substring(0, maxLength) + "…";

        // core-service puts an interaction-target or character-roster-update answer's result fields in its extras.
        private void HandleInteractionTargetResponse(ServerResponsePayload payload, JObject extras)
        {
            if (_agentRegistry is not IMultiCharacterSessionRegistry registry ||
                registry.CurrentMultiCharacterSession == null) return;

            ObserveTtsSession();
            registry.CurrentMultiCharacterSession.CompleteTargetCommand(
                extras.Value<string>("command_id"),
                payload.Status,
                payload.Message,
                extras.Value<string>("active_membership_id"),
                extras.Value<string>("previous_membership_id"),
                extras.Value<int?>("route_epoch") ?? 0,
                extras.Value<bool?>("changed") ?? false);
        }

        private void HandleCharacterRosterUpdateResponse(ServerResponsePayload payload, JObject extras)
        {
            if (_agentRegistry is not IMultiCharacterSessionRegistry registry ||
                registry.CurrentMultiCharacterSession == null) return;

            ObserveTtsSession();
            MultiCharacterRoomSession session = registry.CurrentMultiCharacterSession;
            session.CompleteRosterCommand(
                session.ResolvePendingRosterCommandId(extras.Value<string>("command_id")),
                payload.Status,
                payload.Message,
                extras.Value<string>("code"),
                ReadMembershipDetails(extras["added"]),
                ReadMembershipDetails(extras["removed"]),
                extras["removed_membership_ids"]?.ToObject<List<string>>(),
                extras.Value<string>("active_membership_id"),
                extras.Value<int?>("route_epoch") ?? 0,
                extras.Value<int?>("roster_epoch") ?? 0);
        }

        private static IReadOnlyList<RoomCharacterDetails> ReadMembershipDetails(JToken token) =>
            token == null || token.Type == JTokenType.Null
                ? Array.Empty<RoomCharacterDetails>()
                : token.ToObject<List<RoomCharacterDetails>>() ??
                  (IReadOnlyList<RoomCharacterDetails>)Array.Empty<RoomCharacterDetails>();

        private void HandlePipelineError(ProtocolMessage<PipelineErrorPayload> message)
        {
            PipelineErrorPayload payload = message.Payload;
            if (payload == null)
            {
                _logger.Warning("Received error message without payload.", LogCategory.Transport);
                return;
            }

            string errorText = payload.Error ?? "Unknown pipeline error";
            bool isFatal = payload.Fatal;

            if (isFatal)
                {
                    if (_logger.IsEnabled(LogLevel.Error, LogCategory.Transport))
                        _logger.Error($"Fatal pipeline error: {errorText}", LogCategory.Transport);
                }
            else
                {
                    if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                        _logger.Warning($"Pipeline error: {errorText}", LogCategory.Transport);
                }

            string errorCode = isFatal
                ? SessionErrorCodes.ServerFatalError
                : SessionErrorCodes.ServerError;

            string participantId = message.Packet.ParticipantId ?? string.Empty;
            _eventHub?.Publish(SessionError.Create(
                errorCode,
                errorText,
                isRecoverable: !isFatal,
                characterId: ResolveCharacterId(participantId),
                participantId: participantId
            ).WithTurnId(_characterResponseState.OpenReplyTurnId(ResolveParticipantId(participantId))));
        }

        // A group command's answer may be relayed by any member's participant, so the member it names is the one it
        // is for; otherwise, and when it names none, the answering participant's character.
        private string ResolveAnswerCharacterId(string commandType, JObject extras, string participantId) =>
            (GroupConversationMessageTypes.IsGroupCommand(commandType)
                ? ResolveMemberCharacterId(extras.Value<string>("membership_id"))
                : null) ?? ResolveCharacterId(participantId);

        // The character seated as a roster membership; null when there is no roster or no such seat.
        private string ResolveMemberCharacterId(string membershipId) =>
            string.IsNullOrEmpty(membershipId) || _agentRegistry is not IMultiCharacterSessionRegistry registry
                ? null
                : registry.CurrentMultiCharacterSession?.FindByMembershipId(membershipId)?.CharacterId;

        /// <summary>
        ///     The character that sent a message, through <see cref="ProtocolCharacterResolver.TryAttribute" />; empty
        ///     when the sender is no character this room can place.
        /// </summary>
        private string ResolveCharacterId(string participantId) =>
            TryAttribute(participantId, out IConvaiCharacterAgent agent) ? agent.CharacterId : string.Empty;

        /// <summary>The Character ID and display name of a message's sender; both empty when it is unattributed.</summary>
        private (string CharacterId, string DisplayName) ResolveCharacterInfo(string participantId)
        {
            if (!TryAttribute(participantId, out IConvaiCharacterAgent agent)) return (string.Empty, string.Empty);

            string name = !string.IsNullOrEmpty(agent.CharacterName)
                ? agent.CharacterName
                : agent.CharacterId;
            return (agent.CharacterId, name);
        }

        private bool TryAttribute(string participantId, out IConvaiCharacterAgent agent)
        {
            if (ProtocolCharacterResolver.TryAttribute(_agentRegistry, _connectedCharacterId(), participantId,
                    out agent))
                return true;

            string sender = participantId ?? string.Empty;
            bool firstTime;
            lock (_unattributedSenders)
                firstTime = _unattributedSenders.Add(sender);
            if (firstTime && _logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                _logger.Debug($"Message sender is no character in this room: participant='{sender}'.",
                    LogCategory.Transport);
            return false;
        }

        /// <summary>
        ///     Normalizes missing participant IDs in a room without a roster, where the connected character is the only
        ///     one. Some RTVI projections omit participant identity on early packets and add it on later packets for
        ///     the same response. A roster room names each message's sender itself.
        /// </summary>
        private string ResolveParticipantId(string participantId)
        {
            bool hasConnectedCharacter = ProtocolCharacterResolver.TryGetConnectedCharacter(_agentRegistry,
                _connectedCharacterId(), out IConvaiCharacterAgent agent);

            if (!string.IsNullOrWhiteSpace(participantId))
            {
                // Identity may appear only after anonymous response packets have already established correlation state.
                if (hasConnectedCharacter)
                    _characterResponseState.PromoteAnonymousParticipant(participantId);

                return participantId;
            }

            return hasConnectedCharacter &&
                   _agentRegistry.TryGetParticipantId(agent.CharacterId, out string mappedParticipantId) &&
                   !string.IsNullOrWhiteSpace(mappedParticipantId)
                ? mappedParticipantId
                : string.Empty;
        }

        /// <summary>
        ///     The participant a message came from. In a roster room every character actor stamps its own membership on
        ///     what it sends, so the membership decides and the packet's sender is bound to it on first sight; a packet
        ///     whose sender the transport has not identified yet still reaches its character. <c>character-status</c>
        ///     and <c>character-removed</c> are about the membership they name, which another actor may relay, so they
        ///     keep the packet's sender, as does a message from a player: only characters attribute what they send.
        ///     So do group conversation room events and the answers to group commands: any actor may send one while
        ///     naming another member.
        /// </summary>
        private string ResolveSender(ProtocolEnvelope envelope, string packetSender)
        {
            MultiCharacterRoomSession session =
                (_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;
            if (session == null) return packetSender;

            string type = envelope.Type;
            if (type is RtviMessageTypes.CharacterStatus or RtviMessageTypes.CharacterRemoved) return packetSender;
            if (GroupConversationMessageTypes.IsRoomEvent(type)) return packetSender;
            if (type == RtviMessageTypes.ServerResponse &&
                GroupConversationMessageTypes.IsGroupCommand(ReadAttribution(envelope.Raw, "event_type")))
                return packetSender;
            if (IsPlayerParticipant(session, packetSender)) return packetSender;

            // core-service puts the attribution in the message's data, inside a server-message too.
            JObject attribution = envelope.Raw?["data"] as JObject;
            CharacterRoomMembership membership = session.Resolve(
                ReadAttribution(attribution, "membership_id"),
                ReadAttribution(attribution, "participant_identity"),
                null);
            if (membership == null) return packetSender;

            if (!string.IsNullOrWhiteSpace(packetSender))
            {
                if (!string.Equals(membership.ParticipantId, packetSender, StringComparison.Ordinal))
                    session.BindParticipant(membership, packetSender);
                // The room controllers and audio routing bind only the session, so the registry can lag behind it.
                if (membership.Character != null &&
                    (!_agentRegistry.TryGetParticipantId(membership.CharacterId, out string registered) ||
                     !string.Equals(registered, packetSender, StringComparison.Ordinal)))
                    _agentRegistry.SetParticipantId(membership.CharacterId, packetSender);

                return packetSender;
            }

            return string.IsNullOrWhiteSpace(membership.ParticipantId)
                ? membership.ParticipantIdentity
                : membership.ParticipantId;
        }

        // A field of the wrong type is no field: Value<string> would throw on an object or an array.
        private static string ReadAttribution(JObject source, string key) =>
            source?[key] is JValue { Type: JTokenType.String } value ? (string)value : null;

        // A participant the transport knows whose identity names no seat is a player, as the room controllers announce
        // it.
        private bool IsPlayerParticipant(MultiCharacterRoomSession session, string participantId)
        {
            if (string.IsNullOrWhiteSpace(participantId)) return false;
            IRemoteParticipant participant = FindRemoteParticipant(_transport?.Room, participantId);
            return participant != null && session.Resolve(null, participant.Identity, participantId) == null;
        }

        private static IRemoteParticipant FindRemoteParticipant(IRoomFacade room, string participantId)
        {
            if (room == null) return null;
            if (room.TryGetParticipantBySid(participantId, out IRemoteParticipant participant)) return participant;
            room.TryGetParticipantByIdentity(participantId, out participant);
            return participant;
        }

        private void HandleCharacterReady(ProtocolMessage message)
        {
            string participantId = message.Packet.ParticipantId;
            if (string.IsNullOrEmpty(participantId))
                _logger.Info("Received bot-ready (participant ID not available)", LogCategory.Character);
            else
            {
                if (_logger.IsEnabled(LogLevel.Info, LogCategory.Character))
                    _logger.Info($"Received bot-ready for participant: {participantId}",
                    LogCategory.Character);
            }

            WarnIfUnsupportedProtocolVersion(message.Fields);

            CharacterRoomMembership membership = ResolveMembership(message.Fields, participantId);
            MarkAndPublishCharacterReady(membership, participantId, "bot-ready");
        }

        private void MarkAndPublishCharacterReady(
            CharacterRoomMembership membership,
            string participantId,
            string signalName)
        {
            string normalizedParticipantId = participantId ?? string.Empty;
            // A sender the transport has not identified yet arrives as its seat identity, which names the seat and is
            // no participant id.
            if ((_agentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession?.Resolve(
                    null, normalizedParticipantId, null) is { } seat)
            {
                membership ??= seat;
                normalizedParticipantId = string.Empty;
            }

            if (membership != null &&
                _agentRegistry is IMultiCharacterSessionRegistry registry)
            {
                registry.CurrentMultiCharacterSession?.MarkReady(membership, normalizedParticipantId);
                if (!string.IsNullOrWhiteSpace(normalizedParticipantId))
                    _agentRegistry.SetParticipantId(membership.CharacterId, normalizedParticipantId);
            }

            ObserveTtsSession();
            if (membership?.MembershipId == _ttsSession?.ActiveMembershipId && membership != null)
                ApplySavedTtsChoice(null, membership);
            if (_eventHub == null) return;

            string characterId = membership?.CharacterId ?? ResolveCharacterId(normalizedParticipantId);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Character))
                _logger.Debug(
                $"Resolved {signalName}: participantId='{participantId ?? "(null)"}' -> characterId='{characterId}'",
                LogCategory.Character);

            var characterReadyEvent = membership == null
                ? CharacterReady.Create(characterId, normalizedParticipantId)
                : CharacterReady.Create(
                    characterId,
                    normalizedParticipantId,
                    membership.MembershipId,
                    membership.CharacterSessionId,
                    membership.ParticipantIdentity);

            _eventHub.Publish(new CharacterReadySignalled(characterReadyEvent, signalName, this));
        }

        private void WithdrawCharacterReady(string membershipId)
        {
            if (string.IsNullOrEmpty(membershipId)) return;
            _eventHub?.Publish(new CharacterReadyWithdrawn(membershipId, this));
        }

        private void WarnIfUnsupportedProtocolVersion(JToken readyData)
        {
            // A version that is not a string is treated as missing rather than costing the readiness.
            string version = (readyData as JObject)?["version"] is JValue { Type: JTokenType.String } value
                ? (string)value
                : null;
            if (_protocolVersionChecked || string.IsNullOrWhiteSpace(version)) return;

            _protocolVersionChecked = true;
            if (version.Split('.')[0].Trim() == RtviProtocol.MajorVersion) return;
            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.Transport))
                _logger.Warning(
                    $"The server speaks RTVI protocol {TruncateForLog(version)}; this SDK reads " +
                    $"{RtviProtocol.MajorVersion}.x. Messages may lack fields the SDK expects, such as " +
                    "transcript word progress.",
                    LogCategory.Transport);
        }

        private void HandleCharacterStatus(CharacterStatusPayload data, string participantId)
        {
            if (data == null || _agentRegistry is not IMultiCharacterSessionRegistry registry) return;
            MultiCharacterRoomSession session = registry.CurrentMultiCharacterSession;
            if (session == null) return;

            string status = data.Status;
            // A lifecycle event names the character it is about, and another character can relay it; only an event
            // that names no membership is about its sender.
            CharacterRoomMembership membership = session.Resolve(
                data.MembershipId,
                data.ParticipantIdentity,
                string.IsNullOrWhiteSpace(data.MembershipId) ? participantId : null);
            membership ??= session.UpsertMembership(CreateLifecycleMembershipDetails(data), _agentRegistry.Characters);
            if (membership == null) return;

            session.ObserveRosterEpoch(data.RosterEpoch ?? 0);
            if (string.Equals(status, "ready", StringComparison.OrdinalIgnoreCase))
            {
                string subjectParticipantId = ResolveCharacterStatusParticipantId(
                    session,
                    membership,
                    participantId);
                MarkAndPublishCharacterReady(membership, subjectParticipantId, "character-status");
                return;
            }

            // Starting, failed or dispatch_failed: the membership is no longer ready, so its next
            // ready is a new transition.
            WithdrawCharacterReady(membership.MembershipId);
            if (!string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(status, "dispatch_failed", StringComparison.OrdinalIgnoreCase)) return;

            session.MarkFailed(membership, data.FailureCode);
        }

        private string ResolveCharacterStatusParticipantId(
            MultiCharacterRoomSession session,
            CharacterRoomMembership membership,
            string relayParticipantId)
        {
            if (!string.IsNullOrWhiteSpace(membership?.ParticipantId))
                return membership.ParticipantId;
            if (string.IsNullOrWhiteSpace(relayParticipantId))
                return string.Empty;

            CharacterRoomMembership relayMembership = session?.Resolve(null, null, relayParticipantId);
            if (ReferenceEquals(relayMembership, membership))
                return relayParticipantId;
            if (_agentRegistry.TryGetCharacterByParticipantId(
                    relayParticipantId,
                    out IConvaiCharacterAgent relayCharacter) &&
                ReferenceEquals(relayCharacter, membership?.Character))
                return relayParticipantId;

            // As in a single-character room, a roster of one takes the packet sender as the ready participant.
            // In a roster room the coordinator may relay status for another membership, so
            // an unverified sender must never become the subject character's participant SID.
            return session?.Characters.Count == 1 ? relayParticipantId : string.Empty;
        }

        private void HandleCharacterRemoved(CharacterRemovedPayload data)
        {
            if (_agentRegistry is not IMultiCharacterSessionRegistry registry) return;
            WithdrawCharacterReady(data?.MembershipId);
            registry.CurrentMultiCharacterSession?.RemoveMembership(data?.MembershipId, data?.RosterEpoch ?? -1);
        }

        // The initial member comes from the connect response, so a lifecycle event never seats one: an event relayed
        // by another character carries that character's is_initial, not its subject's.
        private static RoomCharacterDetails CreateLifecycleMembershipDetails(CharacterStatusPayload data) => new()
        {
            MembershipId = data.MembershipId,
            CharacterId = data.CharacterId,
            CharacterSessionId = data.CharacterSessionId,
            ParticipantIdentity = data.ParticipantIdentity,
            ProvisioningStatus = data.Status,
            FailureCode = data.FailureCode
        };

        private CharacterRoomMembership ResolveMembership(JToken rawPayload, string participantId)
        {
            if (_agentRegistry is not IMultiCharacterSessionRegistry registry) return null;
            MultiCharacterRoomSession session = registry.CurrentMultiCharacterSession;
            if (session == null) return null;

            JObject payload = rawPayload as JObject;
            JObject data = payload?["data"] as JObject ?? payload;
            JObject about = data?["about"] as JObject ?? data;
            return session.Resolve(
                about?.Value<string>("membership_id"),
                about?.Value<string>("participant_identity"),
                participantId);
        }
    }
}
