using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.LipSync;
using Convai.Tests.Fixtures;
using Convai.Tests.Fixtures.Profiling;
using Newtonsoft.Json.Linq;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public sealed class LipSyncProtocolIngressTests
    {
        private readonly List<GameObject> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
                if (_createdObjects[i] != null)
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);

            _createdObjects.Clear();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator PackedData_WarmedIngestion_StaysWithinAllocationBudget()
        {
            var registry = new AgentRegistry();
            registry.RegisterCharacter(CreateCharacter("character-1"));
            registry.RegisterCharacter(CreateCharacter("character-2"));
            registry.Configure(CreateRoomDetails(), registry.Characters);
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            int delivered = 0;
            LipSyncPackedDataReceived last = default;
            System.Action<LipSyncPackedDataReceived> observer = value => { delivered++; last = value; };
            eventHub.Subscribe(observer);
            var logger = new TestLogger { Enabled = false };
            var ingress = new LipSyncProtocolIngress(registry, eventHub, logger, CreateTransportOptions());
            var packet = new ProtocolPacket(CreatePackedDataPayload(), "character:membership-2", true);
            int accepted = 0;
            using var measurement = new AllocationByteMeasurement();
            yield return measurement.MeasureWarmedCalls(_ => { if (ingress.TryHandlePacket(packet)) accepted++; });

            int expected = AllocationByteMeasurement.WarmupCalls + 2 * AllocationByteMeasurement.MeasuredCalls;
            Assert.That(accepted, Is.EqualTo(expected));
            Assert.That(delivered, Is.EqualTo(expected));
            Assert.That(last.CharacterId, Is.EqualTo("character-2"));
            Assert.That(last.ParticipantId, Is.EqualTo("character:membership-2"));
            Assert.That(last.Chunk.ChannelNames[0], Is.EqualTo("jawOpen"));
            Assert.That(last.Chunk.Frames[0][0], Is.EqualTo(0.75f));
            System.GC.KeepAlive(observer);
            // Measured on the owned, indexed chunk (the only accepted shape); its owner key costs ~54 bytes.
            Assert.That(measurement.Bytes, Is.LessThanOrEqualTo(578L * AllocationByteMeasurement.MeasuredCalls),
                "Warmed per-operation allocation must not exceed the measured baseline; tighten after optimizing this path.");
        }

        [TestCase("character:membership-2")]
        [TestCase("participant-2")]
        [TestCase("character-2")]
        public void PackedData_MultiCharacterSender_RoutesToOwningCharacter(string sender)
        {
            var registry = new AgentRegistry();
            ConvaiCharacter first = CreateCharacter("character-1");
            ConvaiCharacter second = CreateCharacter("character-2");
            registry.RegisterCharacter(first);
            registry.RegisterCharacter(second);
            var session = registry.Configure(CreateRoomDetails(), registry.Characters);
            session.BindParticipant(session.FindByMembershipId("membership-2"), "participant-2");

            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var received = new List<LipSyncPackedDataReceived>();
            eventHub.Subscribe<LipSyncPackedDataReceived>(received.Add);
            var ingress = new LipSyncProtocolIngress(
                registry,
                eventHub,
                new ConvaiLogger(),
                CreateTransportOptions());

            var packet = new ProtocolPacket(
                CreatePackedDataPayload(),
                sender,
                true);

            Assert.IsTrue(ingress.TryHandlePacket(packet));
            Assert.That(received, Has.Count.EqualTo(1),
                "The participant identity from the room roster must not drop the second character's LipSync frames.");
            Assert.That(received[0].CharacterId, Is.EqualTo("character-2"));
            Assert.That(received[0].ParticipantId, Is.EqualTo(sender));
        }

        [TestCase("participant-3", false, null, 1)]
        [TestCase("character-3", false, null, 1)]
        [TestCase("participant-3", true, null, 0)]
        [TestCase("character-3", true, null, 0)]
        [TestCase("unknown", false, null, 0)]
        [TestCase("", false, null, 0)]
        [TestCase("unknown", false, "character-3", 1)]
        [TestCase("", false, "character-3", 1)]
        [TestCase("", true, "character-3", 0)]
        public void PackedData_RegistryBindingAndConnectedCharacter_AreUsedOnlyWithoutAnActiveRoster(
            string sender, bool hasRoster, string connectedCharacterId, int expectedDeliveries)
        {
            var registry = new AgentRegistry();
            registry.RegisterCharacter(CreateCharacter("character-3"));
            registry.SetParticipantId("character-3", "participant-3");
            if (hasRoster) registry.Configure(CreateRoomDetails(), registry.Characters);

            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var received = new List<LipSyncPackedDataReceived>();
            eventHub.Subscribe<LipSyncPackedDataReceived>(received.Add);
            var ingress = new LipSyncProtocolIngress(
                registry, eventHub, new ConvaiLogger(), CreateTransportOptions(), () => connectedCharacterId);

            Assert.IsTrue(ingress.TryHandlePacket(
                new ProtocolPacket(CreatePackedDataPayload(), sender, true)));

            Assert.That(received, Has.Count.EqualTo(expectedDeliveries));
            if (expectedDeliveries > 0)
            {
                Assert.That(received[0].CharacterId, Is.EqualTo("character-3"));
                Assert.That(received[0].ParticipantId, Is.EqualTo(sender));
            }
        }

        [Test]
        public void PackedData_InvalidRows_PublishesHeldRowsAndWarnsOncePerWindow()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var received = new List<LipSyncPackedDataReceived>();
            eventHub.Subscribe<LipSyncPackedDataReceived>(received.Add);
            var logger = new TestLogger();
            var ingress = new LipSyncProtocolIngress(
                CreateLegacyRegistry(), eventHub, logger, CreateTransportOptions());
            var packet = new ProtocolPacket(
                CreatePackedDataPayload("[[0.75],[],[0.25]]"), "participant-3", true);

            Assert.IsTrue(ingress.TryHandlePacket(packet));
            Assert.IsTrue(ingress.TryHandlePacket(packet));

            Assert.That(received, Has.Count.EqualTo(2));
            Assert.That(received[0].Chunk.FrameCount, Is.EqualTo(3), "the invalid row keeps its position");
            Assert.That(received[0].Chunk.Frames[1][0], Is.EqualTo(0.75f));
            Assert.That(received[0].Chunk.Frames[2][0], Is.EqualTo(0.25f));
            List<string> warnings = Warnings(logger);
            Assert.That(warnings, Has.Count.EqualTo(1), "repeats inside the window are suppressed");
            StringAssert.Contains(LipSyncServerMessageParser.InvalidRowsHeldReason, warnings[0]);
            StringAssert.Contains("Held invalid rows in 'chunked-neurosync-blendshapes' payload", warnings[0]);
        }

        [Test]
        public void PackedData_RowsOfAnotherWidth_AreDroppedWithAWarning()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var received = new List<LipSyncPackedDataReceived>();
            eventHub.Subscribe<LipSyncPackedDataReceived>(received.Add);
            var logger = new TestLogger();
            var ingress = new LipSyncProtocolIngress(
                CreateLegacyRegistry(), eventHub, logger, CreateTransportOptions());

            Assert.IsTrue(ingress.TryHandlePacket(new ProtocolPacket(
                CreatePackedDataPayload("[[0.1,0.2],[0.3,0.4]]"), "participant-3", true)));

            Assert.That(received, Is.Empty);
            List<string> warnings = Warnings(logger);
            Assert.That(warnings, Has.Count.EqualTo(1));
            StringAssert.Contains(LipSyncServerMessageParser.RowWidthMismatchReason, warnings[0]);
            StringAssert.Contains("Dropped 'chunked-neurosync-blendshapes' payload", warnings[0]);
        }

        [TestCase("", Description = "no owner and no start_frame_index")]
        [TestCase("\"neurosync_turn_id\":1,", Description = "owner without start_frame_index")]
        [TestCase("\"start_frame_index\":0,", Description = "start_frame_index without owner")]
        [TestCase("\"epoch\":2,\"start_frame_index\":0,", Description = "epoch alone is not an owner")]
        public void PackedData_WithoutOwnerOrStartFrameIndex_IsDroppedWithAWarning(string timeline)
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var received = new List<LipSyncPackedDataReceived>();
            eventHub.Subscribe<LipSyncPackedDataReceived>(received.Add);
            var logger = new TestLogger();
            var ingress = new LipSyncProtocolIngress(
                CreateLegacyRegistry(), eventHub, logger, CreateTransportOptions());

            Assert.IsTrue(ingress.TryHandlePacket(new ProtocolPacket(
                CreatePackedDataPayload(timeline: timeline), "participant-3", true)));

            Assert.That(received, Is.Empty);
            List<string> warnings = Warnings(logger);
            Assert.That(warnings, Has.Count.EqualTo(1));
            StringAssert.Contains("[lipsync.parse.missing_timeline] Dropped 'chunked-neurosync-blendshapes' payload", warnings[0]);
        }

        private static List<string> Warnings(TestLogger logger) => logger.Entries
            .Where(entry => entry.Level == LogLevel.Warning)
            .Select(entry => entry.Message)
            .ToList();

        private AgentRegistry CreateLegacyRegistry()
        {
            var registry = new AgentRegistry();
            registry.RegisterCharacter(CreateCharacter("character-3"));
            registry.SetParticipantId("character-3", "participant-3");
            return registry;
        }

        private ConvaiCharacter CreateCharacter(string characterId)
        {
            var gameObject = new GameObject($"LipSyncProtocolIngressTests_{characterId}");
            _createdObjects.Add(gameObject);
            ConvaiCharacter character = gameObject.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterId);
            return character;
        }

        private static RoomDetails CreateRoomDetails()
        {
            var characters = new List<RoomCharacterDetails>
            {
                CreateMembership("membership-1", "character-1", "character:membership-1", true),
                CreateMembership("membership-2", "character-2", "character:membership-2", false)
            };

            return new RoomDetails(
                "token",
                "room-name",
                "session-1",
                "wss://room",
                roomSessionId: "room-1",
                activeMembershipId: "membership-1",
                characters: characters);
        }

        private static RoomCharacterDetails CreateMembership(
            string membershipId,
            string characterId,
            string participantIdentity,
            bool isInitial)
        {
            return new JObject
            {
                ["membership_id"] = membershipId,
                ["character_id"] = characterId,
                ["character_session_id"] = $"session:{membershipId}",
                ["participant_identity"] = participantIdentity,
                ["is_initial"] = isInitial,
                ["provisioning_status"] = "dispatch_accepted"
            }.ToObject<RoomCharacterDetails>();
        }

        private static ReadOnlyMemory<byte> CreatePackedDataPayload(
            string blendshapes = "[[0.75]]",
            string timeline = "\"neurosync_turn_id\":1,\"start_frame_index\":0,")
        {
            string json =
                "{\"type\":\"server-message\",\"data\":{" +
                "\"type\":\"chunked-neurosync-blendshapes\"," + timeline +
                "\"blendshapes\":" + blendshapes + "}}";
            return Encoding.UTF8.GetBytes(json);
        }

        private static LipSyncTransportOptions CreateTransportOptions() =>
            new(
                true,
                "neurosync",
                LipSyncProfileId.ARKit,
                "arkit",
                new[] { "jawOpen" },
                60,
                LipSyncTransportOptions.DefaultFramesBufferDuration);
    }
}
