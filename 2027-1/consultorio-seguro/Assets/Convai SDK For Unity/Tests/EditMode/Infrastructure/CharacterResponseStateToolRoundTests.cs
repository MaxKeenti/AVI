using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.Protocol;
using CharacterResponseState = Convai.Runtime.Protocol.CharacterResponseState.Decisions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     A reply that calls a tool: the model's next round belongs to the same reply, and the server's one
    ///     completion ends it, once no tool call is left to wait for.
    /// </summary>
    public class CharacterResponseStateToolRoundTests
    {
        private const string Participant = "participant-1";

        // The server's tool-span markers send no completion between rounds, but NeuroSync's fallback marker for
        // native LLM audio (frame_processor_v3.py _ensure_playback_completion_marker) carries no continuation
        // flag, so a round 1 completion can still arrive while the tool runs. The next round's one completion
        // ends the reply.
        [Test]
        public void CompletionWhileTheToolRuns_IsHeldAndTheNextRoundReplacesIt()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);

            Assert.IsNull(state.ObserveTurnCompleted(Participant, null, false, false, null, out string reason));
            Assert.AreEqual(CharacterResponseState.HeldForNextRoundReason, reason);
            Assert.IsFalse(state.TryGetReleasableHold(Participant, out _), "the tool is still running");

            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false,
                out CharacterResponseState.TurnCompletion? onStop);
            Assert.IsNull(onStop, "the model's next round is expected");
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long hold));

            Assert.IsNull(state.ObserveLlmStarted(Participant));
            Assert.IsNull(state.ReleaseHeldCompletion(Participant, hold), "the next round started");
            CharacterResponseState.TurnCompletion? final = Complete(state);
            Assert.AreEqual(turnId, final.Value.TurnId);
            Assert.IsFalse(final.Value.IsSynthesized);
        }

        [Test]
        public void HeldCompletion_IsReleasedOnceWhenNoNextRoundStarts()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            CallTool(state);
            Assert.IsNull(Complete(state));
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long hold));

            CharacterResponseState.TurnCompletion? released = state.ReleaseHeldCompletion(Participant, hold);

            Assert.AreEqual(turnId, released.Value.TurnId);
            Assert.IsFalse(released.Value.WasInterrupted);
            Assert.IsFalse(released.Value.IsSynthesized);
            Assert.IsNull(state.ReleaseHeldCompletion(Participant, hold));
            state.ObserveLlmStarted(Participant);
            Assert.AreNotEqual(turnId, TurnId(state), "a start after the release is a new reply");
        }

        [Test]
        public void NoResponseNotice_AfterAHeldCompletion_EndsTheReplyAtOnce()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            Assert.IsNull(Complete(state));

            CharacterResponseState.TurnCompletion? closed = state.ObserveNoResponse(Participant);

            Assert.IsFalse(closed.Value.WasInterrupted);
            Assert.IsFalse(closed.Value.IsSynthesized);
        }

        [Test]
        public void CancelledToolCall_ExpectsNoNextRound()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            Assert.IsNull(Complete(state));

            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", true,
                out CharacterResponseState.TurnCompletion? onStop);

            Assert.IsFalse(onStop.Value.WasInterrupted);
            Assert.IsFalse(onStop.Value.IsSynthesized);
        }

        [Test]
        public void ParallelToolCalls_KeepTheReplyWaitingUntilTheLastReturns()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-2", false, out _);
            Complete(state);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-2", false, out _);
            Assert.IsFalse(state.TryGetReleasableHold(Participant, out _), "call-1 is still running");

            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out _));
        }

        // An unknown late stop after round 2 started: a second stop for round 1's call, no longer running or
        // starting, changes nothing, so the reply's completion after round 2 still ends it.
        [Test]
        public void LateSecondStopForACall_DoesNotHoldTheNextRoundsCompletion()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            CallTool(state);
            state.ObserveLlmStarted(Participant);

            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);

            Assert.IsNotNull(Complete(state));
        }

        // core-service puts the last round's response owner on the reply's one completion, so a silent last
        // round shows its id first there.
        [Test]
        public void CompletionNamingAServerIdTheReplyNeverShowed_EndsAReplyThatCalledATool()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), true);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), false);
            CallTool(state);
            state.ObserveLlmStarted(Participant);

            CharacterResponseState.TurnCompletion? final = Complete(state, "cs-1:r2");

            Assert.IsNotNull(final, "the silent last round shows its id first on the completion");
            Assert.AreEqual(turnId, final.Value.TurnId);
        }

        [Test]
        public void UnspokenRoundThatCalledATool_IsHeldForTheNextRound()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);

            Assert.IsNull(state.CloseUnspokenReply(Participant));
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);
            Assert.IsNull(state.ObserveLlmStarted(Participant));

            CharacterResponseState.TurnCompletion? closed = state.CloseUnspokenReply(Participant);
            Assert.AreEqual(turnId, closed.Value.TurnId);
            Assert.IsTrue(closed.Value.IsSynthesized);
        }

        [Test]
        public void ToolCallOfAClosedReply_ChangesNothing()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            Complete(state);

            Assert.AreEqual(turnId,
                state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _));
            Assert.IsNull(state.ObserveLlmStarted(Participant));
            Assert.AreNotEqual(turnId, TurnId(state));
        }

        [Test]
        public void InterruptedCompletion_WhileTheToolRuns_EndsTheReplyAtOnce()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), true);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);

            CharacterResponseState.TurnCompletion? closed = Complete(state, "cs-1:r1", interrupted: true);

            Assert.IsTrue(closed.Value.WasInterrupted);
        }

        [Test]
        public void LlmStarted_WhileSupersededByThePlayer_DoesNotContinueTheRound()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            CallTool(state);
            state.ObserveUserStartedSpeaking(Participant);

            CharacterResponseState.TurnCompletion? replaced = state.ObserveLlmStarted(Participant);

            Assert.AreEqual(turnId, replaced.Value.TurnId);
            Assert.IsTrue(replaced.Value.WasInterrupted);
            Assert.AreNotEqual(turnId, TurnId(state));
        }

        [Test]
        public void HeldCompletion_AfterALocalInterruptIsUndone_ReleasesNormally()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            CallTool(state);
            Assert.IsNull(Complete(state));
            var undoInterrupt = state.ObserveLocalInterrupt(_ => true);
            undoInterrupt();

            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long hold));
            CharacterResponseState.TurnCompletion? released = state.ReleaseHeldCompletion(Participant, hold);

            Assert.AreEqual(turnId, released.Value.TurnId);
            Assert.IsFalse(released.Value.WasInterrupted);
            Assert.IsFalse(released.Value.IsSynthesized);
        }

        [Test]
        public void ReleasableHold_IsNotOfferedWhileThePlayerIsInterrupting()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            CallTool(state);
            Assert.IsNull(Complete(state));
            state.ObserveUserStartedSpeaking(Participant);

            Assert.IsFalse(state.TryGetReleasableHold(Participant, out _));
        }

        // NeuroSync can send the next round's audio ahead of its bot-llm-started, so speech can arrive on a
        // held slot before the round that owns it is observed. The held completion stands for NeuroSync's
        // fallback marker after round 1's native audio, which carries no continuation flag.
        [Test]
        public void SpeechOnAHeldReply_ClearsTheHoldInsteadOfEndingIt()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            CallTool(state);
            Assert.IsNull(Complete(state), "a fallback completion before the next round started is held for it");
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long hold));

            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r2", null, null), true);

            Assert.IsNull(state.ReleaseHeldCompletion(Participant, hold),
                "the hold was given up; a stale release must not end a reply that is speaking");
            Assert.IsFalse(state.TryGetReleasableHold(Participant, out _), "nothing is held any more");

            // The late bot-llm-started still continues the same reply.
            Assert.IsNull(state.ObserveLlmStarted(Participant));
            Assert.AreEqual(turnId, TurnId(state));

            CharacterResponseState.TurnCompletion? final = Complete(state, "cs-1:r2");
            Assert.AreEqual(turnId, final.Value.TurnId);
            Assert.AreEqual("cs-1:r2", final.Value.ResponseId);
            Assert.IsFalse(final.Value.IsSynthesized);
        }

        [Test]
        public void SpeechOpenedSlot_ToolCallThenNextRound_IsEndedByItsOneCompletion()
        {
            var state = new CharacterResponseState();
            state.ObserveSpeech(Participant, new LipSyncResponseOwner("cs-1:r1", null, null), true);
            string turnId = TurnId(state);
            CallTool(state);

            Assert.IsNull(state.ObserveLlmStarted(Participant));
            Assert.AreEqual(turnId, TurnId(state));

            Assert.AreEqual(turnId, Complete(state).Value.TurnId);
        }

        [Test]
        public void CancelledToolCall_WhileThePlayerInterrupts_IsLeftToTheInterruption()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            Assert.IsNull(Complete(state));
            state.ObserveUserStartedSpeaking(Participant);

            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", true,
                out CharacterResponseState.TurnCompletion? onStop);
            Assert.IsNull(onStop, "the player's stop closes the reply");

            CharacterResponseState.TurnCompletion? closed = state.ObserveUserStoppedSpeaking(Participant);
            Assert.AreEqual(turnId, closed.Value.TurnId);
            Assert.IsTrue(closed.Value.WasInterrupted);
            Assert.IsTrue(closed.Value.IsSynthesized);
        }

        [Test]
        public void ReleaseHeldCompletion_WithAStaleVersion_AfterAnotherToolMessage_DoesNothing()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            CallTool(state);
            Assert.IsNull(Complete(state));
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long staleHold));

            // A late duplicate stop for the same call still touches the slot, staling the hold version above.
            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);

            Assert.IsNull(state.ReleaseHeldCompletion(Participant, staleHold));
            Assert.IsTrue(state.TryGetReleasableHold(Participant, out long freshHold));
            Assert.AreNotEqual(staleHold, freshHold);
            Assert.AreEqual(turnId, state.ReleaseHeldCompletion(Participant, freshHold).Value.TurnId);
        }

        [Test]
        public void AbortedCompletion_WhileAToolRuns_EndsTheReplyAtOnce()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);

            CharacterResponseState.TurnCompletion? closed =
                state.ObserveTurnCompleted(Participant, null, false, true, "server-error", out string reason);

            Assert.IsNull(reason);
            Assert.AreEqual(turnId, closed.Value.TurnId);
            Assert.IsTrue(closed.Value.WasAborted);
            Assert.AreEqual("server-error", closed.Value.AbortReason);
        }

        [Test]
        public void ReplyWithToolCallsInTwoRounds_IsEndedByItsOneCompletionAfterTheThirdRound()
        {
            var state = new CharacterResponseState();
            state.ObserveLlmStarted(Participant);
            string turnId = TurnId(state);

            CallTool(state);
            Assert.IsNull(state.ObserveLlmStarted(Participant));

            CallTool(state);
            Assert.IsNull(state.ObserveLlmStarted(Participant));
            Assert.AreEqual(turnId, TurnId(state));

            CharacterResponseState.TurnCompletion? final = Complete(state);
            Assert.AreEqual(turnId, final.Value.TurnId);
            Assert.IsFalse(final.Value.IsSynthesized);
        }

        private static void CallTool(CharacterResponseState state)
        {
            state.ObserveToolCall(Participant, CharacterToolCallStage.Started, null, false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.InProgress, "call-1", false, out _);
            state.ObserveToolCall(Participant, CharacterToolCallStage.Stopped, "call-1", false, out _);
        }

        private static CharacterResponseState.TurnCompletion? Complete(
            CharacterResponseState state, string responseId = null, bool interrupted = false) =>
            state.ObserveTurnCompleted(Participant, responseId, interrupted, false, null, out _);

        private static string TurnId(CharacterResponseState state) =>
            state.ResolveTranscriptIdentity(Participant, null, null, null).TurnId;
    }
}
