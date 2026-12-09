using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     The client side of one group voice conversation (contract v0.1): it sends <c>client-ready</c>, drops
    ///     duplicate and out-of-date room events, keeps the generation and the press mute gate, tracks lines, and
    ///     sends the conversation commands.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The room creates one when a group-mode connect succeeds and disposes it when the room goes. Its
    ///         events are raised on the main thread; a listener that throws is logged and the others still run. The
    ///         transcript reads the session's lines and the newest press's utterance from the event hub
    ///         (<see cref="GroupLineStarted" />, <see cref="GroupLineEnded" />, <see cref="GroupPressUtterance" />).
    ///     </para>
    ///     <para>
    ///         Room events can arrive late, out of order or not at all. Every line still raises one
    ///         <see cref="LineStarted" /> and one <see cref="LineEnded" />: a line whose line-started was lost is
    ///         reported from its later events, and an open line is closed with status <c>unknown</c> once a newer
    ///         line or state shows it is over, or once it outlives the line timeout. A press keeps members muted for
    ///         at most <see cref="PressMuteBoundSeconds" /> after its release when nothing else lets them go.
    ///     </para>
    /// </remarks>
    internal sealed class GroupConversationSession : IGroupConversationGate
    {
        /// <summary>How long <c>client-ready</c> waits for every member to be ready before it is sent anyway.</summary>
        internal const double ClientReadyTimeoutSeconds = 15d;

        /// <summary>How long a failed <c>client-ready</c> waits before it is sent again.</summary>
        internal const double ClientReadyRetrySeconds = 1d;

        /// <summary>
        ///     How long a refused <c>player-speech-start</c> waits for another member's acceptance before its mute is
        ///     undone: the server re-answers a command after this long.
        /// </summary>
        internal const double PressRefusalWindowSeconds = 1.5d;

        /// <summary>
        ///     How long after a release the player's own speech events may still arrive when neither the press's
        ///     commit nor its <c>player-utterance</c> has: on dev8 the user-stopped-speaking came 0.76 s after the
        ///     release.
        /// </summary>
        internal const double PressSpeechGraceSeconds = 2d;

        /// <summary>
        ///     How long after a release a press may keep members muted. By then the server's interrupt at the press
        ///     has cut off whatever the mute holds back, so a lost answer, refusal or line no longer keeps anyone
        ///     silent.
        /// </summary>
        internal const double PressMuteBoundSeconds = 4d;

        /// <summary>
        ///     How long an addressee or end waits for its line-started, which may come through another member's
        ///     participant, before the line is reported without it.
        /// </summary>
        internal const double LineStartGraceSeconds = 2d;

        /// <summary>
        ///     How long an open line waits for its line-ended once a newer line or state shows it is over, before it
        ///     is closed without it.
        /// </summary>
        internal const double LineEndGraceSeconds = 2d;

        /// <summary>How much longer than the service's line deadline an open line waits for its line-ended.</summary>
        internal const double LineTimeoutMarginSeconds = 10d;

        /// <summary>
        ///     The service's hard cap on a line (round 5): once its audio plays, a line's deadline follows the audio up
        ///     to this long after the invitation, and never below <see cref="LineTimeoutSeconds" />.
        /// </summary>
        internal const double ServiceLineHardCapSeconds = 60d;

        /// <summary>How long a missing room event seq may still arrive: on dev8 events came 3-13 s late.</summary>
        internal const double MissedSeqSeconds = 15d;

        private const int SeenSeqCapacity = 512;
        private const int LineCapacity = 32;
        private const int SeqGapCapacity = 32;
        private const int RefusalIdCapacity = 64;
        private const string LogPrefix = "[Convai Group Conversation]";

        private readonly IGroupConversationSender _sender;
        private readonly IGroupConversationAudio _audio;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly Func<double> _clock;
        private readonly Func<string, bool> _memberContextReady;
        private readonly double _createdAt;
        private readonly GroupConversationCommandTracker _commands;
        private readonly GroupConversationMuteGate _muteGate = new();
        private readonly HashSet<string> _readyMembers = new(StringComparer.Ordinal);
        private readonly HashSet<long> _seenSeqs = new();
        private readonly Queue<long> _seenSeqOrder = new();
        private readonly Dictionary<string, ConversationLine> _lines = new(StringComparer.Ordinal);
        private readonly Queue<string> _lineOrder = new();
        private readonly HashSet<string> _retiredLineIds = new(StringComparer.Ordinal);
        private readonly Queue<string> _retiredLineOrder = new();
        private readonly Dictionary<string, ParkedLine> _earlyLineEvents = new(StringComparer.Ordinal);
        private readonly Queue<string> _earlyLineOrder = new();
        // Lines a press cut off. The service keeps naming such a line as the floor until its interrupt lands, so a
        // later running state must not lift that speaker's mute.
        private readonly HashSet<string> _cutLineIds = new(StringComparer.Ordinal);
        // Seconds of the held press the centre of view rested on each member, of all frames observed.
        private readonly Dictionary<string, double> _pressGazeSeconds = new(StringComparer.Ordinal);
        // Command ids whose refusal was reported: every member forwards a command, and a late forward is answered
        // again.
        private readonly HashSet<string> _reportedRefusals = new(StringComparer.Ordinal);
        private readonly Queue<string> _reportedRefusalOrder = new();
        // Room event seqs still missing, oldest first.
        private readonly List<SeqGap> _seqGaps = new();
        private readonly SubscriptionToken _eventToken;
        private readonly SubscriptionToken _commandResultToken;
        private long _lastStateSeq = long.MinValue;
        private long _newestLineStartedSeq = long.MinValue;
        private long _highestSeq;
        private long _spatialSeq;
        private RTVIClientReady _clientReady;
        private bool _clientReadyDue;
        private bool _clientReadyInFlight;
        private double _clientReadyRetryAt = double.MinValue;
        // The newest pause or resume asked for before client-ready.
        private RTVIConversationControl _heldControl;
        private double _pressStartedAt;
        private double _pressObservedSeconds;
        // The envelope id of the newest player-speech-start until the server accepts it or its mute is undone.
        private string _pressStartId;
        private double? _pressRefusedAt;
        private (string Code, string Message) _pressRefusal;
        private double? _pressReleasedAt;
        private bool _pressUndoPending;
        // The newest press, and when the server is done reporting its speech: never while it is held, then a grace
        // after its release, or at once on its commit or its player-utterance.
        private string _newestPressId;
        private bool _newestPressUtterancePublished;
        private double _speechWindowClosesAt = double.NegativeInfinity;
        private bool _disposed;

        /// <param name="clock">
        ///     Monotonic seconds; times the <c>client-ready</c> wait, presses, line recovery and missed events.
        /// </param>
        /// <param name="commandDelay">The delay a command's answer timeout runs on, which tests replace.</param>
        internal GroupConversationSession(string roomSessionId, IReadOnlyList<GroupMember> members,
            IGroupConversationSender sender, IGroupConversationAudio audio, IEventHub eventHub,
            ILogger logger = null, Func<double> clock = null, Func<string, bool> memberContextReady = null,
            Func<int, System.Threading.CancellationToken, Task> commandDelay = null)
        {
            RoomSessionId = roomSessionId ?? string.Empty;
            Members = members ?? Array.Empty<GroupMember>();
            _sender = sender ?? throw new ArgumentNullException(nameof(sender));
            _audio = audio ?? throw new ArgumentNullException(nameof(audio));
            _eventHub = eventHub;
            _logger = logger;
            _clock = clock ?? MonotonicSeconds;
            _memberContextReady = memberContextReady;
            _createdAt = _clock();
            _commands = new GroupConversationCommandTracker(SendCommandAsync, _logger, commandDelay);
            if (_eventHub == null) return;

            // Main-thread delivery: these handlers raise the session's events to user code and silence Unity audio.
            _eventToken = _eventHub.Subscribe<GroupConversationEventReceived>(Ingest);
            _commandResultToken = _eventHub.Subscribe<ServerCommandResultReceived>(OnServerCommandResult);
            Handoffs = new GroupConversationHandoffLog(this, _eventHub, _logger, _clock);
        }

        /// <summary>The room's id; every command carries it as <c>room_session_id</c>.</summary>
        public string RoomSessionId { get; }

        /// <summary>Times each line's audible start and each handoff; null without an event hub.</summary>
        internal GroupConversationHandoffLog Handoffs { get; }

        public IReadOnlyList<GroupMember> Members { get; }

        /// <summary>The state of the newest <c>conversation-state</c>; Unknown before the first.</summary>
        public GroupConversationState State { get; private set; }

        public ConversationStatePayload LastState { get; private set; }

        /// <summary>The highest generation any server event has carried.</summary>
        public int Generation => _muteGate.LastSeenGeneration;

        /// <summary>Whether the transport has taken <c>client-ready</c>, so spatial updates may flow.</summary>
        public bool IsStarted { get; private set; }

        /// <summary>The members a press silenced that have not been given a newer line yet.</summary>
        public IReadOnlyCollection<string> MutedMembershipIds => _muteGate.MutedMembers;

        /// <summary>The newest <c>player-utterance</c> by seq; a late one from an earlier press does not replace it.</summary>
        public PlayerUtterancePayload LastPlayerUtterance { get; private set; }

        /// <summary>Room events that never arrived: seqs still missing <see cref="MissedSeqSeconds" /> after a newer one.</summary>
        public int MissedEventCount { get; private set; }

        /// <summary>Room events that arrived after a newer one.</summary>
        public int LateEventCount { get; private set; }

        /// <summary>The newest run of seqs counted in <see cref="MissedEventCount" />; null while none has been.</summary>
        public (long First, long Last)? LastMissedSeqs { get; private set; }

        /// <summary>
        ///     The server's <c>line_timeout_seconds</c>, its deadline for a line's first audio. A line still open after
        ///     the later of this and <see cref="ServiceLineHardCapSeconds" />, plus
        ///     <see cref="LineTimeoutMarginSeconds" />, after it arrived is closed.
        /// </summary>
        internal double LineTimeoutSeconds { get; set; } = 20d;

        public event Action<ConversationStatePayload> StateChanged;
        public event Action<ConversationLine> LineStarted, LineAddressee, LineEnded;
        public event Action<PlayerUtterancePayload> PlayerUtterance;

        /// <summary>
        ///     The server refused a command: its message type, its code and its message. Raised once per command,
        ///     and for a press only once no other member accepted it.
        /// </summary>
        /// <remarks>The message can quote what was sent; do not log it.</remarks>
        public event Action<string, string, string> CommandFailed;

        /// <summary>Raised once, when the transport has taken <c>client-ready</c>.</summary>
        public event Action Started;

        public bool TryGetMember(string membershipId, out GroupMember member)
        {
            if (!string.IsNullOrEmpty(membershipId))
                for (int i = 0; i < Members.Count; i++)
                    if (string.Equals(Members[i].MembershipId, membershipId, StringComparison.Ordinal))
                    {
                        member = Members[i];
                        return true;
                    }

            member = default;
            return false;
        }

        public bool TryGetMembershipId(ConvaiCharacter character, out string membershipId)
        {
            if (character != null)
                for (int i = 0; i < Members.Count; i++)
                    if (ReferenceEquals(Members[i].Character, character))
                    {
                        membershipId = Members[i].MembershipId;
                        return true;
                    }

            membershipId = null;
            return false;
        }

        public bool TryGetMembershipIdByCharacterId(string characterId, out string membershipId)
        {
            if (!string.IsNullOrEmpty(characterId))
                for (int i = 0; i < Members.Count; i++)
                    if (string.Equals(Members[i].CharacterId, characterId, StringComparison.Ordinal))
                    {
                        membershipId = Members[i].MembershipId;
                        return true;
                    }

            membershipId = null;
            return false;
        }

        /// <summary>A line this session has reported, while it is among the most recent ones.</summary>
        internal bool TryGetLine(string lineId, out ConversationLine line)
        {
            line = null;
            return !string.IsNullOrEmpty(lineId) && _lines.TryGetValue(lineId, out line);
        }

        // A newly attached presentation can recover the newest line even when its floor state was lost.
        internal ConversationLine LatestLine
        {
            get
            {
                ConversationLine latest = null;
                foreach (ConversationLine line in _lines.Values)
                    if (latest == null || line.Seq > latest.Seq) latest = line;
                return latest;
            }
        }

        /// <summary>
        ///     The newest line <paramref name="membershipId" /> speaks, or null. Audio trails the room's events, so the
        ///     line a speaker is heard saying is its own newest one, not the session's: another member's line can
        ///     start while this one is still playing.
        /// </summary>
        /// <param name="membershipId">The speaker.</param>
        /// <param name="voicedOnly">Skip lines that never had audio: declined invitations and failed lines.</param>
        internal ConversationLine LatestLineOf(string membershipId, bool voicedOnly = false)
        {
            if (string.IsNullOrEmpty(membershipId)) return null;

            ConversationLine latest = null;
            foreach (ConversationLine line in _lines.Values)
            {
                if (line.SpeakerMembershipId != membershipId || latest != null && line.Seq <= latest.Seq) continue;
                if (voicedOnly && line.Status is ConversationLineStatus.Declined or ConversationLineStatus.Failed)
                    continue;
                latest = line;
            }

            return latest;
        }

        /// <summary>Applies one room event: duplicates and events of another room are dropped.</summary>
        internal void Ingest(GroupConversationEventReceived evt)
        {
            if (_disposed) return;
            // A previous room's events can still be in flight after a reconnect.
            if (!string.IsNullOrEmpty(evt.RoomSessionId) &&
                !string.Equals(evt.RoomSessionId, RoomSessionId, StringComparison.Ordinal)) return;
            if (!MarkSeen(evt.Seq))
            {
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                    _logger.Debug($"{LogPrefix} Dropped {evt.Type} seq {evt.Seq}: already seen.");
                return;
            }

            TrackSeq(evt.Seq, evt.Type);
            switch (evt.Payload)
            {
                case ConversationStatePayload state:
                    ApplyState(state);
                    break;
                case ConversationLineStartedPayload started:
                    StartLine(started);
                    break;
                case ConversationLineAddresseePayload addressee:
                    ApplyOrParkLineEvent(addressee.LineId, addressee, evt.Type);
                    break;
                case ConversationLineEndedPayload ended:
                    ApplyOrParkLineEvent(ended.LineId, ended, evt.Type);
                    break;
                case PlayerUtterancePayload utterance:
                    ApplyPlayerUtterance(utterance);
                    break;
            }
        }

        /// <summary>Counts a member ready; <c>client-ready</c> goes out once all of them are.</summary>
        internal void NotifyMemberReady(string membershipId)
        {
            if (_disposed || _clientReadyDue || !TryGetMember(membershipId, out _) ||
                (_memberContextReady != null && !_memberContextReady(membershipId)) ||
                !_readyMembers.Add(membershipId) || _readyMembers.Count < Members.Count) return;

            _clientReadyDue = true;
            _ = SendClientReadyAsync();
        }

        /// <summary>
        ///     Runs every frame: settles the newest press, reports lines whose line-started was lost, closes lines
        ///     whose line-ended was lost, counts missed room events, and sends <c>client-ready</c> once its timeout
        ///     passes with members still not ready (or resends one that failed).
        /// </summary>
        internal void Tick()
        {
            if (_disposed) return;

            double now = _clock();
            SettlePress(now);
            InferLostLineStarts(now);
            CloseOverdueLines(now);
            CountMissedSeqs(now);
            SendClientReadyWhenDue(now);
        }

        /// <summary>Whether a press muted this character and no line of a newer generation has unmuted it yet.</summary>
        public bool IsSuppressed(string characterId) =>
            TryGetMembershipIdByCharacterId(characterId, out string membershipId) && _muteGate.IsMuted(membershipId);

        /// <summary>
        ///     Whether a <c>user-started-speaking</c> or <c>user-stopped-speaking</c> arriving now can be the player's:
        ///     from a press until its commit, its <c>player-utterance</c>, or <see cref="PressSpeechGraceSeconds" />
        ///     after its release. Outside that window the pair is the server announcing a line it invited, from the
        ///     invited member, while the microphone is muted.
        /// </summary>
        public bool IsPressWindowOpen() => !_disposed && _clock() < _speechWindowClosesAt;

        public bool IsNewestPress(string pressId) => !_disposed && !string.IsNullOrEmpty(pressId) &&
            string.Equals(pressId, _newestPressId, StringComparison.Ordinal);

        /// <summary>Whether a push-to-talk press newer than <paramref name="pressId" /> has been opened here.</summary>
        internal bool HasPressAfter(string pressId) =>
            _newestPressId != null && !string.Equals(pressId, _newestPressId, StringComparison.Ordinal);

        /// <summary>The <c>press_id</c> of the push-to-talk press being held; null between presses.</summary>
        public string ActivePressId { get; private set; }

        /// <summary>The gaze dwell the last release sent, highest ratio first.</summary>
        public IReadOnlyList<GazeDwell> LastPressDwell { get; private set; } = Array.Empty<GazeDwell>();

        /// <summary>
        ///     Push-to-talk pressed (contract §2.3): silences every member, mutes them until a newer generation, and
        ///     sends <c>player-speech-start</c>. A press still held is aborted first.
        /// </summary>
        /// <param name="inputMembershipId">The member whose speech-to-text takes the player's words.</param>
        /// <returns>
        ///     The new <c>press_id</c>; the release uses it as its envelope id. Null once the session is disposed, when
        ///     nothing is silenced or sent.
        /// </returns>
        internal string BeginPress(string inputMembershipId)
        {
            if (_disposed) return null;
            if (ActivePressId != null) AbortPress();

            // Silence first: audio already on its way when the player pressed must never play (U-1).
            var memberships = new string[Members.Count];
            for (int i = 0; i < Members.Count; i++)
            {
                _audio.Silence(Members[i].CharacterId);
                memberships[i] = Members[i].MembershipId;
            }

            _muteGate.OnPress(memberships);
            Handoffs?.OnPress();
            if (_cutLineIds.Count > LineCapacity) _cutLineIds.Clear();
            if (LastState?.Floor?.LineId is { Length: > 0 } floorLineId) _cutLineIds.Add(floorLineId);
            foreach (ConversationLine line in _lines.Values)
            {
                if (line.HasEnded) continue;

                _cutLineIds.Add(line.LineId);
                line.IsCutOff = true;
            }

            ActivePressId = Guid.NewGuid().ToString();
            _newestPressId = ActivePressId;
            _newestPressUtterancePublished = false;
            _speechWindowClosesAt = double.PositiveInfinity;
            _pressStartedAt = _clock();
            _pressReleasedAt = null;
            _pressGazeSeconds.Clear();
            _pressObservedSeconds = 0d;
            var start = new RTVIPlayerSpeechStart(RoomSessionId, ActivePressId, inputMembershipId);
            // An earlier press still unsettled now stands or falls with this one (the mute gate keeps its undo).
            _pressStartId = start.Id;
            _pressRefusedAt = null;
            _pressRefusal = default;
            _eventHub?.Publish(new GroupConversationPressStarted());
            _ = SendPressEdgeAsync(start);
            return ActivePressId;
        }

        /// <summary>
        ///     Counts one frame of the held press towards gaze dwell. Called every frame; it does nothing between
        ///     presses.
        /// </summary>
        /// <param name="gazeMembershipId">The member the centre of view rests on; null for nobody.</param>
        internal void ObserveGaze(string gazeMembershipId, float deltaSeconds)
        {
            if (ActivePressId == null || deltaSeconds <= 0f) return;

            _pressObservedSeconds += deltaSeconds;
            if (gazeMembershipId == null) return;

            _pressGazeSeconds.TryGetValue(gazeMembershipId, out double seconds);
            _pressGazeSeconds[gazeMembershipId] = seconds + deltaSeconds;
        }

        /// <summary>Push-to-talk released (contract §2.4): sends <c>player-speech-end</c> with the hold and its dwell.</summary>
        internal void EndPress()
        {
            if (ActivePressId == null) return;

            double heldSeconds = Math.Max(0d, _clock() - _pressStartedAt);
            int heldMs = (int)Math.Round(heldSeconds * 1000d);
            // Ratios are of the hold, so frames missed during it count as nobody. Frames timed on another clock can
            // run slightly ahead of the hold; dividing by the larger keeps the sum at most 1.
            double denominator = Math.Max(heldSeconds, _pressObservedSeconds);
            var dwell = new List<GazeDwell>(_pressGazeSeconds.Count);
            if (denominator > 0d)
                foreach (KeyValuePair<string, double> gaze in _pressGazeSeconds)
                {
                    float ratio = (float)Math.Min(1d, gaze.Value / denominator);
                    if (ratio > 0f) dwell.Add(new GazeDwell(gaze.Key, ratio));
                }

            dwell.Sort((a, b) => b.Ratio.CompareTo(a.Ratio));
            LastPressDwell = dwell;
            SendPressEnd(heldMs, dwell);
        }

        /// <summary>
        ///     Ends a press that never captured: <c>player-speech-end</c> with no hold, so the server times it out to
        ///     <c>mode: none</c>.
        /// </summary>
        internal void AbortPress()
        {
            if (ActivePressId == null) return;

            LastPressDwell = Array.Empty<GazeDwell>();
            SendPressEnd(0, Array.Empty<GazeDwell>());
        }

        /// <summary>
        ///     Pauses the conversation. Before <see cref="Started" /> the newest pause or resume is held and sent right
        ///     after <c>client-ready</c>, because the server refuses it until then.
        /// </summary>
        /// <returns>The server's correlated outcome, or a bounded local failure when no answer arrives.</returns>
        public IConvaiOperation<ServerCommandResult> PauseAsync() => SendControlAsync("pause");

        /// <summary>Resumes a paused conversation. Before <see cref="Started" /> it is held, like <see cref="PauseAsync" />.</summary>
        public IConvaiOperation<ServerCommandResult> ResumeAsync() => SendControlAsync("resume");

        public IConvaiOperation<ServerCommandResult> NextTopicAsync() =>
            SendReadyCommand(new RTVIConversationControl(RoomSessionId, "next-topic"));

        /// <param name="starterMembershipId">The member who opens the topic; null lets the server choose.</param>
        public IConvaiOperation<ServerCommandResult> SetTopicAsync(string topicId, string text, string starterMembershipId = null) =>
            SendReadyCommand(new RTVIConversationControl(RoomSessionId, "set-topic", topicId, text, starterMembershipId));

        /// <param name="volunteer">Whether characters may react at the next free moment, rather than just know it.</param>
        /// <param name="audienceMembershipIds">Who learns of it; null or empty means everyone.</param>
        public IConvaiOperation<ServerCommandResult> SendSceneEventAsync(string text, bool volunteer,
            IReadOnlyList<string> audienceMembershipIds = null) =>
            SendReadyCommand(new RTVISceneEvent(RoomSessionId, text, audienceMembershipIds, volunteer));

        /// <summary>Sends silent context to a member; it does not wait for client-ready.</summary>
        /// <param name="sent">The transport send; it reports a failure on the operation, never by throwing.</param>
        internal IConvaiOperation<ServerCommandResult> SendCharacterContext(string membershipId, string characterId,
            Convai.Runtime.Protocol.Messages.DynamicContext payload, string id, out Task sent) =>
            _commands.Track(new RTVICharacterContextUpdate(RoomSessionId, membershipId, payload, id),
                sendImmediately: true, characterId, out sent);

        internal Task SendCharacterEventAsync(CharacterEventPayload payload, string id = null) =>
            SendCommandAsync(new RTVICharacterEvent(RoomSessionId, payload, id));

        /// <summary>Sends a full snapshot; each send gets the next <c>seq</c>, starting at 1.</summary>
        internal Task SendSpatialUpdateAsync(SpatialSnapshot snapshot) =>
            SendCommandAsync(new RTVISpatialUpdate(RoomSessionId, snapshot, ++_spatialSeq));

        internal void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            // Before open lines close, which would log them as unheard.
            Handoffs?.Dispose();
            _commands.Dispose();
            _heldControl = null;
            ActivePressId = null;
            foreach (ConversationLine line in new List<ConversationLine>(_lines.Values)) CloseLine(line);
            if (_eventHub == null) return;
            _eventHub.Unsubscribe(_eventToken);
            _eventHub.Unsubscribe(_commandResultToken);
        }

        private void ApplyState(ConversationStatePayload state)
        {
            _muteGate.ObserveGeneration(state.Generation);
            // Each state is a full snapshot, so one that arrives after a newer one is already out of date.
            if (state.Seq <= _lastStateSeq) return;

            _lastStateSeq = state.Seq;
            LastState = state;
            State = GroupConversationStates.Parse(state.State);
            if (State == GroupConversationState.PlayerTurn && state.Floor?.LineId is { Length: > 0 } cutLineId)
                _cutLineIds.Add(cutLineId);
            UnmuteFloorOfLostLineStarted(state);
            // Only the floor line can still be speaking. A player_turn keeps naming the line a press cut until its
            // interrupted end lands, so that line stays open for its real end, a later state that passes it, or the
            // line timeout.
            if (State != GroupConversationState.Unknown) MarkOpenLinesOver(state.Seq, state.Floor?.LineId);
            SafeEventInvoker.Invoke(StateChanged, state, _logger, "GroupConversationSession.StateChanged",
                LogCategory.Events);
        }

        // The data channel can drop a line-started, and the answer to a press would then play muted. A running state
        // names the floor line and its holder; a line this client never saw start, and that no press cut, is new.
        private void UnmuteFloorOfLostLineStarted(ConversationStatePayload state)
        {
            string lineId = state.Floor?.LineId;
            if (State != GroupConversationState.Running || string.IsNullOrEmpty(lineId) || _lines.ContainsKey(lineId) ||
                _cutLineIds.Contains(lineId) || _retiredLineIds.Contains(lineId))
                return;

            UnmuteSpeaker(state.Floor.MembershipId, state.Generation);
            ParkedLine parked = GetOrParkLine(lineId, state.Generation);
            parked.ObserveFloor(state.Seq, state.Floor.MembershipId);
        }

        private void StartLine(ConversationLineStartedPayload started)
        {
            if (string.IsNullOrEmpty(started.LineId))
            {
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                    _logger.Debug($"{LogPrefix} Dropped conversation-line-started with no line id.");
                return;
            }
            if (_retiredLineIds.Contains(started.LineId)) return;
            bool speakerWasMuted = _muteGate.IsMuted(started.MembershipId);
            UnmuteSpeaker(started.MembershipId, started.Generation, started.InReplyTo?.PressId);

            // Only one member speaks at a time (contract §5.3), so a newer line shows the older open ones are over.
            MarkOpenLinesOver(started.Seq, started.LineId);
            if (started.Seq > _newestLineStartedSeq) _newestLineStartedSeq = started.Seq;

            if (_lines.TryGetValue(started.LineId, out ConversationLine reported))
            {
                // Already reported from the events that overtook it; it only fills in what they could not say.
                reported.Reason = GroupConversationValues.ParseConversationLineReason(started.Reason);
                reported.InReplyToKind = GroupConversationValues.ParseConversationReplyToKind(started.InReplyTo?.Kind);
                reported.InReplyToPressId = started.InReplyTo?.PressId;
                reported.InReplyToLineId = started.InReplyTo?.LineId;
                return;
            }

            _earlyLineEvents.Remove(started.LineId, out ParkedLine parked);
            AddLine(new ConversationLine(started.LineId, started.MembershipId,
                    GroupConversationValues.ParseConversationLineReason(started.Reason), started.Generation,
                    GroupConversationValues.ParseConversationReplyToKind(started.InReplyTo?.Kind),
                    started.InReplyTo?.PressId, started.InReplyTo?.LineId)
                { Seq = started.Seq }, parked?.Events, speakerWasMuted);
        }

        // Stores a new line, folds in the events that overtook it, then raises LineStarted and, for those events, one
        // LineAddressee and one LineEnded. A line whose end arrived first is already ended when it starts.
        private void AddLine(ConversationLine line, List<GroupConversationEventPayload> early, bool speakerWasMuted)
        {
            double now = _clock();
            line.ReceivedAt = now;
            line.IsSuperseded = line.Seq < _newestLineStartedSeq ||
                                (line.Seq < _lastStateSeq && State != GroupConversationState.Unknown &&
                                 (State != GroupConversationState.Running || LastState.Floor?.LineId != line.LineId));
            if (line.IsSuperseded) line.CloseDueAt = now + LineEndGraceSeconds;
            line.IsCutOff = IsCutOff(line.SpeakerMembershipId, line.Generation);
            _lineOrder.Enqueue(line.LineId);
            _lines[line.LineId] = line;
            while (_lineOrder.Count > LineCapacity)
            {
                string retiredId = _lineOrder.Dequeue();
                if (_lines.Remove(retiredId, out ConversationLine retired)) CloseLine(retired);
                _retiredLineIds.Add(retiredId);
                _retiredLineOrder.Enqueue(retiredId);
                if (_retiredLineOrder.Count > SeenSeqCapacity) _retiredLineIds.Remove(_retiredLineOrder.Dequeue());
            }

            bool addressed = false, ended = false;
            if (early != null)
            {
                early.Sort((a, b) => a.Seq.CompareTo(b.Seq));
                foreach (GroupConversationEventPayload payload in early)
                    switch (payload)
                    {
                        case ConversationLineAddresseePayload addressee:
                            addressed |= ApplyAddressee(line, addressee);
                            break;
                        case ConversationLineEndedPayload end:
                            ApplyEnd(line, end);
                            ended = true;
                            break;
                    }
            }

            Handoffs?.OnLineStarted(line, speakerWasMuted);
            SafeEventInvoker.Invoke(LineStarted, line, _logger, "GroupConversationSession.LineStarted",
                LogCategory.Events);
            if (!line.IsSuperseded && !ended)
                _eventHub?.Publish(new GroupLineStarted(line.LineId, line.SpeakerMembershipId));
            if (addressed)
                SafeEventInvoker.Invoke(LineAddressee, line, _logger, "GroupConversationSession.LineAddressee",
                    LogCategory.Events);
            if (ended) RaiseLineEnded(line);
        }

        // Room events come from any member's participant, so an addressee or end can overtake its line-started; it
        // waits for the line rather than being lost.
        private void ApplyOrParkLineEvent(string lineId, GroupConversationEventPayload payload, string type)
        {
            if (string.IsNullOrEmpty(lineId))
            {
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                    _logger.Debug($"{LogPrefix} Dropped {type} with no line id.");
                return;
            }
            if (_retiredLineIds.Contains(lineId)) return;

            if (_lines.TryGetValue(lineId, out ConversationLine line))
            {
                ApplyLineEvent(line, payload);
                return;
            }

            ParkedLine parked = GetOrParkLine(lineId, Generation);
            parked.Add(payload);
            if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                _logger.Debug($"{LogPrefix} Holding {type} for line '{lineId}' until its line-started.");
        }

        private ParkedLine GetOrParkLine(string lineId, int generation)
        {
            if (!_earlyLineEvents.TryGetValue(lineId, out ParkedLine parked))
            {
                _earlyLineEvents[lineId] = parked = new ParkedLine(lineId, _clock(), generation);
                _earlyLineOrder.Enqueue(lineId);
                while (_earlyLineOrder.Count > LineCapacity)
                {
                    string evicted = _earlyLineOrder.Dequeue();
                    if (_earlyLineEvents.Remove(evicted) && _logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                        _logger.Debug($"{LogPrefix} Dropped the held events of line '{evicted}': too many lines " +
                                      "are waiting for their line-started.");
                }
            }

            return parked;
        }

        private void ApplyLineEvent(ConversationLine line, GroupConversationEventPayload payload)
        {
            switch (payload)
            {
                // Once the line has ended, a late addressee is only recorded: the line's events stay in order.
                case ConversationLineAddresseePayload addressee:
                    if (ApplyAddressee(line, addressee) && !line.EndRaised)
                        SafeEventInvoker.Invoke(LineAddressee, line, _logger, "GroupConversationSession.LineAddressee",
                            LogCategory.Events);
                    break;
                // A line closed without its line-ended keeps its one LineEnded. A real end that arrives later only
                // updates the internal line, which gaze reads, and raises no public event.
                case ConversationLineEndedPayload ended:
                    ApplyEnd(line, ended);
                    if (!line.EndRaised) RaiseLineEnded(line);
                    else PublishLineEnded(line);
                    break;
            }
        }

        // A line can be re-aimed by a later addressee; one that arrives after a newer one is out of date.
        private static bool ApplyAddressee(ConversationLine line, ConversationLineAddresseePayload addressee)
        {
            if (addressee.Seq < line.AddresseeSeq) return false;

            line.AddresseeSeq = addressee.Seq;
            line.AddresseeKind = GroupConversationValues.ParseConversationAddresseeKind(addressee.Addressee?.Kind);
            line.AddresseeMembershipId = addressee.Addressee?.MembershipId;
            return true;
        }

        private static void ApplyEnd(ConversationLine line, ConversationLineEndedPayload ended)
        {
            line.End(GroupConversationValues.ParseConversationLineStatus(ended.Status));
            line.Text = ended.Text;
        }

        private void RaiseLineEnded(ConversationLine line)
        {
            if (line.EndRaised) return;
            line.EndRaised = true;
            Handoffs?.OnLineEnded(line);
            SafeEventInvoker.Invoke(LineEnded, line, _logger, "GroupConversationSession.LineEnded", LogCategory.Events);
            PublishLineEnded(line);
        }

        private void PublishLineEnded(ConversationLine line) =>
            _eventHub?.Publish(new GroupLineEnded(line.LineId, line.Status, line.Text));

        private void CloseLine(ConversationLine line)
        {
            if (line.EndRaised) return;
            if (!line.HasEnded) line.End(ConversationLineStatus.Unknown);
            RaiseLineEnded(line);
        }

        // Marks the open lines older than seq, other than the one still on the floor, for closing. Their line-ended
        // may still be on its way through another member's participant, so they get a grace first.
        private void MarkOpenLinesOver(long seq, string floorLineId)
        {
            double dueAt = _clock() + LineEndGraceSeconds;
            foreach (ConversationLine line in _lines.Values)
                if (!line.EndRaised && line.Seq < seq &&
                    !string.Equals(line.LineId, floorLineId, StringComparison.Ordinal))
                {
                    // The transcript learns now that the line is over; its LineEnded waits for the grace.
                    if (!line.IsSuperseded) PublishLineEnded(line);
                    line.IsSuperseded = true;
                    line.CloseDueAt ??= dueAt;
                }
        }

        // A line-started can be lost, or still be on its way through another member's participant. Once the events
        // that overtook it have waited the grace, the line is reported from them.
        private void InferLostLineStarts(double now)
        {
            List<ParkedLine> due = null;
            foreach (ParkedLine parked in _earlyLineEvents.Values)
                if (now - parked.ParkedAt >= LineStartGraceSeconds)
                    (due ??= new List<ParkedLine>()).Add(parked);
            if (due == null) return;

            due.Sort((a, b) => a.FirstSeq.CompareTo(b.FirstSeq));
            foreach (ParkedLine parked in due)
            {
                _earlyLineEvents.Remove(parked.LineId);
                InferLine(parked);
            }
        }

        // The floor names the line's speaker and generation; otherwise its end names the speaker.
        private void InferLine(ParkedLine parked)
        {
            ConversationFloorPayload floor = LastState?.Floor;
            bool onFloor = floor != null && string.Equals(floor.LineId, parked.LineId, StringComparison.Ordinal);
            string speaker = onFloor ? floor.MembershipId : parked.SpeakerMembershipId;
            int generation = onFloor ? LastState.Generation : parked.Generation;
            if (!onFloor)
                foreach (GroupConversationEventPayload payload in parked.Events)
                    if (payload is ConversationLineEndedPayload ended)
                        speaker = ended.MembershipId;

            if (string.IsNullOrEmpty(speaker))
            {
                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                    _logger.Debug($"{LogPrefix} Dropped the held events of line '{parked.LineId}': its " +
                                  "line-started never arrived and nothing names its speaker.");
                return;
            }

            if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                _logger.Debug($"{LogPrefix} Reporting line '{parked.LineId}' without its line-started, which has " +
                              $"not arrived after {LineStartGraceSeconds:0} s.");
            AddLine(new ConversationLine(parked.LineId, speaker, ConversationLineReason.Unknown, generation,
                    ConversationReplyToKind.Unknown, null, null)
                { IsInferred = true, Seq = parked.FirstSeq }, parked.Events, _muteGate.IsMuted(speaker));
        }

        // Every LineStarted gets one LineEnded: an open line is closed once newer evidence has outlived its grace, or
        // once it outlives the server's line timeout, which ends every line.
        private void CloseOverdueLines(double now)
        {
            List<ConversationLine> overdue = null;
            double capSeconds = Math.Max(LineTimeoutSeconds, ServiceLineHardCapSeconds) + LineTimeoutMarginSeconds;
            foreach (ConversationLine line in _lines.Values)
                if (!line.EndRaised && (now >= line.CloseDueAt || now - line.ReceivedAt >= capSeconds))
                    (overdue ??= new List<ConversationLine>()).Add(line);
            if (overdue == null) return;

            overdue.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            foreach (ConversationLine line in overdue)
            {
                bool timedOut = !(now >= line.CloseDueAt);
                if (timedOut && _logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                    _logger.Warning($"{LogPrefix} Closing line '{line.LineId}': no line-ended arrived within " +
                                    $"{capSeconds:0} s. Room events may have stopped arriving.");
                else if (!timedOut && _logger?.IsEnabled(LogLevel.Debug, LogCategory.SDK) == true)
                    _logger.Debug($"{LogPrefix} Closing line '{line.LineId}': a newer line or state shows it is " +
                                  "over and its line-ended has not arrived.");

                line.End(ConversationLineStatus.Unknown);
                line.Text = null;
                RaiseLineEnded(line);
            }
        }

        // The line's speaker is still muted by a press, or a press has opened a newer generation since it started.
        private bool IsCutOff(string membershipId, int generation) =>
            _muteGate.IsMuted(membershipId) || generation < Generation;

        // While the newest press is unsettled its generation is unknown, and an answer to an earlier press can carry
        // the generation its mute expects; that answer was invited before the server saw the newest press.
        private void UnmuteSpeaker(string membershipId, int generation, string inReplyToPressId = null)
        {
            if (ActivePressId != null || (_pressStartId != null && !string.IsNullOrEmpty(inReplyToPressId) &&
                !string.Equals(inReplyToPressId, _newestPressId, StringComparison.Ordinal)))
            {
                _muteGate.ObserveGeneration(generation);
                return;
            }

            if (_muteGate.OnLineStarted(membershipId, generation) && TryGetMember(membershipId, out GroupMember member))
                _audio.Unsilence(member.CharacterId);
        }

        private void ApplyPlayerUtterance(PlayerUtterancePayload utterance)
        {
            _muteGate.ObserveGeneration(utterance.Generation);
            CloseSpeechWindow(utterance.PressId);

            // The server resolved the newest press, so it took it: as good as an acceptance that was lost.
            if (_pressStartId != null && !string.IsNullOrEmpty(utterance.PressId) &&
                string.Equals(utterance.PressId, _newestPressId, StringComparison.Ordinal))
                ConfirmNewestPress(utterance.Generation);

            // Addressing settles the press, but the interrupted line can still be delivering audio. Only a new
            // line or floor restores playback; the bounded press-mute recovery handles missing events.
            if (LastPlayerUtterance == null || utterance.Seq > LastPlayerUtterance.Seq) LastPlayerUtterance = utterance;
            SafeEventInvoker.Invoke(PlayerUtterance, utterance, _logger, "GroupConversationSession.PlayerUtterance",
                LogCategory.Events);
            if (!_newestPressUtterancePublished && IsNewestPress(utterance.PressId))
            {
                _newestPressUtterancePublished = true;
                _eventHub?.Publish(new GroupPressUtterance(utterance.Transcript));
            }
        }

        private void ConfirmNewestPress(int? generation)
        {
            _muteGate.ConfirmPress(generation);
            if (generation.HasValue && ActivePressId == null)
            {
                // Replacement evidence can overtake confirmation. Retry it while the pending press id still
                // excludes replies to earlier presses; addressing alone never restores playback.
                foreach (ConversationLine line in _lines.Values)
                {
                    if (line.HasEnded || line.IsSuperseded || _cutLineIds.Contains(line.LineId)) continue;

                    UnmuteSpeaker(line.SpeakerMembershipId, line.Generation, line.InReplyToPressId);
                    line.IsCutOff = IsCutOff(line.SpeakerMembershipId, line.Generation);
                }

                if (LastState?.Floor?.LineId is { Length: > 0 } floorLineId &&
                    LastState.Seq >= _newestLineStartedSeq &&
                    (!_earlyLineEvents.TryGetValue(floorLineId, out ParkedLine parked) ||
                     !parked.Events.Exists(payload => payload is ConversationLineEndedPayload)))
                    UnmuteFloorOfLostLineStarted(LastState);
            }

            _pressStartId = null;
            _pressRefusedAt = null;
            _pressRefusal = default;
        }

        private bool MarkSeen(long seq)
        {
            if (!_seenSeqs.Add(seq)) return false;

            _seenSeqOrder.Enqueue(seq);
            if (_seenSeqOrder.Count > SeenSeqCapacity) _seenSeqs.Remove(_seenSeqOrder.Dequeue());
            return true;
        }

        // Seqs rise by one per room event, so a jump means events are missing or still on their way through another
        // member's participant. A seq counts as missed only once it has been missing for MissedSeqSeconds.
        private void TrackSeq(long seq, string type)
        {
            if (seq <= 0) return;

            if (_highestSeq == 0)
            {
                _highestSeq = seq;
                return;
            }

            if (seq > _highestSeq)
            {
                if (seq > _highestSeq + 1)
                {
                    _seqGaps.Add(new SeqGap(_highestSeq + 1, seq - 1, _clock(), type));
                    if (_seqGaps.Count > SeqGapCapacity) ReportOldestGap();
                }

                _highestSeq = seq;
                return;
            }

            for (int i = 0; i < _seqGaps.Count; i++)
            {
                SeqGap gap = _seqGaps[i];
                if (seq < gap.First || seq > gap.Last) continue;

                LateEventCount++;
                _seqGaps.RemoveAt(i);
                if (seq < gap.Last) _seqGaps.Insert(i, new SeqGap(seq + 1, gap.Last, gap.OpenedAt, gap.ExposedBy));
                if (seq > gap.First) _seqGaps.Insert(i, new SeqGap(gap.First, seq - 1, gap.OpenedAt, gap.ExposedBy));
                return;
            }
        }

        private void CountMissedSeqs(double now)
        {
            while (_seqGaps.Count > 0 && now - _seqGaps[0].OpenedAt >= MissedSeqSeconds) ReportOldestGap();
        }

        private void ReportOldestGap()
        {
            SeqGap gap = _seqGaps[0];
            _seqGaps.RemoveAt(0);
            MissedEventCount += (int)Math.Min(gap.Last - gap.First + 1, int.MaxValue - MissedEventCount);
            LastMissedSeqs = (gap.First, gap.Last);
            if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                _logger.Warning($"{LogPrefix} Room event seq " +
                                (gap.First == gap.Last ? $"{gap.First}" : $"{gap.First}-{gap.Last}") +
                                $" never arrived (the gap showed at a {gap.ExposedBy}). The conversation recovers " +
                                "from the events that follow.");
        }

        // A refused press is undone once no acceptance followed within the window, and only then reported. A press
        // whose answer or lines were lost is let go a while after its release.
        private void SettlePress(double now)
        {
            if (_pressRefusedAt.HasValue)
            {
                if (now - _pressRefusedAt.Value < PressRefusalWindowSeconds) return;

                (string code, string message) = _pressRefusal;
                UndoPress("the server refused it");
                ReportRefusal(GroupConversationMessageTypes.PlayerSpeechStart, code, message);
            }

            if (ActivePressId != null || !_pressReleasedAt.HasValue ||
                now - _pressReleasedAt.Value < PressMuteBoundSeconds) return;

            _pressReleasedAt = null;
            bool answered = _pressStartId == null;
            _pressStartId = null;
            IReadOnlyList<string> released = _muteGate.ReleaseAll();
            if (released.Count == 0) return;

            // Members no answer reached stay muted after every press, so only a press that was never answered is news.
            LogLevel level = answered ? LogLevel.Debug : LogLevel.Info;
            if (_logger?.IsEnabled(level, LogCategory.SDK) == true)
                _logger.Log(level, $"{LogPrefix} Unmuting {released.Count} members {PressMuteBoundSeconds:0} s " +
                                   "after a press: " + (answered
                                       ? "no line of its generation reached them."
                                       : "the server's answer to it never arrived."), LogCategory.SDK);
            Unsilence(released);
        }

        // The conversation never starts without client-ready, so it is sent anyway once the timeout passes, and a
        // failed send is retried.
        private void SendClientReadyWhenDue(double now)
        {
            if (_disposed || IsStarted || _clientReadyInFlight) return;

            if (!_clientReadyDue)
            {
                if (now - _createdAt < ClientReadyTimeoutSeconds) return;

                if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                    _logger.Warning(
                        $"{LogPrefix} Sending client-ready after {ClientReadyTimeoutSeconds:0} s with " +
                        $"{_readyMembers.Count} of {Members.Count} members ready.");
                _clientReadyDue = true;
            }

            if (now >= _clientReadyRetryAt) _ = SendClientReadyAsync();
        }

        // Every attempt reuses one envelope id, so the server processes client-ready only once.
        private async Task SendClientReadyAsync()
        {
            _clientReady ??= new RTVIClientReady();
            _clientReadyInFlight = true;
            try
            {
                await _sender.SendAsync(_clientReady);
            }
            catch (Exception ex)
            {
                _clientReadyRetryAt = _clock() + ClientReadyRetrySeconds;
                if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                    _logger.Warning($"{LogPrefix} client-ready was not sent; retrying in " +
                                    $"{ClientReadyRetrySeconds:0} s: {ex.GetType().Name}.");
                return;
            }
            finally
            {
                _clientReadyInFlight = false;
            }

            if (_disposed) return;
            IsStarted = true;
            SendHeldControl();
            SafeEventInvoker.Invoke(Started, _logger, "GroupConversationSession.Started", LogCategory.Events);
        }

        // The server refuses conversation-control before client-ready, so the newest pause or resume waits for it.
        private IConvaiOperation<ServerCommandResult> SendControlAsync(string action)
        {
            var message = new RTVIConversationControl(RoomSessionId, action);
            if (IsStarted || _disposed) return _commands.Track(message, sendImmediately: true);

            if (_heldControl != null)
                _commands.CompleteLocal(_heldControl.Id, ServerCommandStatus.Refused, "superseded");
            _heldControl = message;
            return _commands.Track(message, sendImmediately: false);
        }

        private void SendHeldControl()
        {
            if (_heldControl == null) return;

            RTVIConversationControl message = _heldControl;
            _heldControl = null;
            _commands.Send(message.Id);
        }

        private Task SendCommandAsync(RTVISendMessageBase message) =>
            _disposed
                ? Task.FromException(new ObjectDisposedException(nameof(GroupConversationSession)))
                : _sender.SendAsync(message);

        private IConvaiOperation<ServerCommandResult> SendReadyCommand(RTVISendMessageBase message)
        {
            if (IsStarted || _disposed) return _commands.Track(message, sendImmediately: true);

            const string reason = "The group conversation is still starting; wait for Started before sending this command.";
            _logger?.Warning($"{LogPrefix} {reason}");
            return ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(message.Type, ServerCommandStatus.Refused, "conversation_not_started"));
        }

        private void SendPressEnd(int heldMs, IReadOnlyList<GazeDwell> dwell)
        {
            string pressId = ActivePressId;
            ActivePressId = null;
            _pressReleasedAt = _clock();
            _speechWindowClosesAt = _pressReleasedAt.Value + PressSpeechGraceSeconds;
            _ = SendPressEdgeAsync(new RTVIPlayerSpeechEnd(RoomSessionId, pressId, heldMs, dwell));
            if (_pressUndoPending) UndoPress("the press was refused before release");
        }

        // The server is done with a press's speech once it has committed the press or resolved what was said.
        public void CloseSpeechWindow(string pressId)
        {
            if (string.Equals(pressId, _newestPressId, StringComparison.Ordinal))
                _speechWindowClosesAt = double.NegativeInfinity;
        }

        // The send starts synchronously, so a press edge reaches the transport before the stt-toggle or
        // force-user-stopped-speaking that follows it. A lost edge is not resent: the server times the press out.
        private async Task SendPressEdgeAsync(RTVISendMessageBase message)
        {
            try
            {
                await SendCommandAsync(message);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                    _logger.Warning($"{LogPrefix} {message.Type} was not sent: {ex.GetType().Name}.");
                if (message.Id == _pressStartId) UndoPress("it was not sent");
            }
        }

        // The server never stepped the press, so no line of a newer generation will come to lift its mute (or the
        // mute of the unsettled presses before it).
        private void UndoPress(string why)
        {
            _pressStartId = null;
            _pressRefusedAt = null;
            _pressRefusal = default;
            if (_disposed) return;
            _pressUndoPending = ActivePressId != null;
            if (_pressUndoPending) return;

            IReadOnlyList<string> released = _muteGate.UndoPress();
            if (released.Count == 0) return;

            if (_logger?.IsEnabled(LogLevel.Info, LogCategory.SDK) == true)
                _logger.Info($"{LogPrefix} Unmuting {released.Count} members after a press: {why}.");
            Unsilence(released);
        }

        // Lets the released members play again. Their open lines are cut off now only if a newer generation passed
        // them by.
        private void Unsilence(IReadOnlyList<string> released)
        {
            foreach (string membershipId in released)
            {
                if (TryGetMember(membershipId, out GroupMember member)) _audio.Unsilence(member.CharacterId);
                foreach (ConversationLine line in _lines.Values)
                    if (!line.HasEnded &&
                        string.Equals(line.SpeakerMembershipId, membershipId, StringComparison.Ordinal))
                        line.IsCutOff = IsCutOff(membershipId, line.Generation);
            }
        }

        // Every member forwards the press and the server processes the first forward to arrive, so one member's
        // refusal can come with another's acceptance. Only the newest press's own answers settle it, and a refusal
        // counts only if no acceptance follows within the window. An earlier press's acceptance still tells the
        // newest press which generation it can open at the earliest.
        private void ObservePressAnswer(ServerCommandResultReceived result)
        {
            int? generation = result.Generation;
            bool newestPress = _pressStartId != null &&
                               string.Equals(result.CommandId, _pressStartId, StringComparison.Ordinal);
            if (result.Succeeded && newestPress)
            {
                ConfirmNewestPress(generation);
            }
            else if (result.Succeeded && generation.HasValue)
            {
                _muteGate.AcceptEarlierPress(generation.Value);
            }
            else if (newestPress && !_pressRefusedAt.HasValue)
            {
                _pressRefusedAt = _clock();
                _pressRefusal = (result.Reason, result.Message);
            }
        }

        private void OnServerCommandResult(ServerCommandResultReceived result)
        {
            // A release commits under its press id; a pending answer only means an earlier capture is finalizing.
            if (result.CommandType == "force-user-stopped-speaking" && result.Reason != "stt_finalization_pending")
                CloseSpeechWindow(result.StopId ?? string.Empty);

            // Any member's participant may relay the answer, so it is matched on the command type (and a press's on
            // its command id). An answer with no status in either shape says nothing about success.
            if (_disposed || string.IsNullOrEmpty(result.Status) ||
                !GroupConversationMessageTypes.IsGroupCommand(result.CommandType)) return;
            if (_commands.Receive(result)) return;

            // A press's refusal is reported once it settles, from Tick: another member's forward may be accepted.
            if (result.CommandType == GroupConversationMessageTypes.PlayerSpeechStart)
            {
                ObservePressAnswer(result);
                return;
            }

            // A character-context-update's own operation reports its refusal.
            if (result.Succeeded || result.CommandType == GroupConversationMessageTypes.CharacterContextUpdate) return;
            if (!MarkRefusalReported(result.CommandId)) return;

            ReportRefusal(result.CommandType, result.Reason, result.Message);
        }

        private bool MarkRefusalReported(string commandId)
        {
            if (string.IsNullOrEmpty(commandId)) return true;
            if (!_reportedRefusals.Add(commandId)) return false;

            _reportedRefusalOrder.Enqueue(commandId);
            if (_reportedRefusalOrder.Count > RefusalIdCapacity) _reportedRefusals.Remove(_reportedRefusalOrder.Dequeue());
            return true;
        }

        private void ReportRefusal(string type, string code, string message)
        {
            if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                _logger.Warning($"{LogPrefix} The server refused {type}: code={code}.");
            SafeEventInvoker.Invoke(CommandFailed, type, code, message, _logger, "GroupConversationSession.CommandFailed",
                LogCategory.Events);
        }

        private static double MonotonicSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        // The addressee and end events that arrived before their line-started, the room's generation when the first
        // of them came, and when.
        private sealed class ParkedLine
        {
            public ParkedLine(string lineId, double parkedAt, int generation)
            {
                LineId = lineId;
                ParkedAt = parkedAt;
                Generation = generation;
            }

            public string LineId { get; }
            public double ParkedAt { get; }
            public int Generation { get; }
            public long FirstSeq { get; private set; } = long.MaxValue;
            public List<GroupConversationEventPayload> Events { get; } = new(2);
            public string SpeakerMembershipId { get; private set; }

            public void ObserveFloor(long seq, string membershipId)
            {
                SpeakerMembershipId = membershipId;
                if (seq < FirstSeq) FirstSeq = seq;
            }

            public void Add(GroupConversationEventPayload payload)
            {
                Events.Add(payload);
                if (payload.Seq < FirstSeq) FirstSeq = payload.Seq;
            }
        }

        // A run of missing seqs, when the event that exposed it arrived, and that event's type.
        private readonly struct SeqGap
        {
            public SeqGap(long first, long last, double openedAt, string exposedBy)
            {
                First = first;
                Last = last;
                OpenedAt = openedAt;
                ExposedBy = exposedBy;
            }

            public long First { get; }
            public long Last { get; }
            public double OpenedAt { get; }
            public string ExposedBy { get; }
        }
    }
}
