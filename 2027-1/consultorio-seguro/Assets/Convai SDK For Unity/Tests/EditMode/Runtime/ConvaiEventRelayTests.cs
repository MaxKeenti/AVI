using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Editor.Inspectors;
using Convai.Runtime.DynamicContext;
using SerializedObject = UnityEditor.SerializedObject;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Events;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Runtime.Transcripts;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;
using ILogger = Convai.Domain.Logging.ILogger;
using System.Reflection;

namespace Convai.Tests.EditMode
{
    public class ConvaiEventRelayTests
    {
        private readonly List<GameObject> _createdObjects = new();

        private static void InvokePrivateLifecycle(Component component, string methodName)
        {
            component.GetType()
                .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(component, null);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        [Test]
        public void SessionRelay_Publishes_State_Error_And_Lifecycle_Events_Once()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            ConvaiSessionEventRelay relay = CreateRelay<ConvaiSessionEventRelay>("SessionRelay");
            relay.BindForTesting(eventsFacade);

            int connectedCount = 0;
            int reconnectingCount = 0;
            int reconnectedCount = 0;
            int disconnectedCount = 0;
            int errorCount = 0;
            int usageLimitCount = 0;
            SessionStateChangedRelayData lastState = null;

            relay.OnConnected.AddListener(() => connectedCount++);
            relay.OnReconnecting.AddListener(() => reconnectingCount++);
            relay.OnReconnected.AddListener(() => reconnectedCount++);
            relay.OnDisconnected.AddListener(() => disconnectedCount++);
            relay.OnUsageLimitReached.AddListener(() => usageLimitCount++);
            relay.OnSessionError.AddListener(_ => errorCount++);
            relay.OnSessionStateChanged.AddListener(data => lastState = data);

            eventHub.Publish(SessionStateChanged.Create(SessionState.Connecting, SessionState.Connected, "session-1"));
            eventHub.Publish(SessionStateChanged.Create(SessionState.Connected, SessionState.Reconnecting, "session-1"));
            eventHub.Publish(SessionStateChanged.Create(SessionState.Reconnecting, SessionState.Connected, "session-1"));
            eventHub.Publish(SessionStateChanged.Create(SessionState.Connected, SessionState.Disconnected, "session-1"));
            eventHub.Publish(SessionError.Create("connection.timeout", "Timed out", "session-1"));
            eventHub.Publish(UsageLimitReached.Create("daily", "Daily usage exhausted"));

            Assert.AreEqual(1, connectedCount);
            Assert.AreEqual(1, reconnectingCount);
            Assert.AreEqual(1, reconnectedCount);
            Assert.AreEqual(1, disconnectedCount);
            Assert.AreEqual(1, errorCount);
            Assert.AreEqual(1, usageLimitCount);
            Assert.NotNull(lastState);
            Assert.AreEqual(SessionState.Disconnected, lastState.NewState);

            relay.enabled = false;
            InvokePrivateLifecycle(relay, "OnDisable");
            eventHub.Publish(SessionStateChanged.Create(SessionState.Connecting, SessionState.Connected, "session-2"));

            Assert.AreEqual(1, connectedCount, "Disabled relay should unsubscribe from the facade.");
        }

        [Test]
        public void SessionRelay_Publishes_Idle_And_Background_Payloads()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            ConvaiSessionEventRelay relay = CreateRelay<ConvaiSessionEventRelay>("SessionLifecycleRelay");
            relay.BindForTesting(eventsFacade);

            UserIdleWarningRelayData warning = null;
            UserIdleTimeoutRelayData timeout = null;
            RuntimeBackgroundStateRelayData background = null;
            relay.OnUserIdleWarning.AddListener(data => warning = data);
            relay.OnUserIdleTimeout.AddListener(data => timeout = data);
            relay.OnRuntimeBackgroundStateChanged.AddListener(data => background = data);

            DateTime warningAt = new(2026, 7, 31, 10, 0, 0, DateTimeKind.Utc);
            eventHub.Publish(new UserIdleWarningReceived(120, "Idle", warningAt));
            eventHub.Publish(new UserIdleTimeoutElapsed(
                warningAt,
                warningAt.AddSeconds(120),
                warningAt.AddSeconds(121)));
            eventHub.Publish(RuntimeBackgroundStateChanged.Create(
                true,
                RuntimeBackgroundPolicy.PauseTimeline,
                RuntimeBackgroundPolicy.MuteButCatchUp,
                RuntimePauseReason.ApplicationBackground));

            Assert.NotNull(warning);
            Assert.AreEqual(120, warning.RemainingSeconds);
            Assert.NotNull(timeout);
            Assert.AreEqual(warningAt.AddSeconds(120).ToString("O"), timeout.DeadlineUtc);
            Assert.NotNull(background);
            Assert.IsTrue(background.UsedPlatformFallback);
            Assert.AreEqual(RuntimeBackgroundPolicy.MuteButCatchUp, background.EffectivePolicy);
        }

        [Test]
        public void TranscriptRelay_RoutesEntryChanges_AndAppliesTheCharacterFilter()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(transcriptEngine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelay");
            relay.ConfigureForTesting(characterIdFilter: "npc-1");
            relay.BindForTesting(transcripts);
            ConvaiTranscriptEventRelay playerRelay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayPlayer");
            playerRelay.ConfigureForTesting(ConvaiTranscriptEventRelay.SpeakerFilter.Player, "npc-1");
            playerRelay.BindForTesting(transcripts);

            var updated = new List<TranscriptEntryRelayData>();
            var finalized = new List<TranscriptEntryRelayData>();
            relay.OnEntryUpdated.AddListener(updated.Add);
            relay.OnEntryFinalized.AddListener(finalized.Add);
            var playerUpdated = new List<TranscriptEntryRelayData>();
            var playerFinalized = new List<TranscriptEntryRelayData>();
            playerRelay.OnEntryUpdated.AddListener(playerUpdated.Add);
            playerRelay.OnEntryFinalized.AddListener(playerFinalized.Add);

            // Both pieces of the reply carry one response id, because that is the only thing the
            // transport publishes: character response state resolves every character transcript's
            // identity (Decisions.ResolveTranscriptIdentity), which keeps one sticky id per
            // participant for the whole response. An interim published without one is a different
            // response as far as the engine is concerned, and it is right to commit the turn before
            // it — see RoomTranscriptEngineTests.Character_New_ResponseId_Starts_Fresh_Turn_For_
            // Same_Character. This fixture wants the ordinary case: one utterance, streamed then
            // finalised.
            eventHub.Publish(CharacterTranscriptReceived.Create(
                "npc-1", "Camila", "Final", false, responseId: "response-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create("npc-2", "Other", "Filtered", true));
            eventHub.Publish(CharacterTranscriptReceived.Create(
                "npc-1",
                "Camila",
                " line",
                false,
                responseId: "response-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false));

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "Streaming",
                turnId: "turn-1",
                messageId: "turn-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "Stable",
                TranscriptionPhase.AsrFinal,
                turnId: "turn-1",
                messageId: "turn-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("turn-1"));

            // The VAD stop alone no longer ends the player's turn — it delimits an acoustic burst,
            // and the backend can continue one utterance after a short pause, so the engine waits for
            // an authoritative boundary (see RoomTranscriptEngine.OnEvent(PlayerSpeakingStateChanged)).
            // The processed final is that boundary, and it is what finalizes the entry the relay reports.
            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "Stable",
                new SpeakerInfo("player-1", "You", string.Empty),
                "turn-1"));

            // The character id filter relays only that character's entries, and is ignored for the player filter.
            Assert.AreEqual(new[] { "Final", "Final line" }, updated.Select(data => data.Text).ToArray());
            Assert.IsTrue(updated.All(data => !data.IsFinal && !data.IsReplay));
            Assert.AreEqual(1, finalized.Count);
            Assert.AreEqual(TranscriptSpeakerType.Character, finalized[0].SpeakerType);
            Assert.AreEqual("npc-1", finalized[0].SpeakerId);
            Assert.AreEqual("Final line", finalized[0].Text);
            Assert.AreEqual(TranscriptOutcome.Completed, finalized[0].Outcome);
            Assert.AreEqual(new[] { "Streaming", "Stable" }, playerUpdated.Select(data => data.Text).ToArray());
            Assert.IsTrue(playerUpdated.All(data => !data.IsFinal && !data.IsReplay));
            Assert.AreEqual(1, playerFinalized.Count);
            Assert.AreEqual(TranscriptSpeakerType.Player, playerFinalized[0].SpeakerType);
            Assert.AreEqual("turn-1", playerFinalized[0].EntryId);
            Assert.AreEqual("Stable", playerFinalized[0].Text);
            Assert.IsTrue(playerFinalized[0].IsFinal);
        }

        [Test]
        public void TranscriptRelay_SpeakerFilter_RelaysOnlyThatKindOfSpeaker()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(transcriptEngine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelaySpeaker");
            relay.ConfigureForTesting(ConvaiTranscriptEventRelay.SpeakerFilter.Player);
            relay.BindForTesting(transcripts);
            var finalized = new List<TranscriptEntryRelayData>();
            relay.OnEntryFinalized.AddListener(finalized.Add);

            eventHub.Publish(CharacterTranscriptReceived.Create("npc-1", "Camila", "Reply.", true, turnId: "reply-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false, turnId: "reply-1"));
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "Typed.", "typed-1"));

            Assert.AreEqual(new[] { "typed-1" }, finalized.Select(data => data.EntryId).ToArray());
        }

        [Test]
        public void TranscriptRelay_FinalizedCharacterEntry_ReportsAnInterruptedReply()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(transcriptEngine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayInterrupted");
            relay.BindForTesting(transcripts);
            var finals = new List<TranscriptEntryRelayData>();
            relay.OnEntryFinalized.AddListener(finals.Add);

            eventHub.Publish(CharacterTranscriptReceived.Create("npc-1", "Camila", "Cut short.", true, turnId: "reply-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, true, turnId: "reply-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create("npc-1", "Camila", "Finished.", true, turnId: "reply-2"));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false, turnId: "reply-2"));

            Assert.AreEqual(2, finals.Count);
            Assert.AreEqual("Cut short.", finals[0].Text);
            Assert.AreEqual(TranscriptOutcome.Interrupted, finals[0].Outcome);
            Assert.AreEqual("Finished.", finals[1].Text);
            Assert.AreEqual(TranscriptOutcome.Completed, finals[1].Outcome);
        }

        [Test]
        public void TranscriptRelay_FinalizedCharacterEntry_ReportsTheWholeTextOfAnInterruptedReply()
        {
            EventHub eventHub = CreateEventHub();
            using var transcriptEngine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(transcriptEngine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayCutText");
            relay.BindForTesting(transcripts);
            var finals = new List<TranscriptEntryRelayData>();
            relay.OnEntryFinalized.AddListener(finals.Add);

            // Generated text (bot-llm-text), then a word-timing update that only got through "Hello".
            eventHub.Publish(new CharacterTranscriptReceived(
                "npc-1",
                "Camila",
                "Hello there.",
                TranscriptLifecycle.Stable,
                turnId: "reply-1",
                messageId: null,
                responseId: null,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                updateId: null,
                isSpoken: false,
                aggregatedBy: null,
                outputSegmentId: null,
                spokenProgress: null));
            eventHub.Publish(new CharacterTranscriptReceived(
                "npc-1",
                "Camila",
                "Hello there.",
                TranscriptLifecycle.Streaming,
                turnId: "reply-1",
                messageId: null,
                responseId: null,
                sourceKind: TranscriptSegmentSourceKind.BotOutput,
                updateId: null,
                isSpoken: true,
                aggregatedBy: null,
                outputSegmentId: 1,
                spokenProgress: new TranscriptSpokenProgress(TranscriptSpokenStatus.InProgress, "Hello", " there.")));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, true, turnId: "reply-1"));

            Assert.AreEqual(1, finals.Count);
            Assert.AreEqual("Hello there.", finals[0].Text);
            Assert.AreEqual(TranscriptOutcome.Interrupted, finals[0].Outcome);
            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.AreEqual("Hello", entry.SpokenText);
            Assert.AreEqual(TranscriptSpokenExtent.Partial, entry.SpokenExtent);
        }

        [Test]
        public void TranscriptRelay_RebindsWithoutReceivingOldFacadeEvents()
        {
            EventHub firstHub = CreateEventHub();
            EventHub secondHub = CreateEventHub();
            using var firstEngine = new RoomTranscriptEngine(firstHub);
            using var secondEngine = new RoomTranscriptEngine(secondHub);
            using var firstTranscripts = new ConvaiTranscripts(firstEngine);
            using var secondTranscripts = new ConvaiTranscripts(secondEngine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayRebind");

            int count = 0;
            relay.OnEntryUpdated.AddListener(_ => count++);
            relay.BindForTesting(firstTranscripts);
            firstHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "first",
                turnId: "turn-1", messageId: "turn-1"));

            relay.BindForTesting(secondTranscripts);
            firstHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "old",
                turnId: "turn-1", messageId: "turn-1"));
            secondHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "second",
                turnId: "turn-2", messageId: "turn-2"));

            Assert.AreEqual(2, count);
        }

        [Test]
        public void TranscriptRelay_ReplaysHistoryOnBind_AndForwardsAReset()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "earlier", "typed-1"));
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayReplay");
            var updated = new List<TranscriptEntryRelayData>();
            int resets = 0;
            relay.OnEntryUpdated.AddListener(updated.Add);
            relay.OnReset.AddListener(() => resets++);

            relay.BindForTesting(transcripts);
            transcripts.ClearHistory();

            TranscriptEntryRelayData replayed = updated.Single();
            Assert.AreEqual("typed-1", replayed.EntryId);
            Assert.IsTrue(replayed.IsReplay);
            Assert.IsTrue(replayed.IsFinal);
            Assert.AreEqual(1, resets);
        }

        // The player's Transcript setting and the background pause hide the shipped views; gameplay wired to the
        // relay keeps reacting.
        [Test]
        public void TranscriptRelay_ForwardsEntriesWhilePresentationHidden()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelaySetting");
            var updated = new List<TranscriptEntryRelayData>();
            var finalized = new List<TranscriptEntryRelayData>();
            relay.OnEntryUpdated.AddListener(updated.Add);
            relay.OnEntryFinalized.AddListener(finalized.Add);
            transcripts.SetPresentationEnabled(false);
            relay.BindForTesting(transcripts);

            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                "player-1", "You", "open the door", "typed-hidden"));

            Assert.AreEqual("typed-hidden", updated.Single().EntryId);
            Assert.AreEqual("typed-hidden", finalized.Single().EntryId);
            Assert.AreEqual("open the door", finalized.Single().Text);
        }

        [Test]
        public void TranscriptRelay_PayloadCarriesTheConversationLineAndTheOrder()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub, null,
                membershipId => membershipId == "member-a" ? ("npc-a", "agent-a") : default);
            using var transcripts = new ConvaiTranscripts(engine);
            ConvaiTranscriptEventRelay relay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayLine");
            var finalized = new List<TranscriptEntryRelayData>();
            relay.OnEntryFinalized.AddListener(finalized.Add);
            relay.BindForTesting(transcripts);

            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "Hello.", "typed-1"));
            eventHub.Publish(new GroupLineStarted("line-1", "member-a"));
            eventHub.Publish(new CharacterTranscriptReceived(
                "npc-a",
                "Npc",
                "Alpha speaks.",
                TranscriptLifecycle.Stable,
                participantId: "agent-a",
                turnId: "reply-a1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: "reply-a1"));

            TranscriptEntryRelayData typed = finalized.Single(data => data.EntryId == "typed-1");
            TranscriptEntryRelayData reply = finalized.Single(data => data.EntryId == "reply-a1");
            Assert.AreEqual(string.Empty, typed.ConversationLineId, "A player entry speaks no line.");
            Assert.AreEqual("line-1", reply.ConversationLineId, "Matches the line's LineStarted and LineEnded.");
            Assert.That(transcripts.TryGetEntry("reply-a1", out TranscriptEntry entry), Is.True);
            Assert.AreEqual(entry.Order, reply.Order);
            Assert.Greater(reply.Order, typed.Order);
        }

        [Test]
        public void CharacterRelay_Forwards_Local_Character_Callbacks()
        {
            EventHub eventHub = CreateEventHub();
            var connectionService = new MockRoomConnectionService();
            var audioService = new MockRoomAudioService();
            var agentRegistry = new MockAgentRegistry();
            var logger = new TestLogger();

            var go = new GameObject("RelayCharacter");
            _createdObjects.Add(go);

            ConvaiCharacter character = go.AddComponent<ConvaiCharacter>();
            character.Configure("npc-1", "Camila");
            character.InjectDependencies(new ConvaiCharacterDependencies(
                eventHub,
                connectionService,
                audioService,
                agentRegistry,
                logger));

            agentRegistry.SetParticipantId("npc-1", "participant-1");

            ConvaiCharacterEventRelay relay = go.AddComponent<ConvaiCharacterEventRelay>();
            relay.BindForTesting(character);

            int speechStartedCount = 0;
            int speechStoppedCount = 0;
            int readyCount = 0;
            CharacterSpokenLineRelayData spokenLine = null;
            CharacterTurnCompletedRelayData turn = null;

            relay.OnSpeechStarted.AddListener(() => speechStartedCount++);
            relay.OnSpeechStopped.AddListener(() => speechStoppedCount++);
            relay.OnCharacterReady.AddListener(() => readyCount++);
            relay.OnSpokenLine.AddListener(data => spokenLine = data);
            relay.OnTurnCompleted.AddListener(data => turn = data);

            eventHub.Publish(CharacterSpeechStateChanged.StartedSpeaking("npc-1"));
            // The character raises OnSpokenLine once per line it speaks.
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Hello there", 0, characterId: "npc-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("npc-1", "participant-1", true));
            eventHub.Publish(CharacterReady.Create("npc-1", "participant-1"));
            eventHub.Publish(CharacterSpeechStateChanged.StoppedSpeaking("npc-1"));

            Assert.AreEqual(1, speechStartedCount);
            Assert.AreEqual(1, speechStoppedCount);
            Assert.AreEqual(1, readyCount);
            Assert.NotNull(spokenLine);
            Assert.AreEqual("npc-1", spokenLine.CharacterId);
            Assert.AreEqual("Hello there", spokenLine.Text);
            Assert.NotNull(turn);
            Assert.IsTrue(turn.WasInterrupted);

            relay.enabled = false;
            InvokePrivateLifecycle(relay, "OnDisable");
            eventHub.Publish(CharacterSpeechStateChanged.StartedSpeaking("npc-1"));

            Assert.AreEqual(1, speechStartedCount, "Disabled relay should unsubscribe from ConvaiCharacter callbacks.");
        }

        [TestCase(typeof(ConvaiSessionEventRelay), false)]
        [TestCase(typeof(ConvaiTranscriptEventRelay), false)]
        [TestCase(typeof(ConvaiSessionEventRelay), true)]
        [TestCase(typeof(ConvaiTranscriptEventRelay), true)]
        public void StartupWarnings_WaitForInjectionAndDistinguishAnUnreadyManager(Type relayType, bool assigned)
        {
            var owner = new GameObject("Startup Relay");
            owner.SetActive(false);
            _createdObjects.Add(owner);
            Component relay = owner.AddComponent(relayType);
            if (assigned)
            {
                var managerObject = new GameObject("Uninitialized Manager");
                managerObject.SetActive(false);
                _createdObjects.Add(managerObject);
                var manager = managerObject.AddComponent<ConvaiManager>();
                using var serialized = new UnityEditor.SerializedObject(relay);
                serialized.FindProperty("_manager").objectReferenceValue = manager;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                InvokePrivateLifecycle(relay, "OnEnable");
                Assert.That(sink.Entries.Where(e => e.Category == LogCategory.Events), Is.Empty);
                // Simulate a scene without an attached manager, independently of the active Editor scene.
                ((IInjectable<IConvaiSceneServices>)relay).InjectDependencies(ConvaiSceneServices.Empty);
                InvokePrivateLifecycle(relay, "Start");
                var messages = sink.Entries.Where(e => e.Category == LogCategory.Events).Select(e => e.Message).ToArray();
                Assert.That(messages, Has.Length.EqualTo(1));
                Assert.That(messages[0], Does.Contain(assigned ? "present but not initialized" : "found no active Convai Manager"));
            }
            finally
            {
                InvokePrivateLifecycle(relay, "OnDisable");
                ConvaiLogger.UnregisterSink(sink);
            }
        }

        [Test]
        public void RelayConfigurationWarnings_AreOnlyForAReferenceThatCannotResolve()
        {
            ConvaiSessionEventRelay sessionRelay = CreateRelay<ConvaiSessionEventRelay>("SessionRelayWarning");
            ConvaiTranscriptEventRelay transcriptRelay = CreateRelay<ConvaiTranscriptEventRelay>("TranscriptRelayWarning");
            ConvaiCharacterEventRelay characterRelay = CreateRelay<ConvaiCharacterEventRelay>("CharacterRelayWarning");

            Assert.IsEmpty(sessionRelay.GetConfigurationWarning());
            Assert.IsEmpty(transcriptRelay.GetConfigurationWarning());
            foreach (var relay in new MonoBehaviour[] { sessionRelay, transcriptRelay })
            {
                using var serialized = new UnityEditor.SerializedObject(relay);
                serialized.FindProperty("_autoResolveManager").boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            Assert.IsNotEmpty(sessionRelay.GetConfigurationWarning());
            Assert.IsNotEmpty(transcriptRelay.GetConfigurationWarning());
            Assert.IsNotEmpty(characterRelay.GetConfigurationWarning());
        }

        [Test]
        public void DynamicContextRelay_InspectorWarning_MatchesCharacterEventsWording()
        {
            var dynamicRelay = CreateRelay<ConvaiDynamicContextRelay>("DynamicContextWarning");
            var characterRelay = CreateRelay<ConvaiCharacterEventRelay>("CharacterEventsWarning");
            var editor = UnityEditor.Editor.CreateEditor(dynamicRelay, typeof(ConvaiDynamicContextRelayEditor));
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            try
            {
                foreach (bool autoResolve in new[] { false, true })
                {
                    foreach (var relay in new MonoBehaviour[] { dynamicRelay, characterRelay })
                    {
                        using var serialized = new SerializedObject(relay);
                        serialized.FindProperty("_autoResolveCharacter").boolValue = autoResolve;
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                    editor.serializedObject.Update();
                    editor.GetType().GetMethod("OnRefresh", instance).Invoke(editor, null);
                    string warning = (string)editor.GetType().GetField("_warning", instance).GetValue(editor);
                    Assert.That(warning, Is.Not.Null.And.Not.Empty);
                    Assert.That(warning, Is.EqualTo(characterRelay.GetConfigurationWarning()));
                }

                dynamicRelay.gameObject.AddComponent<ConvaiCharacter>();
                editor.serializedObject.Update();
                editor.GetType().GetMethod("OnRefresh", instance).Invoke(editor, null);
                Assert.That(editor.GetType().GetField("_warning", instance).GetValue(editor), Is.Null,
                    "A locally resolvable character must not produce a configuration warning.");

                using (var serialized = new SerializedObject(dynamicRelay))
                {
                    serialized.FindProperty("_character").objectReferenceValue = dynamicRelay.GetComponent<ConvaiCharacter>();
                    serialized.FindProperty("_autoResolveCharacter").boolValue = false;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                editor.serializedObject.Update();
                editor.GetType().GetMethod("OnRefresh", instance).Invoke(editor, null);
                Assert.That(editor.GetType().GetField("_warning", instance).GetValue(editor), Is.Null,
                    "An explicit character must work with auto-resolution disabled.");
            }
            finally
            {
                Object.DestroyImmediate(editor);
            }
        }

        [Test]
        public void Manager_FailedDisconnect_ReachesEventsAndSessionRelay()
        {
            EventHub eventHub = CreateEventHub();
            using var eventsFacade = new ConvaiEvents(eventHub);
            var managerObject = new GameObject("Manager");
            _createdObjects.Add(managerObject);
            ConvaiRoomManager room = managerObject.AddComponent<ConvaiRoomManager>();
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            typeof(ConvaiRoomManager).GetProperty(nameof(ConvaiRoomManager.ConnectionCoordinator))!
                .GetSetMethod(true)!.Invoke(room, new object[] { new FailingDisconnectCoordinator() });
            var host = (ConvaiRuntimeHost)FormatterServices.GetUninitializedObject(typeof(ConvaiRuntimeHost));
            typeof(ConvaiRuntimeHost).GetField("_eventHub", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(host, eventHub);
            typeof(ConvaiRuntimeHost).GetProperty(nameof(ConvaiRuntimeHost.Events))!
                .GetSetMethod(true)!.Invoke(host, new object[] { eventsFacade });
            typeof(ConvaiManager).GetField("_host", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(manager, host);
            typeof(ConvaiManager).GetField("_roomManager", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(manager, room);

            ConvaiSessionEventRelay relay = CreateRelay<ConvaiSessionEventRelay>("SessionRelay");
            relay.BindForTesting(eventsFacade);
            SessionError? received = null;
            int relayErrors = 0;
            eventsFacade.OnSessionError += e => received = e;
            relay.OnSessionError.AddListener(_ => relayErrors++);

            Assert.DoesNotThrow(() => manager.DisconnectAsync().AsTask().GetAwaiter().GetResult());

            Assert.IsTrue(received.HasValue);
            Assert.AreEqual(SessionErrorCodes.ConnectionFailed, received.Value.ErrorCode);
            StringAssert.Contains("Disconnect failed", received.Value.Message);
            Assert.AreEqual(1, relayErrors);
        }

        private sealed class FailingDisconnectCoordinator : IRoomConnectionCoordinator
        {
            public SessionState CurrentState => SessionState.Connected;
            public bool IsConnected => true;
            public RoomSession CurrentSession => RoomSession.Empty;

            public IConvaiOperation<RoomSession> ConnectAsync(
                RoomSessionConnectOptions options = null,
                CancellationToken ct = default) =>
                ConvaiOperation<RoomSession>.Succeeded(RoomSession.Empty);

            public IConvaiOperation<Unit> DisconnectAsync(CancellationToken ct = default) =>
                ConvaiOperation<Unit>.Failed(new InvalidOperationException("transport gone"));
        }

        private T CreateRelay<T>(string name) where T : Component
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            return go.AddComponent<T>();
        }

        private static EventHub CreateEventHub() => new(new ImmediateUnityScheduler());
    }
}
