#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Protocol.Messages;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.GroupConversation.Simulation
{
    /// <summary>
    ///     A stand-in for the server side of a group conversation (contract v0.1), so a scene can be rehearsed with
    ///     no backend. It reads the commands a session sends and answers with the room events the server would send.
    /// </summary>
    /// <remarks>
    ///     <para>Its rules are deliberately simple; the real server owns the real ones.</para>
    ///     <list type="bullet">
    ///         <item>
    ///             The conversation runs once the nearest member is within the hearing range (10 m) and at least two
    ///             members are within the group radius (4 m) of the anchor. Beyond the hearing range plus the pause
    ///             hysteresis (12 m) it goes idle, after the current line.
    ///         </item>
    ///         <item>
    ///             A line lasts 0.06 s per character of its text, up to the line timeout (20 s), with 0.8 s between
    ///             lines. Speakers rotate in roster order from the topic's starter, else the member closest to the
    ///             player. Every third line is addressed to the next member, who answers it.
    ///         </item>
    ///         <item>
    ///             A press bumps the generation, interrupts the line and holds the floor. Its release goes to the
    ///             member the player looked at for the dwell threshold (<c>tagged</c>, <c>gaze</c>), else to the
    ///             closest (<c>open</c>, <c>default</c>), who answers.
    ///         </item>
    ///         <item>
    ///             An activity marks its member busy. Busy members and members outside the group radius do not
    ///             volunteer. An activity finished with delivery <c>tell</c> is reported at the next free moment.
    ///         </item>
    ///         <item>After six lines on a topic the conversation lulls; the next topic opens after the lull.</item>
    ///         <item>
    ///             <c>conversation-control</c> is honoured, and a <c>scene-event</c> with <c>volunteer</c> gets one
    ///             reaction.
    ///         </item>
    ///     </list>
    ///     <para>
    ///         Settings come from the connect request's overrides, else the contract defaults (§8). Lines carry canned
    ///         text built from the topic and the speaker's name; nothing the player says is heard.
    ///     </para>
    /// </remarks>
    internal sealed class SimulatedGroupConversationServer
    {
        internal const double SecondsPerCharacter = 0.06d;
        internal const double GapSeconds = 0.8d;
        internal const int LinesPerTopic = 6;
        private const string ParticipantId = "simulator";

        private readonly string _roomSessionId;
        private readonly IReadOnlyList<(string MembershipId, string Name)> _members;
        private readonly IReadOnlyList<GroupConversationTopic> _topics;
        private readonly Action<GroupConversationEventReceived> _emit;
        private readonly Action<ServerCommandResultReceived> _answer;
        private readonly Func<double> _clock;
        private readonly float _hearingRangeM;
        private readonly float _pauseHysteresisM;
        private readonly float _groupRadiusM;
        private readonly float _gazeDwellThreshold;
        private readonly double _lullSeconds;
        private readonly double _lineTimeoutSeconds;

        private readonly Dictionary<string, (float ToPlayer, float ToGroup)> _spatial = new(StringComparer.Ordinal);
        private readonly List<(string MembershipId, string Description)> _busy = new();

        // Lines that must be spoken before anyone volunteers, in order.
        private readonly List<PlannedLine> _due = new();

        // Room events held back by DelayTicks, with the ticks each still waits.
        private readonly List<(GroupConversationEventReceived Event, int TicksLeft)> _delayed = new();

        private GroupConversationState _state;
        private bool _stateChanged;
        private bool _clientReady;
        private bool _hasSpatial;
        private bool _playerInRange;
        private bool _inRange;
        private bool _pausedByControl;
        private bool _lulling;
        private long _seq;
        private int _generation;
        private ConversationTopicPayload _topic;
        private GroupConversationTopic _nextTopic;
        private int _topicIndex = -1;
        private int _linesInTopic;
        private int _lineCount;
        private string _floorLineId;
        private string _floorMembershipId;
        private string _floorText;
        private string _lastSpeaker;
        private string _pressId;
        private double _lineEndsAt;
        private double _nextLineAt;
        private double _lullEndsAt;

        /// <param name="members">The seated members in roster order, with the names their lines use.</param>
        /// <param name="request">Supplies the topics and the setting overrides; null keeps the defaults.</param>
        /// <param name="emit">Receives every room event, in order unless <see cref="DelayTicks" /> holds some back.</param>
        /// <param name="clock">Seconds; drives line lengths, gaps and the lull.</param>
        internal SimulatedGroupConversationServer(string roomSessionId,
            IReadOnlyList<(string MembershipId, string Name)> members, GroupConversationConnectRequest request,
            Action<GroupConversationEventReceived> emit, Func<double> clock,
            Action<ServerCommandResultReceived> answer = null)
        {
            _roomSessionId = roomSessionId ?? string.Empty;
            _members = members ?? throw new ArgumentNullException(nameof(members));
            _emit = emit ?? throw new ArgumentNullException(nameof(emit));
            _answer = answer;
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _topics = (IReadOnlyList<GroupConversationTopic>)request?.Scene?.Topics ??
                      Array.Empty<GroupConversationTopic>();
            _hearingRangeM = request?.Spatial?.HearingRangeM ?? 10f;
            _pauseHysteresisM = request?.Spatial?.PauseHysteresisM ?? 2f;
            _groupRadiusM = request?.Spatial?.GroupRadiusM ?? 4f;
            _gazeDwellThreshold = request?.Spatial?.GazeDwellThreshold ?? 0.6f;
            _lullSeconds = request?.Timing?.LullSeconds ?? 30f;
            _lineTimeoutSeconds = request?.Timing?.LineTimeoutSeconds ?? 20f;
            QueueNextAuthoredTopic();
        }

        /// <summary>
        ///     Drops a room event when it returns true, as a lossy transport does. The event still takes its seq, so the
        ///     session sees the gap.
        /// </summary>
        internal Func<GroupConversationEventPayload, bool> DropFilter { get; set; }

        /// <summary>
        ///     Holds a room event back for the returned number of ticks (each <see cref="Receive" /> runs one), so
        ///     later events overtake it, as when it is relayed through a slower participant. 0 sends it at once.
        /// </summary>
        internal Func<GroupConversationEventPayload, int> DelayTicks { get; set; }

        // The conversation never starts before client-ready and the first spatial-update (contract §2.1).
        private bool IsLive => _clientReady && _hasSpatial;

        /// <summary>Applies one command the session sent, then advances the conversation.</summary>
        internal void Receive(RTVISendMessageBase message)
        {
            if (message == null) return;

            bool tracked = message.Type is GroupConversationMessageTypes.ConversationControl or
                GroupConversationMessageTypes.SceneEvent;
            if (tracked && !_clientReady)
            {
                Answer(message, false);
                return;
            }

            // Read the wire form, so the simulation sees exactly what the server would.
            JObject data = message.Data as JObject ??
                           (message.Data != null ? JObject.FromObject(message.Data) : new JObject());
            switch (message.Type)
            {
                case GroupConversationMessageTypes.ClientReady:
                    _clientReady = true;
                    break;
                case GroupConversationMessageTypes.SpatialUpdate:
                    ApplySpatial(data);
                    break;
                case GroupConversationMessageTypes.PlayerSpeechStart:
                    BeginPress(data.Value<string>("press_id"));
                    break;
                case GroupConversationMessageTypes.PlayerSpeechEnd:
                    EndPress(data);
                    break;
                case GroupConversationMessageTypes.CharacterEvent:
                    ApplyCharacterEvent(data);
                    break;
                case GroupConversationMessageTypes.SceneEvent:
                    ApplySceneEvent(data);
                    break;
                case GroupConversationMessageTypes.ConversationControl:
                    ApplyControl(data);
                    break;
            }

            Tick();
            if (tracked) Answer(message, true);
        }

        private void Answer(RTVISendMessageBase message, bool succeeded) =>
            _answer?.Invoke(ServerCommandResultReceived.Create(message.Type, succeeded ? "success" : "error", "",
                new JObject
                {
                    ["command_id"] = message.Id, ["ok"] = succeeded,
                    ["code"] = succeeded ? null : "conversation_not_running"
                }, "", ParticipantId));

        /// <summary>Ends lines, starts the next ones and ends lulls as the clock passes them. Call every frame.</summary>
        internal void Tick()
        {
            ReleaseDelayed();
            if (!IsLive) return;

            if (_state == GroupConversationState.Unknown) SetState(GroupConversationState.Idle);
            Advance(_clock());
            FlushState();
        }

        // Sends conversation-state if anything in it changed since the last one.
        private void FlushState()
        {
            if (!_stateChanged) return;

            _stateChanged = false;
            var busy = new List<ConversationBusyPayload>(_busy.Count);
            foreach ((string membershipId, string description) in _busy)
                busy.Add(new ConversationBusyPayload { MembershipId = membershipId, Description = description });
            Emit(GroupConversationMessageTypes.ConversationState, new ConversationStatePayload
            {
                ContractVersion = "0.1",
                Generation = _generation,
                State = ToWire(_state),
                Topic = _topic,
                Floor = _floorLineId != null
                    ? new ConversationFloorPayload { LineId = _floorLineId, MembershipId = _floorMembershipId }
                    : null,
                Busy = busy,
                Player = new ConversationPlayerPayload { InRange = _playerInRange }
            });
        }

        private void Advance(double now)
        {
            if (_floorLineId != null)
            {
                if (now < _lineEndsAt) return;

                EndLine("completed");
                _nextLineAt = now + GapSeconds;
                bool topicDone = _linesInTopic >= LinesPerTopic && _due.Count == 0 && _nextTopic == null;
                if (topicDone) StartLull(now);
            }

            // The player holds the floor from press to release.
            if (_pressId != null) return;

            if (!_inRange || _pausedByControl)
            {
                SetState(_pausedByControl ? GroupConversationState.Paused : GroupConversationState.Idle);
                return;
            }

            if (_state is GroupConversationState.Idle or GroupConversationState.Paused)
            {
                SetState(GroupConversationState.Running);
                _nextLineAt = now;
            }

            if (now < _nextLineAt) return;

            // A lull outlasts a walk away, a pause or a press nobody answers; only an owed line or a new topic cuts it.
            if (_lulling && _due.Count == 0 && _nextTopic == null)
            {
                SetState(GroupConversationState.Lull);
                if (now < _lullEndsAt) return;

                _linesInTopic = 0;
                QueueNextAuthoredTopic();
            }

            StartNextLine(now);
        }

        private void StartNextLine(double now)
        {
            PlannedLine line;
            if (_due.Count > 0)
            {
                line = _due[0];
                _due.RemoveAt(0);
            }
            else if (_nextTopic != null)
            {
                line = OpenTopic();
            }
            else if (TryPickVolunteer(out string volunteer))
            {
                line = new PlannedLine(volunteer, "volunteered");
            }
            else
            {
                StartLull(now);
                return;
            }

            _lulling = false;
            _lineCount++;
            _floorLineId = Guid.NewGuid().ToString();
            _floorMembershipId = line.Speaker;
            _floorText = line.Text ?? Filler(line.Speaker, line.Reason);
            // The server ends every line within the line timeout; the contract names no status for that, so it completes.
            _lineEndsAt = now + Math.Min(SecondsPerCharacter * _floorText.Length, _lineTimeoutSeconds);
            SetState(GroupConversationState.Running);
            _stateChanged = true;
            FlushState();
            Emit(GroupConversationMessageTypes.ConversationLineStarted, new ConversationLineStartedPayload
            {
                Generation = _generation,
                LineId = _floorLineId,
                MembershipId = line.Speaker,
                Reason = line.Reason,
                InReplyTo = line.ReplyTo
            });

            var addressee = new ConversationAddresseePayload { Kind = "everyone" };
            if (line.Reason == "addressed")
            {
                addressee.Kind = "player";
            }
            // A topic's last line goes to everyone, so no answer holds up the lull.
            else if (_lineCount % 3 == 0 && _linesInTopic + 1 < LinesPerTopic)
            {
                string next = NextInRoster(line.Speaker);
                addressee.Kind = "character";
                addressee.MembershipId = next;
                _due.Insert(0, new PlannedLine(next, "handoff",
                    new ConversationReplyRefPayload { Kind = "line", LineId = _floorLineId }));
            }

            Emit(GroupConversationMessageTypes.ConversationLineAddressee,
                new ConversationLineAddresseePayload { LineId = _floorLineId, Addressee = addressee });
        }

        private void StartLull(double now)
        {
            SetState(GroupConversationState.Lull);
            _lulling = true;
            _lullEndsAt = now + _lullSeconds;
        }

        private PlannedLine OpenTopic()
        {
            GroupConversationTopic topic = _nextTopic;
            _nextTopic = null;
            _topic = new ConversationTopicPayload { Id = topic.Id, Text = topic.Text };
            _linesInTopic = 0;
            string starter = IsMember(topic.StarterCharacterId) ? topic.StarterCharacterId : Closest();
            return new PlannedLine(starter, "topic");
        }

        private void EndLine(string status)
        {
            Emit(GroupConversationMessageTypes.ConversationLineEnded, new ConversationLineEndedPayload
            {
                LineId = _floorLineId,
                MembershipId = _floorMembershipId,
                Status = status,
                Text = _floorText
            });
            _lastSpeaker = _floorMembershipId;
            _floorLineId = null;
            _floorMembershipId = null;
            _floorText = null;
            _linesInTopic++;
            _stateChanged = true;
        }

        private void BeginPress(string pressId)
        {
            if (!IsLive || string.IsNullOrEmpty(pressId)) return;

            _pressId = pressId;
            _generation++;
            if (_floorLineId != null) EndLine("interrupted");
            // A press drops every pending invitation (contract §2.3); action reports still wait their turn.
            _due.RemoveAll(line => line.Reason is "handoff" or "addressed");
            SetState(GroupConversationState.PlayerTurn);
            _stateChanged = true;
        }

        private void EndPress(JObject data)
        {
            string pressId = data.Value<string>("press_id");
            if (_pressId == null || pressId != _pressId) return;

            _pressId = null;
            string looked = null;
            float lookedRatio = 0f;
            if (data["gaze_dwell"] is JArray dwell)
                foreach (JToken entry in dwell)
                {
                    float ratio = entry.Value<float>("ratio");
                    if (ratio <= lookedRatio) continue;
                    looked = entry.Value<string>("membership_id");
                    lookedRatio = ratio;
                }

            var utterance = new PlayerUtterancePayload
            {
                Generation = _generation,
                PressId = pressId,
                AddressedMembershipIds = new List<string>(),
                Queue = new List<string>()
            };
            if (data.Value<int>("held_ms") <= 0)
            {
                // An aborted press never captured anything, so the server times it out.
                utterance.Transcript = "";
                utterance.Mode = "none";
                utterance.Reason = "empty-transcript";
            }
            else if (!_inRange)
            {
                // Nobody would hear it, so nobody answers; a reply must not wait for the player's return.
                utterance.Transcript = "(simulated speech)";
                utterance.Mode = "none";
                utterance.Reason = "nobody-in-range";
            }
            else if (lookedRatio >= _gazeDwellThreshold && IsMember(looked))
            {
                utterance.Transcript = "(simulated speech)";
                utterance.Mode = "tagged";
                utterance.Reason = "gaze";
                utterance.AddressedMembershipIds.Add(looked);
                utterance.Queue.Add(looked);
            }
            else
            {
                utterance.Transcript = "(simulated speech)";
                utterance.Mode = "open";
                utterance.Reason = "default";
                utterance.Queue.Add(Closest());
            }

            Emit(GroupConversationMessageTypes.PlayerUtterance, utterance);
            if (utterance.Queue.Count > 0)
                _due.Insert(0, new PlannedLine(utterance.Queue[0], "addressed",
                    new ConversationReplyRefPayload { Kind = "player", PressId = pressId }));
            _nextLineAt = _clock() + GapSeconds;
        }

        private void ApplySpatial(JObject data)
        {
            if (data["characters"] is JArray characters)
                foreach (JToken character in characters)
                {
                    string membershipId = character.Value<string>("membership_id");
                    if (membershipId == null) continue;
                    _spatial[membershipId] = (character.Value<float>("distance_to_player_m"),
                        character.Value<float>("distance_to_group_m"));
                }

            _hasSpatial = true;
            float nearest = NearestDistanceToPlayer();
            bool playerInRange = nearest <= _hearingRangeM ||
                                 (_playerInRange && nearest <= _hearingRangeM + _pauseHysteresisM);
            if (playerInRange != _playerInRange)
            {
                _playerInRange = playerInRange;
                _stateChanged = true;
            }

            if (!_inRange)
            {
                int inGroup = 0;
                foreach ((float ToPlayer, float ToGroup) spatial in _spatial.Values)
                    if (spatial.ToGroup <= _groupRadiusM)
                        inGroup++;
                _inRange = nearest <= _hearingRangeM && inGroup >= 2;
            }
            else if (!_playerInRange)
            {
                _inRange = false;
            }
        }

        private void ApplyCharacterEvent(JObject data)
        {
            string membershipId = data.Value<string>("membership_id");
            if (!IsMember(membershipId)) return;

            _busy.RemoveAll(entry => entry.MembershipId == membershipId);
            _stateChanged = true;
            switch (data.Value<string>("kind"))
            {
                case CharacterEventPayload.ActivityStarted:
                    _busy.Add((membershipId, data.Value<string>("description")));
                    break;
                case CharacterEventPayload.ActivityFinished when data.Value<string>("delivery") == "tell":
                    string answer = data.Value<string>("answer");
                    string name = NameOf(membershipId);
                    _due.Add(new PlannedLine(membershipId, "report", null,
                        string.IsNullOrEmpty(answer) ? $"{name} reporting back." : $"{name} reporting back: {answer}"));
                    break;
            }
        }

        private void ApplySceneEvent(JObject data)
        {
            if (data.Value<string>("reaction") != "volunteer") return;

            // The closest of the audience reacts; "all" is everyone.
            string reactor = null;
            float best = float.MaxValue;
            JArray audience = data["audience"] as JArray;
            foreach ((string MembershipId, string Name) member in _members)
            {
                if (audience != null && !Contains(audience, member.MembershipId)) continue;
                float distance = _spatial.TryGetValue(member.MembershipId, out (float ToPlayer, float ToGroup) spatial)
                    ? spatial.ToPlayer
                    : float.MaxValue;
                if (reactor != null && distance >= best) continue;
                reactor = member.MembershipId;
                best = distance;
            }

            if (reactor != null)
                _due.Add(new PlannedLine(reactor, "scene-event", null, $"{NameOf(reactor)} reacting to what happened."));
        }

        private void ApplyControl(JObject data)
        {
            switch (data.Value<string>("action"))
            {
                case "pause":
                    _pausedByControl = true;
                    break;
                case "resume":
                    _pausedByControl = false;
                    break;
                case "next-topic":
                    QueueNextAuthoredTopic();
                    break;
                case "set-topic" when data["topic"] is JObject topic:
                    _nextTopic = new GroupConversationTopic
                    {
                        Id = topic.Value<string>("id") ?? string.Empty,
                        Text = topic.Value<string>("text") ?? string.Empty,
                        StarterCharacterId = topic.Value<string>("starter_character_id")
                    };
                    break;
            }
        }

        private void QueueNextAuthoredTopic()
        {
            if (_topics.Count == 0) return;

            _topicIndex = (_topicIndex + 1) % _topics.Count;
            _nextTopic = _topics[_topicIndex];
        }

        // The next member after the last speaker, in roster order, who is neither busy nor away from the group.
        private bool TryPickVolunteer(out string volunteer)
        {
            int start = IndexOf(_lastSpeaker);
            for (int step = 1; step <= _members.Count; step++)
            {
                string candidate = _members[(start + step) % _members.Count].MembershipId;
                if (candidate == _lastSpeaker || _busy.Exists(entry => entry.MembershipId == candidate)) continue;
                if (_spatial.TryGetValue(candidate, out (float ToPlayer, float ToGroup) spatial) &&
                    spatial.ToGroup > _groupRadiusM) continue;

                volunteer = candidate;
                return true;
            }

            volunteer = null;
            return false;
        }

        private string NextInRoster(string membershipId) =>
            _members[(IndexOf(membershipId) + 1) % _members.Count].MembershipId;

        private string Closest()
        {
            string closest = _members[0].MembershipId;
            float best = float.MaxValue;
            foreach ((string MembershipId, string Name) member in _members)
                if (_spatial.TryGetValue(member.MembershipId, out (float ToPlayer, float ToGroup) spatial) &&
                    spatial.ToPlayer < best)
                {
                    closest = member.MembershipId;
                    best = spatial.ToPlayer;
                }

            return closest;
        }

        private float NearestDistanceToPlayer()
        {
            float nearest = float.MaxValue;
            foreach ((float ToPlayer, float ToGroup) spatial in _spatial.Values)
                nearest = Math.Min(nearest, spatial.ToPlayer);
            return nearest;
        }

        private string Filler(string speaker, string reason)
        {
            string name = NameOf(speaker);
            string topic = _topic?.Text ?? "all this";
            return reason switch
            {
                "topic" => $"{name} opening the topic: {topic}",
                "addressed" => $"{name} answering the player about {topic}",
                "handoff" => $"{name} answering that, on {topic}",
                _ => $"{name} adding a thought on {topic}"
            };
        }

        private void SetState(GroupConversationState state)
        {
            if (_state == state) return;

            _state = state;
            _stateChanged = true;
        }

        private void Emit(string type, GroupConversationEventPayload payload)
        {
            payload.RoomSessionId = _roomSessionId;
            payload.Seq = ++_seq;
            if (DropFilter?.Invoke(payload) == true) return;

            var evt = GroupConversationEventReceived.Create(type, payload.Seq, _roomSessionId, ParticipantId, payload);
            int delay = DelayTicks?.Invoke(payload) ?? 0;
            if (delay > 0) _delayed.Add((evt, delay));
            else _emit(evt);
        }

        // Sends the held events whose delay has run out, in the order they were held.
        private void ReleaseDelayed()
        {
            for (int i = 0; i < _delayed.Count;)
            {
                (GroupConversationEventReceived evt, int ticksLeft) = _delayed[i];
                if (ticksLeft > 1)
                {
                    _delayed[i++] = (evt, ticksLeft - 1);
                    continue;
                }

                _delayed.RemoveAt(i);
                _emit(evt);
            }
        }

        private bool IsMember(string membershipId) => membershipId != null && IndexOf(membershipId) >= 0;

        private int IndexOf(string membershipId)
        {
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].MembershipId == membershipId)
                    return i;

            return -1;
        }

        private string NameOf(string membershipId)
        {
            int index = IndexOf(membershipId);
            return index >= 0 ? _members[index].Name : membershipId;
        }

        private static bool Contains(JArray values, string value)
        {
            foreach (JToken token in values)
                if (token.Type == JTokenType.String && (string)token == value)
                    return true;

            return false;
        }

        private static string ToWire(GroupConversationState state) => state switch
        {
            GroupConversationState.Idle => "idle",
            GroupConversationState.Running => "running",
            GroupConversationState.PlayerTurn => "player_turn",
            GroupConversationState.WaitingForPlayer => "waiting_for_player",
            GroupConversationState.Lull => "lull",
            GroupConversationState.Paused => "paused",
            _ => null
        };

        private sealed class PlannedLine
        {
            public PlannedLine(string speaker, string reason, ConversationReplyRefPayload replyTo = null,
                string text = null)
            {
                Speaker = speaker;
                Reason = reason;
                ReplyTo = replyTo;
                Text = text;
            }

            public string Speaker { get; }
            public string Reason { get; }
            public ConversationReplyRefPayload ReplyTo { get; }

            /// <summary>Null for canned filler built when the line starts, from the topic it opens in.</summary>
            public string Text { get; }
        }
    }
}
#endif
