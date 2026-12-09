using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Runtime.Protocol;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public void LipSyncFastPath_ValidPacket_PublishesPackedData()
        {
            RtviTestContext context = CreateContext(CreateLipSyncOptions());
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            LipSyncPackedDataReceived captured = default;
            context.EventHub.Subscribe<LipSyncPackedDataReceived>(evt => captured = evt);

            bool handled = context.Handler.TryHandleLipSyncServerMessage(CreateRawPacket(
                "{\"type\":\"server-message\",\"data\":{\"type\":\"chunked-neurosync-blendshapes\",\"blendshapes\":[[0.1,0.2]],\"response_id\":\"response-1\",\"neurosync_turn_id\":1,\"epoch\":2,\"start_frame_index\":0}}",
                "participant-1"));

            Assert.IsTrue(handled);
            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("participant-1", captured.ParticipantId);
            Assert.AreEqual(1, captured.FrameCount);
            Assert.AreEqual("response-1", captured.Chunk.Owner.ResponseId);
        }

        [Test]
        public void LipSyncFastPath_NonCandidate_ReturnsFalse()
        {
            RtviTestContext context = CreateContext(CreateLipSyncOptions());

            bool handled = context.Handler.TryHandleLipSyncServerMessage(CreateRawPacket(
                "{\"type\":\"bot-ready\"}",
                "participant-1"));

            Assert.IsFalse(handled);
        }

        [Test]
        public void LipSyncFastPath_MalformedCandidate_IsConsumedWithoutPublication()
        {
            RtviTestContext context = CreateContext(CreateLipSyncOptions());
            int published = 0;
            context.EventHub.Subscribe<LipSyncPackedDataReceived>(_ => published++);

            bool handled = context.Handler.TryHandleLipSyncServerMessage(CreateRawPacket(
                "{\"type\":\"server-message\",\"data\":{\"type\":\"chunked-neurosync-blendshapes\",\"blendshapes\":[[0.1]}",
                "participant-1"));

            Assert.IsTrue(handled);
            Assert.AreEqual(0, published);
        }

        [Test]
        public void LipSyncFastPath_UnresolvedParticipant_IsConsumedWithoutPublication()
        {
            RtviTestContext context = CreateContext(CreateLipSyncOptions());
            int published = 0;
            context.EventHub.Subscribe<LipSyncPackedDataReceived>(_ => published++);

            bool handled = context.Handler.TryHandleLipSyncServerMessage(CreateRawPacket(
                "{\"type\":\"server-message\",\"data\":{\"type\":\"chunked-neurosync-blendshapes\",\"blendshapes\":[[0.1,0.2]],\"neurosync_turn_id\":1,\"start_frame_index\":0}}",
                "missing-participant"));

            Assert.IsTrue(handled);
            Assert.AreEqual(0, published);
        }

        [TestCase("")]
        [TestCase("missing-participant")]
        public void TurnStats_UnresolvedParticipant_IsDroppedWithoutPublication(string sender)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Mateo"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            int published = 0;
            context.EventHub.Subscribe<BlendshapeTurnStatsReceived>(_ => published++);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "blendshape-turn-stats",
                new JObject { ["stats"] = new JObject { ["total_blendshapes"] = 60, ["fps"] = 60.0 } },
                sender));

            Assert.AreEqual(0, published);
            Assert.That(context.Logger.Entries.Any(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("lipsync.route.character_unresolved")));
        }

        [Test]
        public void TurnStats_MapsInterruptionAndLatencyFields()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var captured = new List<BlendshapeTurnStatsReceived>();
            context.EventHub.Subscribe<BlendshapeTurnStatsReceived>(captured.Add);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "blendshape-turn-stats",
                new JObject
                {
                    ["response_id"] = "cs-1:r3",
                    ["stats"] = new JObject
                    {
                        ["total_blendshapes"] = 90,
                        ["total_audio_bytes"] = 96000,
                        ["total_turn_duration_ms"] = 2100.0,
                        ["total_audio_duration_ms"] = 1500.0,
                        ["fps"] = 60.0,
                        ["was_interrupted"] = true,
                        ["ttfb_ms"] = 180.5,
                        ["ttfe_ms"] = 190.0,
                        ["ttfa_ms"] = 240.25
                    }
                },
                "participant-1"));
            // core-service's ZMQ NeuroSync path measures no latencies: the keys are sent as null.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "blendshape-turn-stats",
                new JObject
                {
                    ["stats"] = new JObject
                    {
                        ["total_blendshapes"] = 60,
                        ["fps"] = 60.0,
                        ["was_interrupted"] = false,
                        ["ttfb_ms"] = JValue.CreateNull(),
                        ["ttfe_ms"] = JValue.CreateNull(),
                        ["ttfa_ms"] = JValue.CreateNull()
                    }
                },
                "participant-1"));

            Assert.That(captured, Has.Count.EqualTo(2));
            Assert.That(captured[0].WasInterrupted, Is.True);
            Assert.That(captured[0].TtfbMs, Is.EqualTo(180.5));
            Assert.That(captured[0].TtfeMs, Is.EqualTo(190.0));
            Assert.That(captured[0].TtfaMs, Is.EqualTo(240.25));
            Assert.That(captured[1].WasInterrupted, Is.False);
            Assert.That(captured[1].TtfbMs, Is.Null);
            Assert.That(captured[1].TtfeMs, Is.Null);
            Assert.That(captured[1].TtfaMs, Is.Null);
        }

        [TestCase("1,2,3", "Messages: 3 (seq 1-3, 0 not seen)")]
        [TestCase("1,2,3,5", "Messages: 4 (seq 1-5, 1 not seen)")]
        [TestCase(",", "Messages: 2 (no sequence)")]
        public void TurnStats_LogLine_ReportsChunkMessagesAndSequenceSpan(string sequences, string expectedSegment)
        {
            RtviTestContext context = CreateContext(CreateLipSyncOptions());
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            string[] chunkSequences = sequences.Split(',');
            foreach (string sequence in chunkSequences)
            {
                string sequenceField = sequence.Length > 0 ? $",\"sequence\":{sequence}" : string.Empty;
                Assert.IsTrue(context.Handler.TryHandleLipSyncServerMessage(CreateRawPacket(
                    "{\"type\":\"server-message\",\"data\":{\"type\":\"chunked-neurosync-blendshapes\",\"blendshapes\":[[0.1,0.2]],\"response_id\":\"cs-1:r5\",\"start_frame_index\":0" +
                    sequenceField + "}}",
                    "participant-1")));
            }

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "blendshape-turn-stats",
                new JObject
                {
                    ["response_id"] = "cs-1:r5",
                    ["stats"] = new JObject { ["total_blendshapes"] = chunkSequences.Length, ["fps"] = 60.0 }
                },
                "participant-1"));

            string line = TurnStatsLine(context);
            StringAssert.Contains(
                $"TurnStats - Server: {chunkSequences.Length} frames | " +
                $"Received: {chunkSequences.Length} frames (owner-scoped) | Match: YES | " +
                expectedSegment + " | Owner: response='cs-1:r5'",
                line);
        }

        [Test]
        public void TurnStats_LogLine_WithoutOwnerChunks_OmitsMessagesSegment()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "blendshape-turn-stats",
                new JObject
                {
                    ["response_id"] = "cs-1:r6",
                    ["stats"] = new JObject { ["total_blendshapes"] = 60, ["fps"] = 60.0 }
                },
                "participant-1"));

            string line = TurnStatsLine(context);
            StringAssert.Contains("Received: 0 frames (no chunks for owner) | Match: NO | Owner: response='cs-1:r6'", line);
            StringAssert.DoesNotContain("Messages:", line);
        }

        private static string TurnStatsLine(RtviTestContext context)
        {
            List<string> lines = context.Logger.Entries
                .Where(entry => entry.Level == LogLevel.Info && entry.Message.Contains("TurnStats - Server"))
                .Select(entry => entry.Message)
                .ToList();
            Assert.That(lines, Has.Count.EqualTo(1));
            Assert.That(lines[0], Does.Not.Contain("\n"), "tools read the TurnStats line as a single line");
            return lines[0];
        }

        [Test]
        public void NeurosyncCancel_ForcedTurnEnd_LogsWarning()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "neurosync-blendshapes-cancel",
                new JObject { ["response_id"] = "cs-1:r4", ["neurosync_turn_id"] = 4, ["reason"] = "forced_turn_end" },
                "participant-1"));

            Assert.That(context.Logger.Entries.Any(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("reason='forced_turn_end'")), Is.True);
        }

        [Test]
        public void NeurosyncCancel_Interruption_DoesNotWarn()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "neurosync-blendshapes-cancel",
                new JObject { ["response_id"] = "cs-1:r4", ["neurosync_turn_id"] = 4, ["reason"] = "interruption" },
                "participant-1"));

            Assert.That(context.Logger.Entries.Any(entry => entry.Level == LogLevel.Warning), Is.False);
        }

        private static LipSyncTransportOptions CreateLipSyncOptions() => new(
            true,
            "neurosync",
            LipSyncProfileId.ARKit,
            "arkit",
            new[] { "A", "B" },
            60,
            LipSyncTransportOptions.DefaultFramesBufferDuration);

        internal static ProtocolPacket CreateRawPacket(string json, string participantId) => new(
            Encoding.UTF8.GetBytes(json),
            participantId,
            true);
    }
}
