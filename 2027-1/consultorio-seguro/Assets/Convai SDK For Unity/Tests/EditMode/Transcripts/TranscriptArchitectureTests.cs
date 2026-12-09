using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Domain.Types;
using Convai.Runtime.Facades;
using Convai.Runtime.Settings;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    public class TranscriptArchitectureTests
    {
        [Test]
        public void TimelineEntries_ReusesOrderedCollectionAndPreservesOrder()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "first", "typed-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "second",
                turnId: "turn-2", messageId: "turn-2"));
            TranscriptTimeline timeline = transcripts.CurrentTimeline;

            IReadOnlyList<TranscriptEntry> firstRead = timeline.Entries;
            IReadOnlyList<TranscriptEntry> secondRead = timeline.Entries;

            Assert.AreSame(firstRead, secondRead);
            CollectionAssert.AreEqual(new[] { "typed-1", "turn-2" }, firstRead.Select(entry => entry.Id).ToArray());
            Assert.IsTrue(firstRead[0].IsFinal);
            Assert.IsFalse(firstRead[1].IsFinal);
            Assert.Greater(firstRead[1].Order, firstRead[0].Order);
        }

        [Test]
        public void CurrentTimeline_ReusesMappedTimelineWhileEngineSnapshotIsUnchanged()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);

            TranscriptTimeline firstRead = transcripts.CurrentTimeline;
            TranscriptTimeline secondRead = transcripts.CurrentTimeline;

            Assert.AreSame(firstRead, secondRead);
        }

        [Test]
        public void CurrentTimeline_MapsNewTimelineAfterEngineChange()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            TranscriptTimeline beforeChange = transcripts.CurrentTimeline;

            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "hello", "typed-1"));
            TranscriptTimeline afterChange = transcripts.CurrentTimeline;

            Assert.AreNotSame(beforeChange, afterChange);
            Assert.AreEqual("hello", afterChange.Entries.Single().Text);
        }

        [Test]
        public void VadStopLeavesPlayerTurnOpen_UntilProcessedFinalCommitsIt()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var changes = new List<TranscriptChangeKind>();
            using IDisposable subscription = transcripts.Subscribe(
                batch => changes.AddRange(batch.Changes.Select(change => change.Kind)));

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "helo",
                TranscriptionPhase.AsrFinal,
                turnId: "turn-1",
                messageId: "turn-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("turn-1"));

            TranscriptEntry active = transcripts.CurrentTimeline.Entries.Single();
            Assert.AreEqual("helo", active.Text);
            Assert.IsFalse(active.IsFinal);
            Assert.AreEqual(TranscriptOutcome.Open, active.Outcome);
            Assert.AreEqual(0, changes.Count(kind => kind == TranscriptChangeKind.Finalized));

            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "hello",
                new SpeakerInfo("player-1", "You", string.Empty),
                "turn-1"));

            TranscriptEntry corrected = transcripts.CurrentTimeline.Entries.Single();
            Assert.AreEqual("hello", corrected.Text);
            Assert.IsTrue(corrected.IsFinal);
            Assert.AreEqual(TranscriptEntrySource.ProcessedVoice, corrected.Source);
            Assert.AreEqual(1, changes.Count(kind => kind == TranscriptChangeKind.Finalized));
            Assert.AreEqual(0, changes.Count(kind => kind == TranscriptChangeKind.Corrected));
        }

        [Test]
        public void LocalPlayerName_RemainsAuthoritativeThroughProcessedFinal()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            var speakerInfo = new SpeakerInfo("srv-id", "Server Name", "p1");

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "srv-id",
                "Rishav",
                "hi",
                TranscriptionPhase.AsrFinal,
                speakerInfo: speakerInfo,
                turnId: "turn-1",
                messageId: "turn-1"));

            Assert.AreEqual("Rishav", engine.CurrentTimeline.ActiveTurns.Single().Participant.DisplayName);

            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "hi",
                speakerInfo,
                "turn-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("Rishav", turn.Participant.DisplayName);
            Assert.AreEqual("srv-id", turn.Participant.PlayerOrCharacterId);
            Assert.AreEqual("p1", turn.Participant.ParticipantId);
        }

        [Test]
        public void ProcessedFinalWithSpeakerAttribution_ReusesAsrSessionTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "local-player",
                "You",
                "Hey, hello, how are you",
                TranscriptionPhase.Interim,
                turnId: "session-1",
                messageId: "session-1"));

            var attributedSpeaker = new SpeakerInfo("speaker-1", "Player", "participant-1");
            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "Hey, hello—how are you doing today?",
                attributedSpeaker,
                "session-1"));

            Assert.AreEqual(0, engine.CurrentTimeline.ActiveTurns.Count);
            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("session-1", turn.TurnId);
            Assert.AreEqual("Player", turn.Participant.DisplayName);
            Assert.AreEqual("Hey, hello—how are you doing today?", turn.DisplayText);
        }

        [Test]
        public void FinalWithoutMessageId_EnrichesLatestUnattributedPlayerTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "local-player",
                "You",
                "Hey, helo",
                TranscriptionPhase.AsrFinal,
                turnId: "session-1",
                messageId: "session-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session-1"));

            var attributedSpeaker = new SpeakerInfo("speaker-1", "Player", "participant-1");
            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "Hey, hello",
                attributedSpeaker));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("session-1", turn.TurnId);
            Assert.AreEqual("Player", turn.Participant.DisplayName);
            Assert.AreEqual("participant-1", turn.Participant.ParticipantId);
            Assert.AreEqual("Hey, hello", turn.DisplayText);
        }

        [Test]
        public void BotPreviewIsTheReplyText_BotOutputDoesNotReplaceIt()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            // Deltas repeat ("ha") and carry their own spacing; they join exactly as received.
            foreach (string delta in new[] { "Ha", "ha", "ha", "! How are you?" })
                eventHub.Publish(CreatePreviewDelta(delta));
            eventHub.Publish(CreateCharacterUpdate("Hahaha!", TranscriptSegmentSourceKind.BotOutput, "packet-5"));
            eventHub.Publish(CharacterTurnCompleted.Create("character-1", "participant-1", false));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("Hahaha! How are you?", turn.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.BotLlmPreview, turn.PrimaryTextSource);
        }

        [Test]
        public void InterruptedBotTurnRetainsReceivedText_AndRejectsStalePackets()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            CharacterTranscriptReceived output = CreateReplyText("Partial answer", "bot-turn-1");
            eventHub.Publish(output);
            eventHub.Publish(CharacterTurnCompleted.Create("character-1", "participant-1", true,
                turnId: "bot-turn-1"));

            TranscriptTurnSnapshot interrupted = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.IsTrue(interrupted.WasInterrupted);
            Assert.AreEqual("Partial answer", interrupted.DisplayText);

            eventHub.Publish(CreateReplyText(" stale tail", "bot-turn-1"));

            Assert.AreEqual(0, engine.CurrentTimeline.ActiveTurns.Count);
            Assert.AreEqual(1, engine.CurrentTimeline.CommittedTurns.Count);
            Assert.AreEqual("Partial answer", engine.CurrentTimeline.CommittedTurns.Single().DisplayText);
        }

        [Test]
        public void SpokenProgress_DoesNotChangeTheRoomTranscript()
        {
            // The wire shape of word progress: one bot-output per spoken word, each repeating its sentence,
            // with no envelope id.
            string[] texts = { "Hello there.", "Hello there.", "Hello there.", "How are you?", "How are you?" };
            TranscriptSpokenProgress?[] progress =
            {
                new TranscriptSpokenProgress(TranscriptSpokenStatus.New, string.Empty, "Hello there."),
                new TranscriptSpokenProgress(TranscriptSpokenStatus.InProgress, "Hello", " there."),
                new TranscriptSpokenProgress(TranscriptSpokenStatus.Completed, "Hello there.", string.Empty),
                new TranscriptSpokenProgress(TranscriptSpokenStatus.InProgress, "How", " are you?"),
                new TranscriptSpokenProgress(TranscriptSpokenStatus.InProgress, "How are", " you?")
            };

            TranscriptTurnSnapshot withProgress = PublishBotOutputs(texts, progress);
            TranscriptTurnSnapshot withoutProgress = PublishBotOutputs(texts, new TranscriptSpokenProgress?[texts.Length]);

            Assert.AreEqual("Hello there. How are you?", withProgress.DisplayText);
            Assert.AreEqual(withoutProgress.DisplayText, withProgress.DisplayText);
            Assert.AreEqual(withoutProgress.Revision, withProgress.Revision);
            Assert.AreEqual(withoutProgress.State, withProgress.State);
        }

        [Test]
        public void TtsCaptionsAreSpeechAligned_AndDoNotCreateChatHistory()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var received = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(received.Add);

            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Hello "));
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "world"));

            Assert.AreEqual(0, transcripts.CurrentTimeline.Entries.Count);
            Assert.AreEqual("Hello world", received.Last().Text);
            Assert.IsFalse(received.Last().IsFinal);

            eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, "participant-1", false));

            Assert.IsTrue(received.Last().IsFinal);
            Assert.AreEqual(TranscriptCaptionState.Completed, received.Last().State);
        }

        [Test]
        public void SubscriptionsCopyOptions_AndFirstStreamingUpdateIsAdded()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var options = new TranscriptSubscriptionOptions { IncludeOpen = true };
            var changes = new List<TranscriptChangeKind>();
            using IDisposable all = transcripts.Subscribe(
                batch => changes.AddRange(batch.Changes.Select(change => change.Kind)));

            using IDisposable subscription = transcripts.SubscribeFinalized(_ => { }, options);
            options.SpeakerType = TranscriptSpeakerType.Character;

            Assert.IsNull(options.Replay, "Subscribing must not write the method default into the caller's options.");
            Assert.IsTrue(options.IncludeOpen);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "hello",
                turnId: "turn-1",
                messageId: "turn-1"));

            Assert.AreEqual(TranscriptChangeKind.Added, changes.Single());
        }

        [Test]
        public void ProcessedFinalThenCompleted_ProduceOneTerminalCallback()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var terminalChanges = new List<TranscriptChangeKind>();
            using IDisposable subscription = transcripts.SubscribeFinalized(change => terminalChanges.Add(change.Kind));

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "local-player", "You", "hello", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));

            var speaker = new SpeakerInfo("player-1", "Player", "participant-1");
            eventHub.Publish(FinalUserTranscriptionReceived.Create("Hello.", speaker, "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                speaker.SpeakerId,
                speaker.SpeakerName,
                string.Empty,
                TranscriptionPhase.Completed,
                speakerInfo: speaker,
                turnId: "session-1",
                messageId: "session-1"));

            CollectionAssert.AreEqual(new[] { TranscriptChangeKind.Finalized }, terminalChanges);
            Assert.AreEqual("Hello.", transcripts.CurrentTimeline.Entries.Single().Text);
        }

        [Test]
        public void TypedLineEcho_ProducesOneCorrection()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var changes = new List<TranscriptChangeKind>();
            using IDisposable subscription = transcripts.Subscribe(
                batch => changes.AddRange(batch.Changes.Select(change => change.Kind)));

            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "helo", "typed-1"));
            var speaker = new SpeakerInfo("player-1", "You", "participant-1");
            eventHub.Publish(FinalUserTranscriptionReceived.Create("hello", speaker, "typed-1"));

            CollectionAssert.AreEqual(
                new[] { TranscriptChangeKind.Added, TranscriptChangeKind.Finalized, TranscriptChangeKind.Corrected },
                changes);
            Assert.AreEqual("hello", transcripts.CurrentTimeline.Entries.Single().Text);
        }

        [Test]
        public void ClearHistory_NotifiesSubscribersWithOneReset()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var changes = new List<TranscriptChange>();
            using IDisposable subscription = transcripts.Subscribe(batch => changes.AddRange(batch.Changes));

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hello",
                turnId: "turn-1", messageId: "turn-1"));
            transcripts.ClearHistory();

            Assert.AreEqual(2, changes.Count);
            Assert.AreEqual(TranscriptChangeKind.Added, changes[0].Kind);
            Assert.AreEqual(TranscriptChangeKind.Reset, changes[1].Kind);
            Assert.AreEqual(TranscriptResetReason.Cleared, changes[1].ResetReason);
            Assert.IsNull(changes[1].EntryId);
        }

        [Test]
        public void RuntimeTranscriptToggle_OnlyControlsPresentationRouting()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var settings = new TestRuntimeSettingsService(true);
            using var applier = new RuntimeSettingsTranscriptApplier(
                settings,
                transcripts.SetPresentationEnabled);

            settings.SetTranscriptEnabled(false);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                "player-1",
                "You",
                "captured while hidden",
                "typed-1"));

            Assert.IsFalse(transcripts.IsPresentationEnabled);
            Assert.AreEqual(1, engine.CurrentTimeline.CommittedTurns.Count);
            Assert.AreEqual("captured while hidden", engine.CurrentTimeline.CommittedTurns.Single().DisplayText);

            settings.SetTranscriptEnabled(true);
            Assert.IsTrue(transcripts.IsPresentationEnabled);
            Assert.AreEqual(1, engine.CurrentTimeline.CommittedTurns.Count);
        }

        [Test]
        public void ProcessedFinalWithoutIdentity_IsIgnoredWhenMultipleTurnsAreEligible()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "first", "typed-1"));
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "second", "typed-2"));

            eventHub.Publish(FinalUserTranscriptionReceived.Create("wrong", SpeakerInfo.Empty));

            CollectionAssert.AreEqual(
                new[] { "first", "second" },
                engine.CurrentTimeline.CommittedTurns.Select(turn => turn.DisplayText).ToArray());
        }

        [Test]
        public void VadBurstStops_RemainOneSemanticPlayerTurn_AndNextCharacterReplyIsVisible()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            DateTime startedAt = new(2026, 7, 18, 11, 0, 0, DateTimeKind.Utc);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "first phrase",
                TranscriptionPhase.AsrFinal,
                turnId: "session-1",
                messageId: "session-1",
                timestamp: startedAt));
            eventHub.Publish(new PlayerSpeakingStateChanged(
                "session-1",
                false,
                startedAt.AddMilliseconds(100)));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                string.Empty,
                TranscriptionPhase.Completed,
                turnId: "session-1",
                messageId: "session-1",
                timestamp: startedAt.AddMilliseconds(300)));

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "second phrase",
                TranscriptionPhase.AsrFinal,
                turnId: "session-2",
                messageId: "session-2",
                timestamp: startedAt.AddMilliseconds(500)));
            eventHub.Publish(new PlayerSpeakingStateChanged(
                "session-2",
                false,
                startedAt.AddMilliseconds(600)));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                string.Empty,
                TranscriptionPhase.Completed,
                turnId: "session-2",
                messageId: "session-2",
                timestamp: startedAt.AddMilliseconds(800)));

            TranscriptTurnSnapshot semanticTurn = engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("first phrase second phrase", semanticTurn.DisplayText);
            Assert.AreEqual(2, semanticTurn.Segments.Count);

            eventHub.Publish(new FinalUserTranscriptionReceived(
                "corrected complete utterance",
                SpeakerInfo.Empty,
                string.Empty,
                startedAt.AddSeconds(1)));
            eventHub.Publish(new CharacterTranscriptReceived(
                "character-1",
                "Camila",
                "character reply",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                turnId: "response-2",
                responseId: "response-2",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                updateId: "packet-2",
                timestamp: startedAt.AddSeconds(1.1)));

            TranscriptTurnSnapshot playerTurn = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("corrected complete utterance", playerTurn.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.PlayerProcessedFinal, playerTurn.PrimaryTextSource);
            Assert.AreEqual(
                "character reply",
                engine.CurrentTimeline.ActiveTurns.Single(turn =>
                    turn.Participant.Kind == TranscriptParticipantKind.Character).DisplayText);
        }

        [Test]
        public void ProcessedFinalWithoutIdentity_CorrectsOpenVoiceTurnDespiteOlderHistory()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            DateTime startedAt = new(2026, 7, 18, 10, 0, 0, DateTimeKind.Utc);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "earlier typed turn",
                TranscriptionPhase.Completed,
                turnId: "typed-1",
                messageId: "typed-1",
                sourceKind: TranscriptSegmentSourceKind.PlayerTypedText,
                timestamp: startedAt));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1",
                "You",
                "uncorrected speech",
                TranscriptionPhase.AsrFinal,
                turnId: "session-2",
                messageId: "session-2",
                timestamp: startedAt.AddSeconds(10)));

            eventHub.Publish(new PlayerSpeakingStateChanged(
                string.Empty,
                false,
                startedAt.AddSeconds(10.1)));
            eventHub.Publish(new FinalUserTranscriptionReceived(
                "corrected speech",
                SpeakerInfo.Empty,
                string.Empty,
                startedAt.AddSeconds(10.12)));

            TranscriptTurnSnapshot corrected = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.TurnId == "session-2");
            Assert.AreEqual("corrected speech", corrected.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.PlayerProcessedFinal, corrected.PrimaryTextSource);

            eventHub.Publish(new CharacterTranscriptReceived(
                "character-1",
                "Camila",
                "character reply",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                turnId: "session-2",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                updateId: "packet-1",
                timestamp: startedAt.AddSeconds(10.2)));

            Assert.AreEqual(
                "character reply",
                engine.CurrentTimeline.ActiveTurns.Single(turn =>
                    turn.Participant.Kind == TranscriptParticipantKind.Character).DisplayText);
        }

        [Test]
        public void StaleCharacterPacket_DoesNotSilentlyCommitOpenPlayerTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CreateReplyText("done", "bot-turn-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("character-1", "participant-1", false));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "still speaking",
                turnId: "player-turn-1", messageId: "player-turn-1"));

            eventHub.Publish(CreateReplyText("stale", "bot-turn-1"));

            TranscriptTurnSnapshot playerTurn = engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("player-turn-1", playerTurn.TurnId);
            Assert.AreEqual("still speaking", playerTurn.DisplayText);
        }

        [Test]
        public void ProcessedFinal_ReplacesWholeMultiSegmentTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hello there", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "how", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "how are you", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));

            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "Hello there, how are you?",
                new SpeakerInfo("player-1", "You", string.Empty),
                "session-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("Hello there, how are you?", turn.DisplayText);
            Assert.AreEqual(2, turn.Segments.Count);
        }

        [Test]
        public void GeneratedText_WinsOverBotOutput_InEitherArrivalOrder()
        {
            AssertBotProjection("spoken", TranscriptSegmentSourceKind.BotOutput,
                "generated", TranscriptSegmentSourceKind.BotLlmPreview, "generated");
            AssertBotProjection("generated", TranscriptSegmentSourceKind.BotLlmPreview,
                "spoken", TranscriptSegmentSourceKind.BotOutput, "generated");
        }

        [Test]
        public void ListeningPhase_PublishesCreatedTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            TranscriptUpdateBatch received = null;
            engine.Changed += batch => received = batch;

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Listening,
                turnId: "session-1", messageId: "session-1"));

            Assert.NotNull(received);
            Assert.AreEqual("session-1", received.ChangedTurns.Single().TurnId);
            Assert.AreEqual(TranscriptTurnState.Listening, engine.CurrentTimeline.ActiveTurns.Single().State);
        }

        [Test]
        public void CharacterHistory_IsNotDroppedWhilePlayerSpeaking()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("player-turn-1"));
            eventHub.Publish(CreateReplyText("retain this", "bot-turn-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.AreEqual(TranscriptParticipantKind.Character, turn.Participant.Kind);
            Assert.AreEqual("retain this", turn.DisplayText);
        }

        [Test]
        public void FingerprintCache_IsBounded()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            MethodInfo deduplicate = typeof(RoomTranscriptEngine).GetMethod(
                "IsDuplicateUpdateLocked",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo fingerprints = typeof(RoomTranscriptEngine).GetField(
                "_lastUpdateFingerprintByMessageId",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.NotNull(deduplicate);
            Assert.NotNull(fingerprints);
            for (int index = 0; index < 2100; index++)
            {
                deduplicate.Invoke(engine, new object[]
                {
                    $"packet-{index}",
                    TranscriptLifecycle.Streaming,
                    TranscriptSegmentSourceKind.BotOutput,
                    "text"
                });
            }

            var cache = (Dictionary<string, string>)fingerprints.GetValue(engine);
            Assert.LessOrEqual(cache.Count, 2048);
        }

        [Test]
        public void CaptionIdentityTransition_ReusesParticipantKey()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            using IDisposable subscription = transcripts.SubscribeCaptions(_ => { });

            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Hello."));
            eventHub.Publish(new CharacterTranscriptReceived(
                "character-1",
                "Camila",
                "Hello. How are you?",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                turnId: "bot-turn-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "How are you?"));

            FieldInfo field = typeof(ConvaiTranscripts).GetField(
                "_lastCaptionsByActor",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var captionsByActor = (Dictionary<string, TranscriptCaption>)field.GetValue(transcripts);
            Assert.AreEqual(1, captionsByActor.Count);
            Assert.AreEqual("Hello. How are you?", transcripts.CurrentCaptions.Captions.Single().Text);
        }

        [Test]
        public void SpokenLine_BeforeAnyHistory_KeepsItsCharacterOnTheCaption()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);

            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Hello.", characterId: "character-1"));

            TranscriptCaption caption = transcripts.CurrentCaptions.Captions.Single();
            Assert.That((caption.Speaker.Id, caption.Text), Is.EqualTo(("character-1", "Hello.")));
            Assert.That(new TranscriptCaptionSubscriptionOptions { SpeakerId = "character-1" }.Matches(caption),
                Is.True, "A character-filtered caption view keeps the line.");
        }

        private static void AssertBotProjection(
            string firstText,
            TranscriptSegmentSourceKind firstSource,
            string secondText,
            TranscriptSegmentSourceKind secondSource,
            string expected)
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CreateCharacterUpdate(firstText, firstSource, "packet-1"));
            eventHub.Publish(CreateCharacterUpdate(secondText, secondSource, "packet-2"));
            Assert.AreEqual(expected, engine.CurrentTimeline.ActiveTurns.Single().DisplayText);
        }

        private static CharacterTranscriptReceived CreatePreviewDelta(string text) =>
            new(
                "character-1",
                "Camila",
                text,
                TranscriptLifecycle.Streaming,
                participantId: "participant-1",
                turnId: "bot-turn-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);

        private static CharacterTranscriptReceived CreateCharacterUpdate(
            string text,
            TranscriptSegmentSourceKind source,
            string updateId)
        {
            return new CharacterTranscriptReceived(
                "character-1",
                "Camila",
                text,
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                turnId: "bot-turn-1",
                sourceKind: source,
                updateId: updateId);
        }

        private static CharacterTranscriptReceived CreateReplyText(string text, string turnId)
        {
            return new CharacterTranscriptReceived(
                "character-1",
                "Camila",
                text,
                TranscriptLifecycle.Streaming,
                participantId: "participant-1",
                turnId: turnId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);
        }

        private static TranscriptTurnSnapshot PublishBotOutputs(string[] texts, TranscriptSpokenProgress?[] progress)
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CreatePreviewDelta("Hello there. How are you?"));

            for (int i = 0; i < texts.Length; i++)
            {
                eventHub.Publish(new CharacterTranscriptReceived(
                    "character-1",
                    "Camila",
                    texts[i],
                    TranscriptLifecycle.Stable,
                    participantId: "participant-1",
                    turnId: "bot-turn-1",
                    messageId: null,
                    responseId: null,
                    sourceKind: TranscriptSegmentSourceKind.BotOutput,
                    updateId: null,
                    isSpoken: true,
                    aggregatedBy: "sentence",
                    outputSegmentId: i < 3 ? 1 : 2,
                    spokenProgress: progress[i]));
            }

            return engine.CurrentTimeline.ActiveTurns.Single();
        }

        private static EventHub CreateEventHub() => new(new ImmediateUnityScheduler());

        private sealed class TestRuntimeSettingsService : IConvaiRuntimeSettingsService
        {
            public TestRuntimeSettingsService(bool transcriptEnabled)
            {
                Current = CreateSnapshot(transcriptEnabled);
            }

            public ConvaiRuntimeSettingsSnapshot Current { get; private set; }

            public event Action<ConvaiRuntimeSettingsChanged> Changed;

            public ConvaiRuntimeSettingsApplyResult Apply(ConvaiRuntimeSettingsPatch patch) =>
                throw new NotSupportedException();

            public ConvaiRuntimeSettingsApplyResult ResetToDefaults() => throw new NotSupportedException();

            public void SetTranscriptEnabled(bool enabled)
            {
                ConvaiRuntimeSettingsSnapshot previous = Current;
                Current = CreateSnapshot(enabled);
                Changed?.Invoke(new ConvaiRuntimeSettingsChanged(
                    previous,
                    Current,
                    ConvaiRuntimeSettingsChangeMask.TranscriptEnabled));
            }

            private static ConvaiRuntimeSettingsSnapshot CreateSnapshot(bool transcriptEnabled) =>
                new("Player", transcriptEnabled, true, null);
        }
    }
}
