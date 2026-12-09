using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Transcripts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Replays what core-service sends while a character's reply calls a tool: the function-call messages of
    ///     Pipecat's RTVI observer, the model's next round, and the one completion the server sends after the last
    ///     round (core-service docs/VOICE_TURN_BOUNDARIES.md, "Output boundaries": a round that continues the reply
    ///     sends none).
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void ToolCallMessages_PublishOneEventPerStage()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterToolCallChanged> toolCalls = Collect<CharacterToolCallChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Let me check."));
            context.Gateway.ProcessIncoming(ToolCallStarted("get_weather"));
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1", "get_weather",
                new JObject { ["city"] = "Paris" }));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1", functionName: "get_weather",
                result: new JObject { ["sky"] = "clear" }));

            Assert.That(toolCalls.Select(e => e.Stage), Is.EqualTo(new[]
            {
                CharacterToolCallStage.Started, CharacterToolCallStage.InProgress, CharacterToolCallStage.Stopped
            }));
            Assert.That(toolCalls.Select(e => e.ToolCallId), Is.EqualTo(new[] { string.Empty, "call-1", "call-1" }));
            Assert.That(toolCalls.Select(e => e.FunctionName), Is.All.EqualTo("get_weather"));
            Assert.That(toolCalls.Select(e => e.CharacterId), Is.All.EqualTo("char-1"));
            Assert.That(toolCalls.Select(e => e.TurnId), Is.All.EqualTo(transcripts.Single().TurnId));
            Assert.AreEqual("{\"city\":\"Paris\"}", toolCalls[1].ArgumentsJson);
            Assert.AreEqual("{\"sky\":\"clear\"}", toolCalls[2].ResultJson);
            Assert.IsFalse(toolCalls[2].Cancelled);
        }

        // Tools the server reports at its default level send only the call's id.
        [Test]
        public void ToolCallReportedByIdOnly_LeavesTheOtherFieldsEmpty()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterToolCallChanged> toolCalls = Collect<CharacterToolCallChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1", cancelled: true));

            Assert.That(toolCalls, Has.Count.EqualTo(3));
            Assert.That(toolCalls.Select(e => e.FunctionName), Is.All.Empty);
            Assert.That(toolCalls.Select(e => e.ArgumentsJson), Is.All.Empty);
            Assert.That(toolCalls.Select(e => e.ResultJson), Is.All.Empty);
            Assert.IsTrue(toolCalls[2].Cancelled);
        }

        [Test]
        public void ToolCallArgumentsAndResults_AreNeverLogged()
        {
            RtviTestContext context = CreateSlotContext();

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1", "find_address",
                new JObject { ["street"] = "secret street" }));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1", result: new JValue("secret result")));

            Assert.IsTrue(context.Logger.Contains("toolCallId=call-1"));
            Assert.IsFalse(context.Logger.Contains("secret"));
        }

        // The model's next round arrives as another bot-llm-started for the same reply; diagnostics must not
        // read like a new reply started.
        [Test]
        public void ContinuedRound_LogsItsRoundNumberInsteadOfANewReply()
        {
            RtviTestContext context = CreateToolRoundContext();

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));

            Assert.IsTrue(context.Logger.Contains("Character LLM continued for participant: participant-1, round=2"));
            Assert.AreEqual(1, context.Logger.Entries.Count(entry =>
                    entry.Message.Contains("Character LLM started for participant: participant-1")),
                "only round 1 is a new reply");
        }

        // With character speech off, a reply held for its tool call's next round is not a completion; diagnostics
        // must say so instead of being silent.
        [Test]
        public void SpeechOffReplyHeldForItsToolCall_LogsAHeldLine()
        {
            RtviTestContext context = CreateToolRoundContext();
            context.Handler.SendData(new RTVITtsToggle(false));

            ProcessRoundThatCallsATool(context);

            Assert.IsTrue(context.Logger.Contains(
                "Character reply held for its next tool-call round: participant=participant-1"));
        }

        [Test]
        public void McpToolHeartbeat_IsPublishedAsAHeartbeat()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterToolCallChanged> toolCalls = Collect<CharacterToolCallChanged>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(McpToolHeartbeat("call-1", 5000));

            CharacterToolCallChanged heartbeat = toolCalls.Last();
            Assert.AreEqual(CharacterToolCallStage.Heartbeat, heartbeat.Stage);
            Assert.AreEqual("call-1", heartbeat.ToolCallId);
            Assert.AreEqual("mcp_weather_lookup", heartbeat.FunctionName);
            Assert.AreEqual(toolCalls[0].TurnId, heartbeat.TurnId);
        }

        // Without lip-sync round 1's audio plays before the model's next round starts, and the server sends no
        // completion for round 1. The tool can return while round 1 still plays or after its audio ended.
        [TestCase(true)]
        [TestCase(false)]
        public void ToolReply_IsOneReplyWithOneCompletion(bool toolReturnsWhileRound1Plays)
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            if (toolReturnsWhileRound1Plays) context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(Speaking(false));
            if (!toolReturnsWhileRound1Plays) context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            Assert.That(completions, Is.Empty, "the model's next round follows the tool call");
            Assert.That(delay.Pending, Is.Zero, "no completion is held, so there is nothing to wait for");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("It is sunny."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            string turnId = transcripts.First().TurnId;
            Assert.That(transcripts.Select(e => e.TurnId), Is.All.EqualTo(turnId));
            Assert.That(speech.Select(e => e.TurnId), Is.All.EqualTo(turnId));
            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(turnId, completion.TurnId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
            TranscriptTurnSnapshot turn = CharacterTurns(transcriptEngine).Single();
            StringAssert.Contains("Let me check.", turn.DisplayText);
            StringAssert.Contains("It is sunny.", turn.DisplayText);
            Assert.AreEqual(TranscriptTurnState.Committed, turn.State);
        }

        // With lip-sync the server holds round 1's audio, so the model's next round can start before round 1 has
        // spoken. Each round's audio can carry its own response id. Round 1's audio ending does not end the reply;
        // the one completion after the last round does.
        [Test]
        public void ToolReply_Round1PlayingAfterTheNextRoundStarted_IsEndedByTheOneCompletion()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            List<CharacterSpeechStateChanged> speech = Collect<CharacterSpeechStateChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(ReplyText("It is sunny."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            Assert.That(completions, Is.Empty, "round 1's audio ending does not end the reply");

            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r2"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r2"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual("cs-1:r2", completion.ResponseId);
            Assert.That(speech.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, true, false }));
            Assert.That(speech.Select(e => e.TurnId), Is.All.EqualTo(completion.TurnId));
        }

        // A reply that used the vision tool, in the order production sent it on 2026-11-13: a silent round that
        // only calls the tool, the answer's round, then one bot-turn-completed together with the speech stop. The
        // SDK used to wait for a completion per round, dropped this one as round 1's, and the lost-completion
        // repair closed the reply 10 s after its speech stopped.
        [Test]
        public void VisionToolReply_AsSentLive_CompletesOnceAtItsCompletion()
        {
            var delay = new ManualDelay();
            var repairDelay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            context.Handler.CharacterResponses.ReplyCloseDelay = repairDelay.Delay;
            using var transcriptEngine = new RoomTranscriptEngine(context.EventHub);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context, text: null);
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("I can see a red mug."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r27"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r27"));
            Assert.That(completions, Is.Empty);

            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r27"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.That(transcripts.Select(e => e.TurnId), Is.All.EqualTo(completion.TurnId));
            Assert.AreEqual("cs-1:r27", completion.ResponseId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized, "the server's completion, not the repair, ends the reply");
            TranscriptTurnSnapshot turn = CharacterTurns(transcriptEngine).Single();
            Assert.AreEqual(completion.TurnId, turn.TurnId);
            Assert.AreEqual(TranscriptTurnState.Committed, turn.State);
            Assert.IsTrue(context.Logger.Contains("Character LLM continued for participant: participant-1, round=2"));
            Assert.IsFalse(context.Logger.Contains("Dropped bot-turn-completed"));
            Assert.That(delay.Pending, Is.Zero, "nothing was held for a next round");

            repairDelay.Elapse();
            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.AreEqual(0, context.Handler.CharacterResponses.RepliesClosed);
        }

        // abstain is core-service's tool that asks for no next round (pipelines/bot.py). It sends llm-no-response,
        // and its stop and the round's completion can arrive in either order; the completion ends the reply.
        [TestCase(true)]
        [TestCase(false)]
        public void AbstainingToolCall_CompletesWithoutWaitingForANextRound(bool stopFirst)
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "llm-no-response", new JObject { ["reason"] = "abstain" }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            if (stopFirst) context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            Assert.That(completions, Is.Empty);
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.That(completions, Has.Count.EqualTo(1), "the round's completion ends the reply");
            if (!stopFirst) context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));

            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.IsFalse(completions[0].IsSynthesized);
            Assert.That(delay.Pending, Is.Zero);
        }

        // A tool that asks for no next round without saying so (run_llm=False): core-service sends the reply's
        // completion after the tool's result (tts/bot_turn_complete_mixin.py), and the wire does not say no round
        // follows. The reply ends once no round started within the wait after that completion. A running tool
        // (here an MCP tool's heartbeat) keeps the reply open as long as it runs.
        [Test]
        public void ToolWithoutANextRound_CompletesWhenTheWaitEnds()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context, "Done.");
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(McpToolHeartbeat("call-1", 5000));
            Assert.That(delay.Pending, Is.Zero, "the tool is still running");
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.That(completions, Is.Empty);
            Assert.That(delay.Requested, Is.EqualTo(new[] { CharacterResponseState.NextToolRoundWaitMs }));

            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        // With character speech off the SDK made the held completion, so the one the wait releases is synthesized.
        [Test]
        public void TextOnlyToolWithoutANextRound_CompletesWhenTheWaitEnds()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Handler.SendData(new RTVITtsToggle(false));

            ProcessRoundThatCallsATool(context, "Done.");
            Assert.That(delay.Pending, Is.Zero, "the tool is still running");
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            Assert.That(completions, Is.Empty);
            Assert.That(delay.Requested, Is.EqualTo(new[] { CharacterResponseState.NextToolRoundWaitMs }));

            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // The disconnect ends the reply that waits for its next round, as it ends every open reply. A wait armed
        // before the connection dropped belongs to the old session and ends nothing more.
        [Test]
        public void Disconnect_CancelsTheWaitForTheNextRound()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.That(delay.Pending, Is.EqualTo(1), "the reply waits for the model's next round");

            context.Transport.RaiseStateChanged(TransportState.Disconnected);
            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasAborted);
            Assert.AreEqual("disconnected", completion.AbortReason);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // The player speaking while the tool runs: the server cancels the call and runs no next round. The
        // interruption clears the pending completion (tts/bot_turn_complete_mixin.py), and without lip-sync ids
        // the server sends no interrupted completion either.
        [Test]
        public void PlayerSpeakingWhileTheToolRuns_EndsTheReplyAsInterrupted()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1", cancelled: true));
            delay.Elapse();
            Assert.That(completions, Is.Empty, "the player's interruption closes the reply");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(transcripts.Single().TurnId, completion.TurnId);
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // The player's start does not change the held reply, so a wait that began before it still ends. It leaves
        // the reply to the interruption and does not wait again; the player's stop closes the reply.
        [Test]
        public void PlayerSpeakingWhileTheReplyWaitsForItsNextRound_EndsTheReplyAsInterrupted()
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.That(delay.Pending, Is.EqualTo(1), "the reply waits for the model's next round");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));

            delay.Elapse();
            Assert.That(completions, Is.Empty, "the player's interruption closes the reply");
            Assert.That(delay.Pending, Is.Zero, "the reply does not wait again");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(transcripts.Single().TurnId, completion.TurnId);
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // An interrupt sent while the reply waits for its next round can find nothing to stop, and the server
        // refuses it. The reply is kept: the next round, which can speak before its bot-llm-started, continues
        // it, and without one the wait ends it. Either way it completes once, not interrupted. A wait that ends
        // before the refusal arrives leaves the reply to the answer.
        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void RefusedInterruptWhileTheReplyWaitsForItsNextRound_CompletesOnceAfterTheLastRound(
            bool nextRoundFollows, bool waitEndsFirst)
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            // The server completes the reply after the tool's result only when no round follows; a reply that
            // continues gets its one completion after the next round.
            if (!nextRoundFollows) context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Handler.SendData(new RTVIInterruptBot());
            if (waitEndsFirst)
            {
                delay.Elapse();
                Assert.That(completions, Is.Empty, "the interrupt's answer decides how the reply ends");
            }

            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: false));

            if (nextRoundFollows)
            {
                context.Gateway.ProcessIncoming(Speaking(true));
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
                delay.Elapse();
                Assert.That(completions, Is.Empty, "the next round continues the reply");
                context.Gateway.ProcessIncoming(ReplyText("It is sunny."));
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
                context.Gateway.ProcessIncoming(Speaking(false));
                context.Gateway.ProcessIncoming(TurnCompleted(false));
            }
            else
            {
                delay.Elapse();
            }

            CharacterTurnCompleted completion = completions.Single();
            Assert.That(transcripts.Select(e => e.TurnId), Is.All.EqualTo(completion.TurnId));
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
        }

        // An interrupt the server carried out ends the waiting reply once, as interrupted, whether its wait ran out
        // before the answer or after.
        [TestCase(false)]
        [TestCase(true)]
        public void ConfirmedInterruptWhileTheReplyWaitsForItsNextRound_EndsItOnceAsInterrupted(bool waitEndsFirst)
        {
            var delay = new ManualDelay();
            RtviTestContext context = CreateToolRoundContext(delay);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            context.Handler.SendData(new RTVIInterruptBot());
            if (waitEndsFirst) delay.Elapse();
            context.Gateway.ProcessIncoming(InterruptAnswer(succeeded: true));
            delay.Elapse();

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsTrue(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
        }

        // Word timings across the rounds of one reply: the room transcript keeps the reply open while it waits for
        // its next round, and settles it once, at the server's one completion after the last round, with every
        // round's text heard.
        [Test]
        public void ToolReply_SettlesCompleteAfterTheLastRound()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            using var engine = new RoomTranscriptEngine(context.EventHub);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Let me check."));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(WordProgress("Let me check.", 1, "Let me check.", ""));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            Assert.AreNotEqual(TranscriptTurnState.Committed, CharacterTurns(engine).Single().State,
                "the reply waits for its next round");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" It is sunny."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(WordProgress("It is sunny.", 2, "It is sunny.", ""));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            TranscriptTurnSnapshot reply = CharacterTurns(engine).Single();
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.IsFalse(reply.WasInterrupted);
            Assert.AreEqual("Let me check. It is sunny.", reply.DisplayText);
            Assert.AreEqual(reply.DisplayText, reply.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Complete, reply.SpokenExtent);
        }

        // With character speech off the server sends no completions; the reply ends with its last round's text.
        [Test]
        public void TextOnlyToolReply_CompletesAfterItsLastRound()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Handler.SendData(new RTVITtsToggle(false));

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            Assert.That(completions, Is.Empty, "the model's next round follows the tool call");
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("It is sunny."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.That(transcripts.Select(e => e.TurnId), Is.All.EqualTo(completion.TurnId));
            Assert.IsTrue(completion.IsSynthesized);
        }

        [Test]
        public async Task PushToTalk_WaitsForTheAnswersLastRound()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            using PttReleaseCoordinator session = WirePushToTalk(context);
            session.TryPress("participant-1", false, null, 0);
            await session.ReleaseAsync();

            ProcessRoundThatCallsATool(context);
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));

            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        // One reply, one entry, one segment per model round, finalized by the server's one completion after the
        // answer's round.
        [Test]
        public void ToolReply_IsOneEntryWithOneSegmentPerRound()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Let me check."));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("It is"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" sunny."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.Text, entry.IsFinal, entry.Outcome),
                Is.EqualTo(("Let me check. It is sunny.", true, TranscriptOutcome.Completed)));
            Assert.That(entry.Segments.Select(segment => (segment.Text, segment.IsFinal, segment.OutputId)),
                Is.EqualTo(new[] { ("Let me check.", true, (string)null), ("It is sunny.", true, (string)null) }));
        }

        // At a round boundary one space is added only when neither side has whitespace there.
        [TestCase("Let me check.", "It is sunny.", "Let me check. It is sunny.")]
        [TestCase("Let me check. ", "It is sunny.", "Let me check. It is sunny.")]
        [TestCase("Let me check.", " It is sunny.", "Let me check. It is sunny.")]
        [TestCase("Let me check.\n", "It is sunny.", "Let me check.\nIt is sunny.")]
        public void RoundBoundary_JoinsWithOneSpaceOnlyWhenNeitherSideHasWhitespace(
            string round1, string round2, string expected)
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText(round1));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText(round2));

            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That(entry.Text, Is.EqualTo(expected));
            Assert.That(entry.Segments.Select(segment => segment.Text), Is.EqualTo(new[] { round1, round2 }));
        }

        // Inside a round nothing is added: repeated and whitespace-only pieces stay as sent.
        [Test]
        public void TextInsideARound_JoinsVerbatim()
        {
            RtviTestContext context = CreateToolRoundContext(new ManualDelay());
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            foreach (string piece in new[] { "Ha", "ha", "\n\n", "ha", "ha", "!" })
                context.Gateway.ProcessIncoming(ReplyLlmText(piece));

            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That(entry.Text, Is.EqualTo("Haha\n\nhaha!"));
            Assert.That(entry.Segments.Single().Text, Is.EqualTo("Haha\n\nhaha!"));
        }

        private static RtviTestContext CreateToolRoundContext(ManualDelay delay = null)
        {
            RtviTestContext context = CreateContext(
                delay: delay == null ? null : (Func<int, CancellationToken, Task>)delay.Delay);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            return context;
        }

        // Round 1 of a reply that calls a tool, in core-service's order (services/llm_service.py): the tool is
        // announced and starts running before the round's bot-llm-stopped.
        private static void ProcessRoundThatCallsATool(RtviTestContext context, string text = "Let me check.")
        {
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            if (text != null) context.Gateway.ProcessIncoming(ReplyText(text));
            context.Gateway.ProcessIncoming(ToolCallStarted());
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
        }

        // The handler's wait for a next tool-call round, finished only when a test says the time has passed.
        private sealed class ManualDelay
        {
            private readonly List<TaskCompletionSource<bool>> _pending = new();

            public int Pending => _pending.Count;

            // The wait each armed delay asked for, in milliseconds.
            public List<int> Requested { get; } = new();

            public Task Delay(int milliseconds, CancellationToken token)
            {
                Requested.Add(milliseconds);
                var tick = new TaskCompletionSource<bool>();
                _pending.Add(tick);
                return tick.Task;
            }

            // The handler resumes with ConfigureAwait(false). Under Unity's synchronization context that resumption
            // is queued to the thread pool; without one it runs inline, so the release is done when this returns.
            public void Elapse()
            {
                TaskCompletionSource<bool>[] due = _pending.ToArray();
                _pending.Clear();
                SynchronizationContext context = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try
                {
                    foreach (TaskCompletionSource<bool> tick in due) tick.SetResult(true);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                }
            }
        }

        // Pipecat's RTVI observer (processors/frameworks/rtvi/observer.py) puts the fields in data. The name,
        // arguments and result are there only for tools the server reports by name or in full, and
        // llm-function-call-started never carries the call's id.
        private static ProtocolPacket ToolCallStarted(string functionName = null) =>
            CreateInboundPacket("llm-function-call-started", "participant-1",
                functionName == null ? new JObject() : new JObject { ["function_name"] = functionName });

        private static ProtocolPacket ToolCallInProgress(string toolCallId, string functionName = null,
            JObject arguments = null)
        {
            var data = new JObject { ["tool_call_id"] = toolCallId };
            if (functionName != null) data["function_name"] = functionName;
            if (arguments != null) data["arguments"] = arguments;
            return CreateInboundPacket("llm-function-call-in-progress", "participant-1", data);
        }

        private static ProtocolPacket ToolCallStopped(string toolCallId, bool cancelled = false,
            string functionName = null, JToken result = null)
        {
            var data = new JObject { ["tool_call_id"] = toolCallId, ["cancelled"] = cancelled };
            if (functionName != null) data["function_name"] = functionName;
            if (result != null) data["result"] = result;
            return CreateInboundPacket("llm-function-call-stopped", "participant-1", data);
        }

        // An MCP tool's liveness tick (services/mcp/client.py), sent as a server-message every five seconds.
        private static ProtocolPacket McpToolHeartbeat(string toolCallId, int elapsedMs) =>
            CreateServerMessagePacket("mcp-tool-heartbeat", new JObject
            {
                ["tool_call_id"] = toolCallId,
                ["function_name"] = "mcp_weather_lookup",
                ["elapsed_ms"] = elapsedMs
            }, "participant-1");
    }
}
