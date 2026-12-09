using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     How a character's reply ends up in the room transcript, replayed through the handler and the engine in
    ///     the server's order: <c>bot-llm-text</c> first, speech and word-timing <c>bot-output</c> after, then
    ///     the reply's completion. All text is synthetic.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void TwoCharacters_PlayerSpeech_ClosesOnlyTheReplyItInterrupted()
        {
            RtviTestContext context = CreateSlotContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Ravi"));
            context.Registry.SetParticipantId("char-2", "participant-2");
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-2"));
            context.Gateway.ProcessIncoming(ReplyLlmText("One is talking.", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Two is", "participant-2"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1", "participant-1"));
            // The player's speech is routed to the first character, whose agent reports it.
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" still talking.", "participant-2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1", "participant-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot first = CharacterTurn(engine, "char-1");
            TranscriptTurnSnapshot second = CharacterTurn(engine, "char-2");
            Assert.AreEqual(TranscriptTurnState.Interrupted, first.State);
            Assert.AreEqual("One is talking.", first.DisplayText);
            Assert.AreEqual(TranscriptTurnState.Stable, second.State, "The other character was not interrupted.");
            Assert.AreEqual("Two is still talking.", second.DisplayText);

            context.Gateway.ProcessIncoming(Speaking(true, "cs-2:r1", "participant-2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-2:r1", "participant-2"));
            context.Gateway.ProcessIncoming(Lifecycle("bot-turn-completed",
                new JObject { ["response_id"] = "cs-2:r1", ["was_interrupted"] = false }, "participant-2"));

            second = CharacterTurn(engine, "char-2");
            Assert.AreEqual(TranscriptTurnState.Committed, second.State);
            Assert.AreEqual("Two is still talking.", second.DisplayText);
        }

        [Test]
        public void Disconnect_MidReply_AbortsEachOpenReplyOnce_AndClosesItsTurnAndCaption()
        {
            RtviTestContext context = CreateSlotContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Ravi"));
            context.Registry.SetParticipantId("char-2", "participant-2");
            using var engine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-2"));
            context.Gateway.ProcessIncoming(ReplyLlmText("One is talking.", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("One is talking.", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Two is", "participant-2"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1", "participant-1"));
            Assert.AreEqual(TranscriptCaptionState.Active, engine.CurrentCaptions.Captions.Single().State);

            context.Transport.RaiseStateChanged(TransportState.Disconnected);

            TranscriptTurnSnapshot first = CharacterTurn(engine, "char-1");
            TranscriptTurnSnapshot second = CharacterTurn(engine, "char-2");
            Assert.That(completions.Select(completion => (completion.CharacterId, completion.TurnId)),
                Is.EquivalentTo(new[] { ("char-1", first.TurnId), ("char-2", second.TurnId) }));
            Assert.That(completions, Has.All.Matches<CharacterTurnCompleted>(completion =>
                completion.IsSynthesized && completion.WasAborted && !completion.WasInterrupted &&
                completion.AbortReason == "disconnected"));
            Assert.IsFalse(context.Logger.Contains("Character turn aborted"),
                "The SDK's own synthesized aborts are expected traffic, not a server failure.");
            Assert.AreEqual(TranscriptTurnState.Interrupted, first.State);
            Assert.AreEqual(TranscriptTurnState.Interrupted, second.State);
            Assert.AreEqual(TranscriptCaptionState.Interrupted, engine.CurrentCaptions.Captions.Single().State);

            context.Transport.RaiseStateChanged(TransportState.Disconnected);

            Assert.AreEqual(2, completions.Count, "A second disconnect has no open reply left to close.");
        }

        [Test]
        public void Reconnecting_ClosesNoReply()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Still talking."));
            context.Transport.RaiseStateChanged(TransportState.Reconnecting);

            Assert.That(completions, Is.Empty);
            Assert.AreEqual("char-1", engine.CurrentTimeline.ActiveTurns.Single().Participant.PlayerOrCharacterId);
        }

        [Test]
        public void ProductionOrder_WordUpdatesAfterTheText_LeaveTheReplyWhole_AndItCompletesSpoken()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            int batches = 0;
            engine.Changed += _ => batches++;

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(ReplyLlmText(" How are you today?"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hello there. How are you today?"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            TranscriptTurnSnapshot beforeWords = CharacterTurns(engine).Single();
            int batchesBeforeWords = batches;

            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello", " there."));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello there.", ""));
            context.Gateway.ProcessIncoming(WordProgress("How are you today?", 2, "How are", " you today?"));

            Assert.AreSame(beforeWords, CharacterTurns(engine).Single(), "Word updates do not republish the reply.");
            Assert.AreEqual(batchesBeforeWords, batches);
            Assert.AreEqual("Hello there. How are you today?", beforeWords.DisplayText);

            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.AreEqual("Hello there. How are you today?", reply.DisplayText,
                "A completed reply keeps its whole text, although its last sentence never reported its last word.");
            Assert.AreEqual(reply.DisplayText, reply.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
        }

        [Test]
        public void VoiceWithoutWordTimings_InterruptedReply_KeepsItsTextWithAnUnknownExtent()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("First sentence. Second sentence."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("First sentence. Second sentence."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.IsTrue(reply.WasInterrupted);
            Assert.AreEqual("First sentence. Second sentence.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.Unknown, reply.SpokenExtent);
            Assert.AreEqual(string.Empty, reply.SpokenText);
        }

        [Test]
        public void ReplyInterruptedBeforeItSpoke_WasNotHeard()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Let me think."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.IsTrue(reply.WasInterrupted);
            Assert.AreEqual("Let me think.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.None, reply.SpokenExtent);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedBeforeItsFirstWord_KeepsItsTextAndWasNotHeard()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hi.", 1, "Hi.", ""));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("A long answer."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r2"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r2"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single(turn => turn.WasInterrupted);
            Assert.AreEqual("A long answer.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.None, reply.SpokenExtent);
            Assert.AreEqual(string.Empty, reply.SpokenText);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedWithEmptySpokenText_KeepsItsTextAndWasNotHeard()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            // A transformed span, such as a number, can hold the cursor at nothing while it is spoken.
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "", "Hello there."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual("Hello there.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.None, reply.SpokenExtent);
            Assert.IsTrue(reply.HasText, "The bubble and relay must still see text to complete on.");
            Assert.IsTrue(reply.CompletedAtUtc.HasValue);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedWithWhitespaceOnlySpokenText_KeepsItsTextAndWasNotHeard()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            // A performed audio tag reports only whitespace before any real word.
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, " ", "Hello there."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual("Hello there.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.None, reply.SpokenExtent);
            Assert.IsTrue(reply.HasText, "The bubble and relay must still see text to complete on.");
            Assert.IsTrue(reply.CompletedAtUtc.HasValue);
        }

        [Test]
        public void VoiceWithWordTimings_SpokenTextRunsPastGeneratedText_SettlesCompleteWithTheGeneratedText()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            // The voice's own report runs a little past the reply it was given.
            context.Gateway.ProcessIncoming(WordProgress("Hello there. More", 1, "Hello there. More", ""));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual("Hello there.", reply.DisplayText);
            Assert.AreEqual("Hello there.", reply.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedWithRewordedSpokenText_KeepsTheWholeTextAndSettlesPartial()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("**Hello** there, friend."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            // The voice was given markdown-stripped text, so it never matches the generated text at all.
            context.Gateway.ProcessIncoming(WordProgress("Hello there, friend.", 1, "Hello there,", " friend."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual("**Hello** there, friend.", reply.DisplayText);
            Assert.AreEqual("Hello there,", reply.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Partial, reply.SpokenExtent);
        }

        [Test]
        public void TextOnlyReply_IsNotSpoken()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            context.Handler.SendData(new RTVITtsToggle(false));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Just text."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.AreEqual("Just text.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.NotSpoken, reply.SpokenExtent);
            Assert.AreEqual(string.Empty, reply.SpokenText);
        }

        [Test]
        public void WordTimingReply_ClosesWithTheServersResponseId()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello", " there."));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual("cs-1:r1", reply.ResponseId,
                "The turn's ResponseId must match its CharacterTurnCompleted.ResponseId, not the SDK's own slot id.");
        }

        [Test]
        public void OpenReply_WithWordProgress_ReportsAnUnknownExtentUntilItSettles()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello", " there."));

            TranscriptTurnSnapshot open = CharacterTurns(engine).Single();
            Assert.AreNotEqual(TranscriptTurnState.Committed, open.State);
            Assert.AreEqual(TranscriptSpokenExtent.Unknown, open.SpokenExtent);
            Assert.AreEqual(string.Empty, open.SpokenText);
        }

        [Test]
        public void WordProgressWithoutASegmentId_DoesNotDuplicateTheSpokenSentence()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there. How are you today?"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("Hello there.", "Hello", " there."));
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("Hello there.", "Hello there.", ""));
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("How are you today?", "How", " are you today?"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptSpokenExtent.Partial, reply.SpokenExtent);
            Assert.AreEqual("Hello there. How", reply.SpokenText,
                "A repeated word update with no segment id must not duplicate its sentence.");
        }

        [Test]
        public void WordProgressWithoutASegmentId_EqualTextWithRestartingProgress_KeepsBothCopies()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Yes. Yes."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("Yes.", "Yes.", ""));
            // A second, genuinely different "Yes." segment: its progress starts over instead of extending
            // the first one's, even though the text is identical.
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("Yes.", "Y", "es."));
            context.Gateway.ProcessIncoming(WordProgressWithoutSegmentId("Yes.", "Yes.", ""));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            // Both "Yes." segments finished before the interruption landed, so the spoken text covers the whole
            // generated reply.
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
            Assert.AreEqual("Yes. Yes.", reply.SpokenText,
                "Two segments with equal text must not merge into one just because the text matches; " +
                "progress that restarts means a new segment, so both copies are kept.");
            Assert.AreEqual("Yes. Yes.", reply.DisplayText);
        }

        [Test]
        public void Disconnect_MidReplyWithWordProgress_SettlesPartial_AndKeepsTheWholeReply()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there. How are you today?"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello", " there."));

            context.Transport.RaiseStateChanged(TransportState.Disconnected);

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptSpokenExtent.Partial, reply.SpokenExtent);
            Assert.AreEqual("Hello", reply.SpokenText);
            Assert.AreEqual("Hello there. How are you today?", reply.DisplayText);
            Assert.IsTrue(reply.WasAborted);
            Assert.IsTrue(reply.IsSynthesized);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedMidSentence_KeepsTheWholeReplyAndReportsWhatWasSpoken()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(ReplyLlmText(" How are you today?"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hello there. How are you today?"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello", " there."));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello there.", ""));
            context.Gateway.ProcessIncoming(WordProgress("How are you today?", 2, "How", " are you today?"));
            context.Gateway.ProcessIncoming(WordProgress("How are you today?", 2, "How are", " you today?"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptTurnState.Interrupted, reply.State);
            Assert.AreEqual("Hello there. How are you today?", reply.DisplayText);
            Assert.AreEqual("Hello there. How are", reply.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Partial, reply.SpokenExtent);
        }

        [Test]
        public void VoiceWithWordTimings_InterruptedAfterItsLastWord_KeepsTheWholeReply()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hello there."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello there.", ""));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.IsTrue(reply.WasInterrupted);
            Assert.AreEqual("Hello there.", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
        }

        // The pause between the sentences can stop the bot before the refusal arrives: that stop waits for the
        // answer, so the caption is not cut to its first sentence.
        [TestCase(false)]
        [TestCase(true)]
        public void RefusedInterrupt_ReplyTheServerKeptPlaying_IsNotCutAtItsNextPause(bool pauseFirst)
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            context.Gateway.ProcessIncoming(ReplyLlmText(" How are you today?"));
            // Audio without ids: after a confirmed local interrupt, the SDK closes such a reply at its next stop.
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(WordProgress("Hello there.", 1, "Hello there.", ""));
            context.Handler.SendData(new RTVIInterruptBot());
            if (pauseFirst) context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: false));
            if (!pauseFirst) context.Gateway.ProcessIncoming(Speaking(false));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(WordProgress("How are you today?", 2, "How are you today?", ""));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.IsFalse(reply.WasInterrupted);
            Assert.AreEqual("Hello there. How are you today?", reply.DisplayText);
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
        }

        // Word progress as the server sends it: the whole sentence, split at the word being played, with no
        // spoken field.
        private static ProtocolPacket WordProgress(string sentence, long segmentId, string spokenText,
            string remainingText, string participantId = "participant-1")
        {
            JObject message = new()
            {
                ["type"] = "bot-output",
                ["data"] = new JObject
                {
                    ["text"] = sentence,
                    ["aggregated_by"] = "sentence",
                    ["segment_id"] = segmentId,
                    ["will_be_spoken"] = true,
                    ["spoken_status"] = remainingText.Length == 0 ? "completed" : "in-progress",
                    ["spoken_progress"] = new JObject
                    {
                        ["accumulated_text"] = spokenText,
                        ["remaining_text"] = remainingText
                    }
                }
            };
            return CreateRawPacket(message.ToString(), participantId);
        }

        // Word progress from a voice that sends no segment id: the same wire shape as WordProgress, without
        // "segment_id".
        private static ProtocolPacket WordProgressWithoutSegmentId(string sentence, string spokenText,
            string remainingText, string participantId = "participant-1")
        {
            JObject message = new()
            {
                ["type"] = "bot-output",
                ["data"] = new JObject
                {
                    ["text"] = sentence,
                    ["aggregated_by"] = "sentence",
                    ["will_be_spoken"] = true,
                    ["spoken_status"] = remainingText.Length == 0 ? "completed" : "in-progress",
                    ["spoken_progress"] = new JObject
                    {
                        ["accumulated_text"] = spokenText,
                        ["remaining_text"] = remainingText
                    }
                }
            };
            return CreateRawPacket(message.ToString(), participantId);
        }

        private static TranscriptTurnSnapshot CharacterTurn(RoomTranscriptEngine engine, string characterId) =>
            CharacterTurns(engine).Single(turn => turn.Participant.PlayerOrCharacterId == characterId);
    }
}
