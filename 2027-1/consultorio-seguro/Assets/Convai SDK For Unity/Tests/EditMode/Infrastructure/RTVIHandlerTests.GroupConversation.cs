using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Group conversation room events as core-service sends them in a two-character roster room: bare, or as a
    ///     server-message, with their fields in data either way. Any character's actor may relay one.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        private const string Bare = "bare";
        private const string WrappedNested = "wrapped-nested";

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void ConversationState_PublishesOneTypedEvent(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-state", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 57, ["contract_version"] = "0.1", ["generation"] = 4,
                ["state"] = "running",
                ["topic"] = new JObject { ["id"] = "t1", ["text"] = "Why did line 2 stop?" },
                ["floor"] = new JObject { ["line_id"] = "line-1", ["membership_id"] = "membership-b" },
                ["busy"] = new JArray(new JObject
                    { ["membership_id"] = "membership-a", ["description"] = "walking to pressure valve 2" }),
                ["player"] = new JObject { ["in_range"] = true }
            }, "participant-a"));

            GroupConversationEventReceived received = events.Single();
            Assert.That(received.Type, Is.EqualTo("conversation-state"));
            Assert.That(received.Seq, Is.EqualTo(57));
            Assert.That(received.RoomSessionId, Is.EqualTo("room-1"));
            Assert.That(received.ParticipantId, Is.EqualTo("participant-a"));
            var state = (ConversationStatePayload)received.Payload;
            Assert.That(state.ContractVersion, Is.EqualTo("0.1"));
            Assert.That(state.Generation, Is.EqualTo(4));
            Assert.That(state.State, Is.EqualTo("running"));
            Assert.That(state.Topic.Id, Is.EqualTo("t1"));
            Assert.That(state.Topic.Text, Is.EqualTo("Why did line 2 stop?"));
            Assert.That(state.Floor.LineId, Is.EqualTo("line-1"));
            Assert.That(state.Floor.MembershipId, Is.EqualTo("membership-b"));
            Assert.That(state.Busy.Single().MembershipId, Is.EqualTo("membership-a"));
            Assert.That(state.Busy.Single().Description, Is.EqualTo("walking to pressure valve 2"));
            Assert.That(state.Player.InRange, Is.True);
        }

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void ConversationLine_PublishesStartedAddresseeAndEnded(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-started", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 58, ["generation"] = 4, ["line_id"] = "line-1",
                ["membership_id"] = "membership-b", ["reason"] = "addressed",
                ["in_reply_to"] = new JObject { ["kind"] = "player", ["press_id"] = "press-1" }
            }, "participant-a"));
            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-addressee", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 59, ["line_id"] = "line-1",
                ["addressee"] = new JObject { ["kind"] = "character", ["membership_id"] = "membership-a" }
            }, "participant-b"));
            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-ended", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 61, ["line_id"] = "line-1",
                ["membership_id"] = "membership-b", ["status"] = "interrupted", ["text"] = "I think it's the motor."
            }, "participant-a"));

            Assert.That(events.Select(e => e.Type), Is.EqualTo(new[]
                { "conversation-line-started", "conversation-line-addressee", "conversation-line-ended" }));
            Assert.That(events.Select(e => e.Seq), Is.EqualTo(new long[] { 58, 59, 61 }));
            Assert.That(events.Select(e => e.ParticipantId), Is.EqualTo(new[]
                { "participant-a", "participant-b", "participant-a" }));

            var started = (ConversationLineStartedPayload)events[0].Payload;
            Assert.That(started.Generation, Is.EqualTo(4));
            Assert.That(started.LineId, Is.EqualTo("line-1"));
            Assert.That(started.MembershipId, Is.EqualTo("membership-b"));
            Assert.That(started.Reason, Is.EqualTo("addressed"));
            Assert.That(started.InReplyTo.Kind, Is.EqualTo("player"));
            Assert.That(started.InReplyTo.PressId, Is.EqualTo("press-1"));
            Assert.That(started.InReplyTo.LineId, Is.Null);

            var addressee = (ConversationLineAddresseePayload)events[1].Payload;
            Assert.That(addressee.LineId, Is.EqualTo("line-1"));
            Assert.That(addressee.Addressee.Kind, Is.EqualTo("character"));
            Assert.That(addressee.Addressee.MembershipId, Is.EqualTo("membership-a"));

            var ended = (ConversationLineEndedPayload)events[2].Payload;
            Assert.That(ended.LineId, Is.EqualTo("line-1"));
            Assert.That(ended.MembershipId, Is.EqualTo("membership-b"));
            Assert.That(ended.Status, Is.EqualTo("interrupted"));
            Assert.That(ended.Text, Is.EqualTo("I think it's the motor."));
            Assert.That(context.Logger.Contains("the motor"), Is.False, "spoken text is never logged");
        }

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void PlayerUtterance_PublishesOneTypedEvent(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(RoomEvent(form, "player-utterance", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 62, ["generation"] = 4, ["press_id"] = "press-1",
                ["transcript"] = "Marcus, what did the alarm say?", ["mode"] = "tagged",
                ["addressed_membership_ids"] = new JArray("membership-b"),
                ["queue"] = new JArray("membership-b", "membership-a"), ["reason"] = "name"
            }, "participant-b"));

            GroupConversationEventReceived received = events.Single();
            Assert.That(received.Type, Is.EqualTo("player-utterance"));
            Assert.That(received.Seq, Is.EqualTo(62));
            var utterance = (PlayerUtterancePayload)received.Payload;
            Assert.That(utterance.Generation, Is.EqualTo(4));
            Assert.That(utterance.PressId, Is.EqualTo("press-1"));
            Assert.That(utterance.Transcript, Is.EqualTo("Marcus, what did the alarm say?"));
            Assert.That(utterance.Mode, Is.EqualTo("tagged"));
            Assert.That(utterance.AddressedMembershipIds, Is.EqualTo(new[] { "membership-b" }));
            Assert.That(utterance.Queue, Is.EqualTo(new[] { "membership-b", "membership-a" }));
            Assert.That(utterance.Reason, Is.EqualTo("name"));
            Assert.That(context.Logger.Contains("alarm say"), Is.False, "the transcript is never logged");
        }

        [Test]
        public void RoomEvent_SentTwice_IsPublishedTwice_AndUnknownFieldsAreIgnored()
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);
            var data = new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 70, ["generation"] = 5, ["state"] = "lull",
                ["topic"] = new JObject { ["id"] = "t2", ["text"] = "Restart?", ["mood"] = "tense" },
                ["floor"] = null,
                ["future_field"] = new JObject { ["anything"] = new JArray(1, 2) }
            };

            context.Gateway.ProcessIncoming(CreateInboundPacket("conversation-state", "participant-a", data));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("conversation-state",
                new JObject { ["data"] = data.DeepClone() }, "participant-b"));

            Assert.That(events.Select(e => e.Seq), Is.EqualTo(new long[] { 70, 70 }),
                "the session, not the handler, drops a seq it has seen");
            var state = (ConversationStatePayload)events[0].Payload;
            Assert.That(state.State, Is.EqualTo("lull"));
            Assert.That(state.Topic.Id, Is.EqualTo("t2"));
            Assert.That(state.Floor, Is.Null);
            Assert.That(state.Busy, Is.Null);
        }

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void MalformedRoomEvent_IsDroppedWithAWarning(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-ended", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = "not-a-number", ["line_id"] = "line-1",
                ["status"] = "completed", ["text"] = "PRIVATE_LINE"
            }, "participant-a"));
            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-started", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 80, ["generation"] = new JObject(),
                ["line_id"] = "line-2", ["membership_id"] = "membership-a"
            }, "participant-a"));

            Assert.That(events, Is.Empty);
            Assert.That(context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("Dropped a malformed conversation-line-")), Is.EqualTo(2));
            Assert.That(context.Logger.Contains("Handler threw"), Is.False);
            Assert.That(context.Logger.Contains("PRIVATE_LINE"), Is.False);
        }

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void LineStartedAboutOneMember_RelayedByAnother_DoesNotRebindEither(string form)
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            // Membership-a's actor relays the coordinator's line event about membership-b; the event's own keys win.
            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-line-started", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 58, ["generation"] = 4, ["line_id"] = "line-1",
                ["membership_id"] = "membership-b", ["participant_identity"] = "character:membership-b",
                ["reason"] = "handoff"
            }, "participant-a"));

            AssertSeatsUnchanged(context, session);
            Assert.That(events.Single().ParticipantId, Is.EqualTo("participant-a"));
        }

        [Test]
        public void GroupCommandAnswer_NamingAnotherMember_DoesNotRebindItsSender()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            List<ServerCommandResultReceived> results = Collect<ServerCommandResultReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "character-context-update",
                ["status"] = "success",
                ["extras"] = new JObject { ["update_id"] = "update-1", ["membership_id"] = "membership-b" },
                ["data"] = new JObject
                {
                    ["membership_id"] = "membership-b",
                    ["participant_identity"] = "character:membership-b"
                }
            }, "participant-a"));

            AssertSeatsUnchanged(context, session);
            ServerCommandResultReceived result = results.Single();
            Assert.That(result.CommandType, Is.EqualTo("character-context-update"));
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.ParticipantId, Is.EqualTo("participant-a"));
        }

        [Test]
        public void GroupCommandAnswer_ReportsItsOutcomeAndCode()
        {
            RtviTestContext context = CreateRosterContext();
            List<ServerCommandResultReceived> results = Collect<ServerCommandResultReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "conversation-control", ["status"] = "error", ["message"] = "No conversation yet.",
                ["extras"] = new JObject { ["ok"] = false, ["code"] = "conversation_not_running" }
            }, "participant-a"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "player-speech-start", ["status"] = "success",
                ["extras"] = new JObject { ["ok"] = true }
            }, "participant-b"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "scene-event", ["status"] = "error",
                ["extras"] = new JObject { ["code"] = "unknown_membership" }
            }, "participant-a"));

            Assert.That(results.Select(r => r.CommandType), Is.EqualTo(new[]
                { "conversation-control", "player-speech-start", "scene-event" }));
            Assert.That(results.Select(r => r.Succeeded), Is.EqualTo(new[] { false, true, false }));
            Assert.That(results.Select(r => r.Reason), Is.EqualTo(new[]
                { "conversation_not_running", string.Empty, "unknown_membership" }));
        }

        [Test]
        public async Task GroupCommands_SerializeAndSendThroughTheHandler()
        {
            RtviTestContext context = CreateRosterContext();
            RTVISendMessageBase[] messages = GroupConversation.GroupConversationMessagesTests.AllMessages();

            foreach (RTVISendMessageBase message in messages) await context.Handler.SendDataAsync(message);

            Assert.That(context.Transport.SentPayloads.Select(payload => JObject.Parse(payload).Value<string>("type")),
                Is.EqualTo(messages.Select(message => message.Type)));
        }

        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void UnmodeledRoomEvent_IsPublishedForItsSeq(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(RoomEvent(form, "conversation-debug", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 90, ["bids"] = new JArray(new JObject { ["score"] = 0.4 })
            }, "participant-a"));

            GroupConversationEventReceived received = events.Single();
            Assert.That(received.Type, Is.EqualTo("conversation-debug"));
            Assert.That(received.Seq, Is.EqualTo(90));
            Assert.That(received.RoomSessionId, Is.EqualTo("room-1"));
            Assert.That(received.Payload, Is.TypeOf<UnmodeledRoomEventPayload>());
        }

        // Contract v0.2 may add a room event; until this client knows it, it is never mistaken for another.
        [Test]
        public void UnknownServerMessage_IsNotParsedAsAPlayerUtterance()
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> events = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("conversation-topic-changed", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 91, ["topic"] = new JObject { ["id"] = "t3" }
            }, "participant-a"));

            Assert.That(events, Is.Empty);
            Assert.IsTrue(context.Logger.Contains("No handler registered"));
        }

        // A burst dropped Elena's bot-llm-started; the relayed line-started still says her next text is a new line.
        [TestCase(Bare)]
        [TestCase(WrappedNested)]
        public void LineStarted_WhoseBotLlmStartedWasLost_PutsTheLinesTextOnANewTurn(string form)
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            CompleteReplyOf(context, "participant-b", "First line.");

            context.Gateway.ProcessIncoming(LineStarted("line-2", "membership-b", 5, "participant-a", form));
            context.Gateway.ProcessIncoming(ReplyLlmText("Second line.", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" More of it.", "participant-b"));

            Assert.That(transcripts.Select(e => e.TurnId).Distinct().Count(), Is.EqualTo(2));
            Assert.That(transcripts[1].TurnId, Is.EqualTo(transcripts[2].TurnId));
        }

        [Test]
        public void LineStartedRelayedAgain_AfterItsReplyCompleted_LeavesALateTailOnThatReply()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(LineStarted("line-2", "membership-b", 5, "participant-a"));
            CompleteReplyOf(context, "participant-b", "The line.");
            context.Gateway.ProcessIncoming(LineStarted("line-2", "membership-b", 5, "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" A late tail.", "participant-b"));

            Assert.That(transcripts.Select(e => e.TurnId).Distinct().Count(), Is.EqualTo(1));
        }

        // The member's bot-stopped-speaking and bot-turn-completed were both lost; the line's end, relayed by
        // another member, survived.
        [TestCase("completed", false)]
        [TestCase("declined", false)]
        [TestCase("interrupted", true)]
        [TestCase("failed", true)]
        public void LineEnded_WithTheMembersCompletionLost_ClosesItsReplyAfterTheGrace(string status,
            bool interrupted)
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);

            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("I think it's the motor.", "participant-b"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-b:r1", "participant-b"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, status, "participant-a"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, status, "participant-b"));
            Assert.That(completions, Is.Empty, "the member's own completion may still be on its way");
            Assert.That(delay.Pending, Is.EqualTo(1), "a relayed copy arms no second close");

            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.That(completion.CharacterId, Is.EqualTo("char-b"));
            Assert.That(completion.IsSynthesized, Is.True);
            Assert.That(completion.WasInterrupted, Is.EqualTo(interrupted));
            Assert.That(speech.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }),
                "the member stops speaking with its reply");
            Assert.That(context.Logger.Contains("motor"), Is.False);
        }

        [Test]
        public void LineEnded_WhenTheMembersCompletionCameInTime_ClosesNothingMore()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Done.", "participant-b"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, "completed", "participant-a"));
            context.Gateway.ProcessIncoming(Lifecycle("bot-turn-completed",
                new JObject { ["was_interrupted"] = false }, "participant-b"));
            delay.Elapse();

            Assert.That(completions.Single().IsSynthesized, Is.False);
        }

        // The end of the member's previous line arrived late, after its next line started.
        [Test]
        public void LineEndedOfAnOlderLine_DoesNotCloseTheMembersNewerReply()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            context.Gateway.ProcessIncoming(LineStarted("line-2", "membership-b", 3, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, "completed", "participant-a"));

            Assert.That(delay.Pending, Is.Zero);
            delay.Elapse();
            Assert.That(completions, Is.Empty, "the newer reply is still thinking");
        }

        [Test]
        public void RoomEventForAnotherSession_DoesNotCloseOrPublishIntoTheCurrentRoom()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<GroupConversationEventReceived> roomEvents = Collect<GroupConversationEventReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Current reply.", "participant-b"));

            context.Gateway.ProcessIncoming(RoomEvent(Bare, "conversation-line-ended", new JObject
            {
                ["room_session_id"] = "older-room", ["seq"] = 20, ["line_id"] = "older-line",
                ["membership_id"] = "membership-b", ["status"] = "completed"
            }, "participant-a"));
            delay.Elapse();

            Assert.That(roomEvents, Is.Empty);
            Assert.That(completions, Is.Empty);
            Assert.That(delay.Pending, Is.Zero);
        }

        [Test]
        public void LineEndGrace_RestartsAfterLateText_AndClosesTheSameReply()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Opening.", "participant-b"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, "completed", "participant-a"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" Late tail.", "participant-b"));

            delay.Elapse();
            Assert.That(completions, Is.Empty);
            Assert.That(delay.Pending, Is.EqualTo(1), "Late text restarts the inactivity grace.");
            delay.Elapse();

            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.IsTrue(completions[0].IsSynthesized);
            Assert.IsFalse(completions[0].WasInterrupted);
        }

        [Test]
        public void LineEndGrace_ArmedForAnOlderReplyNeverClosesItsReplacement()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Earlier.", "participant-b"));
            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, "completed", "participant-a"));
            context.Gateway.ProcessIncoming(LineStarted("line-2", "membership-b", 3, "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Newer.", "participant-b"));
            Assert.That(completions, Has.Count.EqualTo(1), "The new reply replaced the earlier reply.");

            delay.Elapse();
            delay.Elapse();

            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.That(delay.Pending, Is.Zero, "An old line's evidence never follows its newer reply.");
        }

        [Test]
        public void FirstDelayedLineEnd_CannotCloseANewerReplyWhoseLineStartWasLost()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateRosterContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(LineStarted("line-1", "membership-b", 1, "participant-a"));
            CompleteReplyOf(context, "participant-b", "Earlier reply.");
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Newer reply.", "participant-b"));

            context.Gateway.ProcessIncoming(LineEnded("line-1", "membership-b", 2, "completed", "participant-a"));
            delay.Elapse();

            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.That(delay.Pending, Is.Zero, "An older line cannot arm a timer for the newer reply.");
        }

        private static void CompleteReplyOf(RtviTestContext context, string participantId, string text)
        {
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", participantId));
            context.Gateway.ProcessIncoming(ReplyLlmText(text, participantId));
            context.Gateway.ProcessIncoming(Lifecycle("bot-turn-completed",
                new JObject { ["was_interrupted"] = false }, participantId));
        }

        private static ProtocolPacket LineStarted(string lineId, string membershipId, long seq, string relayedBy,
            string form = Bare) =>
            RoomEvent(form, "conversation-line-started", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = seq, ["generation"] = 1, ["line_id"] = lineId,
                ["membership_id"] = membershipId, ["reason"] = "handoff"
            }, relayedBy);

        private static ProtocolPacket LineEnded(string lineId, string membershipId, long seq, string status,
            string relayedBy) =>
            RoomEvent(Bare, "conversation-line-ended", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = seq, ["line_id"] = lineId,
                ["membership_id"] = membershipId, ["status"] = status, ["text"] = "I think it's the motor."
            }, relayedBy);

        private static void AssertSeatsUnchanged(RtviTestContext context, MultiCharacterRoomSession session)
        {
            Assert.That(session.FindByMembershipId("membership-a").ParticipantId, Is.EqualTo("participant-a"));
            Assert.That(session.FindByMembershipId("membership-b").ParticipantId, Is.EqualTo("participant-b"));
            Assert.That(context.Registry.TryGetParticipantId("char-a", out string a) ? a : null,
                Is.EqualTo("participant-a"));
            Assert.That(context.Registry.TryGetParticipantId("char-b", out string b) ? b : null,
                Is.EqualTo("participant-b"));
        }

        // A room event in one of the forms core-service sends: bare with its fields in data, or as a server-message
        // with its fields in data.data, where the relaying actor's attribution fills only the keys the event lacks.
        private static ProtocolPacket RoomEvent(string form, string type, JObject fields, string sender)
        {
            if (form == Bare) return CreateInboundPacket(type, sender, fields);

            var nested = (JObject)fields.DeepClone();
            string relay = sender == "participant-a" ? "membership-a" : "membership-b";
            if (nested["membership_id"] == null) nested["membership_id"] = relay;
            if (nested["participant_identity"] == null) nested["participant_identity"] = "character:" + relay;
            return CreateServerMessagePacket(type, new JObject { ["data"] = nested }, sender);
        }
    }
}
