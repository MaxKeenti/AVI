using System;
using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.LipSync;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Transcripts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Replays the lifecycle sequences core-service sends for a character and checks that each reply has
    ///     one turn id and one completion. Speaking and turn-completed messages are flat, with their fields at
    ///     the top level, as the LiveKit output transport sends them.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void Reconnect_NextReplyIsNotDroppedFromTheTranscript()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);

            // Each connection builds a new handler; the transcript engine lives for the runtime host.
            foreach (string reply in new[] { "First reply.", "Second reply." })
            {
                CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
                registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
                registry.SetParticipantId("char-1", "participant-1");
                gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
                gateway.ProcessIncoming(ReplyText(reply));
                gateway.ProcessIncoming(TurnCompleted(false));
            }

            Assert.That(CharacterTurns(transcriptEngine).Select(turn => turn.DisplayText),
                Is.EquivalentTo(new[] { "First reply.", "Second reply." }));
        }

        [Test]
        public void TextAfterTheReplyCompleted_LandsOnTheFinishedTurn()
        {
            RtviTestContext context = CreateSlotContext();
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Here you go."));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Gateway.ProcessIncoming(ReplyText("A late tail."));

            TranscriptTurnSnapshot turn = CharacterTurns(transcriptEngine).Single();
            Assert.AreEqual("Here you go.", turn.DisplayText);
            Assert.AreEqual(TranscriptTurnState.Committed, turn.State);
        }

        [Test]
        public void InteractionId_IsNeverUsedAsAReplyId()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "interaction-created",
                new JObject { ["interaction_id"] = "interaction-9", ["character_session_id"] = "character-session-1" },
                "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Hello."));

            CharacterTranscriptReceived transcript = transcripts.Single();
            Assert.AreNotEqual("interaction-9", transcript.ResponseId);
            StringAssert.StartsWith("participant-1:character-response-", transcript.TurnId);
        }

        [Test]
        public void SpeechEvents_CarryTheTurnIdOfTheirReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r2"));

            string turnId = transcripts.Single().TurnId;
            Assert.That(speech.Select(e => e.TurnId), Is.EqualTo(new[] { turnId, turnId }));
            Assert.That(speech.Select(e => e.ResponseId), Is.EqualTo(new[] { "cs-1:r2", "cs-1:r2" }));
        }

        [Test]
        public void StopFromAnotherReply_IsNotPublishedAsSpeechStopped()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);
            List<LipSyncResponseLifecycleChanged> lipSync = Collect<LipSyncResponseLifecycleChanged>(context);

            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));

            Assert.That(speech.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true }));
            Assert.That(lipSync.Select(e => e.Owner.ResponseId), Is.EqualTo(new[] { "cs-1:r2", "cs-1:r1" }));
        }

        [Test]
        public void TurnCompleted_CarriesTheTurnIdOfItsReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(transcripts.Single().TurnId, completion.TurnId);
            Assert.AreEqual(completion.TurnId, completion.ResponseId);
            Assert.IsFalse(completion.IsSynthesized);
        }

        // A reply without server ids reports its TurnId as the ResponseId of its speech and its completion.
        [Test]
        public void IdlessReply_SpeechAndCompletionCarryTheTurnIdAsResponseId()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            string turnId = transcripts.Single().TurnId;
            Assert.That(speech.Select(e => e.ResponseId), Is.EqualTo(new[] { turnId, turnId }));
            Assert.AreEqual(turnId, completions.Single().ResponseId);
        }

        // The completion of an interrupted reply arrives after the next reply started.
        [Test]
        public void LateCompletionForTheInterruptedReply_DoesNotCloseTheNextReply()
        {
            RtviTestContext context = CreateSlotContext();
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("First."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Second."));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            string secondTurn = transcripts.Last().TurnId;
            Assert.That(completions.Where(e => e.TurnId == secondTurn), Is.Empty);
            Assert.IsNull(CharacterTurns(transcriptEngine).Single(turn => turn.TurnId == secondTurn).CompletedAtUtc);
        }

        // With lip-sync on, the transport's interrupted completion (with ids) and the turn tracker's
        // (without) can both arrive, in either order.
        [TestCase(true)]
        [TestCase(false)]
        public void InterruptedReplyWithAndWithoutIdCompletion_PublishesOneCompletion(bool idFirst)
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, idFirst ? "cs-1:r1" : null));
            context.Gateway.ProcessIncoming(TurnCompleted(true, idFirst ? null : "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.AreEqual("cs-1:r1", completion.ResponseId);
        }

        [Test]
        public void IdlessInterruptedCompletionAfterTheNextReplyStarted_IsDropped()
        {
            RtviTestContext context = CreateSlotContext();
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Next."));
            context.Gateway.ProcessIncoming(TurnCompleted(true));

            Assert.That(completions, Has.Count.EqualTo(1));
            string nextTurn = transcripts.Single().TurnId;
            Assert.IsNull(CharacterTurns(transcriptEngine).Single(turn => turn.TurnId == nextTurn).CompletedAtUtc);
        }

        // Two server allocators can mint the same response id for different replies.
        [Test]
        public void ReusedServerIdInANewReply_IsPublishedForTheNewTurn()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            for (int reply = 0; reply < 2; reply++)
            {
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
                context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r3"));
                context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r3"));
                context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r3"));
            }

            Assert.That(completions, Has.Count.EqualTo(2));
            Assert.AreNotEqual(completions[0].TurnId, completions[1].TurnId);
        }

        // Before the character's participant is known, a reply is tracked without one and moves to the
        // participant once a message names it.
        [Test]
        public void ReplyWithoutAParticipant_AfterAnEarlierReply_MovesToTheParticipantAndCompletesOnce()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket("bot-llm-text", "Next.", string.Empty));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            string nextTurn = transcripts.Single().TurnId;
            Assert.That(completions.Skip(1).Select(e => (e.TurnId, e.ResponseId)),
                Is.EqualTo(new[] { (nextTurn, nextTurn) }));
        }

        // The server answers interrupt-bot once the interruption settled, so its stop usually comes first. Until the
        // answer that stop may be a pause the server refuses to cut; see RefusedInterrupt_LeavesTheReplyOpenAtItsNextPause.
        [TestCase(false)]
        [TestCase(true)]
        public void ClientInterrupt_WithoutIds_ClosesTheReplyOnceItStoppedAndTheServerConfirmed(bool answerFirst)
        {
            RtviTestContext context = CreateSlotContext();
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Once upon a time."));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Handler.SendData(new RTVIInterruptBot());
            if (answerFirst) context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true));
            context.Gateway.ProcessIncoming(Speaking(false));
            if (!answerFirst)
            {
                Assert.That(completions, Is.Empty, "the answer decides whether the stop ended the reply");
                context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true));
            }

            context.Gateway.ProcessIncoming(Speaking(false));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
            Assert.AreEqual(transcripts.Single().TurnId, completion.TurnId);
            Assert.AreEqual(TranscriptTurnState.Interrupted, CharacterTurns(transcriptEngine).Single().State);
        }

        [Test]
        public void ServerVoiceInterruption_WithoutIds_ClosesOnceAndDropsTheLateIdlessCompletion()
        {
            DateTime now = SlotClockStart;
            RtviTestContext context = CreateSlotContext(() => now);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            now = now.AddMilliseconds(200);
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        [Test]
        public void InterruptionBeforeSpeech_ClosesTheReplyWhenTheNextOneStarts()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Let me think."));
            context.Handler.SendData(new RTVIInterruptBot());
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Sure."));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(transcripts[0].TurnId, completion.TurnId);
            Assert.IsTrue(completion.WasInterrupted);
            Assert.AreNotEqual(transcripts[0].TurnId, transcripts[1].TurnId);
        }

        [Test]
        public void InterruptionBeforeSpeech_ClosesTheReplyWhenThePlayerStops()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Let me think."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // A pause long after the player started is not an interruption.
        [Test]
        public void PauseLongAfterThePlayerStarted_DoesNotCloseTheReply()
        {
            DateTime now = SlotClockStart;
            RtviTestContext context = CreateSlotContext(() => now);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            now = now.AddMilliseconds(900);
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            now = now.AddSeconds(3);
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        // With ids the server completes the interrupted reply itself.
        [Test]
        public void InterruptedReplyWithIds_WaitsForTheServerCompletion()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        [Test]
        public void BotLlmStarted_OnAnOpenReply_StartsANewReplyAndClosesTheOpenOneAsCompleted()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Let me check."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("It is sunny."));

            Assert.AreNotEqual(transcripts[0].TurnId, transcripts[1].TurnId);
            Assert.That(completions.Select(e => (e.TurnId, e.WasInterrupted, e.IsSynthesized)),
                Is.EqualTo(new[] { (transcripts[0].TurnId, false, true) }));
        }

        // The turn tracker's id-less interrupted completion arrives before the bot's stop.
        [Test]
        public void IdlessInterruptedCompletionBeforeTheStop_IsTheOnlyCompletion()
        {
            DateTime now = SlotClockStart;
            RtviTestContext context = CreateSlotContext(() => now);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true));
            now = now.AddMilliseconds(100);
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        [Test]
        public void FailedInterruptSend_DoesNotCloseTheReplyAtItsNextPause()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Transport.SendFailure = new InvalidOperationException("data channel unavailable");

            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await context.Handler.SendDataAsync(new RTVIInterruptBot()));
            context.Gateway.ProcessIncoming(Speaking(false));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        // The refusal can arrive before the reply's next pause or after it. In a single-character room it can also
        // come without a sender, and is then that character's.
        [TestCase("participant-1", false)]
        [TestCase("participant-1", true)]
        [TestCase("", false)]
        [TestCase("", true)]
        public void RefusedInterrupt_LeavesTheReplyOpenAtItsNextPause(string answeringParticipant, bool pauseFirst)
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Handler.SendData(new RTVIInterruptBot());
            if (pauseFirst) context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: false, answeringParticipant));
            if (!pauseFirst) context.Gateway.ProcessIncoming(Speaking(false));

            Assert.That(completions, Is.Empty, "the server kept the reply going");
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            Assert.That(completions, Is.Empty, "and its next pause is a pause too");
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.IsFalse(completions.Single().WasInterrupted);
        }

        // Server VAD: each character's pipeline reports the player's speech from its own participant.
        [Test]
        public void PlayerStartFromAnotherCharacter_LeavesTheOpenReplyOpen()
        {
            DateTime now = SlotClockStart;
            RtviTestContext context = CreateContext(utcNow: () => now);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-a"));
            context.Gateway.ProcessIncoming(Speaking(true, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-b"));
            now = now.AddMilliseconds(100);
            context.Gateway.ProcessIncoming(Speaking(false, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-b"));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(Lifecycle("bot-turn-completed",
                new JObject { ["was_interrupted"] = false }, "participant-a"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual("participant-a", completion.ParticipantId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        [Test]
        public void RosterInterrupt_ClosesOnlyTheRoutedCharacter()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            session.MarkReady(session.FindByMembershipId("membership-a"), "participant-a");
            session.MarkReady(session.FindByMembershipId("membership-b"), "participant-b");
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            string[] participants = { "participant-a", "participant-b" };

            foreach (string participant in participants)
            {
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", participant));
                context.Gateway.ProcessIncoming(Speaking(true, participantId: participant));
            }

            context.Handler.SendData(new RTVIInterruptBot());
            foreach (string participant in participants)
                context.Gateway.ProcessIncoming(Speaking(false, participantId: participant));
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true, "participant-a"));

            Assert.That(completions.Select(e => e.ParticipantId), Is.EqualTo(new[] { "participant-a" }));
        }

        [Test]
        public void TextOnlyReply_CompletesWhenItsTextEnds()
        {
            RtviTestContext context = CreateSlotContext();
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Handler.SendData(new RTVITtsToggle(false));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Just text."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
            Assert.AreEqual(TranscriptTurnState.Committed, CharacterTurns(transcriptEngine).Single().State);
        }

        [Test]
        public void TextOnlyReply_ThatSpeaksAnyway_WaitsForTheServerCompletion()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Handler.SendData(new RTVITtsToggle(false));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Spoken after all."));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            Assert.IsFalse(completions.Single().IsSynthesized);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WithSpeechOn_LlmStopped_DoesNotCompleteTheReply(bool toggledBackOn)
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            if (toggledBackOn)
            {
                context.Handler.SendData(new RTVITtsToggle(false));
                context.Handler.SendData(new RTVITtsToggle(true));
            }

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Coming up."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            Assert.That(completions, Is.Empty);
        }

        [Test]
        public void LlmNoResponse_FollowedByTheServersTurnCompleted_PublishesOneCompletion()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "llm-no-response", new JObject { ["reason"] = "abstain" }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        [Test]
        public void LlmNoResponse_Alone_PublishesNoCompletion()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "llm-no-response", new JObject { ["reason"] = "abstain" }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            Assert.That(completions, Is.Empty);
        }

        [Test]
        public void LlmNoResponse_CarriesTheTurnIdOfTheReplyItEnds()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            List<LlmNoResponseReceived> noResponses = Collect<LlmNoResponseReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "llm-no-response", new JObject { ["reason"] = "abstain" }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            string turnId = noResponses.Single().TurnId;
            Assert.IsNotEmpty(turnId);
            Assert.AreEqual(completions.Single().TurnId, turnId, "An app pairs the decline with the reply it ended.");
        }

        [Test]
        public void PipelineError_DuringAReply_CarriesItsTurnId()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<SessionError> errors = Collect<SessionError>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Let me think."));
            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "error", "participant-1", data: new JObject { ["error"] = "tts failed", ["fatal"] = false }));

            Assert.AreEqual(transcripts.Single().TurnId, errors.Single().TurnId);
        }

        [Test]
        public void UsageLimit_DuringAReply_CarriesItsTurnId()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<SessionError> errors = Collect<SessionError>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("One moment."));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "usage-limit-reached", new JObject { ["quota_type"] = "daily", ["message"] = "limit" },
                "participant-1"));

            Assert.AreEqual(transcripts.Single().TurnId, errors.Single().TurnId);
        }

        [Test]
        public void PipelineError_WithNoReplyOpen_NamesNoTurn()
        {
            RtviTestContext context = CreateSlotContext();
            List<SessionError> errors = Collect<SessionError>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "error", "participant-1", data: new JObject { ["error"] = "stt failed", ["fatal"] = false }));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "error", "participant-1", data: new JObject { ["error"] = "late", ["fatal"] = false }));

            Assert.That(errors.Select(e => e.TurnId), Is.EqualTo(new[] { string.Empty, string.Empty }),
                "An error before a reply opens, or after it completed, belongs to no reply.");
        }

        [Test]
        public void BotEmotion_CarriesTheTurnIdOfItsReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterEmotionChanged> emotions = Collect<CharacterEmotionChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Great to see you."));
            context.Gateway.ProcessIncoming(BotEmotion("joy"));

            Assert.AreEqual(transcripts.Single().TurnId, emotions.Single().UtteranceId);
        }

        // Emotions follow the reply's text, so the player can cut the reply off before a late one arrives.
        [Test]
        public void BotEmotion_AfterTheReplyClosedAsInterrupted_IsDroppedUntilTheNextReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterEmotionChanged> emotions = Collect<CharacterEmotionChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Handler.SendData(new RTVIInterruptBot());
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true));
            context.Gateway.ProcessIncoming(BotEmotion("anger"));

            Assert.That(emotions, Is.Empty);
            Assert.IsTrue(context.Logger.Contains("Dropped bot-emotion for a reply cut short (interrupted or aborted)"));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(BotEmotion("joy"));

            Assert.That(emotions.Select(e => e.Emotion), Is.EqualTo(new[] { "joy" }));
        }

        // A reply the server aborted (its audio delivery failed) is cut short too, just like an interrupted one.
        [Test]
        public void BotEmotion_AfterTheReplyClosedAsAborted_IsDroppedUntilTheNextReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterEmotionChanged> emotions = Collect<CharacterEmotionChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateRawPacket(
                "{\"type\":\"bot-turn-completed\",\"response_id\":\"cs-1:r3\",\"was_interrupted\":false," +
                "\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"}", "participant-1"));
            context.Gateway.ProcessIncoming(BotEmotion("anger"));

            Assert.That(emotions, Is.Empty);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(BotEmotion("joy"));

            Assert.That(emotions.Select(e => e.Emotion), Is.EqualTo(new[] { "joy" }));
        }

        [Test]
        public void BotEmotion_AfterTheReplyCompletedNormally_IsPublishedForThatReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            List<CharacterEmotionChanged> emotions = Collect<CharacterEmotionChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Gateway.ProcessIncoming(BotEmotion("joy"));

            Assert.AreEqual(completions.Single().TurnId, emotions.Single().UtteranceId);
        }

        [Test]
        public void ActionBatch_CarriesTheTurnIdOfItsReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterActionReceived> batches = Collect<CharacterActionReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("On my way."));
            context.Gateway.ProcessIncoming(ActionBatch());

            Assert.AreEqual(transcripts.Single().TurnId, batches.Single().TurnId);
        }

        [Test]
        public void ActionBatch_AfterTheReplyClosedAsInterrupted_IsDroppedUntilTheNextReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterActionReceived> batches = Collect<CharacterActionReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Handler.SendData(new RTVIInterruptBot());
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true));
            context.Gateway.ProcessIncoming(ActionBatch());

            Assert.That(batches, Is.Empty);
            Assert.IsTrue(context.Logger.Contains("Dropped an action batch for a reply cut short (interrupted or aborted)"));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ActionBatch());

            Assert.That(batches, Has.Count.EqualTo(1));
        }

        // A reply the server aborted (its audio delivery failed) is cut short too, just like an interrupted one.
        [Test]
        public void ActionBatch_AfterTheReplyClosedAsAborted_IsDroppedUntilTheNextReply()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterActionReceived> batches = Collect<CharacterActionReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateRawPacket(
                "{\"type\":\"bot-turn-completed\",\"response_id\":\"cs-1:r3\",\"was_interrupted\":false," +
                "\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"}", "participant-1"));
            context.Gateway.ProcessIncoming(ActionBatch());

            Assert.That(batches, Is.Empty);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ActionBatch());

            Assert.That(batches, Has.Count.EqualTo(1));
        }

        // The live room dropped bot-stopped-speaking while the reply's completion still arrived.
        [Test]
        public void StopLost_TheCompletionReportsTheCharacterStopped_AndTheLateStopIsNotASecondStop()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);
            List<LipSyncResponseLifecycleChanged> lipSync = Collect<LipSyncResponseLifecycleChanged>(context);
            var order = new List<string>();
            context.EventHub.Subscribe<CharacterSpeechStateChanged>(e => order.Add(e.IsSpeaking ? "start" : "stop"));
            context.EventHub.Subscribe<CharacterTurnCompleted>(_ => order.Add("completed"));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            Assert.That(order, Is.EqualTo(new[] { "start", "stop", "completed" }));
            Assert.That(speech.Select(e => (e.CharacterId, e.TurnId)), Is.All.EqualTo(("char-1", speech[0].TurnId)));
            Assert.That(speech[1].ResponseId, Is.EqualTo("cs-1:r1"));
            Assert.That(lipSync.Select(e => (e.IsSpeaking, e.Owner.ResponseId)),
                Is.EqualTo(new[] { (true, "cs-1:r1"), (false, "cs-1:r1") }),
                "lip sync gets the completion's stop for the open speech owner");

            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));

            Assert.That(speech, Has.Count.EqualTo(2), "OnSpeechStopped fires once");
            Assert.That(lipSync.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, false }),
                "lip sync still gets the server's stop for its owner");
            Assert.AreEqual(1, context.Handler.CharacterResponses.SpeechStopsSynthesized);
        }

        [Test]
        public void Disconnect_WhileSpeaking_ReportsTheCharacterStopped()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Transport.RaiseStateChanged(TransportState.Disconnected);

            Assert.That(speech.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void CompletionLostAfterTheStop_ClosesTheReplyAfterTheWait()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateSlotContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            using var engine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Last words before the lull."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            Assert.That(completions, Is.Empty);

            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.IsSynthesized);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.AreEqual(TranscriptTurnState.Committed, CharacterTurns(engine).Single().State);
            Assert.IsTrue(context.Logger.Entries.Any(entry =>
                entry.Level == LogLevel.Info && entry.Message.Contains("bot-turn-completed never arrived")));
            Assert.AreEqual(1, context.Handler.CharacterResponses.RepliesClosed);

            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));
            Assert.That(completions, Has.Count.EqualTo(1), "the server's late completion closes nothing again");
            Assert.AreEqual(1, context.Handler.CharacterResponses.RepliesClosed);
        }

        [Test]
        public void CompletionInTime_LeavesTheWaitWithNothingToClose()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateSlotContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));
            delay.Elapse();

            Assert.IsFalse(completions.Single().IsSynthesized);
        }

        [Test]
        public void SpeechResumingAfterAPause_KeepsTheReplyOpenPastTheWait()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateSlotContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            delay.Elapse();

            Assert.That(completions, Is.Empty, "the reply is speaking again");
        }

        [Test]
        public void CompletionWait_ArmedBeforeADisconnect_ClosesNothingAfterIt()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateSlotContext();
            context.Handler.CharacterResponses.ReplyCloseDelay = delay.Delay;
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Transport.RaiseStateChanged(TransportState.Disconnected);
            delay.Elapse();

            Assert.IsTrue(completions.Single().WasAborted, "only the disconnect closed the reply");
        }

        // Hands Free sends a final for each segment; an interim after it shows the player is still talking, so a
        // character speaking then is not replying to the player's turn.
        [Test]
        public void PlayerTalkingOnAfterASegmentFinal_IsNotEndedByACharacterSpeaking()
        {
            RtviTestContext context = CreateSlotContext();
            List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("Tell me about", isFinal: true));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("the alarm", isFinal: false));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true }),
                "the player is still speaking");

            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("the alarm", isFinal: true));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }),
                "the player went quiet after the final, so the character is replying");
        }

        // The session keeps a room event without a room id, so the handler must not drop it first.
        [Test]
        public void RoomEventWithoutARoomId_IsKept_AndOneOfAnotherRoomIsDroppedWithADebugLog()
        {
            RtviTestContext context = CreateRosterContext();
            List<GroupConversationEventReceived> roomEvents = Collect<GroupConversationEventReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("conversation-debug", "participant-a",
                new JObject { ["seq"] = 21 }));
            context.Gateway.ProcessIncoming(CreateInboundPacket("conversation-debug", "participant-a",
                new JObject { ["room_session_id"] = "older-room", ["seq"] = 22 }));

            Assert.That(roomEvents.Select(e => e.Seq), Is.EqualTo(new long[] { 21 }));
            Assert.That(context.Logger.Entries.Any(entry => entry.Level == LogLevel.Debug &&
                                                            entry.Message.Contains("conversation-debug") &&
                                                            entry.Message.Contains("seq=22")), Is.True,
                "the drop is logged with the event's type and seq");
        }

        // An empty batch is a valid answer that selected no action, and is published like any other.
        private static ProtocolPacket ActionBatch() =>
            CreateServerMessagePacket("action-response", new JObject { ["actions"] = new JArray() },
                "participant-1");

        // The server sends an emotion as a label and a scale only (models/rtvi.py).
        private static ProtocolPacket BotEmotion(string emotion) =>
            CreateServerMessagePacket("bot-emotion", new JObject { ["emotion"] = emotion, ["scale"] = 2 },
                "participant-1");

        private static readonly DateTime SlotClockStart = new(2026, 9, 25, 12, 0, 0, DateTimeKind.Utc);

        private static RtviTestContext CreateSlotContext(Func<DateTime> utcNow = null)
        {
            RtviTestContext context = CreateContext(utcNow: utcNow);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            return context;
        }

        private static RoomCharacterDetails RosterMembership(string membershipId, string characterId) =>
            new JObject
            {
                ["membership_id"] = membershipId,
                ["character_id"] = characterId,
                ["character_session_id"] = "character-session-" + membershipId,
                ["participant_identity"] = "character:" + membershipId,
                ["is_initial"] = membershipId == "membership-a",
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();

        private static List<T> Collect<T>(RtviTestContext context) where T : notnull
        {
            var events = new List<T>();
            context.EventHub.Subscribe<T>(events.Add);
            return events;
        }

        // Flat lifecycle message as the LiveKit output transport sends it: fields at the top level.
        private static ProtocolPacket Lifecycle(string type, JObject fields = null,
            string participantId = "participant-1")
        {
            JObject message = new() { ["type"] = type };
            if (fields != null) message.Merge(fields);
            return CreateRawPacket(message.ToString(), participantId);
        }

        private static ProtocolPacket Speaking(bool started, string responseId = null,
            string participantId = "participant-1") =>
            Lifecycle(started ? "bot-started-speaking" : "bot-stopped-speaking",
                responseId == null ? null : new JObject { ["response_id"] = responseId },
                participantId);

        private static ProtocolPacket TurnCompleted(bool interrupted, string responseId = null)
        {
            var fields = new JObject { ["was_interrupted"] = interrupted };
            if (responseId != null) fields["response_id"] = responseId;
            return Lifecycle("bot-turn-completed", fields);
        }

        // core-service's answer to interrupt-bot (handlers/rtvi_client_msg_handler.py), sent once the interruption
        // settled; refused when its pipeline has nothing to interrupt.
        private static ProtocolPacket InterruptAnswer(bool succeeded, string participantId = "participant-1") =>
            CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "interrupt-bot",
                ["status"] = succeeded ? "success" : "error",
                ["message"] = succeeded
                    ? "Bot interrupted successfully"
                    : "No interruption target on the effective output path",
                ["extras"] = new JObject { ["outcome"] = succeeded ? "completed" : "no_target" }
            }, participantId);

        private static ProtocolPacket ReplyText(string text) =>
            CreateBotTranscriptionPacket("bot-llm-text", text, "participant-1");
    }
}
