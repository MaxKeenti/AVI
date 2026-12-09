using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [TestCase("bot-llm-text", TranscriptSegmentSourceKind.BotLlmPreview, TranscriptLifecycle.Streaming, LogLevel.Info)]
        [TestCase("bot-output", TranscriptSegmentSourceKind.BotOutput, TranscriptLifecycle.Stable, LogLevel.Info)]
        [TestCase("bot-llm-text", TranscriptSegmentSourceKind.BotLlmPreview, TranscriptLifecycle.Streaming, LogLevel.Debug)]
        [TestCase("bot-output", TranscriptSegmentSourceKind.BotOutput, TranscriptLifecycle.Stable, LogLevel.Debug)]
        public void CharacterTranscription_LogsOnlyEnabledMetadataAndPreservesDelivery(
            string route, TranscriptSegmentSourceKind source, TranscriptLifecycle lifecycle, LogLevel level)
        {
            const string text = "<transcript-placeholder>";
            RtviTestContext context = CreateContext();
            context.Logger.Level = level;
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "<character-placeholder>"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var received = new List<CharacterTranscriptReceived>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(received.Add);

            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(route, text, "participant-1"));

            Assert.That(received, Has.Count.EqualTo(1));
            Assert.That(received[0].Text == text, Is.True, "Transcript delivery must be unchanged.");
            Assert.That(received[0].SourceKind, Is.EqualTo(source));
            Assert.That(received[0].Lifecycle, Is.EqualTo(lifecycle));
            LogEntry[] logs = context.Logger.Entries.Where(entry =>
                entry.Source == "RTVIHandler" &&
                (entry.Category == LogCategory.Character || entry.Category == LogCategory.Events)).ToArray();
            Assert.That(logs.Length, Is.EqualTo(level == LogLevel.Debug ? 2 : 0),
                "The recording logger retains disabled calls too; Info must never call a transcript log sink.");
            foreach (LogEntry log in logs)
            {
                Assert.That(log.Level, Is.EqualTo(LogLevel.Debug));
                Assert.That(log.Message.Contains(text), Is.False, "Transcript content must never reach diagnostics.");
                StringAssert.Contains("participant=participant-1", log.Message);
                StringAssert.Contains($"length={text.Length}", log.Message);
                StringAssert.Contains($"source={source}", log.Message);
                StringAssert.Contains($"lifecycle={lifecycle}", log.Message);
            }
        }

        [TestCase("bot-llm-text", LogLevel.Info)]
        [TestCase("bot-output", LogLevel.Info)]
        [TestCase("bot-llm-text", LogLevel.Debug)]
        [TestCase("bot-output", LogLevel.Debug)]
        public void CharacterTranscription_MatchingATypedLine_IsDeliveredWithoutLoggingText(string route, LogLevel level)
        {
            const string text = "<typed-placeholder>";
            RtviTestContext context = CreateContext();
            context.Logger.Level = level;
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "<character-placeholder>"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            context.Handler.SendData(new RTVIUserTextMessage(text, "typed-placeholder-id"));
            context.Logger.Entries.Clear();
            int delivered = 0;
            context.EventHub.Subscribe<CharacterTranscriptReceived>(_ => delivered++);

            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(route, text, "participant-1"));

            Assert.That(delivered, Is.EqualTo(1), "A reply that uses the player's words is still the character's reply.");
            LogEntry[] logs = context.Logger.Entries.Where(entry =>
                entry.Source == "RTVIHandler").ToArray();
            Assert.That(logs.Length, Is.EqualTo(level == LogLevel.Debug ? 2 : 0));
            foreach (LogEntry log in logs)
                Assert.That(log.Message.Contains(text), Is.False, "Transcript content must never reach diagnostics.");
        }

        [TestCase(LogCategory.Character, LogCategory.Events)]
        [TestCase(LogCategory.Events, LogCategory.Character)]
        public void CharacterTranscription_RespectsEachDiagnosticCategory(LogCategory disabled, LogCategory retained)
        {
            RtviTestContext context = CreateContext();
            context.Logger.DisabledCategory = disabled;
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "<character-placeholder>"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket("bot-output", "<placeholder>", "participant-1"));
            LogEntry[] logs = context.Logger.Entries.Where(entry =>
                entry.Source == "RTVIHandler").ToArray();
            Assert.That(logs, Has.Length.EqualTo(1));
            Assert.That(logs[0].Category, Is.EqualTo(retained));
        }

        [TestCase("bot-output", LogCategory.Character)]
        [TestCase("bot-output", LogCategory.Events)]
        public void CharacterDiagnostics_CategoryOverrideWorksWhenDefaultDebugIsDisabled(
            string route, LogCategory enabledCategory)
        {
            const string text = "<transcript-placeholder>";
            RtviTestContext context = CreateContext();
            context.Logger.Level = LogLevel.Info;
            context.Logger.CategoryLevels[enabledCategory] = LogLevel.Debug;
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "<character-placeholder>"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            int delivered = 0;
            context.EventHub.Subscribe<CharacterTranscriptReceived>(_ => delivered++);

            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(route, text, "participant-1"));

            Assert.That(delivered, Is.EqualTo(1));
            LogEntry[] logs = context.Logger.Entries.Where(entry =>
                entry.Source == "RTVIHandler" && entry.Level == LogLevel.Debug).ToArray();
            Assert.That(logs, Has.Length.EqualTo(1));
            Assert.That(logs[0].Category, Is.EqualTo(enabledCategory));
            Assert.That(logs[0].Message.Contains(text), Is.False, "Transcript content must never reach diagnostics.");
            StringAssert.Contains($"length={text.Length}", logs[0].Message);
        }

        [Test]
        public void BotReady_SignalsResolvedCharacter()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterReadySignalled captured = default;
            context.EventHub.Subscribe<CharacterReadySignalled>(signal => captured = signal);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1"));

            Assert.AreEqual("char-1", captured.Ready.CharacterId);
            Assert.AreEqual("participant-1", captured.Ready.ParticipantId);
            Assert.AreEqual("bot-ready", captured.SignalName);
            Assert.AreSame(context.Handler, captured.Connection);
        }

        [Test]
        public void CharacterStatus_StartingBetweenReadies_WithdrawsTheMembership()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            var membershipDetails = new JObject
            {
                ["membership_id"] = "membership-1",
                ["character_id"] = "char-1",
                ["character_session_id"] = "character-session-1",
                ["participant_identity"] = "character:membership-1",
                ["is_initial"] = true,
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();
            context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    characters: new List<RoomCharacterDetails> { membershipDetails }),
                context.Registry.Characters);
            var signals = new List<string>();
            context.EventHub.Subscribe<CharacterReadySignalled>(signal => signals.Add("ready:" + signal.Ready.MembershipId));
            context.EventHub.Subscribe<CharacterReadyWithdrawn>(withdrawn => signals.Add("withdrawn:" + withdrawn.MembershipId));

            context.Gateway.ProcessIncoming(CharacterStatusPacket("ready"));
            context.Gateway.ProcessIncoming(CharacterStatusPacket("starting"));
            context.Gateway.ProcessIncoming(CharacterStatusPacket("ready"));

            Assert.That(signals, Is.EqualTo(new[] { "ready:membership-1", "withdrawn:membership-1", "ready:membership-1" }));
        }

        [Test]
        public void BotReady_OtherMajorProtocolVersion_WarnsOncePerConnection()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", BotReadyData("1.1.0"), "ready-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", BotReadyData("1.1.0"), "ready-2"));

            Assert.AreEqual(1, context.Logger.Entries.Count(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("RTVI protocol 1.1.0")));
        }

        [Test]
        public void BotReady_ProtocolVersion2_DoesNotWarn()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", BotReadyData("2.0.0")));

            Assert.IsFalse(context.Logger.Contains("RTVI protocol"));
        }

        [TestCase("3.0")]
        [TestCase("3.0.0")]
        public void BotReady_ProtocolVersion3_Warns(string version)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", BotReadyData(version)));

            Assert.IsTrue(context.Logger.Contains($"RTVI protocol {version}"));
        }

        [Test]
        public void BotReady_WithoutProtocolVersion_DoesNotWarn()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            JObject data = BotReadyData("2.0.0");
            data.Remove("version");

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", data));

            Assert.IsFalse(context.Logger.Contains("RTVI protocol"));
        }

        [Test]
        public void BotReady_MalformedProtocolVersion_IsTreatedAsMissingAndStillAnnouncesReady()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            int readyEvents = 0;
            context.EventHub.Subscribe<CharacterReadySignalled>(_ => readyEvents++);
            JObject data = BotReadyData("2.0.0");
            data["version"] = new JObject { ["major"] = 3 };

            Assert.DoesNotThrow(() =>
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-ready", "participant-1", data)));

            Assert.AreEqual(1, readyEvents);
            Assert.IsFalse(context.Logger.Contains("RTVI protocol"));
        }

        // Pipecat rtvi/processor.py _send_bot_ready: data = {version: PROTOCOL_VERSION, about}.
        private static JObject BotReadyData(string version) => new()
        {
            ["version"] = version,
            ["about"] = new JObject { ["library"] = "pipecat-ai", ["library_version"] = "1.5.0" }
        };

        private static Convai.Runtime.Protocol.ProtocolPacket CharacterStatusPacket(string status) =>
            CreateInboundPacket("character-status", "participant-1", new JObject
            {
                ["status"] = status,
                ["membership_id"] = "membership-1",
                ["character_id"] = "char-1",
                ["character_session_id"] = "character-session-1",
                ["participant_identity"] = "character:membership-1",
                ["roster_epoch"] = 1
            });

        [Test]
        public void CharacterStatusReady_PublishesReadyEventWithMembershipAndParticipantIdentity()
        {
            RtviTestContext context = CreateContext();
            var character = new TestCharacterAgent("char-1", "Camila");
            context.Registry.RegisterCharacter(character);
            var membershipDetails = new JObject
            {
                ["membership_id"] = "membership-1",
                ["character_id"] = "char-1",
                ["character_session_id"] = "character-session-1",
                ["participant_identity"] = "character:membership-1",
                ["is_initial"] = true,
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    characters: new List<RoomCharacterDetails> { membershipDetails }),
                context.Registry.Characters);
            CharacterReady captured = default;
            int readyEventCount = 0;
            context.EventHub.Subscribe<CharacterReadySignalled>(signal =>
            {
                captured = signal.Ready;
                readyEventCount++;
            });

            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "character-status",
                "participant-1",
                new JObject
                {
                    ["status"] = "ready",
                    ["membership_id"] = "membership-1",
                    ["character_id"] = "char-1",
                    ["character_session_id"] = "character-session-1",
                    ["participant_identity"] = "character:membership-1",
                    ["is_initial"] = true,
                    ["roster_epoch"] = 1
                }));

            Assert.AreEqual(1, readyEventCount);
            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("participant-1", captured.ParticipantId);
            Assert.AreEqual("membership-1", captured.MembershipId);
            Assert.AreEqual("character-session-1", captured.CharacterSessionId);
            Assert.AreEqual("character:membership-1", captured.ParticipantIdentity);
            Assert.IsTrue(session.IsReady);
            Assert.AreEqual("participant-1", session.InitialCharacter.ParticipantId);
        }

        [Test]
        public void CharacterStatusReady_RelayedByAnotherCharacter_PreservesBothParticipantBindings()
        {
            RtviTestContext context = CreateContext();
            var characterA = new TestCharacterAgent("char-a", "Camila");
            var characterB = new TestCharacterAgent("char-b", "Marcus");
            context.Registry.RegisterCharacter(characterA);
            context.Registry.RegisterCharacter(characterB);
            var membershipA = new JObject
            {
                ["membership_id"] = "membership-a",
                ["character_id"] = "char-a",
                ["character_session_id"] = "character-session-a",
                ["participant_identity"] = "character:membership-a",
                ["is_initial"] = true,
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();
            var membershipB = new JObject
            {
                ["membership_id"] = "membership-b",
                ["character_id"] = "char-b",
                ["character_session_id"] = "character-session-b",
                ["participant_identity"] = "character:membership-b",
                ["is_initial"] = false,
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    characters: new List<RoomCharacterDetails> { membershipA, membershipB }),
                context.Registry.Characters);
            CharacterRoomMembership roomCharacterA = session.FindByMembershipId("membership-a");
            CharacterRoomMembership roomCharacterB = session.FindByMembershipId("membership-b");
            session.MarkReady(roomCharacterA, "participant-a");
            session.MarkReady(roomCharacterB, "participant-b");
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");
            CharacterReady captured = default;
            context.EventHub.Subscribe<CharacterReadySignalled>(signal => captured = signal.Ready);

            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "character-status",
                "participant-a",
                new JObject
                {
                    ["status"] = "ready",
                    ["membership_id"] = "membership-b",
                    ["character_id"] = "char-b",
                    ["character_session_id"] = "character-session-b",
                    ["participant_identity"] = "character:membership-b",
                    ["is_initial"] = false,
                    ["roster_epoch"] = 2
                }));

            Assert.AreEqual("participant-a", roomCharacterA.ParticipantId);
            Assert.AreEqual("participant-b", roomCharacterB.ParticipantId);
            Assert.IsTrue(context.Registry.TryGetCharacterByParticipantId("participant-a", out var resolvedA));
            Assert.AreSame(characterA, resolvedA);
            Assert.AreEqual("char-b", captured.CharacterId);
            Assert.AreEqual("participant-b", captured.ParticipantId);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RosterLifecycle_ReadsTopLevelFieldsBesideAttributionData(bool serverWrapped)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterTurnCompleted completed = default;
            context.EventHub.Subscribe<CharacterTurnCompleted>(e => completed = e);
            var speech = new List<CharacterSpeechStateChanged>();
            context.EventHub.Subscribe<CharacterSpeechStateChanged>(speech.Add);

            context.Gateway.ProcessIncoming(RosterLifecyclePacket("bot-started-speaking",
                new JObject { ["response_id"] = "cs-1:r7" }, serverWrapped));
            context.Gateway.ProcessIncoming(RosterLifecyclePacket("bot-stopped-speaking",
                new JObject { ["response_id"] = "cs-1:r7" }, serverWrapped));
            context.Gateway.ProcessIncoming(RosterLifecyclePacket("bot-turn-completed",
                new JObject { ["response_id"] = "cs-1:r7", ["was_interrupted"] = true }, serverWrapped));

            Assert.That(speech.Select(e => e.ResponseId), Is.EqualTo(new[] { "cs-1:r7", "cs-1:r7" }));
            Assert.That(completed.ResponseId, Is.EqualTo("cs-1:r7"));
            Assert.That(completed.WasInterrupted, Is.True);
        }

        // Multi-character rooms keep lifecycle fields at the top level and add a `data` object that
        // carries only room attribution (core-service livekit.py _attribute_roster_message).
        private static Convai.Runtime.Protocol.ProtocolPacket RosterLifecyclePacket(string type, JObject fields, bool serverWrapped)
        {
            JObject message = new() { ["type"] = type };
            foreach (JProperty field in fields.Properties()) message[field.Name] = field.Value;
            message["data"] = new JObject
            {
                ["room_session_id"] = "room-session-1",
                ["membership_id"] = "membership-1",
                ["character_id"] = "char-1",
                ["participant_identity"] = "agent-1",
                ["is_initial"] = true
            };

            JObject outer = serverWrapped
                ? new JObject { ["type"] = "server-message", ["data"] = message }
                : message;
            return CreateRawPacket(outer.ToString(), "participant-1");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CompletionAndStopForAnotherReply_AreNotPublished(bool serverWrapped)
        {
            Convai.Runtime.Protocol.ProtocolPacket LifecyclePacket(string type, string participant, JObject fields = null)
            {
                if (serverWrapped) return CreateServerMessagePacket(type, fields, participant);
                JObject message = fields ?? new JObject();
                message["type"] = type;
                return CreateRawPacket(message.ToString(), participant);
            }
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var completions = new List<CharacterTurnCompleted>();
            context.EventHub.Subscribe<CharacterTurnCompleted>(completions.Add);
            var speech = new List<CharacterSpeechStateChanged>();
            context.EventHub.Subscribe<CharacterSpeechStateChanged>(speech.Add);
            context.Gateway.ProcessIncoming(LifecyclePacket("bot-started-speaking", "participant-1",
                new JObject { ["response_id"] = "current" }));
            context.Gateway.ProcessIncoming(LifecyclePacket("bot-stopped-speaking", "participant-1",
                new JObject { ["response_id"] = "old" }));
            context.Gateway.ProcessIncoming(LifecyclePacket("bot-turn-completed", "participant-1",
                new JObject { ["response_id"] = "old" }));
            context.Gateway.ProcessIncoming(LifecyclePacket("bot-stopped-speaking", "participant-1"));
            Assert.That(completions, Is.Empty);
            Assert.That(speech.Select(e => e.ResponseId), Is.EqualTo(new[] { "current", "current" }));
        }

        [Test]
        public void BotTurnCompleted_CarriesAbortedDelivery()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterTurnCompleted completed = default;
            context.EventHub.Subscribe<CharacterTurnCompleted>(e => completed = e);

            context.Gateway.ProcessIncoming(CreateRawPacket(
                "{\"type\":\"bot-turn-completed\",\"response_id\":\"cs-1:r3\",\"was_interrupted\":false," +
                "\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"}", "participant-1"));

            Assert.That(completed.WasAborted, Is.True);
            Assert.That(completed.AbortReason, Is.EqualTo("audio_delivery_failed"));
            Assert.That(completed.WasInterrupted, Is.False);
            Assert.That(completed.WasCutShort, Is.True);
            Assert.IsTrue(context.Logger.Contains("Character turn aborted"),
                "A server-reported abort still warrants a Warning.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BotTurnCompleted_ReadsAbortedDeliveryBesideAttributionData(bool serverWrapped)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterTurnCompleted completed = default;
            context.EventHub.Subscribe<CharacterTurnCompleted>(e => completed = e);

            context.Gateway.ProcessIncoming(RosterLifecyclePacket("bot-turn-completed",
                new JObject
                {
                    ["response_id"] = "cs-1:r3",
                    ["was_interrupted"] = false,
                    ["was_aborted"] = true,
                    ["error_reason"] = "audio_delivery_failed"
                }, serverWrapped));

            Assert.That(completed.WasAborted, Is.True);
            Assert.That(completed.AbortReason, Is.EqualTo("audio_delivery_failed"));
            Assert.That(completed.WasInterrupted, Is.False);
            Assert.That(completed.WasCutShort, Is.True);
        }

        [Test]
        public void BotTurnCompleted_ClearsGeneratedResponseIdentity()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var transcripts = new List<CharacterTranscriptReceived>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-llm-text", "First", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-turn-completed", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-llm-text", "Second", "participant-1"));

            Assert.AreEqual(2, transcripts.Count);
            Assert.AreNotEqual(transcripts[0].ResponseId, transcripts[1].ResponseId);
        }

        [Test]
        public void BotLlmStarted_AfterThePlayerInterrupts_BeginsANewReplyWithoutWaitingForItsCompletion()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var transcripts = new List<CharacterTranscriptReceived>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);
            var completions = new List<CharacterTurnCompleted>();
            context.EventHub.Subscribe<CharacterTurnCompleted>(completions.Add);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-output", "Interrupted answer", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-output", "Next answer", "participant-1"));

            Assert.AreEqual(2, transcripts.Count);
            Assert.AreNotEqual(transcripts[0].ResponseId, transcripts[1].ResponseId);
            Assert.AreNotEqual(transcripts[0].TurnId, transcripts[1].TurnId);
            Assert.That(completions.Select(e => (e.TurnId, e.WasInterrupted, e.IsSynthesized)),
                Is.EqualTo(new[] { (transcripts[0].TurnId, true, true) }));
        }

        [Test]
        public void ServerMessage_BotEmotion_PublishesResolvedEmotion()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterEmotionChanged captured = default;
            context.EventHub.Subscribe<CharacterEmotionChanged>(evt => captured = evt);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "bot-emotion",
                new Newtonsoft.Json.Linq.JObject { ["emotion"] = "happy", ["scale"] = 3 },
                "participant-1"));

            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("happy", captured.Emotion);
            Assert.AreEqual(3, captured.Intensity);
        }
    }
}
