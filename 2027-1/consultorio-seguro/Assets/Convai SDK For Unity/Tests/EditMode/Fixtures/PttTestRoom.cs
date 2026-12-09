using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>A real room press session with a controllable capture and an in-process server.</summary>
    internal sealed class PttTestRoom
    {
        internal const string ParticipantId = "participant-1";
        private readonly ConvaiRoomManager _room;
        private readonly ProtocolGateway _gateway;
        private readonly IEventHub _events;
        private readonly string _characterId;
        private Func<string, string, CancellationToken, Task<PttCommitResult>> _commit;
        private Func<int, CancellationToken, Task> _delay;
        internal RoomPushToTalk Module { get; }
        internal RecordingRoomPttHost Host { get; }
        internal PttState State => Module.PttState;
        internal string Error => Module.PttError;
        internal string TurnId => Module.AnswerTurnId;
        internal bool IsBusy => Module.HasPendingPttRelease;

        private PttTestRoom(ConvaiRoomManager room, string characterId, IEventHub events,
            TurnTakingOptions options)
        {
            _room = room;
            _characterId = characterId;
            _events = events ?? new FakeEventHub();
            var registry = new MockAgentRegistry();
            registry.RegisterCharacter(new TestCharacterAgent(characterId, "Character"));
            registry.SetParticipantId(characterId, ParticipantId);
            _gateway = new ProtocolGateway();
            var transport = new MockRealtimeTransport
            {
                Room = new TestRoomFacade("room", new TestRemoteParticipant(ParticipantId, "agent-1")),
                Send = SendAsync
            };
            var handler = new RTVIHandler(_gateway, transport, registry, new Player(),
                new RecordingUnityScheduler(), new TestLogger(), _events);
            room.BindConnection(new TestRoomController(handler));
            if (options != null) Apply(room, options);
            Host = new RecordingRoomPttHost(room, _events);
            Module = room.ComposePushToTalk(Host, (ms, ct) => _delay(ms, ct));
            Reset();
        }

        internal static PttTestRoom Connect(ConvaiRoomManager room, TurnTakingOptions options,
            string characterId = "character-1", IEventHub events = null) =>
            new(room, characterId, events, options);

        internal static void Apply(ConvaiRoomManager room, TurnTakingOptions options) =>
            room.SetCurrentResolvedTurnTakingOptions(TurnTakingOptionsResolver.ResolveFromSource(options));

        /// <summary>Sets the server response and clock for the next press, through the production module.</summary>
        internal PttTestRoom Reset(Func<string, string, CancellationToken, Task<PttCommitResult>> commit = null,
            Func<int, CancellationToken, Task> delay = null)
        {
            _commit = commit ?? ((id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));
            _delay = delay ?? ((ms, ct) => Task.Delay(Timeout.Infinite, ct));
            Module.ResetPttSession();
            // Prepare subscriptions before a controller subscribes, just as the old fixture's ready session did.
            // The deliberately unresolved character cannot open capture or send a command.
            Module.BeginPttCapture("unbound-fixture-character");
            return this;
        }

        internal bool Press() => Module.BeginPttCapture(_characterId);
        internal Task<PttCommitResult> ReleaseAsync() => Module.ReleasePttCaptureAsync();
        internal void ObserveOutcome(string participantId, string outcome)
        {
            switch (outcome)
            {
                case "llm_no_response":
                    _events.Publish(LlmNoResponseReceived.Create(_characterId, participantId, "abstain"));
                    break;
                case "moderation_flagged":
                    _events.Publish(ModerationResponseReceived.Create(true, "player input", "flagged", _characterId, participantId));
                    break;
                case "session_error":
                    _events.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline down", participantId: participantId));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(outcome));
            }
        }

        private async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            JObject message = JObject.Parse(Encoding.UTF8.GetString(payload.Span));
            if (message.Value<string>("type") != "force-user-stopped-speaking") return;
            string id = message.Value<string>("id");
            PttCommitResult result = await _commit(id, ParticipantId, ct);
            var answer = new JObject
            {
                ["type"] = "server-message",
                ["data"] = new JObject
                {
                    ["type"] = "server-response", ["event_type"] = "force-user-stopped-speaking",
                    ["status"] = result.Status == PttCommitStatus.Failed ? "failed" : "success",
                    ["extras"] = new JObject
                    {
                        ["stop_id"] = result.ReleaseId, ["status"] = result.Status.ToString().ToLowerInvariant(),
                        ["reason"] = result.Reason, ["response_id"] = result.ResponseId, ["reconnect_required"] = result.ReconnectRequired
                    }
                }
            };
            _gateway.ProcessIncoming(new ProtocolPacket(Encoding.UTF8.GetBytes(answer.ToString()), ParticipantId, true));
        }

        private sealed class Player : IPlayerSession
        {
            public string PlayerId => "player-1";
            public string PlayerName => "Player";
        }
    }
}
