using System.Collections.Generic;
using System.Linq;
using System.Text;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Character replies replayed in the order the server sends them: bot-llm-started, bot-llm-text deltas,
    ///     a bot-transcription each time the server's buffer holds a sentence end (the whole buffer, so it can
    ///     end mid-word, and it keeps an unfinished end for the next reply), then speech and the turn's
    ///     completion. All text is synthetic.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void BotTranscription_IsOnlyASentenceEnd()
        {
            EventHub eventHub = CreateEventHub();
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            var transcripts = new List<CharacterTranscriptReceived>();
            var lines = new List<CharacterSpokenLine>();
            eventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);
            eventHub.Subscribe<CharacterSpokenLine>(lines.Add);

            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("Hello"));
            gateway.ProcessIncoming(ReplyLlmText(" there."));
            gateway.ProcessIncoming(ReplyBotTranscription("Hello there."));

            Assert.That(transcripts.Select(e => e.SourceKind), Is.EqualTo(new[]
            {
                TranscriptSegmentSourceKind.BotLlmPreview, TranscriptSegmentSourceKind.BotLlmPreview
            }));
            Assert.That(lines, Is.Empty, "A line waits until the character speaks it.");

            gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-1", "cs-1:r1"));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Hello there." }));
            Assert.That(lines[0].CharacterId, Is.EqualTo("char-1"));
            Assert.That(lines[0].ParticipantId, Is.EqualTo("participant-1"));
            Assert.That(lines[0].LineIndex, Is.EqualTo(0));
        }

        [Test]
        public void BotTranscription_WithoutLlmText_PublishesNothing()
        {
            EventHub eventHub = CreateEventHub();
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            var transcripts = new List<CharacterTranscriptReceived>();
            var lines = new List<string>();
            eventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);
            eventHub.Subscribe<CharacterSpokenLine>(line => lines.Add(line.Text));

            gateway.ProcessIncoming(ReplyBotTranscription("Hello there."));
            gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-1", "cs-1:r1"));

            Assert.That(transcripts, Is.Empty);
            Assert.That(lines, Is.Empty);
        }

        [Test]
        public void GeneratedText_IsNotSpoken_UnlessTheServerSaysSo()
        {
            EventHub eventHub = CreateEventHub();
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            registry.RegisterCharacter(new TestCharacterAgent("char-2", "Ravi"));
            registry.SetParticipantId("char-2", "participant-2");
            var received = new List<(TranscriptSegmentSourceKind, bool)>();
            eventHub.Subscribe<CharacterTranscriptReceived>(e => received.Add((e.SourceKind, e.IsSpoken)));

            gateway.ProcessIncoming(ReplyLlmText("Hello there."));
            gateway.ProcessIncoming(CreateBotTranscriptionPacket("bot-llm-text", "Hi again.", "participant-2",
                spoken: true));
            gateway.ProcessIncoming(CreateBotTranscriptionPacket("bot-output", "Hello there.", "participant-1"));

            Assert.That(received, Is.EqualTo(new[]
            {
                (TranscriptSegmentSourceKind.BotLlmPreview, false),
                (TranscriptSegmentSourceKind.BotLlmPreview, true),
                (TranscriptSegmentSourceKind.BotOutput, true)
            }));
        }

        [Test]
        public void BotTranscriptionUsedAsASentenceEnd_LogsLengthOnly()
        {
            RtviTestContext context = CreateContext();
            RegisterReplyCharacter(context.Registry);

            context.Gateway.ProcessIncoming(ReplyLlmText("<reply-placeholder>"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("<leaked-tail><reply-placeholder>"));

            Assert.IsTrue(context.Logger.Contains(
                "Used bot-transcription as a sentence end: participant=participant-1, length=32"));
            Assert.IsFalse(context.Logger.Contains("placeholder>"));
        }

        [Test]
        public void Reply_IsOneBubbleWithTheCompleteLlmText_AndCommitsWhenTheTurnCompletes()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            var lines = new List<string>();
            eventHub.Subscribe<CharacterSpokenLine>(line => lines.Add(line.Text));

            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("Hello! I am Conv"));
            gateway.ProcessIncoming(ReplyBotTranscription("Hello! I am Conv"));
            gateway.ProcessIncoming(ReplyLlmText("ai. How"));
            gateway.ProcessIncoming(ReplyBotTranscription("ai. How"));
            gateway.ProcessIncoming(ReplyLlmText(" can I help?"));
            gateway.ProcessIncoming(ReplyBotTranscription(" can I help?"));
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            ProcessReplyEnd(gateway, "cs-1:r1", wasInterrupted: false);

            TranscriptTurnSnapshot reply = CharacterTurns(transcriptEngine).Single();
            Assert.AreEqual("Hello! I am Convai. How can I help?", reply.DisplayText);
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.AreEqual(TranscriptSegmentSourceKind.BotLlmPreview, reply.PrimaryTextSource);
            Assert.That(lines, Is.EqualTo(new[] { "Hello!", "I am Convai.", "How can I help?" }),
                "One spoken line per sentence, released when the character starts speaking.");
        }

        [Test]
        public void InterruptedReply_UnfinishedEnd_DoesNotLeakIntoTheNextReply()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            var lines = new List<string>();
            eventHub.Subscribe<CharacterSpokenLine>(line => lines.Add(line.Text));

            // " And the next step is" holds no sentence end, so the server never sends it as
            // bot-transcription and keeps it in its buffer when the reply is interrupted.
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("First answer."));
            gateway.ProcessIncoming(ReplyBotTranscription("First answer."));
            gateway.ProcessIncoming(ReplyLlmText(" And the next step is"));
            ProcessReplyEnd(gateway, "cs-1:r1", wasInterrupted: true);

            // The server puts that unfinished end in front of the next reply's first bot-transcription.
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("Sure."));
            gateway.ProcessIncoming(ReplyBotTranscription(" And the next step isSure."));
            gateway.ProcessIncoming(ReplyLlmText(" Here it is."));
            gateway.ProcessIncoming(ReplyBotTranscription(" Here it is."));
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            ProcessReplyEnd(gateway, "cs-1:r2", wasInterrupted: false);

            TranscriptTurnSnapshot[] replies = CharacterTurns(transcriptEngine)
                .OrderBy(turn => turn.RoomSequence)
                .ToArray();
            Assert.AreEqual(2, replies.Length);
            Assert.AreEqual("First answer. And the next step is", replies[0].DisplayText);
            Assert.IsTrue(replies[0].WasInterrupted);
            Assert.AreEqual("Sure. Here it is.", replies[1].DisplayText);
            Assert.That(lines, Is.EqualTo(new[] { "First answer.", "Sure.", "Here it is." }),
                "The interrupted reply's unfinished end is never a spoken line.");
        }

        [Test]
        public void CharacterTextWhileAnEchoIsPending_DoesNotCancelTheEcho()
        {
            EventHub eventHub = CreateEventHub();
            var playerSession = new RecordingPlayerSession();
            RTVIHandler handler = CreateHandler(eventHub, playerSession, out ProtocolGateway gateway,
                out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            int starts = 0;
            eventHub.Subscribe<PlayerSpeakingStateChanged>(e =>
            {
                if (e.IsSpeaking) starts++;
            });

            handler.SendData(new RTVIUserTextMessage("hello", "typed-1"));
            gateway.ProcessIncoming(ReplyLlmText("Still finishing the last answer"));
            gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));
            gateway.ProcessIncoming(CreateUserTranscriptionPacket("hello", isFinal: true));
            gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));

            Assert.That(starts, Is.Zero);
            Assert.That(playerSession.StartedSessionIds, Is.Empty);
        }

        [Test]
        public void Reply_WithBotOutputAndSpeakingStartedBetweenDeltas_IsOneTurnWithUnchangedGeneratedLines()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            var lines = new List<string>();
            eventHub.Subscribe<CharacterSpokenLine>(line => lines.Add(line.Text));

            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("Hello! I am Conv"));
            // bot-started-speaking lands between two bot-llm-text deltas, the way the server can interleave it.
            gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-1", "cs-1:r1"));
            gateway.ProcessIncoming(ReplyLlmText("ai. How can I help?"));
            gateway.ProcessIncoming(ReplyBotOutput("Hello! I am Convai. How can I help?",
                segmentId: 1, spokenStatus: "new", accumulatedText: "", remainingText: "Hello! I am Convai. How can I help?"));
            gateway.ProcessIncoming(ReplyBotOutput("Hello! I am Convai. How can I help?",
                segmentId: 1, spokenStatus: "completed", accumulatedText: "Hello! I am Convai. How can I help?", remainingText: ""));
            gateway.ProcessIncoming(ReplyBotTranscription("Hello! I am Convai. How can I help?"));
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            ProcessReplyEnd(gateway, "cs-1:r1", wasInterrupted: false);

            TranscriptTurnSnapshot reply = CharacterTurns(transcriptEngine).Single();
            Assert.AreEqual("Hello! I am Convai. How can I help?", reply.DisplayText);
            Assert.AreEqual(TranscriptTurnState.Committed, reply.State);
            Assert.That(lines, Is.EqualTo(new[] { "Hello! I am Convai. How can I help?" }),
                "The reply's first word-timing update comes after it started speaking, so its lines stay the " +
                "generated sentences.");
        }

        [Test]
        public void TwoParticipants_WithInterleavedLlmTextDeltas_ProduceSeparateTurnsWithOwnText()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            CreateHandler(eventHub, out ProtocolGateway gateway, out TestAgentRegistry registry);
            RegisterReplyCharacter(registry);
            registry.RegisterCharacter(new TestCharacterAgent("char-2", "Ravi"));
            registry.SetParticipantId("char-2", "participant-2");

            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-2"));
            gateway.ProcessIncoming(ReplyLlmText("Hello", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText("Hi", "participant-2"));
            gateway.ProcessIncoming(ReplyLlmText(" there.", "participant-1"));
            gateway.ProcessIncoming(ReplyLlmText(" friend.", "participant-2"));

            TranscriptTurnSnapshot[] replies = CharacterTurns(transcriptEngine);
            Assert.AreEqual(2, replies.Length);
            Assert.AreEqual("Hello there.",
                replies.Single(reply => reply.Participant.PlayerOrCharacterId == "char-1").DisplayText);
            Assert.AreEqual("Hi friend.",
                replies.Single(reply => reply.Participant.PlayerOrCharacterId == "char-2").DisplayText);
        }

        private static void RegisterReplyCharacter(TestAgentRegistry registry)
        {
            registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            registry.SetParticipantId("char-1", "participant-1");
        }

        private static ProtocolPacket ReplyLlmText(string text, string participantId = "participant-1") =>
            CreateBotTranscriptionPacket("bot-llm-text", text, participantId);

        private static ProtocolPacket ReplyBotTranscription(string text, string participantId = "participant-1") =>
            CreateBotTranscriptionPacket("bot-transcription", text, participantId);

        private static ProtocolPacket ReplyBotOutput(
            string text,
            string participantId = "participant-1",
            long? segmentId = null,
            string spokenStatus = null,
            string accumulatedText = null,
            string remainingText = null)
        {
            JObject data = new()
            {
                ["text"] = text,
                ["spoken"] = true
            };
            if (segmentId.HasValue) data["segment_id"] = segmentId.Value;
            if (spokenStatus != null) data["spoken_status"] = spokenStatus;
            if (accumulatedText != null || remainingText != null)
                data["spoken_progress"] = new JObject
                {
                    ["accumulated_text"] = accumulatedText ?? string.Empty,
                    ["remaining_text"] = remainingText ?? string.Empty
                };

            JObject outer = new()
            {
                ["type"] = "bot-output",
                ["data"] = data
            };

            return new ProtocolPacket(
                Encoding.UTF8.GetBytes(outer.ToString()),
                participantId,
                true);
        }

        private static void ProcessReplyEnd(ProtocolGateway gateway, string responseId, bool wasInterrupted)
        {
            gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-1", responseId));
            gateway.ProcessIncoming(CreateBotSpeechPacket("bot-stopped-speaking", "participant-1", responseId));
            gateway.ProcessIncoming(CreateRawPacket(new JObject
            {
                ["type"] = "bot-turn-completed", ["response_id"] = responseId, ["was_interrupted"] = wasInterrupted
            }.ToString(), "participant-1"));
        }
    }
}
