using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Protocol.Messages;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [TestCase(LogLevel.Info, false, "<orphan-placeholder>")]
        [TestCase(LogLevel.Debug, false, "<orphan-placeholder>")]
        [TestCase(LogLevel.Debug, true, "<orphan-placeholder>")]
        [TestCase(LogLevel.Debug, false, null)]
        [TestCase(LogLevel.Debug, false, "")]
        public void OrphanedProcessedFinal_PreservesDeliveryAndLogsOnlyEnabledMetadata(
            LogLevel level, bool disablePlayer, string text)
        {
            RtviTestContext context = CreateContext();
            context.Logger.Level = level;
            if (disablePlayer) context.Logger.DisabledCategory = LogCategory.Player;
            var finals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(finals.Add);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "final-user-transcription", new JObject { ["text"] = text }));

            Assert.That(context.PlayerSession.Transcriptions, Is.Empty,
                "The orphaned final must not start a speaking session.");
            Assert.That(finals, Has.Count.EqualTo(1));
            Assert.That(finals[0].Text == (text ?? string.Empty), Is.True,
                "The orphaned final must still be delivered.");
            LogEntry[] logs = context.Logger.Entries.Where(entry => entry.Category == LogCategory.Player).ToArray();
            bool enabled = level == LogLevel.Debug && !disablePlayer;
            Assert.That(logs, Has.Length.EqualTo(enabled ? 2 : 0),
                "The logger retains disabled calls, so this checks caller-side guards too.");
            foreach (LogEntry log in logs)
            {
                Assert.That(log.Level, Is.EqualTo(LogLevel.Debug));
                StringAssert.Contains($"length={text?.Length ?? 0}", log.Message);
                if (!string.IsNullOrEmpty(text))
                    Assert.That(log.Message.Contains(text), Is.False, "Transcript content must not reach diagnostics.");
            }
        }

        [TestCase(LogLevel.Info)]
        [TestCase(LogLevel.Debug)]
        public void PlayerTranscription_LogsOnlyEnabledMetadataAndPreservesDelivery(LogLevel level)
        {
            const string interim = "<interim-placeholder>";
            const string asrFinal = "<asr-final-placeholder>";
            const string processed = "<processed-placeholder>";
            RtviTestContext context = CreateContext();
            context.Logger.Level = level;

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket(interim, isFinal: false));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket(asrFinal, isFinal: true));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "final-user-transcription",
                new JObject { ["text"] = processed }));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));

            CollectionAssert.AreEqual(
                new[]
                {
                    TranscriptionPhase.Listening,
                    TranscriptionPhase.Interim,
                    TranscriptionPhase.AsrFinal,
                    TranscriptionPhase.Completed
                },
                context.PlayerSession.Transcriptions.Select(entry => entry.Phase).ToArray(),
                "Player transcript delivery must be unchanged.");
            LogEntry[] playerLogs = context.Logger.Entries
                .Where(entry => entry.Category == LogCategory.Player).ToArray();
            foreach (LogEntry log in playerLogs)
            {
                Assert.That(log.Message.Contains(interim), Is.False, "Player transcript text must never reach diagnostics.");
                Assert.That(log.Message.Contains(asrFinal), Is.False, "Player transcript text must never reach diagnostics.");
                Assert.That(log.Message.Contains(processed), Is.False, "Player transcript text must never reach diagnostics.");
            }

            LogEntry[] transcriptionLogs = playerLogs
                .Where(entry => entry.Message.Contains("player transcription")).ToArray();
            Assert.That(transcriptionLogs.Length, Is.EqualTo(level == LogLevel.Debug ? 3 : 0),
                "The recording logger retains disabled calls too; Info must never call a transcript log sink.");
            foreach (LogEntry log in transcriptionLogs)
            {
                Assert.That(log.Level, Is.EqualTo(LogLevel.Debug));
                StringAssert.Contains("length=", log.Message);
            }
        }

        [Test]
        public void PlayerSpeech_OrdinaryCycle_UsesNormalTranscriptionPath()
        {
            RtviTestContext context = CreateContext();

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("working", isFinal: false));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("worked", isFinal: true));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "final-user-transcription",
                new JObject { ["text"] = "Worked" }));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));

            Assert.AreEqual(1, context.PlayerSession.StartedSessionIds.Count);
            Assert.AreEqual(context.PlayerSession.StartedSessionIds, context.PlayerSession.CompletedSessionIds);
            CollectionAssert.AreEqual(
                new[]
                {
                    TranscriptionPhase.Listening,
                    TranscriptionPhase.Interim,
                    TranscriptionPhase.AsrFinal,
                    TranscriptionPhase.Completed
                },
                context.PlayerSession.Transcriptions.Select(entry => entry.Phase).ToArray());
        }

        [Test]
        public void TypedText_MultiplePendingMessages_UsesNewestMessage()
        {
            RtviTestContext context = CreateContext();
            var finals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(finals.Add);

            context.Handler.SendData(new RTVIUserTextMessage("first", "typed-1"));
            context.Handler.SendData(new RTVIUserTextMessage("second", "typed-2"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "final-user-transcription",
                new JObject { ["text"] = "second" }));

            Assert.That(finals.Select(e => (e.MessageId, e.Text)), Is.EqualTo(new[] { ("typed-2", "second") }));
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
        }

        [Test]
        public void PlayerSpeech_DuplicateStart_DoesNotStartSecondSession()
        {
            RtviTestContext context = CreateContext();

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));

            Assert.AreEqual(1, context.PlayerSession.StartedSessionIds.Count);
            Assert.IsTrue(context.Logger.Contains("duplicate user-started-speaking"));
        }

        [Test]
        public void PlayerSpeech_OrphanStopWithoutSession_IsIgnored()
        {
            RtviTestContext context = CreateContext();
            int stoppedEvents = 0;
            context.EventHub.Subscribe<PlayerSpeakingStateChanged>(evt =>
            {
                if (!evt.IsSpeaking) stoppedEvents++;
            });

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));

            Assert.AreEqual(0, stoppedEvents);
            Assert.IsEmpty(context.PlayerSession.Transcriptions);
            Assert.IsTrue(context.Logger.Contains("without an active speech session"));
        }

        [Test]
        public void PlayerSpeech_InterimAfterPause_SynthesizesMatchingStartBeforeNextStop()
        {
            RtviTestContext context = CreateContext();
            int startedEvents = 0;
            int stoppedEvents = 0;
            context.EventHub.Subscribe<PlayerSpeakingStateChanged>(evt =>
            {
                if (evt.IsSpeaking)
                    startedEvents++;
                else
                    stoppedEvents++;
            });

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("first phrase", isFinal: false));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("second phrase", isFinal: false));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));

            Assert.AreEqual(2, startedEvents);
            Assert.AreEqual(2, stoppedEvents);
            Assert.IsFalse(context.Logger.Contains("without a preceding user-started-speaking"));
            Assert.AreEqual(1, context.Handler.LifecycleRepairs.PlayerSpeechStartsInferred);
        }

        // A character starting to speak ends the player's speech once their latest transcript is final, which covers a
        // lost user-stopped-speaking.
        [Test]
        public void PlayerSpeechWithAFinal_WhoseStopWasLost_EndsWhenACharacterStartsReplying()
        {
            RtviTestContext context = CreateSlotContext();
            List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("Tell me about the alarm", isFinal: true));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-stopped-speaking"));
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }),
                "the late stop ends nothing again");

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, true }),
                "the next sentence is not dropped as a duplicate start");
        }

        [Test]
        public void PlayerSpeechWithoutAFinal_IsNotEndedByACharacterSpeaking()
        {
            RtviTestContext context = CreateSlotContext();
            List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);

            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("Tell me", isFinal: false));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));

            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true }),
                "nothing shows the server has closed the player's turn");
        }

        [Test]
        public void UserLlmText_IsUnhandled_AndItsTextIsNeverLogged()
        {
            RtviTestContext context = CreateContext();

            context.Gateway.ProcessIncoming(CreateRawPacket(
                "{\"label\":\"rtvi-ai\",\"type\":\"user-llm-text\",\"data\":{\"text\":\"PRIVATE_USER_TEXT\"}}",
                "participant-1"));

            Assert.IsTrue(context.Logger.Contains("No handler registered; type=user-llm-text"));
            Assert.IsFalse(context.Logger.Contains("PRIVATE_USER_TEXT"));
        }
    }
}
