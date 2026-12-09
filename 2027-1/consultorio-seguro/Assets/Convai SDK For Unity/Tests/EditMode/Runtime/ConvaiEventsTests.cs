using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Core;
using Convai.Runtime.Logging;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode
{
    public class ConvaiEventsTests
    {
        [Test]
        public void Handler_Exception_Does_Not_Block_Other_Handlers()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            bool healthyHandlerCalled = false;

            eventsFacade.OnLlmNoResponseReceived += _ => throw new NullReferenceException("boom");
            eventsFacade.OnLlmNoResponseReceived += _ => healthyHandlerCalled = true;

            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                using (QuietConsole.HideAll())
                    eventHub.Publish(LlmNoResponseReceived.Create("char-1", "participant-1", "abstain"));
            }
            finally
            {
                ConvaiLogger.UnregisterSink(sink);
            }

            Assert.IsTrue(healthyHandlerCalled);
            LogEntry error = sink.Entries.Single(entry => entry.Level == LogLevel.Error);
            Assert.AreEqual("boom", error.Exception?.Message, "The failure is logged once, with its exception.");
        }

        [Test]
        public void LlmNoResponse_Provides_Character_Context()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            (string CharacterId, string ParticipantId, string Reason) captured = default;

            eventsFacade.OnLlmNoResponseReceived += e =>
                captured = (e.CharacterId, e.ParticipantId, e.Reason);

            eventHub.Publish(LlmNoResponseReceived.Create("char-1", "participant-1", "abstain"));

            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("participant-1", captured.ParticipantId);
            Assert.AreEqual("abstain", captured.Reason);
        }

        [Test]
        public void ServerCommandResult_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            ServerCommandResultReceived captured = default;
            eventsFacade.OnServerCommandResultReceived += e => captured = e;

            eventHub.Publish(ServerCommandResultReceived.Create(
                "interrupt-bot", "error", "No interruption target on the effective output path",
                new JObject { ["outcome"] = "no_target" }, "char-1", "participant-1"));

            Assert.AreEqual("interrupt-bot", captured.CommandType);
            Assert.AreEqual("no_target", captured.Reason);
            Assert.AreEqual("char-1", captured.CharacterId);
        }

        [Test]
        public void InteractionCreated_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            (string InteractionId, string CharacterSessionId) captured = default;

            eventsFacade.OnInteractionCreated += e =>
                captured = (e.InteractionId, e.CharacterSessionId);

            eventHub.Publish(InteractionCreated.Create(
                "char-1",
                "participant-1",
                "a4fce023-d850-4210-9d10-8c98228d1b4b",
                "0ded6a03-aeec-4c8b-a64b-0ee910695203"));

            Assert.AreEqual("a4fce023-d850-4210-9d10-8c98228d1b4b", captured.InteractionId);
            Assert.AreEqual("0ded6a03-aeec-4c8b-a64b-0ee910695203", captured.CharacterSessionId);
        }

        [Test]
        public void CharacterToolCallChanged_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            CharacterToolCallChanged captured = default;

            eventsFacade.OnCharacterToolCallChanged += e => captured = e;

            eventHub.Publish(CharacterToolCallChanged.Create("char-1", "participant-1", "turn-1",
                CharacterToolCallStage.Stopped, "call-1", "get_weather", string.Empty, "{\"sky\":\"clear\"}",
                false));

            Assert.AreEqual(CharacterToolCallStage.Stopped, captured.Stage);
            Assert.AreEqual("call-1", captured.ToolCallId);
            Assert.AreEqual("turn-1", captured.TurnId);
            Assert.AreEqual("{\"sky\":\"clear\"}", captured.ResultJson);
        }

        [Test]
        public void CharacterAudioPlaybackStateChanged_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            CharacterAudioPlaybackStateChanged captured = default;

            eventsFacade.OnCharacterAudioPlaybackStateChanged += e => captured = e;

            eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1", "turn-1"));

            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.IsFalse(captured.IsPlaying);
            Assert.AreEqual("turn-1", captured.TurnId);
        }

        [Test]
        public void CharacterTurnPlaybackCompleted_Event_Is_Exposed_UntilDisposed()
        {
            EventHub eventHub = CreateEventHub();
            var eventsFacade = new ConvaiEvents(eventHub);
            var captured = new List<CharacterTurnPlaybackCompleted>();
            eventsFacade.OnCharacterTurnPlaybackCompleted += captured.Add;

            eventHub.Publish(CharacterTurnPlaybackCompleted.Create("char-1", "turn-1"));
            eventsFacade.Dispose();
            eventHub.Publish(CharacterTurnPlaybackCompleted.Create("char-1", "turn-2"));

            Assert.AreEqual(1, captured.Count);
            Assert.AreEqual("char-1", captured[0].CharacterId);
            Assert.AreEqual("turn-1", captured[0].TurnId);
        }

        [Test]
        public void IdleTimeout_And_BackgroundState_Are_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            UserIdleTimeoutElapsed idleTimeout = default;
            RuntimeBackgroundStateChanged backgroundState = default;

            eventsFacade.OnUserIdleTimeoutElapsed += e => idleTimeout = e;
            eventsFacade.OnRuntimeBackgroundStateChanged += e => backgroundState = e;

            DateTime warningAt = new(2026, 7, 31, 10, 0, 0, DateTimeKind.Utc);
            eventHub.Publish(new UserIdleTimeoutElapsed(
                warningAt,
                warningAt.AddSeconds(120),
                warningAt.AddSeconds(121)));
            eventHub.Publish(RuntimeBackgroundStateChanged.Create(
                true,
                RuntimeBackgroundPolicy.PauseTimeline,
                RuntimeBackgroundPolicy.MuteButCatchUp,
                RuntimePauseReason.ApplicationBackground));

            Assert.AreEqual(warningAt.AddSeconds(120), idleTimeout.DeadlineUtc);
            Assert.IsTrue(backgroundState.IsBackgrounded);
            Assert.AreEqual(RuntimeBackgroundPolicy.PauseTimeline, backgroundState.RequestedPolicy);
            Assert.AreEqual(RuntimeBackgroundPolicy.MuteButCatchUp, backgroundState.EffectivePolicy);
        }

        [Test]
        public void BlendshapeTurnStats_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            BlendshapeTurnStatsReceived captured = default;

            eventsFacade.OnBlendshapeTurnStatsReceived += e => captured = e;

            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1",
                "participant-1",
                150,
                150,
                48000,
                3000d,
                2800d,
                50d));

            Assert.AreEqual("char-1", captured.CharacterId);
            Assert.AreEqual("participant-1", captured.ParticipantId);
            Assert.AreEqual(2800d, captured.TotalAudioDurationMs);
            Assert.IsTrue(captured.FrameCountMatches);
        }

        [Test]
        public void SessionEnding_Event_Is_Exposed()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            SessionEndingReceived captured = default;
            eventsFacade.OnSessionEndingReceived += e => captured = e;

            eventHub.Publish(SessionEndingReceived.Create("char-1", "participant-1", "idle_timeout", true,
                "Session ending after 600 seconds of inactivity."));

            Assert.AreEqual("idle_timeout", captured.Reason);
            Assert.IsTrue(captured.Reconnectable);
        }

        private static EventHub CreateEventHub() => new(new ImmediateUnityScheduler());
    }
}
