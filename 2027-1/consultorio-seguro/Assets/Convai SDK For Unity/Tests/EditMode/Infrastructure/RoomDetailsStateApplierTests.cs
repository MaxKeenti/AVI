using System;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RoomDetailsStateApplierTests
    {
        [SetUp]
        [TearDown]
        public void ResetMemoryNotice() => RoomDetailsStateApplier.ResetMemorySkippedNoticeForTests();

        [Test]
        public void Apply_CarriesTheMemoryStatus_AndNotesASkippedMemoryOnlyOnce()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            RoomDetails roomDetails = JsonConvert.DeserializeObject<RoomDetails>(
                "{\"token\":\"t\",\"room_name\":\"r\",\"memory_status\":\"skipped_no_end_user\"}");

            AppliedRoomDetailsState state = RoomDetailsStateApplier.Apply(target, roomDetails, logger);
            RoomDetailsStateApplier.Apply(target, roomDetails, logger);

            Assert.That(state.ResolvedMemoryStatus, Is.EqualTo("skipped_no_end_user"));
            Assert.That(target.ResolvedMemoryStatus, Is.EqualTo("skipped_no_end_user"));
            Assert.That(logger.DebugMessages[0], Does.Contain("Memory Status: skipped_no_end_user"));
            // The Editor gets a warning; a player build would get the same line at Info.
            Assert.That(logger.WarningMessages, Is.EqualTo(new[] { RoomDetailsStateApplier.MemorySkippedNoEndUserMessage }));
        }

        [Test]
        public void Apply_WithActiveOrMissingMemoryStatus_AddsNoNotice()
        {
            var target = new TestTarget();
            var logger = new TestLogger();

            RoomDetailsStateApplier.Apply(target,
                JsonConvert.DeserializeObject<RoomDetails>("{\"token\":\"t\",\"memory_status\":\"active\"}"), logger);
            Assert.That(target.ResolvedMemoryStatus, Is.EqualTo("active"));

            RoomDetailsStateApplier.Apply(target, JsonConvert.DeserializeObject<RoomDetails>("{\"token\":\"t\"}"), logger);
            Assert.That(target.ResolvedMemoryStatus, Is.Null);
            Assert.That(logger.WarningMessages, Is.Empty);
            Assert.That(logger.InfoMessages, Is.Empty);
        }

        [TestCase("active", LongTermMemoryStatus.Active)]
        [TestCase(" Skipped_No_End_User ", LongTermMemoryStatus.SkippedNoEndUser)]
        [TestCase(null, LongTermMemoryStatus.NotReported)]
        [TestCase("disabled", LongTermMemoryStatus.NotReported)]
        public void ToLongTermMemoryStatus_ReadsTheServiceValue(string raw, LongTermMemoryStatus expected) =>
            Assert.That(ConvaiRoomManager.ToLongTermMemoryStatus(raw), Is.EqualTo(expected));

        [Test]
        public void Apply_MapsSharedRoomDetailsFields_AndMarksHasRoomDetails()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            var roomDetails = new RoomDetails(
                "token-a",
                "room-a",
                "session-a",
                "wss://room-a",
                "character-session-a",
                "speaker-a");

            AppliedRoomDetailsState state = RoomDetailsStateApplier.Apply(target, roomDetails, logger);

            Assert.That(state.Token, Is.EqualTo("token-a"));
            Assert.That(target.RoomName, Is.EqualTo("room-a"));
            Assert.That(target.RoomURL, Is.EqualTo("wss://room-a"));
            Assert.That(target.SessionID, Is.EqualTo("session-a"));
            Assert.That(target.CharacterSessionID, Is.EqualTo("character-session-a"));
            Assert.That(target.ResolvedSpeakerId, Is.EqualTo("speaker-a"));
            Assert.That(target.RequestTraceId, Is.Null.Or.Empty);
            Assert.That(target.ResolvedEndUserId, Is.Null.Or.Empty);
            Assert.That(target.ResolvedEndUserMetadata, Is.Null.Or.Empty);
            Assert.That(target.HasRoomDetails, Is.True);
            Assert.That(logger.DebugMessages, Has.Count.EqualTo(1));
            Assert.That(logger.DebugMessages[0], Does.Contain("Room details received:"));
            Assert.That(logger.DebugMessages[0], Does.Contain("Resolved Speaker ID (diagnostics): speaker-…"));
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("token-a"));
        }

        [Test]
        public void Apply_PrefixesLogs_WhenAPrefixIsGiven()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            var roomDetails = new RoomDetails(
                "token-b",
                "room-b",
                "session-b",
                "wss://room-b",
                "character-session-b",
                "speaker-b");

            RoomDetailsStateApplier.Apply(
                target,
                roomDetails,
                logger,
                logPrefix: "[WebGLRoomController]");

            Assert.That(target.Token, Is.EqualTo("token-b"));
            Assert.That(logger.DebugMessages[0], Does.StartWith("[WebGLRoomController] Room details received:"));
            Assert.That(logger.DebugMessages[0], Does.Contain("Token: present (7 chars)"));
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("token-b"));
        }

        [Test]
        public void Apply_OmitsResolvedSpeakerIdFromSummary_WhenNotReturnedByBackend()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            var roomDetails = new RoomDetails(
                "token-c",
                "room-c",
                "session-c",
                "wss://room-c",
                "character-session-c");

            RoomDetailsStateApplier.Apply(target, roomDetails, logger);

            Assert.That(target.ResolvedSpeakerId, Is.Null.Or.Empty);
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("Resolved Speaker ID"));
        }

        [Test]
        public void Apply_MapsTraceAndEndUserEcho_ForDiagnostics()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            var roomDetails = new RoomDetails(
                "token-d",
                "room-d",
                "session-d",
                "wss://room-d",
                "character-session-d",
                "speaker-d",
                requestTraceId: "trace-d",
                endUserId: "player-d",
                endUserMetadata: new Dictionary<string, object>
                {
                    ["name"] = "Player D"
                });

            AppliedRoomDetailsState state = RoomDetailsStateApplier.Apply(target, roomDetails, logger);

            Assert.That(state.RequestTraceId, Is.EqualTo("trace-d"));
            Assert.That(state.ResolvedEndUserId, Is.EqualTo("player-d"));
            Assert.That(state.ResolvedEndUserMetadata?["name"], Is.EqualTo("Player D"));
            Assert.That(target.RequestTraceId, Is.EqualTo("trace-d"));
            Assert.That(target.ResolvedEndUserId, Is.EqualTo("player-d"));
            Assert.That(target.ResolvedEndUserMetadata?["name"], Is.EqualTo("Player D"));
            Assert.That(logger.DebugMessages[0], Does.Contain("Request Trace ID: trace-d"));
            Assert.That(logger.DebugMessages[0], Does.Contain("End User ID: present"));
            Assert.That(logger.DebugMessages[0], Does.Contain("End User Metadata Keys: 1"));
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("player-d"));
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("Player D"));
        }

        [Test]
        public void CreateState_DoesNotSerializeRoomDetails()
        {
            var probe = new SerializationProbe();

            AppliedRoomDetailsState state = RoomDetailsStateApplier.CreateState(CreateRoomDetails(probe));

            Assert.That(probe.Reads, Is.Zero);
            Assert.That(state.Token, Is.EqualTo("token-e"));
        }

        [Test]
        public void Apply_BuildsNoDiagnostics_WhenTransportDebugIsFiltered()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            logger.CategoryLevels[LogCategory.Transport] = LogLevel.Info;
            var probe = new SerializationProbe();

            AppliedRoomDetailsState state = RoomDetailsStateApplier.Apply(
                target,
                CreateRoomDetails(probe),
                logger);

            Assert.That(probe.Reads, Is.Zero);
            Assert.That(logger.DebugMessages, Is.Empty);
            Assert.That(state.Token, Is.EqualTo("token-e"));
            Assert.That(target.Token, Is.EqualTo("token-e"));
            Assert.That(target.RoomName, Is.EqualTo("room-e"));
            Assert.That(target.ResolvedEndUserMetadata?["probe"], Is.SameAs(probe));
            Assert.That(target.HasRoomDetails, Is.True);
        }

        [Test]
        public void Apply_LogsOneRedactedLineWithoutSerializing_WhenTransportDebugIsEnabled()
        {
            var target = new TestTarget();
            var logger = new TestLogger();
            var probe = new SerializationProbe();

            RoomDetailsStateApplier.Apply(target, CreateRoomDetails(probe), logger);

            Assert.That(probe.Reads, Is.Zero);
            Assert.That(logger.DebugMessages, Has.Count.EqualTo(1));
            Assert.That(logger.DebugMessages[0], Does.StartWith("Room details received: Room Name: room-e;"));
            Assert.That(logger.DebugMessages[0], Does.Contain("Token: present (7 chars)"));
            Assert.That(logger.DebugMessages[0], Does.Contain("End User Metadata Keys: 1"));
            Assert.That(logger.DebugMessages[0], Does.Not.Contain("token-e"));
        }

        private static RoomDetails CreateRoomDetails(SerializationProbe probe) => new(
            "token-e",
            "room-e",
            "session-e",
            "wss://room-e",
            "character-session-e",
            endUserMetadata: new Dictionary<string, object>
            {
                ["probe"] = probe
            });

        /// <summary>
        ///     Counts how often the room details were serialized: its only property is read by the JSON
        ///     serializer and by nothing else.
        /// </summary>
        private sealed class SerializationProbe
        {
            public int Reads { get; private set; }

            public string Value
            {
                get
                {
                    Reads++;
                    return "probe";
                }
            }
        }

        private sealed class TestTarget : IRoomDetailsStateTarget
        {
            public string Token { get; set; }
            public string RoomName { get; set; }
            public string RoomURL { get; set; }
            public string SessionID { get; set; }
            public string CharacterSessionID { get; set; }
            public string ResolvedSpeakerId { get; set; }
            public string RequestTraceId { get; set; }
            public string ResolvedEndUserId { get; set; }
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata { get; set; }
            public string ResolvedMemoryStatus { get; set; }
            public bool HasRoomDetails { get; set; }
        }
    }
}
