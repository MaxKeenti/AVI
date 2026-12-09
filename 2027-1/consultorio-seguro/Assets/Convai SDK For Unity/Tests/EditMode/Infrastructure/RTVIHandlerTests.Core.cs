using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public void InboundErrorsAndNoticesDeliverEventsWithoutSendingAnEnvelope()
        {
            RtviTestContext context = CreateContext();
            var errors = new List<SessionError>();
            int idle = 0, ending = 0;
            context.EventHub.Subscribe<SessionError>(errors.Add);
            context.EventHub.Subscribe<UserIdleWarningReceived>(_ => idle++);
            context.EventHub.Subscribe<SessionEndingReceived>(_ => ending++);
            context.Gateway.ProcessIncoming(CreateInboundPacket("error", data: new JObject { ["error"] = "recoverable", ["fatal"] = false }));
            context.Gateway.ProcessIncoming(CreateInboundPacket("error", data: new JObject { ["error"] = "fatal", ["fatal"] = true }));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("user-idle-warning", new JObject { ["seconds_remaining"] = 10 }));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending", new JObject { ["reason"] = "idle_timeout" }));
            Assert.That(errors.Count, Is.EqualTo(2));
            Assert.That(idle, Is.EqualTo(1));
            Assert.That(ending, Is.EqualTo(1));
            Assert.That(context.Transport.SentPayloads, Is.Empty);
        }

        [Test]
        public void SendData_SerializesPayloadIntoTransport()
        {
            RtviTestContext context = CreateContext();

            context.Handler.SendData(new RTVIResetIdleTimer());

            Assert.AreEqual(1, context.Transport.SentPayloads.Count);
            JObject payload = JObject.Parse(context.Transport.SentPayloads[0]);
            Assert.AreEqual("reset-idle-timer", payload.Value<string>("type"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(payload.Value<string>("id")));
        }

        [Test]
        public void SendData_OverLiveKitLimit_IsRefusedBeforeTheTransport()
        {
            RtviTestContext context = CreateContext();
            var message = new RTVIUpdateTemplateKeys(new Dictionary<string, string>
                { ["PlayerBio"] = new string('a', RTVIHandler.MaxDataMessageBytes) });

            Assert.That(context.Handler.SendData(message), Is.False);
            InvalidOperationException error = Assert.ThrowsAsync<InvalidOperationException>(
                async () => await context.Handler.SendDataAsync(message));

            Assert.That(context.Transport.SentPayloads, Is.Empty);
            Assert.That(error.Message, Does.Contain("type=update-template-keys"));
            Assert.That(context.Logger.Entries.Any(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("type=update-template-keys") && e.Message.Contains("payloadBytes=")), Is.True);
            Assert.That(context.Logger.Contains("aaaa"), Is.False);
        }

        [Test]
        public void SendData_WhenSerializationThrows_ReturnsFalseAndLogsNoPayload()
        {
            RtviTestContext context = CreateContext();

            Assert.That(context.Handler.SendData(new UnserializableMessage()), Is.False);

            Assert.That(context.Transport.SentPayloads, Is.Empty);
            Assert.That(context.Logger.Entries.Any(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("could not be serialized") &&
                e.Message.Contains($"type={nameof(UnserializableMessage)}")), Is.True);
            Assert.That(context.Logger.Contains("PRIVATE_PAYLOAD"), Is.False);
        }

        [Test]
        public void SendData_AtLiveKitLimit_IsSent()
        {
            RtviTestContext context = CreateContext();
            var empty = new RTVIUpdateTemplateKeys(new Dictionary<string, string> { ["PlayerBio"] = string.Empty });
            int overhead = Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(empty));
            var atLimit = new RTVIUpdateTemplateKeys(new Dictionary<string, string>
                { ["PlayerBio"] = new string('a', RTVIHandler.MaxDataMessageBytes - overhead) });

            Assert.That(context.Handler.SendData(atLimit), Is.True);
            Assert.That(Encoding.UTF8.GetByteCount(context.Transport.SentPayloads.Single()),
                Is.EqualTo(RTVIHandler.MaxDataMessageBytes));
        }

        [Test]
        public void PipelineError_MapsFatalAndRecoverableSessionErrors()
        {
            RtviTestContext context = CreateContext();
            var errors = new List<SessionError>();
            context.EventHub.Subscribe<SessionError>(errors.Add);

            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "error",
                data: new JObject { ["error"] = "recoverable", ["fatal"] = false }));
            context.Gateway.ProcessIncoming(CreateInboundPacket(
                "error",
                data: new JObject { ["error"] = "fatal", ["fatal"] = true }));

            Assert.AreEqual(2, errors.Count);
            Assert.AreEqual(SessionErrorCodes.ServerError, errors[0].ErrorCode);
            Assert.IsTrue(errors[0].IsRecoverable);
            Assert.AreEqual(SessionErrorCodes.ServerFatalError, errors[1].ErrorCode);
            Assert.IsFalse(errors[1].IsRecoverable);
        }

        [Test]
        public void Metrics_PublishesWithSenderCharacter()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            RtviMetricsReceived captured = default;
            context.EventHub.Subscribe<RtviMetricsReceived>(e => captured = e);

            context.Gateway.ProcessIncoming(CreateInboundPacket("metrics", "participant-1", new JObject
            {
                ["ttfb"] = new JArray(new JObject { ["processor"] = "OpenAILLMService#0", ["value"] = 0.42 })
            }));

            Assert.That(captured.Ttfb?[0]?["value"]?.Value<double>(), Is.EqualTo(0.42));
            Assert.That(captured.Processing, Is.Null);
            Assert.That(captured.CharacterId, Is.EqualTo("char-1"));
            Assert.That(captured.ParticipantId, Is.EqualTo("participant-1"));
        }

        private sealed class UnserializableMessage : RTVISendMessageBase
        {
            public string Value => throw new InvalidOperationException("PRIVATE_PAYLOAD");
        }
    }
}
