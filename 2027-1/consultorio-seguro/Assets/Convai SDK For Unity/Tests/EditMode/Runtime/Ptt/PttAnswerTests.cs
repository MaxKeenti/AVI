using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Room push-to-talk's answer to a release is the first reply the target character opens after the
    ///     player lets go, or, when the server ended the press's turn before the release, the reply it opened for
    ///     it. The wait ends when that reply closes, whether the server completed it or the SDK closed it.
    /// </summary>
    public class PttAnswerTests
    {
        private const string Bot = "bot";
        private const int BotTimeoutMs = 5000;
        private ManualDelay _delay;
        private List<string> _warnings;

        [SetUp]
        public void SetUp()
        {
            _delay = new ManualDelay();
            _warnings = new List<string>();
        }

        [Test]
        public async Task ReplyOpenedBeforeTheRelease_DoesNotEndTheWait()
        {
            string earlier = OpenReply();
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);

            session.ObserveSpeech(Bot, earlier, false);
            session.ObserveCompletion(Completion(earlier, interrupted: true, synthesized: true));

            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
            Assert.That(session.TurnId, Is.Null);
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public async Task AnswerClosing_EndsTheWait_WhoeverClosedIt(bool interrupted, bool synthesized)
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveCompletion(Completion(answer, interrupted, synthesized));

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.TurnId, Is.EqualTo(answer));
        }

        [Test]
        public async Task SilentAnswer_EndsTheWaitWhenItCloses()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);

            session.ObserveCompletion(Completion(OpenReply(), false, false));

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task OnceTheAnswerSpoke_OtherRepliesDoNotEndTheWait()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);
            string answer = OpenReply();
            string later = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveCompletion(Completion(later, false, false));
            session.ObserveCompletion(Completion(answer, false, false, participantId: "other-bot"));

            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
            Assert.That(session.TurnId, Is.EqualTo(answer));
        }

        [Test]
        public async Task AnswerClosingBeforeTheCommitResult_EndsTheWaitOnceCommitted()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            using PttReleaseCoordinator session = Session((id, participant, ct) => commit.Task);
            session.TryPress(Bot, false, null, 0);
            Task<PttCommitResult> release = session.ReleaseAsync();
            await Until(() => session.State == PttState.AwaitingCommit);

            session.ObserveCompletion(Completion(OpenReply(), false, true));
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingCommit));

            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed));
            await release;
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task NextRelease_WaitsForItsOwnAnswer()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);
            string first = OpenReply();
            session.ObserveCompletion(Completion(first, false, false));

            await PressAndRelease(session);
            session.ObserveCompletion(Completion(first, false, false));

            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        [Test]
        public async Task SpeechStoppedFallback_BeforeTheCommitResult_EndsTheWaitOnceCommitted()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            using PttReleaseCoordinator session = Session((id, participant, ct) => commit.Task);
            session.TryPress(Bot, false, null, 0, allowSpeechStoppedFallbackAfterSpeechStart: true);
            Task<PttCommitResult> release = session.ReleaseAsync();
            await Until(() => session.State == PttState.AwaitingCommit);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveSpeech(Bot, answer, false);
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Settle();
            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed));
            await release;

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task SpeechStoppedFallback_WaitsOutAPauseBetweenSentences()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session, speechStoppedFallback: true);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveSpeech(Bot, answer, false);
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "a stop may be a pause");
            session.ObserveSpeech(Bot, answer, true);
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "the answer went on after the pause");

            session.ObserveSpeech(Bot, answer, false);
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Until(() => session.State == PttState.Idle);
        }

        [Test]
        public async Task WithoutTheSpeechStoppedFallback_AStopDoesNotEndTheWait()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveSpeech(Bot, answer, false);

            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        [Test]
        public async Task InterruptingPressFromAwaitingBotTurn_IgnoresTheOldAnswersCloseWhileCapturingOrDraining()
        {
            var drain = new TaskCompletionSource<bool>();
            bool firstRelease = true;
            using PttReleaseCoordinator session = new(
                (participant, ct) => Task.CompletedTask,
                ct => firstRelease ? Task.CompletedTask : drain.Task,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));
            await PressAndRelease(session);
            firstRelease = false;
            string oldAnswer = OpenReply();
            session.ObserveSpeech(Bot, oldAnswer, true);

            Assert.That(session.TryPress(Bot, true, () => { }, 0), Is.True);
            await Until(() => session.State == PttState.Capturing);
            session.ObserveCompletion(Completion(oldAnswer, true, true));
            Assert.That(session.TurnId, Is.Null, "capturing: the interrupted reply's close must not bind the new press");

            Task<PttCommitResult> release = session.ReleaseAsync();
            await Until(() => session.State == PttState.Draining);
            session.ObserveCompletion(Completion(oldAnswer, true, true));
            Assert.That(session.TurnId, Is.Null, "draining: the interrupted reply's close must not bind the new press");

            drain.SetResult(true);
            await release;
        }

        private PttReleaseCoordinator Session(
            Func<string, string, CancellationToken, Task<PttCommitResult>> commit = null,
            Func<string, (string OpenTurnId, bool Speaking, string[] ToolCalls)?> serverAnswer = null) =>
            new((participant, ct) => Task.CompletedTask, ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                commit ?? ((id, participant, ct) =>
                    Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed))),
                _warnings.Add, _delay.Delay, serverAnswer);

        // The server ended the press's turn by itself and opened its reply before the release.
        [Test]
        public async Task ServerEndedTheTurnFirst_NothingIsCommitted_AndItsSpeakingReplyIsTheAnswer()
        {
            string reply = OpenReply();
            bool commitSent = false;
            using PttReleaseCoordinator session = Session((id, participant, ct) =>
                {
                    commitSent = true;
                    return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed));
                },
                participant => participant == Bot
                    ? (reply, true, Array.Empty<string>())
                    : default((string, bool, string[])?));
            Assert.That(session.TryPress(Bot, false, null, BotTimeoutMs), Is.True);

            PttCommitResult result = await session.ReleaseAsync();

            Assert.That(commitSent, Is.False);
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
            Assert.That(session.TurnId, Is.EqualTo(reply), "the reply opened before the release is the answer");
            _delay.Elapse(BotTimeoutMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "a speaking answer is not inactivity");
            Assert.That(session.TryPress(Bot, false, null, BotTimeoutMs), Is.False, "the next press waits");

            session.ObserveSpeech(Bot, reply, false);
            session.ObserveCompletion(Completion(reply, false, false));

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.Null.Or.Empty);
            Assert.That(session.TryPress(Bot, false, null, BotTimeoutMs), Is.True);
        }

        [Test]
        public async Task ServerEndedTheTurnAndItsReplyClosedWhileTheKeyWasHeld_EndsIdleWithoutACommit()
        {
            using PttReleaseCoordinator session = Session(
                (id, participant, ct) => throw new AssertionException("nothing is left to commit"),
                participant => (null, false, Array.Empty<string>()));
            session.TryPress(Bot, false, null, BotTimeoutMs);

            PttCommitResult result = await session.ReleaseAsync();

            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.Null.Or.Empty);
        }

        [Test]
        public async Task ServerEndedTheTurnFirst_AndItsReplyRunsATool_TheWaitDoesNotTimeOut()
        {
            string reply = OpenReply();
            using PttReleaseCoordinator session = Session(
                (id, participant, ct) => throw new AssertionException("nothing is left to commit"),
                participant => (reply, false, new[] { "call-1" }));
            session.TryPress(Bot, false, null, BotTimeoutMs);

            await session.ReleaseAsync();
            _delay.Elapse(BotTimeoutMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "a running tool is not inactivity");

            session.ObserveToolCall(Bot, reply, CharacterToolCallStage.Stopped, "call-1");
            session.ObserveCompletion(Completion(reply, false, false));

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.Null.Or.Empty);
        }

        [Test]
        public async Task PressThatAwaitsNoAnswer_AlwaysCommits()
        {
            bool commitSent = false;
            using PttReleaseCoordinator session = Session((id, participant, ct) =>
                {
                    commitSent = true;
                    return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed));
                },
                participant => (OpenReply(), true, Array.Empty<string>()));
            session.TryPress(Bot, false, null, BotTimeoutMs, releaseId: "press-1", awaitAnswer: false);

            await session.ReleaseAsync();

            Assert.That(commitSent, Is.True, "a group conversation press commits under its press id");
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        private static async Task PressAndRelease(PttReleaseCoordinator session, bool speechStoppedFallback = false)
        {
            Assert.That(session.TryPress(Bot, false, null, 0,
                allowSpeechStoppedFallbackAfterSpeechStart: speechStoppedFallback), Is.True);
            await session.ReleaseAsync();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        // A reply as the room's response slot opens it; its TurnId orders it after every earlier reply.
        private static string OpenReply()
        {
            var replies = new CharacterResponseState.Decisions();
            replies.ObserveLlmStarted(Bot);
            return replies.ResolveTranscriptIdentity(Bot, null, null, null).TurnId;
        }

        private static CharacterTurnCompleted Completion(string turnId, bool interrupted, bool synthesized,
            string participantId = Bot) =>
            CharacterTurnCompleted.Create("character-1", participantId, interrupted, turnId: turnId,
                isSynthesized: synthesized);

        private static async Task Until(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Yield();
            Assert.That(condition(), Is.True);
        }

        private static async Task Settle()
        {
            for (int attempt = 0; attempt < 20; attempt++) await Task.Yield();
        }

        // Delays that complete only when a test says their time has passed.
        private sealed class ManualDelay
        {
            private readonly List<(int Ms, TaskCompletionSource<bool> Tick)> _pending = new();

            public Task Delay(int ms, CancellationToken token)
            {
                var tick = new TaskCompletionSource<bool>();
                _pending.Add((ms, tick));
                return tick.Task;
            }

            public void Elapse(int ms)
            {
                foreach ((int Ms, TaskCompletionSource<bool> Tick) pending in _pending.ToArray())
                    if (pending.Ms == ms) pending.Tick.TrySetResult(true);
                _pending.RemoveAll(pending => pending.Ms == ms);
            }
        }

        [Test]
        public async Task NothingHeardFromTheAnswer_ReturnsToIdleWithAWarning()
        {
            using PttReleaseCoordinator session = Session();
            session.TryPress(Bot, false, null, BotTimeoutMs);
            await session.ReleaseAsync();

            _delay.Elapse(BotTimeoutMs);
            await Until(() => session.State == PttState.Idle);

            Assert.That(session.Error, Is.EqualTo("bot_turn_timeout"));
            Assert.That(_warnings, Has.Count.EqualTo(1));
            Assert.That(session.TryPress(Bot, false, null, BotTimeoutMs), Is.True);
        }

        [Test]
        public async Task WaitTimer_PausesWhileTheAnswerSpeaks()
        {
            using PttReleaseCoordinator session = Session();
            session.TryPress(Bot, false, null, BotTimeoutMs);
            await session.ReleaseAsync();
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            _delay.Elapse(BotTimeoutMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "a long answer is not inactivity");

            session.ObserveSpeech(Bot, answer, false);
            _delay.Elapse(BotTimeoutMs);
            await Until(() => session.State == PttState.Idle);
            Assert.That(session.Error, Is.EqualTo("bot_turn_timeout"));
        }

        [Test]
        public async Task WaitTimer_PausesWhileTheAnswersToolRuns()
        {
            using PttReleaseCoordinator session = Session();
            session.TryPress(Bot, false, null, BotTimeoutMs);
            await session.ReleaseAsync();
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.InProgress, "call-1");
            session.ObserveSpeech(Bot, answer, false);
            _delay.Elapse(BotTimeoutMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "a running tool is not inactivity");

            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-1");
            _delay.Elapse(BotTimeoutMs);
            await Until(() => session.State == PttState.Idle);
            Assert.That(session.Error, Is.EqualTo("bot_turn_timeout"));
        }

        [Test]
        public async Task SpeechStoppedFallback_WaitsForTheAnswersToolToReturn()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session, speechStoppedFallback: true);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.InProgress, "call-1");
            session.ObserveSpeech(Bot, answer, false);
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "the tool is still running");

            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-1");
            session.ObserveSpeech(Bot, answer, true);
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "the next round speaks");
        }

        [Test]
        public async Task ToolStop_DoesNotArmTheSpeechStoppedFallback()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session, speechStoppedFallback: true);
            string answer = OpenReply();

            session.ObserveSpeech(Bot, answer, true);
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.InProgress, "call-1");
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-1");
            _delay.Elapse(PttReleaseCoordinator.SpeechStoppedFallbackDebounceMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn),
                "a tool stop must not arm the fallback; the next round can take longer than its debounce");
        }

        [Test]
        public async Task DuplicateToolStop_DoesNotResumeTheWaitWhileAnotherCallRuns()
        {
            using PttReleaseCoordinator session = Session();
            session.TryPress(Bot, false, null, BotTimeoutMs);
            await session.ReleaseAsync();
            string answer = OpenReply();

            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.InProgress, "call-1");
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.InProgress, "call-2");
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-1");

            // The server's ten-second backstop and a late result can each send a stop for the same call.
            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-1");
            _delay.Elapse(BotTimeoutMs);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "call-2 is still running");

            session.ObserveToolCall(Bot, answer, CharacterToolCallStage.Stopped, "call-2");
            _delay.Elapse(BotTimeoutMs);
            await Until(() => session.State == PttState.Idle);
            Assert.That(session.Error, Is.EqualTo("bot_turn_timeout"));
        }

        [TestCase("llm_no_response")]
        [TestCase("moderation_flagged")]
        [TestCase("session_error")]
        public async Task ServerReportingNoAnswer_EndsTheWaitWithItsReason(string outcome)
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);

            session.ObserveOutcome("other-bot", outcome);
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn), "another character's notice");

            session.ObserveOutcome(Bot, outcome);
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.EqualTo(outcome));
        }

        [Test]
        public async Task NoticeThatNamesNoCharacter_EndsTheWait()
        {
            using PttReleaseCoordinator session = Session();
            await PressAndRelease(session);

            session.ObserveOutcome(null, "moderation_flagged");

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task NoAnswerBeforeTheCommitResult_EndsTheWaitOnceCommitted()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            using PttReleaseCoordinator session = Session((id, participant, ct) => commit.Task);
            session.TryPress(Bot, false, null, 0);
            Task<PttCommitResult> release = session.ReleaseAsync();
            await Until(() => session.State == PttState.AwaitingCommit);

            session.ObserveOutcome(Bot, "llm_no_response");
            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed));
            await release;

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.EqualTo("llm_no_response"));
        }

        [Test]
        public async Task OutcomeThenCompletion_BeforeTheCommitResult_KeepsTheFirstOutcome()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            using PttReleaseCoordinator session = Session((id, participant, ct) => commit.Task);
            session.TryPress(Bot, false, null, 0);
            Task<PttCommitResult> release = session.ReleaseAsync();
            await Until(() => session.State == PttState.AwaitingCommit);
            string answer = OpenReply();

            session.ObserveOutcome(Bot, "llm_no_response");
            session.ObserveCompletion(Completion(answer, interrupted: false, synthesized: false));
            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed));
            await release;

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
            Assert.That(session.Error, Is.EqualTo("llm_no_response"), "the first end wins over a later completion");
        }
    }
}
