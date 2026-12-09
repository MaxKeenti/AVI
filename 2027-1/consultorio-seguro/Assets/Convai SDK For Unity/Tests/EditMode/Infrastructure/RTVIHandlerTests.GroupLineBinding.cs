using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.GroupConversation.Simulation;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Transcripts;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        // These are deliberately packet tests: protocol completion evidence and transcript tagging do not
        // have the same lifetime. No room-manager field or response-state dictionary is set by this fixture.
        [TestCase("bound", "line-1", 1, Bare)]
        [TestCase("bound", "line-1", 1, WrappedNested)]
        [TestCase("no-reply", null, 0, Bare)]
        [TestCase("no-reply", null, 0, WrappedNested)]
        [TestCase("reply-before-line", null, 1, Bare)]
        [TestCase("reply-before-line", null, 1, WrappedNested)]
        [TestCase("interrupted", "line-1", 1, Bare)]
        [TestCase("interrupted", "line-1", 1, WrappedNested)]
        [TestCase("member-left", "line-1", 0, Bare)]
        [TestCase("member-left", "line-1", 0, WrappedNested)]
        [TestCase("press", null, 0, Bare)]
        [TestCase("press", null, 0, WrappedNested)]
        [TestCase("room-mismatch", "line-1", 1, Bare)]
        [TestCase("room-mismatch", "line-1", 1, WrappedNested)]
        [TestCase("reconnect", "line-2", 2, Bare)]
        [TestCase("reconnect", "line-2", 2, WrappedNested)]
        [TestCase("superseded", null, 1, Bare)]
        [TestCase("superseded", null, 1, WrappedNested)]
        [TestCase("inferred", "line-1", 0, Bare)]
        [TestCase("inferred", "line-1", 0, WrappedNested)]
        [TestCase("duplicate-seq", null, 1, Bare)]
        [TestCase("duplicate-seq", null, 1, WrappedNested)]
        [TestCase("simulator", null, 0, Bare)]
        [TestCase("simulator", null, 0, WrappedNested)]
        public void GroupLinePackets_KeepCompletionEvidenceSeparateFromTranscriptTags(
            string scenario, string expectedLastLine, int expectedCompletions,
            string form)
        {
            RtviTestContext context = CreateRosterContext();
            var delay = new ManualDelay();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            using var trace = new GroupLinePacketTrace(context.EventHub);
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            using var engine = new RoomTranscriptEngine(context.EventHub, context.Logger,
                () => new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc),
                resolveMembership: membershipId =>
                {
                    CharacterRoomMembership seat = context.Registry.CurrentMultiCharacterSession
                        .FindByMembershipId(membershipId);
                    return seat == null ? default : (seat.CharacterId, seat.ParticipantId);
                });
            using var transcripts = new ConvaiTranscripts(engine);
            using IDisposable changes = transcripts.Subscribe(batch => trace.Record("public-transcript", batch));
            using IDisposable finals = transcripts.SubscribeFinalized(change => trace.Record("public-final", change));
            using IDisposable captions = transcripts.SubscribeCaptions(snapshot => trace.Record("public-captions", snapshot));
            using var events = new ConvaiEvents(context.EventHub);
            events.OnCharacterTurnCompleted += e => trace.Record("public-completed", e);
            events.OnCharacterSpeechStateChanged += e => trace.Record("public-character-speech", e);
            events.OnPlayerSpeakingStateChanged += e => trace.Record("public-player-speech", e);
            events.OnSessionStateChanged += e => trace.Record("public-session", e);
            events.OnConnected += () => trace.Record("public-connected", null);
            events.OnDisconnected += () => trace.Record("public-disconnected", null);
            var host = new GameObject("GroupLinePacketTrace");
            host.SetActive(false);
            ConvaiGroupConversation facade = host.AddComponent<ConvaiGroupConversation>();
            facade.LineStarted += e => trace.Record("public-line-started", e);
            facade.LineAddresseeResolved += e => trace.Record("public-line-addressee", e);
            facade.LineEnded += e => trace.Record("public-line-ended", e);
            facade.StateChanged += e => trace.Record("public-state", e);
            facade.PlayerUtteranceResolved += e => trace.Record("public-utterance", e);
            facade.Started += () => trace.Record("public-group-started", null);
            facade.Stopped += () => trace.Record("public-group-stopped", null);
            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            void Watch(GroupConversationSession session)
            {
                session.LineStarted += line => trace.Record("session-line-started", line);
                session.LineAddressee += line => trace.Record("session-line-addressee", line);
                session.LineEnded += line => trace.Record("session-line-ended", line);
                session.StateChanged += state => trace.Record("session-state", state);
                session.PlayerUtterance += utterance => trace.Record("session-utterance", utterance);
                facade.AttachSession(session);
            }
            void Send(ProtocolPacket packet)
            {
                trace.Record("packet", new
                {
                    packet.ParticipantId, packet.IsReliable,
                    Payload = JObject.Parse(Encoding.UTF8.GetString(packet.Payload.ToArray()))
                });
                context.Gateway.ProcessIncoming(packet);
                trace.Record("timeline", engine.CurrentTimeline);
            }
            void Start(string id = "line-1", string member = "membership-a", long seq = 1) =>
                Send(LineStarted(id, member, seq, "participant-b", form));
            void End(string id = "line-1", string member = "membership-a", long seq = 2,
                string status = "completed", string room = "room-1") =>
                Send(RoomEvent(form, "conversation-line-ended", new JObject
                {
                    ["room_session_id"] = room, ["seq"] = seq, ["line_id"] = id,
                    ["membership_id"] = member, ["status"] = status, ["text"] = "Synthetic line."
                }, "participant-b"));
            void Reply()
            {
                Send(CreateInboundPacket("bot-llm-started", "participant-a"));
                Send(ReplyLlmText("Synthetic line.", "participant-a"));
            }
            Watch(group);
            try
            {
                switch (scenario)
                {
                    case "bound":
                    case "interrupted":
                        Start();
                        Reply();
                        End(status: scenario == "interrupted" ? "interrupted" : "completed");
                        delay.Elapse();
                        Assert.That(completions.Single().WasInterrupted, Is.EqualTo(scenario == "interrupted"));
                        break;
                    case "no-reply":
                        Start();
                        End();
                        delay.Elapse();
                        Assert.That(engine.CurrentTimeline.TurnsById, Is.Empty);
                        break;
                    case "reply-before-line":
                        Reply();
                        Start();
                        Send(ReplyLlmText(" Synthetic continuation.", "participant-a"));
                        End();
                        delay.Elapse();
                        break;
                    case "member-left":
                        Start();
                        Reply();
                        context.Registry.CurrentMultiCharacterSession.RemoveMembership("membership-a");
                        End();
                        Assert.That(delay.Pending, Is.Zero, "A removed seat cannot supply protocol end evidence.");
                        delay.Elapse();
                        break;
                    case "press":
                        List<PlayerSpeakingStateChanged> speech = Collect<PlayerSpeakingStateChanged>(context);
                        string pressId = group.BeginPress("membership-a");
                        Send(CreateInboundPacket("user-started-speaking", "participant-a"));
                        group.EndPress();
                        Send(RoomEvent(form, "player-utterance", new JObject
                        {
                            ["room_session_id"] = "room-1", ["seq"] = 1, ["generation"] = 1,
                            ["press_id"] = pressId, ["mode"] = "none", ["reason"] = "empty-transcript",
                            ["transcript"] = "Synthetic player line."
                        }, "participant-b"));
                        Assert.That(group.IsPressWindowOpen(), Is.False);
                        Assert.That(speech.Select(change => change.IsSpeaking), Is.EqualTo(new[] { true, false }),
                            "Resolving the press must end the player's speech as well as close the session window.");
                        break;
                    case "room-mismatch":
                        Start();
                        Reply();
                        End(room: "other-room");
                        Assert.That(delay.Pending, Is.Zero, "Another room cannot arm the completion grace.");
                        End();
                        delay.Elapse();
                        break;
                    case "reconnect":
                        Start();
                        context.Transport.RaiseStateChanged(TransportState.Disconnected);
                        context.EventHub.Publish(SessionStateChanged.Create(
                            SessionState.Connected, SessionState.Disconnected, "session-1"));
                        context.EventHub.Publish(SessionStateChanged.Create(
                            SessionState.Connecting, SessionState.Connected, "session-2"));
                        // Probe both disconnect resets before disposing the old session: its line-ended
                        // notification would otherwise clear the pending transcript line for us.
                        Reply();
                        Assert.That(engine.CurrentTimeline.TurnsById.Values.Single().ConversationLineId, Is.Empty,
                            "The unclaimed line from before disconnect must not tag the new reply.");
                        End();
                        Assert.That(delay.Pending, Is.Zero,
                            "The old line must not bind the new reply or arm its completion grace.");
                        delay.Elapse();
                        Assert.That(completions, Is.Empty);
                        group.Dispose();
                        group = CreateClockedGroupSession(context, () => now);
                        Watch(group);
                        Start("line-2", seq: 3);
                        Reply();
                        End("line-2", seq: 4);
                        delay.Elapse();
                        break;
                    case "superseded":
                        Start();
                        Start("line-2", "membership-b", 2);
                        Reply();
                        End(seq: 3);
                        delay.Elapse();
                        Assert.That(completions.Single().IsSynthesized, Is.True,
                            "Protocol evidence survives another member taking the floor; transcript pending does not.");
                        break;
                    case "inferred":
                        Send(RoomEvent(form, "conversation-state", new JObject
                        {
                            ["room_session_id"] = "room-1", ["seq"] = 1, ["generation"] = 1,
                            ["state"] = "running", ["floor"] = new JObject
                                { ["line_id"] = "line-1", ["membership_id"] = "membership-a" }
                        }, "participant-b"));
                        now += GroupConversationSession.LineStartGraceSeconds;
                        group.Tick();
                        Reply();
                        End();
                        Assert.That(delay.Pending, Is.Zero, "An inferred transcript line is not a wire start.");
                        delay.Elapse();
                        break;
                    case "duplicate-seq":
                        Start("line-0", "membership-b");
                        Start();
                        Reply();
                        End();
                        delay.Elapse();
                        break;
                    case "simulator":
                        var server = new SimulatedGroupConversationServer("room-1",
                            new[] { ("membership-a", "Synthetic A"), ("membership-b", "Synthetic B") },
                            new GroupConversationConnectRequest
                            {
                                Scene = new GroupConversationScene
                                {
                                    Topics = new List<GroupConversationTopic>
                                    {
                                        new() { Id = "topic-1", Text = "Synthetic topic.", StarterCharacterId = "membership-a" }
                                    }
                                }
                            }, e => context.EventHub.Publish(e), () => now);
                        server.Receive(new RTVIClientReady());
                        server.Receive(new RTVISpatialUpdate("room-1", new SpatialSnapshot(null, new[]
                        {
                            new SpatialCharacter("membership-a", 2f, 1f, true),
                            new SpatialCharacter("membership-b", 2f, 1f, true)
                        }), 1));
                        Assert.That(group.LatestLine, Is.Not.Null, "The real simulated server must emit a line.");
                        expectedLastLine = group.LatestLine.LineId;
                        Reply();
                        End(expectedLastLine, seq: 20);
                        Assert.That(delay.Pending, Is.Zero, "Simulator hub events do not enter protocol line observation.");
                        delay.Elapse();
                        break;
                }

                TranscriptTurnSnapshot last = engine.CurrentTimeline.TurnsById.Values
                    .Where(turn => turn.Participant.Kind == TranscriptParticipantKind.Character)
                    .OrderBy(turn => turn.RoomSequence).LastOrDefault();
                Assert.That(last?.ConversationLineId ?? string.Empty, Is.EqualTo(expectedLastLine ?? string.Empty));
                Assert.That(completions.Count, Is.EqualTo(expectedCompletions));
                trace.Record("final-timeline", engine.CurrentTimeline);
                trace.Record("completion-waits", delay.Requested);
                trace.Record("logs", context.Logger.Entries.Select(entry => new
                {
                    entry.Level, entry.Category, entry.Source, entry.Message, entry.Context,
                    Exception = entry.Exception?.GetType().Name
                }));
                trace.Record("global-logs", sink.Entries.Select(entry => new
                    { entry.Level, entry.Category, entry.Source, entry.Message, entry.Context }));
                trace.Write(scenario + "/" + form);
            }
            finally
            {
                group.Dispose();
                facade.AttachSession(null);
                UnityEngine.Object.DestroyImmediate(host);
                ConvaiLogger.UnregisterSink(sink);
                context.Handler.DetachFromTransport();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GroupUtterance_AppliesSpeechRepairAfterPlayerUtteranceListenersHaveRun(bool replaceSession)
        {
            RtviTestContext context = CreateRosterContext();
            GroupConversationSession group = CreateClockedGroupSession(context, () => 100d);
            GroupConversationSession replacement = null;
            try
            {
                List<PlayerSpeakingStateChanged> speech = Collect<PlayerSpeakingStateChanged>(context);
                string pressId = group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                int speechChangesInsideListener = -1;
                group.PlayerUtterance += _ =>
                {
                    speechChangesInsideListener = speech.Count;
                    if (replaceSession)
                        replacement = CreateClockedGroupSession(context, () => 100d);
                    (replacement ?? group).BeginPress("membership-a");
                };
                context.Gateway.ProcessIncoming(PlayerUtteranceFor(pressId));

                Assert.That(speechChangesInsideListener, Is.EqualTo(1),
                    "Speech repair must wait until the session's PlayerUtterance listeners finish.");
                Assert.That(speech.Count, Is.EqualTo(1), "The listener opened a new press window.");
                GroupConversationSession current = replacement ?? group;
                Assert.That(context.Handler.GroupConversationGate, Is.SameAs(current));
                Assert.That(current.IsNewestPress(pressId), Is.False);
                Assert.That(current.IsPressWindowOpen(), Is.True);
                if (replaceSession)
                {
                    // Keep the old gate live until cleanup: capturing it before dispatch would end speech.
                    Assert.That(group.IsNewestPress(pressId), Is.True);
                    Assert.That(group.IsPressWindowOpen(), Is.False);
                }
            }
            finally
            {
                replacement?.Dispose();
                group.Dispose();
                context.Handler.DetachFromTransport();
            }
        }

        // Subscribe before the session/transcript consumers, so nested delivery is recorded in order. Recording
        // every domain event type also catches a newly introduced event, not just the ones expected by the test.
        private sealed class GroupLinePacketTrace : IDisposable
        {
            private readonly EventHub _hub;
            private readonly List<SubscriptionToken> _tokens = new();
            private readonly JArray _events = new();

            internal GroupLinePacketTrace(EventHub hub)
            {
                _hub = hub;
                IEnumerable<Type> events = typeof(GroupConversationEventReceived).Assembly.GetTypes()
                    .Where(type => type.IsValueType && !type.IsEnum &&
                                   type.Namespace?.StartsWith("Convai.Domain.DomainEvents.") == true)
                    .Concat(new[] { typeof(GroupLineStarted), typeof(GroupLineEnded), typeof(GroupPressUtterance) });
                foreach (Type type in events)
                    GetType().GetMethod(nameof(Watch), BindingFlags.Instance | BindingFlags.NonPublic)
                        .MakeGenericMethod(type).Invoke(this, null);
            }

            private void Watch<T>() => _tokens.Add(_hub.Subscribe<T>(e => Record("hub:" + typeof(T).Name, e)));

            internal void Record(string kind, object value) => _events.Add(new JObject
                { ["kind"] = kind, ["value"] = value == null ? JValue.CreateNull() : JToken.FromObject(value) });

            internal void Write(string scenario)
            {
                // Absolute clocks and generated identities differ between runs. Preserve identity equality and
                // order by assigning one stable label per generated value, including its occurrences in log text.
                foreach (JProperty property in _events.Descendants().OfType<JProperty>().ToArray())
                    if (property.Value.Type == JTokenType.Date) property.Remove();
                var ids = new Dictionary<string, string>(StringComparer.Ordinal);
                string json = Regex.Replace(_events.ToString(Formatting.None),
                    @"character-response-\d+|\b[0-9a-f]{32}\b|\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b",
                    match => ids.TryGetValue(match.Value, out string id) ? id : ids[match.Value] = "generated-" + ids.Count);
                TestContext.Out.WriteLine("GROUP_LINE_TRACE " + new JObject
                    { ["scenario"] = scenario, ["events"] = JToken.Parse(json) }.ToString(Formatting.None));
            }

            public void Dispose()
            {
                foreach (SubscriptionToken token in _tokens) _hub.Unsubscribe(token);
            }
        }
    }
}
