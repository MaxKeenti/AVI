using System;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Protocol;
using CharacterResponseState = Convai.Runtime.Protocol.CharacterResponseState.Decisions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public class CharacterResponseStateTests
    {
        private const string Participant = "participant-1";

        [Test]
        public void IsTurnAfter_OrdersTurnIdsByWhenTheyWereHandedOut()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string before = TurnId(state);
            long mark = CharacterResponseState.LatestTurnNumber;
            state.ObserveLlmStarted(Participant);
            string after = TurnId(state);
            state.ObserveLlmStarted(null);
            string anonymous = state.ResolveTranscriptIdentity(null, null, null, null).TurnId;

            Assert.IsFalse(CharacterResponseState.IsTurnAfter(before, mark));
            Assert.IsTrue(CharacterResponseState.IsTurnAfter(after, mark));
            Assert.IsTrue(CharacterResponseState.IsTurnAfter(anonymous, mark));
            Assert.IsFalse(CharacterResponseState.IsTurnAfter("turn-from-the-app", mark));
            Assert.IsFalse(CharacterResponseState.IsTurnAfter(null, mark));
        }

        [Test]
        public void LlmStarted_OpensAReplyWithAParticipantScopedLocalTurnId()
        {
            var state = new CharacterResponseState();

            state.ObserveLlmStarted(Participant);
            CharacterResponseState.TranscriptIdentity identity = Identity(state);

            StringAssert.StartsWith("participant-1:character-response-", identity.TurnId);
            Assert.AreEqual(identity.TurnId, identity.MessageId);
            Assert.AreEqual(identity.TurnId, identity.ResponseId);
        }

        [Test]
        public void ResponseIdOnText_AliasesTheReplyWithoutStartingANewTurn()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);

            CharacterResponseState.TranscriptIdentity withId =
                state.ResolveTranscriptIdentity(Participant, "session-1:r5", null, null);
            CharacterResponseState.TranscriptIdentity next = Identity(state);

            Assert.AreEqual(turnId, withId.TurnId);
            Assert.AreEqual("session-1:r5", withId.ResponseId);
            Assert.AreEqual(turnId, next.TurnId);
            Assert.AreEqual("session-1:r5", next.ResponseId);
        }

        [Test]
        public void ExplicitTurnAndMessageIdsOnText_AreKept()
        {
            var state = new CharacterResponseState();

            CharacterResponseState.TranscriptIdentity identity =
                state.ResolveTranscriptIdentity(Participant, "response-2", "message-2", "turn-2");

            Assert.AreEqual("turn-2", identity.TurnId);
            Assert.AreEqual("message-2", identity.MessageId);
            Assert.AreEqual("response-2", identity.ResponseId);
        }

        [Test]
        public void SpeechAfterTheReplyCompleted_OpensANewTurn()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);

            Complete(state);
            CharacterResponseState.SpeechObservation started = state.ObserveSpeech(Participant, default, true);

            Assert.AreNotEqual(turnId, started.TurnId);
            StringAssert.StartsWith("participant-1:character-response-", started.TurnId);
        }

        [Test]
        public void Stop_ReusesTheSpeakingOwnerOnceAndKeepsTheServerId()
        {
            var state = new CharacterResponseState();
            var incoming = new LipSyncResponseOwner("response-1", 7, 2, 4);

            CharacterResponseState.SpeechObservation started = state.ObserveSpeech(Participant, incoming, true);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);
            CharacterResponseState.SpeechObservation again = state.ObserveSpeech(Participant, default, false);

            Assert.AreEqual(incoming.CanonicalKey, started.Owner.CanonicalKey);
            Assert.AreEqual(incoming.CanonicalKey, stopped.Owner.CanonicalKey);
            Assert.IsFalse(again.Owner.HasIdentity);
            Assert.AreEqual("response-1", again.ResponseId);
        }

        [Test]
        public void StopForTheSameReplyWithANewSequence_EndsTheSpeakingOwner()
        {
            // The server numbers start and stop messages separately, so a reply's own stop carries a
            // different sequence than its start.
            var state = new CharacterResponseState();
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("response-1", 7, 2, 10), true);

            state.ObserveSpeech(Participant, new LipSyncResponseOwner("response-1", 7, 2, 11), false);
            CharacterResponseState.SpeechObservation later = state.ObserveSpeech(Participant, default, false);

            Assert.IsFalse(later.Owner.HasIdentity);
        }

        [Test]
        public void StopWithoutAnyReply_CarriesOnlyItsOwnServerId()
        {
            var state = new CharacterResponseState();

            CharacterResponseState.SpeechObservation stopped =
                state.ObserveSpeech(Participant, new LipSyncResponseOwner("response-9", null, null), false);

            Assert.AreEqual(string.Empty, stopped.TurnId);
            Assert.AreEqual("response-9", stopped.ResponseId);
        }

        [Test]
        public void PromoteAnonymousParticipant_KeepsTheReplyTurnId()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(string.Empty);
            string anonymous = state.ResolveTranscriptIdentity(string.Empty, null, null, null).TurnId;

            state.PromoteAnonymousParticipant(Participant);

            StringAssert.StartsWith("character-response-", anonymous);
            Assert.AreEqual(anonymous, TurnId(state));
        }

        [Test]
        public void StopFromAnotherReplysOwner_IsStaleAndKeepsTheSpeakingOwner()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r2", null, null), true);

            CharacterResponseState.SpeechObservation stale =
                state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), false);
            CharacterResponseState.SpeechObservation current = state.ObserveSpeech(Participant, default, false);

            Assert.IsTrue(stale.IsStale);
            Assert.AreEqual("cs-1:r1", stale.Owner.ResponseId);
            Assert.IsFalse(current.IsStale);
            Assert.AreEqual("cs-1:r2", current.Owner.ResponseId);
        }

        [Test]
        public void Completion_ClosesTheReplyOnceWithItsTurnId()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);

            CharacterResponseState.TurnCompletion? first = Complete(state);
            CharacterResponseState.TurnCompletion? second = state.ObserveTurnCompleted(
                Participant, null, false, false, null, out string dropReason);

            Assert.AreEqual(turnId, first.Value.TurnId);
            Assert.AreEqual(turnId, first.Value.ResponseId);
            Assert.IsFalse(first.Value.IsSynthesized);
            Assert.IsNull(second);
            Assert.IsNotEmpty(dropReason);
        }

        [Test]
        public void Completion_ReportsTheServerIdAndTheAbort()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r2", null, null), true);

            CharacterResponseState.TurnCompletion? completion = state.ObserveTurnCompleted(
                Participant, "cs-1:r2", false, true, "audio_delivery_failed", out _);

            Assert.AreEqual("cs-1:r2", completion.Value.ResponseId);
            Assert.IsTrue(completion.Value.WasAborted);
            Assert.AreEqual("audio_delivery_failed", completion.Value.AbortReason);
        }

        [Test]
        public void CompletionForAnEarlierReply_IsDropped()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), true);
            Complete(state, "cs-1:r1");
            state.ObserveLlmStarted(Participant);
            string secondTurn = TurnId(state);

            CharacterResponseState.TurnCompletion? late = Complete(state, "cs-1:r1", interrupted: true);
            CharacterResponseState.TurnCompletion? current = Complete(state);

            Assert.IsNull(late);
            Assert.AreEqual(secondTurn, current.Value.TurnId);
        }

        [Test]
        public void CompletionNamingAnotherServerId_IsDroppedWhileTheReplyHasIds()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r2", null, null), true);

            CharacterResponseState.TurnCompletion? other = Complete(state, "cs-1:r9");
            CharacterResponseState.TurnCompletion? own = Complete(state, "cs-1:r2");

            Assert.IsNull(other);
            Assert.IsNotNull(own);
        }

        [Test]
        public void FirstServerIdOnTheCompletion_AliasesAReplyWithoutIds()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);

            CharacterResponseState.TurnCompletion? completion = Complete(state, "cs-1:r4");

            Assert.AreEqual("cs-1:r4", completion.Value.ResponseId);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void InterruptedCompletionWithAndWithoutAnId_ClosesTheReplyOnce(bool idFirst)
        {
            var state = new CharacterResponseState();
            var owner = new LipSyncResponseOwner("cs-1:r1", null, null);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, owner, true);
            state.ObserveSpeech(Participant, owner, false);

            CharacterResponseState.TurnCompletion? first =
                Complete(state, idFirst ? "cs-1:r1" : null, interrupted: true);
            CharacterResponseState.TurnCompletion? second =
                Complete(state, idFirst ? null : "cs-1:r1", interrupted: true);

            Assert.IsTrue(first.Value.WasInterrupted);
            Assert.AreEqual("cs-1:r1", first.Value.ResponseId);
            Assert.IsNull(second);
        }

        [Test]
        public void IdlessInterruptedCompletion_BeforeTheReplySpoke_IsDropped()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);

            CharacterResponseState.TurnCompletion? interrupted = Complete(state, interrupted: true);
            CharacterResponseState.TurnCompletion? completed = Complete(state);

            Assert.IsNull(interrupted);
            Assert.IsNotNull(completed);
        }

        // The earlier reply spoke without ids, so its late interrupted completion names an id this SDK never saw.
        [Test]
        public void InterruptedCompletionWithAnUnknownId_BeforeTheReplySpoke_IsDropped()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            state.ObserveLlmStarted(Participant);

            CharacterResponseState.TurnCompletion? interrupted = Complete(state, "cs-1:r1", interrupted: true);
            CharacterResponseState.TurnCompletion? completed = Complete(state);

            Assert.IsNull(interrupted);
            Assert.IsNotNull(completed);
        }

        [Test]
        public void CompletionWithoutAKnownReply_ClosesANewOne()
        {
            var state = new CharacterResponseState();

            CharacterResponseState.TurnCompletion? completion = Complete(state, "cs-1:r3");

            Assert.AreEqual("cs-1:r3", completion.Value.ResponseId);
            StringAssert.StartsWith("participant-1:character-response-", completion.Value.TurnId);
        }

        private static readonly DateTime T0 = new(2026, 9, 25, 12, 0, 0, DateTimeKind.Utc);

        // The server always stops the bot after interrupt-bot, so a start that arrives after it was in flight.
        [Test]
        public void LocalInterrupt_ThenAStartAlreadyInFlight_StillClosesOnTheStop()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            state.ObserveSpeech(Participant, default, false);

            state.ObserveLocalInterrupt(_ => true);
            state.ObserveSpeech(Participant, default, true);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);

            Assert.IsTrue(stopped.Completion.Value.WasInterrupted);
            Assert.IsTrue(stopped.Completion.Value.IsSynthesized);
        }

        [TestCase(500, true)]
        [TestCase(800, false)]
        public void ServerVoiceInterruption_WithoutIds_ClosesOnlyOnAPromptStop(int stopAfterMs, bool closes)
        {
            DateTime now = T0;
            var state = new CharacterResponseState(() => now);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);

            state.ObserveUserStartedSpeaking(Participant);
            now = T0.AddMilliseconds(stopAfterMs);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);

            Assert.AreEqual(closes, stopped.Completion.HasValue);
        }

        [Test]
        public void SecondPlayerStartWhileSpeaking_MeasuresTheWindowFromTheLatestStart()
        {
            DateTime now = T0;
            var state = new CharacterResponseState(() => now);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            state.ObserveUserStartedSpeaking(Participant);
            state.ObserveUserStoppedSpeaking(Participant);

            now = T0.AddMilliseconds(900);
            state.ObserveUserStartedSpeaking(Participant);
            now = T0.AddMilliseconds(1100);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);

            Assert.IsNotNull(stopped.Completion);
            Assert.IsTrue(stopped.Completion.Value.WasInterrupted);
        }

        [Test]
        public void InterruptedReplyWithIds_ClosesWhenThePlayerStopsIfTheServerNeverCompletesIt()
        {
            var state = new CharacterResponseState(() => T0);
            var owner = new LipSyncResponseOwner("cs-1:r1", null, null);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, owner, true);
            state.ObserveUserStartedSpeaking(Participant);
            state.ObserveSpeech(Participant, owner, false);

            CharacterResponseState.TurnCompletion? closed = state.ObserveUserStoppedSpeaking(Participant);

            Assert.IsTrue(closed.Value.WasInterrupted);
            Assert.IsTrue(closed.Value.IsSynthesized);
            Assert.AreEqual("cs-1:r1", closed.Value.ResponseId);
        }

        [Test]
        public void UserStoppedWhileTheReplyIsStillSpeaking_KeepsWaiting()
        {
            DateTime now = T0;
            var state = new CharacterResponseState(() => now);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            state.ObserveUserStartedSpeaking(Participant);

            CharacterResponseState.TurnCompletion? atUserStop = state.ObserveUserStoppedSpeaking(Participant);
            now = T0.AddSeconds(3);
            CharacterResponseState.SpeechObservation finalStop = state.ObserveSpeech(Participant, default, false);
            CharacterResponseState.TurnCompletion? server = Complete(state);

            Assert.IsNull(atUserStop);
            Assert.IsNull(finalStop.Completion);
            Assert.IsFalse(server.Value.WasInterrupted);
        }

        [Test]
        public void ServerCompletionOnAnInterruptedReply_IsUsedAsSent()
        {
            var state = new CharacterResponseState(() => T0);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            state.ObserveUserStartedSpeaking(Participant);

            CharacterResponseState.TurnCompletion? server = Complete(state);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);

            Assert.IsFalse(server.Value.WasInterrupted);
            Assert.IsFalse(server.Value.IsSynthesized);
            Assert.IsNull(stopped.Completion);
        }

        [Test]
        public void UserStarted_AfterTheReplyCompleted_ClosesNothing()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            Complete(state);

            state.ObserveUserStartedSpeaking(Participant);

            Assert.IsNull(state.ObserveLlmStarted(Participant));
        }

        [Test]
        public void LocalInterrupt_MarksOnlyTheTargetReply()
        {
            var state = new CharacterResponseState();
            foreach (string participant in new[] { "participant-a", "participant-b" })
            {
                state.ObserveLlmStarted(participant);
                state.ObserveSpeech(participant, default, true);
            }

            state.ObserveLocalInterrupt(participant => participant == "participant-a");

            Assert.IsNotNull(state.ObserveSpeech("participant-a", default, false).Completion);
            Assert.IsNull(state.ObserveSpeech("participant-b", default, false).Completion);
        }

        [Test]
        public void CloseUnspokenReply_WithoutAReply_DoesNothing()
        {
            Assert.IsNull(new CharacterResponseState().CloseUnspokenReply(Participant));
        }

        [Test]
        public void CloseOpenRepliesOnDisconnect_AbortsEachOpenReplyOnce()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string openTurnId = TurnId(state);
            state.ObserveLlmStarted("participant-2");
            state.ObserveTurnCompleted("participant-2", null, false, false, null, out _);

            var closed = state.CloseOpenRepliesOnDisconnect();
            var again = state.CloseOpenRepliesOnDisconnect();

            (string participantId, CharacterResponseState.TurnCompletion completion) = closed.Single();
            Assert.AreEqual(Participant, participantId);
            Assert.AreEqual(openTurnId, completion.TurnId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsTrue(completion.WasAborted);
            Assert.AreEqual("disconnected", completion.AbortReason);
            Assert.IsTrue(completion.IsSynthesized);
            Assert.That(again, Is.Empty);
        }

        [Test]
        public void ReplyClosedWhileSpeaking_ReportsItsSpeechEnded_AndItsLateStopAsAlreadyReported()
        {
            var state = new CharacterResponseState();
            var owner = new LipSyncResponseOwner("cs-1:r1", null, null);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, owner, true);

            CharacterResponseState.TurnCompletion? completed = Complete(state, "cs-1:r1");
            CharacterResponseState.SpeechObservation lateStop = state.ObserveSpeech(Participant, owner, false);
            CharacterResponseState.SpeechObservation secondLateStop = state.ObserveSpeech(Participant, owner, false);

            Assert.IsTrue(completed.Value.EndedOpenSpeech, "bot-stopped-speaking was lost or comes later");
            Assert.IsTrue(lateStop.StopAlreadyReported);
            Assert.IsTrue(secondLateStop.StopAlreadyReported);
        }

        [Test]
        public void ReplyClosedAfterItsStop_ReportsNoSpeechOfItsOwn()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);
            CharacterResponseState.SpeechObservation stopped = state.ObserveSpeech(Participant, default, false);

            CharacterResponseState.TurnCompletion? completed = Complete(state);

            Assert.IsFalse(stopped.StopAlreadyReported);
            Assert.IsFalse(completed.Value.EndedOpenSpeech);
        }

        [Test]
        public void ReplyReplacedWhileSpeaking_ReportsItsSpeechEnded()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, default, true);

            CharacterResponseState.TurnCompletion? replaced = state.ObserveLlmStarted(Participant);

            Assert.IsTrue(replaced.Value.EndedOpenSpeech);
            Assert.IsTrue(replaced.Value.IsSynthesized);
        }

        [Test]
        public void IdleReply_IsNotOneThatWaitsForATool_OrThatThePlayerIsInterrupting()
        {
            var state = new CharacterResponseState(() => T0);
            state.ObserveLlmStarted(Participant);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            Assert.IsFalse(state.TryGetIdleReply(Participant, out _), "the tool is running");

            state.ObserveLlmStarted("participant-2");
            state.ObserveSpeech("participant-2", default, true);
            state.ObserveUserStartedSpeaking("participant-2");
            Assert.IsFalse(state.TryGetIdleReply("participant-2", out _), "the player's stop closes it");

            Assert.IsFalse(state.TryGetIdleReply("participant-3", out _), "no reply at all");
        }

        [Test]
        public void CloseIfStale_OnAReplyALocalInterruptReached_ClosesItAsInterrupted()
        {
            var state = new CharacterResponseState();
            var owner = new LipSyncResponseOwner("cs-1:r1", null, null);
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, owner, true);
            state.ObserveLocalInterrupt(_ => true);
            // With ids the server completes the interrupted reply itself, and that completion was lost.
            Assert.IsNull(state.ObserveSpeech(Participant, owner, false).Completion);
            state.TryGetIdleReply(Participant, out long version);

            CharacterResponseState.TurnCompletion? closed = state.CloseIfStale(Participant, version, false);

            Assert.IsTrue(closed.Value.WasInterrupted);
        }

        [Test]
        public void ExpectNewReply_OnAnOpenReply_ChangesNothing()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string open = TurnId(state);

            state.ExpectNewReply(Participant);
            string sameReply = TurnId(state);
            Complete(state);
            string lateTail = TurnId(state);

            Assert.AreEqual(open, sameReply);
            Assert.AreEqual(open, lateTail, "late text still lands on the finished turn");
        }

        [Test]
        public void LineEnded_TakesBackTheExpectedReply_AndReportsAnOpenReplyAsIdle()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string first = TurnId(state);
            Complete(state);
            state.ExpectNewReply(Participant);

            Assert.IsFalse(state.ObserveLineEnded(Participant, out _), "the closed reply needs no close");
            Assert.AreEqual(first, TurnId(state), "the line ended without a reply of its own");

            state.ObserveLlmStarted(Participant);
            Assert.IsTrue(state.ObserveLineEnded(Participant, out long version));
            Assert.IsNotNull(state.CloseIfStale(Participant, version, true));
        }

        private static CharacterResponseState.TurnCompletion? Complete(
            CharacterResponseState state, string responseId = null, bool interrupted = false) =>
            state.ObserveTurnCompleted(Participant, responseId, interrupted, false, null, out _);

        private static CharacterResponseState.TranscriptIdentity Identity(CharacterResponseState state) =>
            state.ResolveTranscriptIdentity(Participant, null, null, null);

        private static string TurnId(CharacterResponseState state) => Identity(state).TurnId;
    }
}
