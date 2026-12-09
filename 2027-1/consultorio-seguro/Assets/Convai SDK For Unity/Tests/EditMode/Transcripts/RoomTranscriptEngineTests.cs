using System;
using System.Collections;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using Convai.Tests.Fixtures.Profiling;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Transcripts
{
    public class RoomTranscriptEngineTests
    {
        // Retained-history scaling gate. One profiler session measures the same interim update at
        // 20, 100 and 300 retained turns. Every depth must stay under the one recorded ceiling, and
        // the cost must not grow between 100 and 300 turns: a per-update cost that is still
        // proportional to retained history shows up as a ratio, not as an absolute number that a
        // generous ceiling can hide.
        [UnityTest]
        public IEnumerator InterimUpdate_WithRetainedHistory_StaysWithinAllocationBudgetAndFlat()
        {
            var scenarios = new[] { new EngineInterimScenario(20), new EngineInterimScenario(100), new EngineInterimScenario(300) };
            try
            {
                var bytes = new long[scenarios.Length];
                using (var measurement = new AllocationByteMeasurement())
                {
                    for (int i = 0; i < scenarios.Length; i++)
                    {
                        yield return measurement.MeasureWarmedCalls(scenarios[i].Publish);
                        bytes[i] = measurement.Bytes;
                    }
                }

                for (int i = 0; i < scenarios.Length; i++)
                {
                    scenarios[i].AssertState();
                    Assert.That(bytes[i], Is.LessThanOrEqualTo(EngineInterimCeilingBytes * AllocationByteMeasurement.MeasuredCalls),
                        $"Warmed per-operation allocation at {scenarios[i].RetainedTurns} turns must not exceed the recorded ceiling.");
                }

                long hundredTurns = bytes[1], threeHundredTurns = bytes[2];
                Assert.That(hundredTurns, Is.GreaterThan(0));
                Assert.That(
                    threeHundredTurns,
                    Is.LessThanOrEqualTo((long)(hundredTurns * 1.1)),
                    $"Per-update allocation must not grow with retained history: " +
                    $"100 turns={hundredTurns} B, 300 turns={threeHundredTurns} B.");
            }
            finally
            {
                foreach (EngineInterimScenario scenario in scenarios) scenario.Dispose();
            }
        }

        [Test]
        public void RemovingAnEmptyAcousticSegmentUsesTheInjectedClock()
        {
            EventHub eventHub = CreateEventHub();
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            using var engine = new RoomTranscriptEngine(eventHub, null, () => now);
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Kept phrase", TranscriptionPhase.AsrFinal,
                turnId: "kept", messageId: "kept"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Completed,
                turnId: "kept", messageId: "kept"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Listening,
                turnId: "empty", messageId: "empty"));
            now = now.AddSeconds(2);
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Completed,
                turnId: "empty", messageId: "empty"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.That(turn.DisplayText, Is.EqualTo("Kept phrase"));
            Assert.That(turn.Segments.Count, Is.EqualTo(1));
            Assert.That(turn.LastUpdatedAtUtc, Is.EqualTo(now));
        }

        [Test]
        public void Final_Player_Text_Is_Preserved_When_Next_Interim_Arrives_In_Same_Session()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Hey. Hello.", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "You actually",
                turnId: "session-1", messageId: "session-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.AreEqual("session-1", turn.TurnId);
            Assert.AreEqual("Hey. Hello. You actually", turn.DisplayText);
            Assert.AreEqual(TranscriptLifecycle.Streaming, turn.Lifecycle);
        }

        [Test]
        public void Completed_Acoustic_Sessions_Remain_Segments_Of_One_Open_Player_Turn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "First phrase", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Completed,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Second phrase",
                turnId: "session-2", messageId: "session-2"));

            Assert.AreEqual(0, engine.CurrentTimeline.CommittedTurns.Count);
            TranscriptTurnSnapshot active = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.AreEqual("session-1", active.TurnId);
            Assert.AreEqual("First phrase Second phrase", active.DisplayText);
            Assert.AreEqual(2, active.Segments.Count);
        }

        [Test]
        public void Character_Response_Completes_Player_Turn_And_Player_Retry_Starts_New_Turn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Question one", TranscriptionPhase.AsrFinal,
                turnId: "turn-1", messageId: "turn-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Completed,
                turnId: "turn-1", messageId: "turn-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Answer one", true));

            TranscriptTurnSnapshot completedPlayerTurn = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("turn-1", completedPlayerTurn.TurnId);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Question two",
                turnId: "turn-2", messageId: "turn-2"));

            TranscriptTurnSnapshot newPlayerTurn = engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("turn-2", newPlayerTurn.TurnId);
            Assert.AreEqual("Question two", newPlayerTurn.DisplayText);
        }

        [Test]
        public void PlayerSpeech_DoesNotCloseTheCharacterTurn_ItsCompletionDoes()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Long answer", true,
                turnId: "reply-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("turn-2"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Please repeat",
                turnId: "turn-2", messageId: "turn-2"));

            Assert.AreEqual("reply-1", engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Character).TurnId);

            eventHub.Publish(CharacterTurnCompleted.Create("char-1", string.Empty, true, turnId: "reply-1"));

            TranscriptTurnSnapshot interrupted = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Character);
            Assert.AreEqual("reply-1", interrupted.TurnId);
            Assert.IsTrue(interrupted.WasInterrupted);
        }

        [Test]
        public void ReplyTextStreamingOverThePlayer_LeavesTheirVoiceTurnInOnePiece()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Long", false, turnId: "reply-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Please", turnId: "turn-2", messageId: "turn-2"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", " answer", false,
                turnId: "reply-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Please repeat", turnId: "turn-2", messageId: "turn-2"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", " goes on", false,
                turnId: "reply-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Please repeat that.", TranscriptionPhase.AsrFinal,
                turnId: "turn-2", messageId: "turn-2"));

            TranscriptTurnSnapshot player = engine.CurrentTimeline.CommittedTurns
                .Concat(engine.CurrentTimeline.ActiveTurns)
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("turn-2", player.TurnId);
            Assert.AreEqual("Please repeat that.", player.DisplayText);
        }

        [Test]
        public void NewReply_CommitsThePlayersOpenVoiceTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Long answer", false,
                turnId: "reply-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Please repeat", turnId: "turn-2", messageId: "turn-2"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Sure.", false, turnId: "reply-2"));

            TranscriptTurnSnapshot player = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.AreEqual("turn-2", player.TurnId);
            Assert.AreEqual("Please repeat", player.DisplayText);
        }

        [Test]
        public void Completion_ClosesOnlyTheReplyItNames()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "First.", true, turnId: "reply-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-2", "Bob", "Second.", true, turnId: "reply-2"));

            eventHub.Publish(CharacterTurnCompleted.Create("char-2", string.Empty, false, turnId: "reply-2"));
            eventHub.Publish(CharacterTurnCompleted.Create("char-1", string.Empty, false, turnId: "reply-without-text"));

            Assert.AreEqual("reply-1", engine.CurrentTimeline.ActiveTurns.Single().TurnId);
            Assert.AreEqual("reply-2", engine.CurrentTimeline.CommittedTurns.Single().TurnId);
        }

        [Test]
        public void CompletionNamingAClosedReply_ClosesNothing()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "First.", true, turnId: "reply-1"));
            eventHub.Publish(CharacterTurnCompleted.Create("char-1", string.Empty, false, turnId: "reply-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Second.", true, turnId: "reply-2"));

            eventHub.Publish(CharacterTurnCompleted.Create("char-1", string.Empty, true, turnId: "reply-1"));

            Assert.AreEqual("reply-2", engine.CurrentTimeline.ActiveTurns.Single().TurnId);
            TranscriptTurnSnapshot first = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("reply-1", first.TurnId);
            Assert.AreEqual(TranscriptTurnState.Committed, first.State);
        }

        [Test]
        public void TypedMessage_LeavesTheOpenReplyOpen()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Long answer", true,
                turnId: "reply-1"));

            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "Wait", "typed-1"));

            Assert.AreEqual("reply-1", engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Character).TurnId);
        }

        [Test]
        public void PlayerStartingToSpeak_LeavesCharacterCaptionsActive()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Long answer.", 0, characterId: "char-1"));

            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("turn-2"));

            Assert.AreEqual(TranscriptCaptionState.Active, engine.CurrentCaptions.Captions.Single().State);
        }

        // A late completion of an earlier reply must not end the caption of the reply now speaking.
        [Test]
        public void CompletionOfAnEarlierReply_LeavesTheNextReplysCaptionActive()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Line one.", 0, "char-1", "reply-1"));
            eventHub.Publish(CharacterSpokenLine.Create("participant-1", "Line two.", 0, "char-1", "reply-2",
                TranscriptCaptionTiming.ServerProgress));

            eventHub.Publish(CharacterTurnCompleted.Create("char-1", "participant-1", false, turnId: "reply-1"));

            TranscriptCaption caption = engine.CurrentCaptions.Captions.Single();
            Assert.AreEqual(
                ("reply-2", "Line two.", TranscriptCaptionState.Active, TranscriptCaptionTiming.ServerProgress),
                (caption.TurnId, caption.Text, caption.State, caption.Timing));

            eventHub.Publish(CharacterTurnCompleted.Create("char-1", "participant-1", true, turnId: "reply-2"));

            Assert.AreEqual(TranscriptCaptionState.Interrupted, engine.CurrentCaptions.Captions.Single().State);
        }

        [Test]
        public void Character_ResponseId_Joins_Its_Text_Into_One_Turn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CharacterTranscriptReceived.Create(
                "char-1", "Alice", "Hel", false, responseId: "response-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create(
                "char-1", "Alice", "lo!", false, responseId: "response-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.AreEqual("response-1", turn.TurnId);
            Assert.AreEqual("response-1", turn.MessageId);
            Assert.AreEqual("response-1", turn.ResponseId);
            Assert.AreEqual("Hello!", turn.DisplayText);
            Assert.AreEqual(TranscriptLifecycle.Stable, turn.Lifecycle);
        }

        [Test]
        public void Character_New_ResponseId_Starts_Fresh_Turn_For_Same_Character()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CharacterTranscriptReceived.Create(
                "char-1", "Alice", "First answer", true, responseId: "response-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create(
                "char-1", "Alice", "Second answer", true, responseId: "response-2"));

            TranscriptTurnSnapshot completedTurn = engine.CurrentTimeline.CommittedTurns.Single();
            TranscriptTurnSnapshot activeTurn = engine.CurrentTimeline.ActiveTurns.Single();
            Assert.AreEqual("response-1", completedTurn.TurnId);
            Assert.AreEqual("First answer", completedTurn.DisplayText);
            Assert.AreEqual("response-2", activeTurn.TurnId);
            Assert.AreEqual("Second answer", activeTurn.DisplayText);
        }

        [Test]
        public void Duplicate_Player_Update_With_Same_MessageId_Is_Routed_Once()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            int changedCount = 0;
            engine.Changed += _ => changedCount++;

            PlayerTranscriptReceived update = PlayerTranscriptReceived.Create(
                "player-1", "You", "Hello",
                turnId: "turn-1", messageId: "turn-1");
            eventHub.Publish(update);
            eventHub.Publish(update);

            Assert.AreEqual(1, changedCount);
            Assert.AreEqual(1, engine.CurrentTimeline.ActiveTurns.Count);
        }

        [Test]
        public void Same_Player_Text_Without_TurnId_Is_Not_Dropped_After_Previous_Turns_Complete()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Again", TranscriptionPhase.AsrFinal));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "First answer", true));
            eventHub.Publish(CharacterTurnCompleted.Create("char-1", string.Empty, false));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Again", TranscriptionPhase.AsrFinal));
            eventHub.Publish(CharacterTranscriptReceived.Create("char-1", "Alice", "Second answer", true));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Again", TranscriptionPhase.AsrFinal));

            TranscriptTurnSnapshot[] playerTurns = engine.CurrentTimeline.ActiveTurns
                .Concat(engine.CurrentTimeline.CommittedTurns)
                .Where(turn => turn.Participant.Kind == TranscriptParticipantKind.Player)
                .ToArray();
            Assert.AreEqual(3, playerTurns.Length);
            Assert.AreEqual(3, playerTurns.Select(turn => turn.TurnId).Distinct().Count());
            Assert.IsTrue(playerTurns.All(turn => turn.DisplayText == "Again"));
        }

        [Test]
        public void Character_TurnCompleted_Can_Close_Turn_By_ParticipantId_When_CharacterId_Is_Missing()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(new CharacterTranscriptReceived(
                string.Empty,
                "Alice",
                "Hello!",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, "participant-1", false));

            Assert.AreEqual(0, engine.CurrentTimeline.ActiveTurns.Count);
            Assert.AreEqual(1, engine.CurrentTimeline.CommittedTurns.Count);
            Assert.AreEqual("participant-1", engine.CurrentTimeline.CommittedTurns.Single().Participant.ParticipantId);
        }

        [Test]
        public void Aborted_Character_Turn_Is_Marked_Interrupted()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(new CharacterTranscriptReceived(
                string.Empty,
                "Alice",
                "Hello!",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, "participant-1", false,
                "cs-1:r3", wasAborted: true, abortReason: "audio_delivery_failed"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns
                .Concat(engine.CurrentTimeline.ActiveTurns)
                .Single();
            Assert.AreEqual(TranscriptTurnState.Interrupted, turn.State);
        }

        [Test]
        public void Empty_Character_Completion_Does_Not_Close_Open_Turns()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(new CharacterTranscriptReceived(
                string.Empty,
                "Alice",
                "Hello!",
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, string.Empty, false));

            Assert.AreEqual(1, engine.CurrentTimeline.ActiveTurns.Count);
            Assert.AreEqual(0, engine.CurrentTimeline.CommittedTurns.Count);
        }

        [Test]
        public void Typed_Text_Local_Row_Is_Created_Immediately_With_MessageId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "hello", "typed-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("typed-1", turn.TurnId);
            Assert.AreEqual("typed-1", turn.MessageId);
            Assert.AreEqual("hello", turn.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.PlayerTypedText, turn.Segments.Single().SourceKind);
        }

        [Test]
        public void Typed_Text_Echo_With_Matching_MessageId_Updates_Same_Row()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "helo", "typed-1"));
            eventHub.Publish(FinalUserTranscriptionReceived.Create("hello", SpeakerInfo.Empty, "typed-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("typed-1", turn.TurnId);
            Assert.AreEqual("hello", turn.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.PlayerTypedText, turn.PrimaryTextSource);
        }

        [Test]
        public void Typed_Text_Echo_With_Unknown_MessageId_Creates_New_Typed_Row()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", "first", "typed-1"));
            eventHub.Publish(FinalUserTranscriptionReceived.Create("second", SpeakerInfo.Empty, "typed-2"));

            Assert.AreEqual(2, engine.CurrentTimeline.CommittedTurns.Count);
            TranscriptTurnSnapshot echo = engine.CurrentTimeline.CommittedTurns.Single(turn => turn.TurnId == "typed-2");
            Assert.AreEqual("second", echo.DisplayText);
            Assert.AreEqual(TranscriptSegmentSourceKind.PlayerTypedText, echo.Segments.Single().SourceKind);
        }

        [Test]
        public void UpdatePlayerDisplayName_Corrects_PlayerTurns_AndPublishesOnlyOnce()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            eventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                "player-1", "Player", "hello", "typed-1"));
            eventHub.Publish(CharacterTranscriptReceived.Create(
                "char-1", "Alice", "hello back", true, responseId: "response-1"));

            int batchCount = 0;
            TranscriptUpdateBatch lastBatch = null;
            engine.Changed += batch =>
            {
                batchCount++;
                lastBatch = batch;
            };

            engine.UpdatePlayerDisplayName("Rishav");

            TranscriptTurnSnapshot playerTurn = engine.CurrentTimeline.CommittedTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            TranscriptTurnSnapshot characterTurn = engine.CurrentTimeline.ActiveTurns
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Character);
            Assert.AreEqual("Rishav", playerTurn.Participant.DisplayName);
            Assert.AreEqual("Alice", characterTurn.Participant.DisplayName);
            CollectionAssert.AreEquivalent(
                new[] { "typed-1" },
                lastBatch.ChangedTurns.Select(turn => turn.TurnId).ToArray());
            Assert.AreEqual(1, batchCount);

            engine.UpdatePlayerDisplayName("Rishav");

            Assert.AreEqual(1, batchCount);
        }

        [Test]
        public void CharacterChunks_SplitMidWord_JoinVerbatim()
        {
            Assert.AreEqual("Hello! I am Convai, nice to meet you.",
                JoinCharacterChunks("Hello! I am Conv", "ai, nice to meet you."));
        }

        [Test]
        public void CharacterChunks_LonePunctuation_GetsNoSpaceBefore()
        {
            Assert.AreEqual("It is ready.", JoinCharacterChunks("It is ready", "."));
        }

        [Test]
        public void CharacterChunks_IdenticalConsecutiveChunks_AreBothKept()
        {
            Assert.AreEqual("Go!!", JoinCharacterChunks("Go", "!", "!"));
        }

        [Test]
        public void CharacterChunks_WhitespaceOnlyChunk_IsKept()
        {
            Assert.AreEqual("First.\n\nSecond.", JoinCharacterChunks("First.", "\n\n", "Second."));
        }

        // bot-llm-text deltas of one reply, as RTVIHandler publishes them.
        private static string JoinCharacterChunks(params string[] chunks)
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            foreach (string chunk in chunks)
                eventHub.Publish(new CharacterTranscriptReceived(
                    "char-1",
                    "Alice",
                    chunk,
                    TranscriptLifecycle.Streaming,
                    participantId: "participant-1",
                    turnId: "turn-1",
                    sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));

            return engine.CurrentTimeline.ActiveTurns.Single().DisplayText;
        }

        [Test]
        public void ProcessedFinal_KeepsTheLocalPlayersActorId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "helo", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(FinalUserTranscriptionReceived.Create(
                "Hello.", new SpeakerInfo("speaker-9", "Server Name", "PA_1"), "session-1"));

            TranscriptTurnSnapshot turn = engine.CurrentTimeline.CommittedTurns.Single();
            Assert.AreEqual("player-1", turn.Participant.PlayerOrCharacterId);
            Assert.AreEqual("PA_1", turn.Participant.ParticipantId);
        }

        [Test]
        public void ProcessedFinal_WithoutSpeakerId_KeepsTheActorId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "helo", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(FinalUserTranscriptionReceived.Create("Hello.", SpeakerInfo.Empty, "session-1"));

            Assert.AreEqual("player-1",
                engine.CurrentTimeline.CommittedTurns.Single().Participant.PlayerOrCharacterId);
        }

        [Test]
        public void ProcessedFinal_WithoutStableIdentity_OnlyUpdatesAUniqueVoiceTurn(
            [Values(1, 3)] int candidateCount,
            [Values(false, true)] bool completeBeforeFinal,
            [Values(false, true)] bool reverseArrivalOrder)
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            for (int i = 0; i < candidateCount; i++)
            {
                int candidate = reverseArrivalOrder ? candidateCount - i : i + 1;
                eventHub.Publish(PlayerTranscriptReceived.Create(
                    $"player-{candidate}", $"Player {candidate}", $"Raw {candidate}",
                    TranscriptionPhase.Interim, turnId: $"voice-{candidate}", messageId: $"voice-{candidate}"));
            }

            if (completeBeforeFinal)
                eventHub.Publish(CreateGeneratedReply("An answer.", "reply-1"));

            long cursor = engine.CurrentTimeline.Cursor;
            eventHub.Publish(FinalUserTranscriptionReceived.Create("Processed text.", SpeakerInfo.Empty));

            for (int candidate = 1; candidate <= candidateCount; candidate++)
            {
                TranscriptTurnSnapshot turn = engine.CurrentTimeline.TurnsById[$"voice-{candidate}"];
                Assert.That(turn.DisplayText,
                    Is.EqualTo(candidateCount == 1 ? "Processed text." : $"Raw {candidate}"));
                Assert.That(turn.State, Is.EqualTo(candidateCount == 1 || completeBeforeFinal
                    ? TranscriptTurnState.Committed
                    : TranscriptTurnState.Streaming));
            }

            if (candidateCount > 1)
                Assert.That(engine.CurrentTimeline.Cursor, Is.EqualTo(cursor),
                    "An unattributed final must not change any turn when several voice turns are eligible.");
        }

        [Test]
        public void PlayerUpdate_WithSpeakerInfo_KeepsItsOwnActorId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                turnId: "session-1", messageId: "session-1"));

            Assert.AreEqual("player-1",
                engine.CurrentTimeline.ActiveTurns.Single().Participant.PlayerOrCharacterId);
        }

        [Test]
        public void ReplacedReply_ThatSpoke_SettlesComplete()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CreateGeneratedReply("First answer.", "reply-1"));
            eventHub.Publish(new CharacterSpeechStateChanged("char-1", true, DateTime.UtcNow, turnId: "reply-1"));
            eventHub.Publish(CreateGeneratedReply("Second answer.", "reply-2"));

            TranscriptTurnSnapshot replaced =
                engine.CurrentTimeline.CommittedTurns.Single(turn => turn.TurnId == "reply-1");
            Assert.AreEqual(TranscriptSpokenExtent.Complete, replaced.SpokenExtent);
            Assert.AreEqual("First answer.", replaced.SpokenText);
        }

        [Test]
        public void ReplacedReply_ThatNeverSpoke_SettlesNotSpoken()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(CreateGeneratedReply("Unheard answer.", "reply-1"));
            eventHub.Publish(CreateGeneratedReply("Second answer.", "reply-2"));

            TranscriptTurnSnapshot replaced =
                engine.CurrentTimeline.CommittedTurns.Single(turn => turn.TurnId == "reply-1");
            Assert.AreEqual(TranscriptSpokenExtent.NotSpoken, replaced.SpokenExtent);
            Assert.AreEqual(string.Empty, replaced.SpokenText);
        }

        // Generated reply text (bot-llm-text): not itself spoken, so a turn built only from this needs an explicit
        // speech-started event to count as spoken.
        private static CharacterTranscriptReceived CreateGeneratedReply(string text, string turnId)
        {
            return new CharacterTranscriptReceived(
                "char-1",
                "Alice",
                text,
                TranscriptLifecycle.Stable,
                participantId: "participant-1",
                turnId: turnId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);
        }

        // The facade twin of the engine gate, in one profiler session: 20 entries under the default
        // retention limit, then 100 and 1,000 entries at the scale the retention limit allows (set
        // to 1,000 here). An open entry's update maps that entry alone, however many final entries
        // the history holds, so every depth stays under the one ceiling and 1,000 costs no more
        // than 100.
        [UnityTest]
        public IEnumerator FacadeInterimUpdate_WithRetainedHistory_StaysWithinAllocationBudgetAndFlat()
        {
            var scenarios = new[]
            {
                new FacadeInterimScenario(20, null),
                new FacadeInterimScenario(100, 1000),
                new FacadeInterimScenario(1000, 1000)
            };
            try
            {
                var bytes = new long[scenarios.Length];
                using (var measurement = new AllocationByteMeasurement())
                {
                    for (int i = 0; i < scenarios.Length; i++)
                    {
                        yield return measurement.MeasureWarmedCalls(scenarios[i].Publish);
                        bytes[i] = measurement.Bytes;
                    }
                }

                for (int i = 0; i < scenarios.Length; i++)
                {
                    scenarios[i].AssertState();
                    Assert.That(bytes[i], Is.LessThanOrEqualTo(FacadeInterimCeilingBytes * AllocationByteMeasurement.MeasuredCalls),
                        $"Warmed per-operation allocation at {scenarios[i].RetainedTurns} entries must not exceed the recorded ceiling.");
                }

                long hundredEntries = bytes[1], thousandEntries = bytes[2];
                Assert.That(hundredEntries, Is.GreaterThan(0));
                Assert.That(
                    thousandEntries,
                    Is.LessThanOrEqualTo((long)(hundredEntries * 1.1)),
                    $"Per-update allocation must not grow with retained history: " +
                    $"100 entries={hundredEntries} B, 1000 entries={thousandEntries} B.");
            }
            finally
            {
                foreach (FacadeInterimScenario scenario in scenarios) scenario.Dispose();
            }
        }

        private static readonly int ExpectedInterimChanges =
            AllocationByteMeasurement.WarmupCalls + 2 * AllocationByteMeasurement.MeasuredCalls;

        private sealed class EngineInterimScenario : IDisposable
        {
            private readonly EventHub _eventHub = CreateEventHub();
            private readonly RoomTranscriptEngine _engine;
            private readonly PlayerTranscriptReceived[] _updates = CreateInterimUpdates();
            private readonly long _cursor;
            private int _changed;

            internal EngineInterimScenario(int retainedTurns)
            {
                RetainedTurns = retainedTurns;
                _engine = new RoomTranscriptEngine(_eventHub);
                SeedRetainedTurns(_eventHub, retainedTurns);
                _engine.Changed += _ => _changed++;
                _cursor = _engine.CurrentTimeline.Cursor;
            }

            internal int RetainedTurns { get; }

            internal void Publish(int i) => _eventHub.Publish(_updates[i & 1]);

            internal void AssertState()
            {
                Assert.That(_changed, Is.EqualTo(ExpectedInterimChanges));
                Assert.That(_engine.CurrentTimeline.Cursor - _cursor, Is.EqualTo(_changed));
                Assert.That(_engine.CurrentTimeline.CommittedTurns.Count, Is.EqualTo(RetainedTurns));
                Assert.That(_engine.CurrentTimeline.ActiveTurns.Single().DisplayText, Is.EqualTo("fixture-b"));
            }

            public void Dispose() => _engine.Dispose();
        }

        private sealed class FacadeInterimScenario : IDisposable
        {
            private readonly EventHub _eventHub = CreateEventHub();
            private readonly RoomTranscriptEngine _engine;
            private readonly ConvaiTranscripts _transcripts;
            private readonly IDisposable _subscription;
            private readonly PlayerTranscriptReceived[] _updates = CreateInterimUpdates();
            private int _changed;
            private int _entryUpdates;

            internal FacadeInterimScenario(int retainedTurns, int? maxClosedTurns)
            {
                RetainedTurns = retainedTurns;
                _engine = maxClosedTurns is int max
                    ? new RoomTranscriptEngine(_eventHub, null, () => DateTime.UtcNow, maxClosedTurns: max)
                    : new RoomTranscriptEngine(_eventHub);
                _transcripts = new ConvaiTranscripts(_engine);
                SeedRetainedTurns(_eventHub, retainedTurns);
                Assert.That(_transcripts.CurrentTimeline.Entries.Count, Is.EqualTo(retainedTurns));
                _subscription = _transcripts.Subscribe(
                    batch =>
                    {
                        _changed++;
                        for (int i = 0; i < batch.Changes.Count; i++)
                            if (batch.Changes[i].Kind is TranscriptChangeKind.Added or TranscriptChangeKind.Updated)
                                _entryUpdates++;
                    },
                    new TranscriptSubscriptionOptions { Replay = false });
            }

            internal int RetainedTurns { get; }

            internal void Publish(int i) => _eventHub.Publish(_updates[i & 1]);

            internal void AssertState()
            {
                Assert.That(_changed, Is.EqualTo(ExpectedInterimChanges));
                Assert.That(_entryUpdates, Is.EqualTo(_changed));
                Assert.That(_transcripts.CurrentTimeline.Entries.Count(entry => entry.IsFinal), Is.EqualTo(RetainedTurns));
                Assert.That(_transcripts.CurrentTimeline.Entries.Last().Text, Is.EqualTo("fixture-b"));
            }

            public void Dispose()
            {
                _subscription.Dispose();
                _transcripts.Dispose();
                _engine.Dispose();
            }
        }

        private static void SeedRetainedTurns(EventHub eventHub, int retainedTurns)
        {
            for (int i = 0; i < retainedTurns; i++)
                eventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                    "allocation-player", "Synthetic", "fixture", $"retained-{i}"));
        }

        private static PlayerTranscriptReceived[] CreateInterimUpdates() => new[]
        {
            PlayerTranscriptReceived.Create("allocation-player", "Synthetic", "fixture-a",
                turnId: "active", messageId: "active"),
            PlayerTranscriptReceived.Create("allocation-player", "Synthetic", "fixture-b",
                turnId: "active", messageId: "active")
        };

        // Measured on Unity 6000.3.21f1, Editor Edit Mode: 2,892 B per engine update and 4,732 B per
        // engine-plus-facade update at 20, 100 and 300 retained turns alike. One ceiling for every
        // depth is the claim itself — the cost of an update no longer depends on how much history
        // the room holds.
        private const long EngineInterimCeilingBytes = 3200;
        private const long FacadeInterimCeilingBytes = 5200;

        private static EventHub CreateEventHub() => new(new ImmediateUnityScheduler());
    }
}
