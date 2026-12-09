using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public void ServerMessage_BehaviorTree_PublishesNarrativeSection()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            NarrativeSectionChanged captured = default;
            context.EventHub.Subscribe<NarrativeSectionChanged>(evt => captured = evt);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "behavior-tree-response",
                new JObject
                {
                    ["narrative_section_id"] = "section-1",
                    ["bt_code"] = "code",
                    ["bt_constants"] = "constants"
                },
                "participant-1"));

            Assert.AreEqual("section-1", captured.SectionId);
            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("participant-1", captured.ParticipantId);
        }

        [TestCase(1, "char-1")]
        [TestCase(2, "")]
        public void ServerMessage_BehaviorTree_WithoutSender_NamesOnlyTheRosterlessRoomsOneCharacter(
            int characterCount, string expected)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            if (characterCount > 1) context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Marcus"));
            NarrativeSectionChanged captured = default;
            context.EventHub.Subscribe<NarrativeSectionChanged>(evt => captured = evt);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "behavior-tree-response",
                new JObject { ["narrative_section_id"] = "section-1" }));

            Assert.AreEqual("section-1", captured.SectionId);
            Assert.AreEqual(expected, captured.CharacterId);
        }

        [Test]
        public void ServerMessage_UsageLimit_PublishesLimitAndFatalSessionError()
        {
            RtviTestContext context = CreateContext();
            UsageLimitReached limit = default;
            SessionError error = default;
            context.EventHub.Subscribe<UsageLimitReached>(evt => limit = evt);
            context.EventHub.Subscribe<SessionError>(evt => error = evt);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "usage-limit-reached",
                new JObject { ["quota_type"] = "daily", ["message"] = "limit" }));

            Assert.AreEqual("daily", limit.QuotaType);
            Assert.AreEqual("limit", limit.Message);
            Assert.AreEqual(SessionErrorCodes.ServerUsageLimitReached, error.ErrorCode);
            Assert.IsFalse(error.IsRecoverable);
        }

        [Test]
        public void ServerMessage_Moderation_PublishesResult()
        {
            RtviTestContext context = CreateContext();
            ModerationResponseReceived captured = default;
            context.EventHub.Subscribe<ModerationResponseReceived>(evt => captured = evt);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "moderation-response",
                new JObject
                {
                    ["result"] = true,
                    ["user_input"] = "input",
                    ["reason"] = "reason"
                }));

            Assert.IsTrue(captured.WasFlagged);
            Assert.AreEqual("input", captured.UserInput);
            Assert.AreEqual("reason", captured.Reason);
        }

        [Test]
        public void ServerMessage_UnknownType_IsContainedAndLogged()
        {
            RtviTestContext context = CreateContext();

            Assert.DoesNotThrow(() => context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "future-message",
                new JObject())));
            Assert.IsTrue(context.Logger.Contains("No handler registered; type=future-message"));
        }

        [Test]
        public void ContextAnswer_FromAnUnresolvedSender_NamesTheSameCharacterAsItsCommandResult()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            ServerCommandResultReceived result = default;
            context.EventHub.Subscribe<ServerCommandResultReceived>(e => result = e);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "context-update", ["status"] = "success",
                ["extras"] = new JObject { ["update_id"] = "ctx-1" }
            }, "participant-unbound"));

            DynamicContextUpdateResultReceived contextResult = DynamicContextUpdateResultReceived.Create(result);
            Assert.AreEqual("char-1", result.CharacterId, "outside a roster room, the scene's only character");
            Assert.AreEqual(result.CharacterId, contextResult.CharacterId);
            Assert.AreEqual("ctx-1", contextResult.UpdateId);
            Assert.AreEqual("participant-unbound", contextResult.ParticipantId);
        }

        [Test]
        public void ServerResponse_EveryCommand_PublishesOneResultWithSender()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var results = new List<ServerCommandResultReceived>();
            context.EventHub.Subscribe<ServerCommandResultReceived>(results.Add);

            // core-service _send_response / with_response shapes.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "update-template-keys", ["status"] = "success"
            }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "context-update", ["status"] = "success", ["message"] = "Context updated",
                ["extras"] = new JObject { ["update_id"] = "ctx-1" }
            }, "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "parse-error", ["status"] = "error",
                ["message"] = "Failed to parse message: invalid JSON or UTF-8 encoding"
            }, "participant-1"));

            Assert.That(results.Select(r => r.CommandType),
                Is.EqualTo(new[] { "update-template-keys", "context-update", "parse-error" }));
            Assert.That(results.All(r => r.CharacterId == "char-1" && r.ParticipantId == "participant-1"), Is.True);
            Assert.That(results[0].Succeeded, Is.True);
            Assert.That(results[2].Succeeded, Is.False);
        }

        [TestCase("interrupt-bot", "{\"outcome\":\"no_target\"}", "no_target")]
        [TestCase("stt-toggle", "{\"reason\":\"stt_reset_failed\"}", "stt_reset_failed")]
        [TestCase("tts-toggle", "{\"enabled\":false,\"reason\":\"tts_provider_unavailable\"}", "tts_provider_unavailable")]
        public void ServerResponse_ReasonComesFromReasonOrOutcome(string commandType, string extras, string reason)
        {
            RtviTestContext context = CreateContext();
            ServerCommandResultReceived captured = default;
            context.EventHub.Subscribe<ServerCommandResultReceived>(e => captured = e);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = commandType, ["status"] = "error", ["extras"] = JObject.Parse(extras)
            }));

            Assert.That(captured.CommandType, Is.EqualTo(commandType));
            Assert.That(captured.Reason, Is.EqualTo(reason));
            Assert.That(captured.Succeeded, Is.False);
        }

        [Test]
        public void ServerResponse_Error_LogsWarningWithoutServerText()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "user_text_message", ["status"] = "error",
                ["message"] = "Failed to process user_text_message: PRIVATE_TYPED_TEXT"
            }, "participant-1"));

            Assert.That(context.Logger.Entries.Any(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("Server rejected user_text_message: reason=none") &&
                e.Message.Contains("characterId=char-1")), Is.True);
            Assert.That(context.Logger.Contains("PRIVATE_TYPED_TEXT"), Is.False);
        }

        [Test]
        public void ServerResponse_RepeatedRefusal_WarnsOnceInTheWindow()
        {
            RtviTestContext context = CreateContext();
            JObject noTarget = new()
            {
                ["event_type"] = "interrupt-bot", ["status"] = "error",
                ["message"] = "No interruption target on the effective output path",
                ["extras"] = new JObject { ["outcome"] = "no_target" }
            };

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", (JObject)noTarget.DeepClone()));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", (JObject)noTarget.DeepClone()));

            Assert.That(context.Logger.Entries.Count(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("Server rejected interrupt-bot: reason=no_target")), Is.EqualTo(1));
        }

        [Test]
        public void ServerResponse_TriggerAcceptedButNotAnswered_LogsWarning()
        {
            RtviTestContext context = CreateContext();

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "trigger-message", ["status"] = "success",
                ["message"] = "Trigger message processed without response",
                ["extras"] = new JObject
                {
                    ["trigger_name"] = "greet", ["has_speak_tag"] = false, ["respond_mode"] = "auto",
                    ["requested_run_llm"] = "true", ["actual_run_llm"] = "false", ["bot_state"] = "speaking",
                    ["user_speaking"] = false, ["downgraded"] = true, ["downgrade_reason"] = "bot_busy:speaking",
                    ["llm_triggered"] = false
                }
            }));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "trigger-message", ["status"] = "success",
                ["message"] = "Trigger processed but no context generated",
                ["extras"] = new JObject { ["trigger_name"] = "missing-trigger" }
            }));

            string[] warnings = context.Logger.Entries
                .Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToArray();
            Assert.That(warnings, Has.Some.Contains("'greet' was accepted but not answered: reason=bot_busy:speaking"));
            Assert.That(warnings, Has.Some.Contains("'missing-trigger' produced no context"));
        }

        [Test]
        public void ServerResponse_MissingStatus_PublishesUnsucceededResultWithoutThrowing()
        {
            RtviTestContext context = CreateContext();
            ServerCommandResultReceived captured = default;
            context.EventHub.Subscribe<ServerCommandResultReceived>(e => captured = e);

            Assert.DoesNotThrow(() => context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "server-response",
                new JObject { ["event_type"] = "update-template-keys" })));

            Assert.That(captured.CommandType, Is.EqualTo("update-template-keys"));
            Assert.That(captured.Succeeded, Is.False);
        }

        [Test]
        public void ServerResponse_TriggerNameOverLong_WarningTruncatesTriggerName()
        {
            RtviTestContext context = CreateContext();
            string longTriggerName = new('a', 200);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "trigger-message", ["status"] = "success",
                ["message"] = "Trigger message processed without response",
                ["extras"] = new JObject
                {
                    ["trigger_name"] = longTriggerName, ["downgraded"] = true,
                    ["downgrade_reason"] = "bot_busy:speaking"
                }
            }));

            string[] warnings = context.Logger.Entries
                .Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToArray();
            Assert.That(warnings.Any(w => w.Contains(new string('a', 64) + "…")), Is.True,
                "the warning must contain a 64-character prefix of the trigger name followed by an ellipsis");
            Assert.That(warnings.Any(w => w.Contains(new string('a', 65))), Is.False,
                "no warning may contain more than 64 characters of the trigger name");
            Assert.That(warnings.Any(w => w.Contains(longTriggerName)), Is.False,
                "the full trigger name must not appear in any warning");
        }

        [Test]
        public void ServerResponse_TriggerWithMalformedDowngradeFields_StillPublishesTheResult()
        {
            RtviTestContext context = CreateContext();
            ServerCommandResultReceived captured = default;
            context.EventHub.Subscribe<ServerCommandResultReceived>(e => captured = e);

            Assert.DoesNotThrow(() => context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response",
                new JObject
                {
                    ["event_type"] = "trigger-message", ["status"] = "success",
                    ["extras"] = new JObject
                    {
                        ["trigger_name"] = new JArray("greet"), ["downgraded"] = new JObject(),
                        ["downgrade_reason"] = new JObject { ["code"] = "bot_busy" }
                    }
                })));

            Assert.That(captured.CommandType, Is.EqualTo("trigger-message"));
            Assert.That(captured.Succeeded, Is.True);
        }

        [Test]
        public void ServerMessage_SessionEndingWithMalformedFields_IsDroppedWithGatewayError()
        {
            RtviTestContext context = CreateContext();
            var endings = new List<SessionEndingReceived>();
            context.EventHub.Subscribe<SessionEndingReceived>(endings.Add);

            Assert.DoesNotThrow(() => context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending",
                new JObject
                {
                    ["reason"] = new JObject { ["code"] = "idle_timeout" }, ["reconnectable"] = new JArray(),
                    ["message"] = new JObject()
                }, "participant-1")));

            Assert.That(endings, Is.Empty);
            Assert.That(context.Logger.Contains("Handler threw"), Is.True);
        }

        [Test]
        public void ServerMessage_SessionEnding_PublishesOncePerParticipantWithWarning()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Marcus"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            context.Registry.SetParticipantId("char-2", "participant-2");
            var endings = new List<SessionEndingReceived>();
            context.EventHub.Subscribe<SessionEndingReceived>(endings.Add);
            // core-service utils/idle_config.py pushes this upstream and downstream, so it can arrive twice.
            JObject ending = new()
            {
                ["reason"] = "idle_timeout", ["reconnectable"] = true,
                ["message"] = "Session ending after 600 seconds of inactivity."
            };

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending", (JObject)ending.DeepClone(), "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending", (JObject)ending.DeepClone(), "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending", (JObject)ending.DeepClone(), "participant-2"));

            Assert.That(endings.Select(e => e.CharacterId), Is.EqualTo(new[] { "char-1", "char-2" }));
            Assert.That(endings[0].ParticipantId, Is.EqualTo("participant-1"));
            Assert.That(endings[0].Reason, Is.EqualTo("idle_timeout"));
            Assert.That(endings[0].Reconnectable, Is.True);
            Assert.That(endings[0].Message, Is.EqualTo("Session ending after 600 seconds of inactivity."));
            Assert.That(context.Logger.Entries.Any(e => e.Level == LogLevel.Warning &&
                e.Message.Contains("reason=idle_timeout") && e.Message.Contains("characterId=char-1")), Is.True);
            Assert.That(context.Logger.Contains("No handler registered"), Is.False);
        }

        [TestCase("turn-trace")]
        [TestCase("server-log")]
        [TestCase("usage-update")]
        public void ServerMessage_Diagnostic_PublishesWithSenderAndLogsNoContent(string type)
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            ServerDiagnosticReceived captured = default;
            context.EventHub.Subscribe<ServerDiagnosticReceived>(e => captured = e);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket(type, DiagnosticPayload(type), "participant-1"));

            Assert.That(captured.Type, Is.EqualTo(type));
            Assert.That(captured.CharacterId, Is.EqualTo("char-1"));
            Assert.That(captured.ParticipantId, Is.EqualTo("participant-1"));
            Assert.That((captured.Payload["turn_id"] ?? captured.Payload["misc"]?["turn_id"])?.Value<string>(),
                Is.EqualTo("t_abc123"));
            Assert.That(context.Logger.Contains($"Server diagnostic received: type={type}"), Is.True);
            Assert.That(context.Logger.Contains("PRIVATE_SERVER_CONTENT"), Is.False);
            Assert.That(context.Logger.Contains("No handler registered"), Is.False);
        }

        [Test]
        public void UserIdleWarning_CarriesSenderAndRepeatIsPublishedOnce()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            var warnings = new List<UserIdleWarningReceived>();
            context.EventHub.Subscribe<UserIdleWarningReceived>(warnings.Add);
            JObject warning = new()
            {
                ["remaining_seconds"] = 300,
                ["message"] = "You've been idle. You will be disconnected in 5 minutes."
            };

            // Pushed upstream and downstream by core-service utils/idle_config.py.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("user-idle-warning", (JObject)warning.DeepClone(), "participant-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("user-idle-warning", (JObject)warning.DeepClone(), "participant-1"));
            warning["remaining_seconds"] = 60;
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("user-idle-warning", (JObject)warning.DeepClone(), "participant-1"));

            Assert.That(warnings.Select(w => w.RemainingSeconds), Is.EqualTo(new[] { 300, 60 }));
            Assert.That(warnings[0].CharacterId, Is.EqualTo("char-1"));
            Assert.That(warnings[0].ParticipantId, Is.EqualTo("participant-1"));
            Assert.That(warnings[0].Message, Is.EqualTo("You've been idle. You will be disconnected in 5 minutes."));
        }

        [Test]
        public void UsageLimit_FromTwoCharacters_OneLimitAndOneSessionError()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");
            var limits = new List<UsageLimitReached>();
            var errors = new List<SessionError>();
            context.EventHub.Subscribe<UsageLimitReached>(limits.Add);
            context.EventHub.Subscribe<SessionError>(errors.Add);
            JObject limit = new()
            {
                ["quota_type"] = "interaction",
                ["message"] = "You have reached your interaction limit. Please upgrade your plan to continue."
            };

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("usage-limit-reached", (JObject)limit.DeepClone(), "participant-a"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("usage-limit-reached", (JObject)limit.DeepClone(), "participant-b"));

            Assert.That(limits, Has.Count.EqualTo(1));
            Assert.That(limits[0].CharacterId, Is.EqualTo("char-a"));
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].CharacterId, Is.EqualTo("char-a"));
        }

        [Test]
        public void Moderation_And_PipelineError_CarrySenderCharacter()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            ModerationResponseReceived moderation = default;
            SessionError error = default;
            context.EventHub.Subscribe<ModerationResponseReceived>(e => moderation = e);
            context.EventHub.Subscribe<SessionError>(e => error = e);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("moderation-response",
                new JObject { ["result"] = true, ["user_input"] = "input", ["reason"] = "harassment" },
                "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("error", "participant-1",
                new JObject { ["error"] = "LLM provider unavailable", ["fatal"] = false }));

            Assert.That(moderation.CharacterId, Is.EqualTo("char-1"));
            Assert.That(moderation.ParticipantId, Is.EqualTo("participant-1"));
            Assert.That(error.CharacterId, Is.EqualTo("char-1"));
            Assert.That(error.ParticipantId, Is.EqualTo("participant-1"));
        }

        // core-service models/rtvi.py RTVITurnTraceMessage, RTVIServerLogMessage, and the usage-update
        // record from services/usage_credits/browser_payload.py: protobuf MessageToDict, so camelCase
        // field names, int64 as strings and zero values omitted; misc is a string map keyed as sent.
        private static JObject DiagnosticPayload(string type) => type switch
        {
            "turn-trace" => new JObject
            {
                ["turn_id"] = "t_abc123",
                ["events"] = new JObject { ["turn_started"] = 0, ["user_stopped_speaking"] = 10399100 },
                ["segments_ms"] = new JObject { ["llm_first_sentence"] = 499.9, ["tts_ttfb"] = 141.0 },
                ["critical_stage"] = "neurosync", ["critical_stage_ms"] = 1274.0, ["e2e_ms"] = 2300.0,
                ["tags"] = new JObject { ["note"] = "PRIVATE_SERVER_CONTENT" }, ["was_canceled"] = false
            },
            "server-log" => new JObject
            {
                ["level"] = "WARNING", ["logger"] = "handlers.rtvi_client_msg_handler",
                ["message"] = "PRIVATE_SERVER_CONTENT", ["timestamp_ms"] = 1778224006923,
                ["module"] = "rtvi_client_msg_handler", ["line"] = 687, ["turn_id"] = "t_abc123"
            },
            _ => new JObject
            {
                ["correlationId"] = "PRIVATE_SERVER_CONTENT",
                ["requestStartTime"] = "2026-09-25T10:00:00Z", ["requestEndTime"] = "2026-09-25T10:00:02.300Z",
                ["backReferences"] = new JObject
                {
                    ["characterId"] = "char-1", ["sessionId"] = "session-1", ["interactionId"] = "interaction-1"
                },
                ["componentUsage"] = new JArray(new JObject
                {
                    ["provider"] = "ELEVENLABS", ["domain"] = "TTS", ["model"] = "eleven_flash_v2_5",
                    ["usage"] = 128.0, ["usageUnits"] = "characters", ["costE8"] = "3840000",
                    ["currencyCode"] = "USD", ["metadata"] = new JObject { ["modality"] = "audio" }
                }),
                ["misc"] = new JObject { ["status"] = "success", ["turn_id"] = "t_abc123" }
            }
        };

        [Test]
        public void ServerMessage_BotEmotion_ReadsOnlyEmotionAndScale()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Camila"));
            context.Registry.SetParticipantId("char-1", "participant-1");
            CharacterEmotionChanged captured = default;
            context.EventHub.Subscribe<CharacterEmotionChanged>(evt => captured = evt);
            DateTime before = DateTime.UtcNow;

            // core-service sends only {emotion, scale}; nothing else on the message is read.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket(
                "bot-emotion",
                new JObject
                {
                    ["emotion"] = "sad",
                    ["scale"] = 2,
                    ["sequence"] = 7,
                    ["confidence"] = 0.25,
                    ["timestamp_ms"] = 1000,
                    ["duration_ms"] = 900
                },
                "participant-1"));

            Assert.AreEqual("sad", captured.Emotion);
            Assert.AreEqual(2, captured.Intensity);
            Assert.That(captured.Timestamp, Is.GreaterThanOrEqualTo(before));
        }
    }
}
