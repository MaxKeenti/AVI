using System;
using System.Collections.Generic;
using System.Text;
using Convai.Domain.Logging;
using Convai.Runtime.Protocol;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using Unity.Profiling;

namespace Convai.Tests.EditMode.Infrastructure
{
    public sealed class ProtocolGatewayTests
    {
        private const string PrivateFixture = "SYNTHETIC_CONTENT_MUST_STAY_PRIVATE";

        [Test]
        public void DebugFilter_IsRechecked_AndDoesNotChangeDispatch()
        {
            var logger = new TestLogger { Level = LogLevel.Info };
            var gateway = new ProtocolGateway(logger: logger);
            ProtocolPacket packet = Packet("{\"type\":\"user-transcription\",\"data\":{\"text\":\"" + PrivateFixture + "\"}}");
            int handled = 0;
            gateway.RegisterHandler("user-transcription", ProtocolFieldLocation.Data, message =>
            {
                handled++;
                Assert.That(message.Fields.Value<string>("text"), Is.EqualTo(PrivateFixture));
            });

            gateway.ProcessIncoming(packet);
            Assert.That(logger.Entries, Is.Empty);
            logger.Level = LogLevel.Debug;
            gateway.ProcessIncoming(packet);
            List<string> debug = logger.DebugMessages;
            Assert.That(debug, Has.Count.EqualTo(1));
            Assert.That(debug[0], Does.Contain("kind=transcription").And.Contain("dataKind=Object")
                .And.Contain($"bytes={packet.Payload.Length}").And.Contain("reliable=True"));
            Assert.That(debug[0], Does.Not.Contain(PrivateFixture));
            logger.Level = LogLevel.Info;
            gateway.ProcessIncoming(packet);
            Assert.That(logger.DebugMessages, Has.Count.EqualTo(1));
            Assert.That(handled, Is.EqualTo(3));
            Assert.That(logger.ErrorMessages, Is.Empty);
        }

        [TestCase("Convai.RTVI.Parse")]
        [TestCase("Convai.RTVI.HandleMessage")]
        [TestCase("Convai.RTVI.PayloadDeserialize")]
        [TestCase("Convai.RTVI.Handler")]
        public void ProcessingAPacket_IsNamedInTheProfiler(string marker)
        {
            var gateway = new ProtocolGateway();
            gateway.RegisterHandler<FixturePayload>("user-transcription", ProtocolFieldLocation.Data, _ => { });
            ProtocolPacket packet = Packet("{\"type\":\"user-transcription\",\"data\":{\"Value\":1}}");

            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, marker, 1,
                ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            Assert.That(recorder.Valid, Is.True, $"No recorder for {marker}.");
            gateway.ProcessIncoming(packet);
            recorder.Stop();

            Assert.That(recorder.Count == 0 ? 0 : recorder.GetSample(0).Count, Is.EqualTo(1),
                $"{marker} must name its share of a packet's main-thread cost, once per packet.");
        }

        [Test]
        public void DisabledDebug_EmptyAndUnhandledPackets_DoNotCallLogger()
        {
            var logger = new TestLogger { Level = LogLevel.Info };
            var gateway = new ProtocolGateway(logger: logger);
            gateway.ProcessIncoming(new ProtocolPacket(ReadOnlyMemory<byte>.Empty, "", true));
            gateway.ProcessIncoming(Packet("{\"type\":\"unregistered\",\"data\":null}"));
            Assert.That(logger.Entries, Is.Empty);
        }

        [Test]
        public void EnabledDebug_LogsMetadata_AndDispatchesTypedDataByExactType()
        {
            var logger = new TestLogger();
            var gateway = new ProtocolGateway(logger: logger);
            int value = 0;
            gateway.RegisterHandler<FixturePayload>("user-transcription", ProtocolFieldLocation.Data,
                message => value = message.Payload.Value);
            gateway.ProcessIncoming(Packet("{\"type\":\"USER-TRANSCRIPTION\",\"data\":{\"Value\":3}}"));
            Assert.That(value, Is.EqualTo(0), "RTVI types are lowercase and matched exactly.");
            gateway.ProcessIncoming(Packet("{\"type\":\"user-transcription\",\"data\":{\"Value\":17}}"));
            Assert.That(value, Is.EqualTo(17));
            Assert.That(logger.ErrorMessages, Is.Empty);
            List<string> debug = logger.DebugMessages;
            Assert.That(debug, Has.Some.Contains("dataKind=Object"));
            Assert.That(string.Join("", debug), Does.Not.Contain("Value"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ServerMessage_IsUnwrapped_AndEachTypeReadsItsFieldsWhereItKeepsThem(bool serverWrapped)
        {
            var gateway = new ProtocolGateway();
            string besideType = null, inData = null, attribution = null;
            gateway.RegisterHandler("server-response", ProtocolFieldLocation.BesideType, message =>
            {
                besideType = message.Fields.Value<string>("event_type");
                attribution = message.Fields["data"]?.Value<string>("membership_id");
            });
            gateway.RegisterHandler("character-status", ProtocolFieldLocation.Data,
                message => inData = message.Fields.Value<string>("status"));

            string response = "{\"type\":\"server-response\",\"event_type\":\"interrupt-bot\"," +
                              "\"data\":{\"membership_id\":\"membership-1\"}}";
            string status = "{\"type\":\"character-status\",\"data\":{\"status\":\"ready\"}}";
            gateway.ProcessIncoming(Packet(serverWrapped ? Wrap(response) : response));
            gateway.ProcessIncoming(Packet(serverWrapped ? Wrap(status) : status));

            Assert.That(besideType, Is.EqualTo("interrupt-bot"));
            Assert.That(attribution, Is.EqualTo("membership-1"), "data beside type holds only attribution.");
            Assert.That(inData, Is.EqualTo("ready"));

            static string Wrap(string inner) => "{\"type\":\"server-message\",\"id\":\"m1\",\"data\":" + inner + "}";
        }

        [Test]
        public void MalformedJson_ReportsErrorCategoryWithoutRawJsonOrParserMessage()
        {
            var logger = new TestLogger();
            var gateway = new ProtocolGateway(logger: logger);
            gateway.ProcessIncoming(Packet("{\"" + PrivateFixture + "\": [}"));
            List<string> errors = logger.ErrorMessages;
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Does.Contain("Envelope parse error").And.Contain("JsonReaderException")
                .And.Not.Contain(PrivateFixture).And.Not.Contain("JSON:"));
        }

        [Test]
        public void HandlerFailure_IsSanitized_AndLaterDispatchStillWorks()
        {
            var logger = new TestLogger();
            var gateway = new ProtocolGateway(logger: logger);
            int handled = 0;
            gateway.RegisterHandler("fixture", ProtocolFieldLocation.Data, _ =>
            {
                if (++handled == 1) throw new InvalidOperationException(PrivateFixture);
            });
            ProtocolPacket packet = Packet("{\"type\":\"fixture\",\"data\":null}");
            gateway.ProcessIncoming(packet);
            gateway.ProcessIncoming(packet);
            Assert.That(handled, Is.EqualTo(2));
            List<string> errors = logger.ErrorMessages;
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Does.Contain("Handler threw").And.Contain("InvalidOperationException")
                .And.Not.Contain(PrivateFixture));
        }

        [Test]
        public void UnknownDiscriminator_AndTypedConversionFailure_DoNotExposePacketFields()
        {
            var logger = new TestLogger();
            var gateway = new ProtocolGateway(logger: logger);
            gateway.ProcessIncoming(Packet("{\"type\":\"" + PrivateFixture + "\",\"data\":null}"));
            gateway.RegisterHandler<FixturePayload>("fixture", ProtocolFieldLocation.Data,
                _ => Assert.Fail("Invalid value must not dispatch"));
            gateway.ProcessIncoming(Packet("{\"type\":\"fixture\",\"data\":{\"Value\":\"" + PrivateFixture + "\"}}"));
            List<string> debug = logger.DebugMessages;
            List<string> errors = logger.ErrorMessages;
            Assert.That(debug, Has.Count.EqualTo(1));
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(string.Join("", debug) + string.Join("", errors), Does.Not.Contain(PrivateFixture));
        }

        [Test]
        public void UnhandledRtviType_IsNamedInDiagnostics()
        {
            var logger = new TestLogger();
            var gateway = new ProtocolGateway(logger: logger);

            gateway.ProcessIncoming(Packet("{\"type\":\"turn-trace\",\"data\":{}}"));

            Assert.That(logger.DebugMessages, Has.Some.Contains("type=turn-trace"));
        }

        [Test]
        public void DescribeType_AllowUnderscore_AcceptsSnakeCaseButDefaultStillRejectsIt()
        {
            Assert.That(ProtocolGateway.DescribeType("audio_delivery_failed", allowUnderscore: true),
                Is.EqualTo("audio_delivery_failed"));
            Assert.That(ProtocolGateway.DescribeType("audio_delivery_failed"), Is.EqualTo("<unrecognised>"));
            Assert.That(ProtocolGateway.DescribeType("bad reason!", allowUnderscore: true), Is.EqualTo("<unrecognised>"));
        }

        private static ProtocolPacket Packet(string json) => new(Encoding.UTF8.GetBytes(json), "fixture-owner", true);
        private sealed class FixturePayload { public int Value { get; set; } }
    }
}
