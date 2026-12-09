using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Protocol;
using CharacterResponseState = Convai.Runtime.Protocol.CharacterResponseState.Decisions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     OpenAI-backed characters send two <c>bot-llm-started</c> per model round. The second, before anything else
    ///     of the round arrived, is the same start; once the round showed anything, a start is handled as before.
    /// </summary>
    public class CharacterResponseStateRepeatedStartTests
    {
        private const string Participant = "participant-1";

        [Test]
        public void RepeatedLlmStarted_BeforeAnythingElse_IsOneReply()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = state.OpenReplyTurnId(Participant);

            CharacterResponseState.TurnCompletion? repeated = state.ObserveLlmStarted(Participant, out int round);
            string textTurnId = TurnId(state);
            CharacterResponseState.SpeechObservation speech =
                state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), true);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), false);
            CharacterResponseState.TurnCompletion? completion = Complete(state, "cs-1:r1");

            Assert.IsNull(repeated, "the repeated start closes nothing");
            Assert.AreEqual(0, round);
            Assert.AreEqual(turnId, textTurnId);
            Assert.AreEqual(turnId, speech.TurnId);
            Assert.AreEqual(turnId, completion.Value.TurnId);
            Assert.IsFalse(completion.Value.IsSynthesized);
        }

        [TestCase("speech")]
        [TestCase("tool call")]
        public void LlmStarted_AfterTheReplyShowedSomething_ClosesItAndStartsANewReply(string progress)
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = state.OpenReplyTurnId(Participant);
            switch (progress)
            {
                case "speech":
                    state.ObserveSpeech(Participant, default, true);
                    break;
                case "tool call":
                    // Cancelled, so no next round of this reply is expected.
                    state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
                    state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", true, out _);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(progress), progress, null);
            }

            CharacterResponseState.TurnCompletion? closed = state.ObserveLlmStarted(Participant);

            Assert.AreEqual(turnId, closed.Value.TurnId);
            Assert.IsFalse(closed.Value.WasInterrupted);
            Assert.IsTrue(closed.Value.IsSynthesized);
            Assert.AreNotEqual(turnId, state.OpenReplyTurnId(Participant));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LlmStarted_AfterAnInterruptionBeforeAnythingElse_ClosesTheReplyAsInterrupted(bool byPlayer)
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = state.OpenReplyTurnId(Participant);
            if (byPlayer) state.ObserveUserStartedSpeaking(Participant);
            else state.ObserveLocalInterrupt(_ => true);

            CharacterResponseState.TurnCompletion? closed = state.ObserveLlmStarted(Participant);

            Assert.AreEqual(turnId, closed.Value.TurnId);
            Assert.IsTrue(closed.Value.WasInterrupted);
            Assert.AreNotEqual(turnId, state.OpenReplyTurnId(Participant));
        }

        [Test]
        public void LlmStarted_AfterTheRepeatedReplyCompleted_StartsANewReply()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveLlmStarted(Participant);
            string turnId = state.OpenReplyTurnId(Participant);
            Assert.IsNotNull(Complete(state));

            Assert.IsNull(state.ObserveLlmStarted(Participant), "the reply already closed");
            Assert.AreNotEqual(turnId, state.OpenReplyTurnId(Participant));
        }

        [Test]
        public void RepeatedLlmStarted_OfAToolCallsNextRound_StaysThatRound()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = state.OpenReplyTurnId(Participant);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);

            Assert.IsNull(state.ObserveLlmStarted(Participant, out int round));
            Assert.AreEqual(2, round);
            Assert.IsNull(state.ObserveLlmStarted(Participant, out int repeatedRound),
                "the repeated start does not end the reply");
            Assert.AreEqual(0, repeatedRound);

            Assert.AreEqual(2, state.ResolveTranscriptIdentity(Participant, null, null, null).RoundNumber);
            Assert.AreEqual(turnId, Complete(state).Value.TurnId, "the reply's one completion ends it");
        }

        private static CharacterResponseState.TurnCompletion? Complete(
            CharacterResponseState state, string responseId = null) =>
            state.ObserveTurnCompleted(Participant, responseId, false, false, null, out _);

        private static string TurnId(CharacterResponseState state) =>
            state.ResolveTranscriptIdentity(Participant, null, null, null).TurnId;
    }
}
