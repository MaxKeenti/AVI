using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public class PttReleaseTests
    {
        [TestCase(SessionErrorCodes.ServerError, true, ExpectedResult = false,
            TestName = "EndsReplyWait_RecoverablePipelineError_DoesNotEndTheWait")]
        [TestCase(SessionErrorCodes.ServerFatalError, false, ExpectedResult = true,
            TestName = "EndsReplyWait_FatalPipelineError_EndsTheWait")]
        [TestCase(SessionErrorCodes.ServerUsageLimitReached, false, ExpectedResult = true,
            TestName = "EndsReplyWait_UsageLimitReached_EndsTheWait")]
        [TestCase(SessionErrorCodes.ServerUsageLimitReached, true, ExpectedResult = true,
            TestName = "EndsReplyWait_UsageLimitReachedEvenIfMarkedRecoverable_EndsTheWait")]
        [TestCase(SessionErrorCodes.AudioMicUnavailable, true, ExpectedResult = false,
            TestName = "EndsReplyWait_MicrophoneError_DoesNotEndTheWait")]
        [TestCase(SessionErrorCodes.ConnectionTimeout, true, ExpectedResult = false,
            TestName = "EndsReplyWait_ConnectionFailure_DoesNotEndTheWait")]
        [TestCase("lipsync.contract_conflict", false, ExpectedResult = false,
            TestName = "EndsReplyWait_LipSyncContractConflict_DoesNotEndTheWait")]
        public bool EndsReplyWait_FiltersByCategoryAndRecoverability(string errorCode, bool isRecoverable) =>
            AwaitingReplyTracker.EndsReplyWait(
                SessionError.Create(errorCode, "message", isRecoverable: isRecoverable));

        private static ServerCommandResult Result(string participant, string id, string status, string reason = null,
            string outerStatus = "success") =>
            StopAnswer(participant, outerStatus, reason, new JObject
            { ["stop_id"] = id, ["status"] = status, ["reason"] = reason });

        private static ServerCommandResult StopAnswer(string participant, string status, string reason,
            JObject extras) =>
            new("force-user-stopped-speaking",
                status == "success" ? ServerCommandStatus.Succeeded : ServerCommandStatus.Failed, reason,
                participantId: participant, extras: extras);

        [Test]
        public async Task DelayedFinalizationKeepsReleasePendingAndDoesNotOpenAnotherCapture()
        {
            var sent = new List<string>();
            var drain = new TaskCompletionSource<bool>();
            var commit = new TaskCompletionSource<PttCommitResult>();
            using var session = new PttReleaseCoordinator(
                (participant, ct) => { sent.Add("open"); return Task.CompletedTask; },
                ct => { sent.Add("drain"); return drain.Task; },
                (participant, ct) => { sent.Add("mute"); return Task.CompletedTask; },
                (id, participant, ct) => { sent.Add("force:" + id); return commit.Task; });
            Assert.That(session.TryPress("bot", true, () => Assert.Fail("unexpected interruption"), 0), Is.True);
            Task<PttCommitResult> releasing = session.ReleaseAsync();
            Assert.That(session.ReleaseAsync(), Is.SameAs(releasing));
            Assert.That(session.State, Is.EqualTo(PttState.Draining));
            Assert.That(sent, Is.EqualTo(new[] { "open", "drain" }));
            Assert.That(session.TryPress("bot", true, () => Assert.Fail("must not interrupt during release"), 0), Is.False);
            drain.SetResult(true);
            await Until(() => session.State == PttState.AwaitingCommit);
            Assert.That(sent, Is.EqualTo(new[] { "open", "drain", "mute", "force:" + session.ReleaseId }));
            Assert.That(releasing.IsCompleted, Is.False, "A late provider-final result must remain pending.");
            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed));
            await releasing;
            Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        [TestCase(PttCommitStatus.Empty, PttState.Idle)]
        [TestCase(PttCommitStatus.Failed, PttState.Error)]
        public async Task EmptyAndFailureDoNotWaitForBotAudio(PttCommitStatus status, PttState state)
        {
            using var session = Session((id, participant, ct) => Task.FromResult(new PttCommitResult(id, status)));
            session.TryPress("bot", false, null, 0);
            await session.ReleaseAsync();
            Assert.That(session.State, Is.EqualTo(state));
        }

        [Test]
        public async Task OptionalBotTurnGuardOnlyAppliesAfterCommit()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            using var session = Session((id, participant, ct) => commit.Task);
            session.TryPress("bot", false, null, 0, requireTurnCompletion: false);
            Task<PttCommitResult> releasing = session.ReleaseAsync();
            Assert.That(session.TryPress("bot", false, null, 0, requireTurnCompletion: false), Is.False);
            commit.SetResult(new PttCommitResult(session.ReleaseId, PttCommitStatus.Committed, "response"));
            await releasing;
            Assert.That(session.TryPress("bot", false, null, 0, requireTurnCompletion: false), Is.True);
        }

        [Test]
        public async Task CaptureRefusedBecauseTheSessionBecameTextOnly_EndsThePressWithoutRequiringAReconnect()
        {
            // SetMicrophoneAllowed(false) can land while a press is still opening its capture. The room is
            // fine, so push-to-talk has to work again once the microphone is allowed.
            bool allowed = false;
            var muted = new List<string>();
            using var session = new PttReleaseCoordinator(
                (participant, ct) => allowed
                    ? Task.CompletedTask
                    : Task.FromException(new Convai.Runtime.Core.Async.ConvaiOperationException(
                        SessionErrorCodes.AudioMicNotAllowed, "text-only")),
                ct => Task.CompletedTask,
                (participant, ct) => { muted.Add(participant); return Task.CompletedTask; },
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));

            session.TryPress("bot", true, () => {}, 0);
            await Until(() => session.State == PttState.Error);

            Assert.That(session.Error, Is.EqualTo(PttReleaseCoordinator.MicrophoneNotAllowedReason));
            Assert.That(session.LastResult.ReconnectRequired, Is.False);
            Assert.That(muted, Is.EqualTo(new[] { "bot" }),
                "The press had opened backend speech recognition; a capture that never opened must close it again.");

            allowed = true;
            Assert.That(session.TryPress("bot", true, () => {}, 0), Is.True);
        }

        [Test]
        public async Task CaptureThatFailsToOpenForAnyOtherReason_StillRequiresExplicitRecovery()
        {
            using var session = new PttReleaseCoordinator(
                (participant, ct) => Task.FromException(new InvalidOperationException("no device")),
                ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));

            session.TryPress("bot", true, () => {}, 0);
            await Until(() => session.State == PttState.Error);

            Assert.That(session.LastResult.ReconnectRequired, Is.True);
            Assert.That(session.TryPress("bot", true, () => {}, 0), Is.False);
        }

        [Test]
        public async Task DrainFailureNeverSendsMuteOrForceAndRequiresExplicitRecovery()
        {
            using var session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => Task.FromException(new InvalidOperationException("failed sender")),
                (participant, ct) => throw new AssertionException("Mute must follow successful drain"),
                (id, participant, ct) => throw new AssertionException("Force must follow successful drain"));
            session.TryPress("bot", true, () => {}, 0);
            PttCommitResult result = await session.ReleaseAsync();
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Failed));
            Assert.That(result.ReconnectRequired, Is.True);
            Assert.That(session.TryPress("bot", true, () => {}, 0), Is.False);
        }

        [Test]
        public async Task DrainTimeout_RunsOnTheInjectedClock()
        {
            var sent = new List<string>();
            var delays = new List<int>();
            var ticks = new List<TaskCompletionSource<bool>>();
            using var session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => new TaskCompletionSource<bool>().Task,
                (participant, ct) => { sent.Add("mute"); return Task.CompletedTask; },
                (id, participant, ct) =>
                {
                    sent.Add("force");
                    return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed));
                },
                delay: (ms, ct) =>
                {
                    var tick = new TaskCompletionSource<bool>();
                    delays.Add(ms);
                    ticks.Add(tick);
                    return tick.Task;
                });
            session.TryPress("bot", false, null, 0);
            Task<PttCommitResult> releasing = session.ReleaseAsync();

            Assert.That(delays, Is.EqualTo(new[] { PttReleaseCoordinator.UnmuteAckTimeoutMs, 5000 }),
                "the held drain asks the coordinator's clock for its timeout");
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.Draining), "the drain holds until its timeout runs out");

            ticks[1].SetResult(true);
            await Until(() => releasing.IsCompleted);

            PttCommitResult result = await releasing;
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Failed));
            Assert.That(result.Reason, Is.EqualTo("ptt_release_failed"));
            Assert.That(result.ReconnectRequired, Is.True);
            Assert.That(session.State, Is.EqualTo(PttState.Error));
            Assert.That(sent, Is.Empty, "a drain that timed out sends neither the mute nor the release");
        }

        // A source that cannot drain waits the press's tail on the coordinator's clock. The drain's timeout grows by
        // the tail, so even the longest tail ends before it and the release goes out under the press's id.
        [Test]
        public async Task TimedTail_AtItsMaximum_EndsBeforeTheDrainTimeout_AndTheReleaseIsCommitted()
        {
            const int tail = PushToTalkPolicy.MaximumReleaseTailMs;
            var sent = new List<string>();
            var delays = new List<int>();
            var ticks = new List<TaskCompletionSource<bool>>();
            PttReleaseCoordinator session = null;
            session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => session.WaitReleaseTailAsync(ct),
                (participant, ct) => { sent.Add("mute"); return Task.CompletedTask; },
                (id, participant, ct) =>
                {
                    sent.Add("force:" + id);
                    return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed));
                },
                delay: (ms, ct) =>
                {
                    var tick = new TaskCompletionSource<bool>();
                    delays.Add(ms);
                    ticks.Add(tick);
                    return tick.Task;
                });
            using (session)
            {
                session.TryPress("bot", false, null, 0, releaseTailMs: tail);
                Task<PttCommitResult> releasing = session.ReleaseAsync();

                Assert.That(delays, Is.EqualTo(new[] { PttReleaseCoordinator.UnmuteAckTimeoutMs, tail, tail + 5000 }),
                    "the tail and the drain's timeout, which leaves room for the tail");
                await Settle();
                Assert.That(session.State, Is.EqualTo(PttState.Draining), "capture stays open for the tail");
                Assert.That(sent, Is.Empty);

                ticks[1].SetResult(true);
                PttCommitResult result = await releasing;

                Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
                Assert.That(sent, Is.EqualTo(new[] { "mute", "force:" + session.ReleaseId }));
                Assert.That(session.State, Is.EqualTo(PttState.AwaitingBotTurn));
            }
        }

        [Test]
        public async Task ReleaseFromStateCallbackJoinsOneReleaseAndWaitsForCaptureOpening()
        {
            int commits = 0;
            var opening = new TaskCompletionSource<bool>();
            using var session = new PttReleaseCoordinator((participant, ct) => opening.Task,
                ct => Task.CompletedTask, (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => { commits++; return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)); });
            Task<PttCommitResult> release = null;
            session.StateChanged += state =>
            {
                if (state == PttState.Preparing) release = session.ReleaseAsync();
                if (state == PttState.Draining) Assert.That(session.ReleaseAsync(), Is.SameAs(release));
            };
            Assert.That(session.TryPress("bot", false, null, 0), Is.True);
            Assert.That(release.IsCompleted, Is.False);
            Assert.That(commits, Is.Zero);
            opening.SetResult(true);
            Assert.That((await release).Status, Is.EqualTo(PttCommitStatus.Empty));
            Assert.That(commits, Is.EqualTo(1));
        }

        [Test]
        public async Task TrackerRegistersBeforeSendAndPreservesCommittedOnListeningFailure()
        {
            PttCommitTracker tracker = null;
            tracker = new PttCommitTracker((id, participant, ct) =>
            {
                tracker.Receive(Result(participant, id, "committed", "stt_reconnect_failed", "error"));
                return Task.CompletedTask;
            });
            using (tracker)
            {
                PttCommitResult result = await tracker.CommitAsync("release", "bot", default);
                Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
                Assert.That(result.ReconnectRequired, Is.True);
            }
        }

        [Test]
        public async Task RetryUsesSameIdAndCallerCancellationDoesNotEraseSentRelease()
        {
            var sends = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new PttCommitTracker((id, participant, ct) =>
            { sends.Add(id); return Task.CompletedTask; }, (ms, ct) =>
            { var tick = new TaskCompletionSource<bool>(); ticks.Enqueue(tick); return tick.Task; });
            using var caller = new CancellationTokenSource();
            Task<PttCommitResult> abandoned = tracker.CommitAsync("same-release", "bot", caller.Token);
            caller.Cancel();
            try { await abandoned; Assert.Fail("The caller wait should be cancelled."); }
            catch (OperationCanceledException) { }
            Task<PttCommitResult> joined = tracker.CommitAsync("same-release", "bot", default);
            tracker.Receive(Result("wrong-bot", "same-release", "committed"));
            tracker.Receive(Result("bot", "other-release", "committed"));
            tracker.Receive(Result("bot", "same-release", null, "stt_finalization_pending", "error"));
            Assert.That(joined.IsCompleted, Is.False);
            ticks.Dequeue().SetResult(true);
            await Until(() => sends.Count == 2);
            Assert.That(sends, Is.EqualTo(new[] { "same-release", "same-release" }));
            tracker.Receive(Result("bot", "same-release", "empty"));
            Assert.That((await joined).Status, Is.EqualTo(PttCommitStatus.Empty));
        }

        [Test]
        public async Task IdlessAnswer_CommitsThePendingReleaseAndLaterReleasesAreSentOnce()
        {
            var sends = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new PttCommitTracker((id, participant, ct) =>
            { sends.Add(id); return Task.CompletedTask; }, (ms, ct) =>
            { var tick = new TaskCompletionSource<bool>(); ticks.Enqueue(tick); return tick.Task; });

            Task<PttCommitResult> first = tracker.CommitAsync("release-1", "bot", default);
            tracker.Receive(IdlessAnswer("other-bot"));
            tracker.Receive(IdlessAnswer("bot"));

            Assert.That(await Task.WhenAny(first, Task.Delay(1000)), Is.SameAs(first),
                "the answer without an id did not commit the release");
            Assert.That(first.Result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(first.Result.ReleaseId, Is.EqualTo("release-1"));

            Task<PttCommitResult> second = tracker.CommitAsync("release-2", "bot", default);
            await Until(() => ticks.Count == 2);
            ticks.Dequeue();
            ticks.Dequeue().SetResult(true);
            await Until(() => ticks.Count == 1);
            Assert.That(sends, Is.EqualTo(new[] { "release-1", "release-2" }),
                "a server that answers without ids gets each release once");

            tracker.Receive(IdlessAnswer("bot"));
            Assert.That((await second).Status, Is.EqualTo(PttCommitStatus.Committed));
        }

        [Test]
        public async Task IdlessAnswerWithExtrasStatus_KeepsThatStatus()
        {
            using var tracker = new PttCommitTracker((id, participant, ct) => Task.CompletedTask);

            Task<PttCommitResult> pending = tracker.CommitAsync("release-1", "bot", default);
            tracker.Receive(IdlessAnswer("bot", extrasStatus: "empty"));

            PttCommitResult result = await pending;
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Empty),
                "extras.status on an id-less answer must not be defaulted away to committed");
            Assert.That(result.ReleaseId, Is.EqualTo("release-1"));
        }

        [Test]
        public async Task IdlessErrorAnswer_LeavesTheReleaseToItsTimeout()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new PttCommitTracker((id, participant, ct) => Task.CompletedTask, (ms, ct) =>
            { var tick = new TaskCompletionSource<bool>(); ticks.Enqueue(tick); return tick.Task; });

            Task<PttCommitResult> pending = tracker.CommitAsync("release-1", "bot", default);
            tracker.Receive(IdlessAnswer("bot", "error"));
            // The waits before the resends at 2 s and 4 s, then the rest of the 10 s window.
            for (int wait = 0; wait < 3; wait++)
            {
                await Until(() => ticks.Count > 0);
                ticks.Dequeue().SetResult(true);
            }

            PttCommitResult result = await pending;
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Failed));
            Assert.That(result.Reason, Is.EqualTo("ptt_commit_timeout"));
        }

        // core-service answers a release this way when its speech-to-text cannot finalize on request.
        private static ServerCommandResult IdlessAnswer(string participant, string status = "success",
            string extrasStatus = null) =>
            StopAnswer(participant, status, null,
                extrasStatus != null ? new JObject { ["status"] = extrasStatus } : null);

        [Test]
        public async Task DisconnectInvalidatesPendingRelease()
        {
            var tick = new TaskCompletionSource<bool>();
            var tracker = new PttCommitTracker((id, participant, ct) => Task.CompletedTask, (ms, ct) => tick.Task);
            Task<PttCommitResult> pending = tracker.CommitAsync("release", "bot", default);
            tracker.Dispose();
            Assert.That((await pending).Reason, Is.EqualTo("session_closed"));
        }

        // A group press waits for no answer, and the server ends a press whose transcript never comes by itself.
        [Test]
        public async Task LostReleaseAnswer_OfAPressThatAwaitsNoAnswer_EndsIdle_AndTheNextPressIsTaken()
        {
            var warnings = new List<string>();
            using var session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask, (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Failed,
                    reason: PttCommitTracker.CommitTimeoutReason, reconnectRequired: true)),
                warnings.Add, (ms, ct) => new TaskCompletionSource<bool>().Task);

            for (int press = 0; press < 2; press++)
            {
                Assert.That(session.TryPress("bot", false, null, 0, releaseId: $"press-{press}", awaitAnswer: false),
                    Is.True, $"press {press} is taken");
                PttCommitResult result = await session.ReleaseAsync();

                Assert.That(result.ReconnectRequired, Is.False);
                Assert.That(session.State, Is.EqualTo(PttState.Idle));
                Assert.That(session.Error, Is.EqualTo("ptt_commit_timeout"));
                Assert.That(session.CanPress("bot"), Is.True);
            }

            Assert.That(warnings.Count, Is.EqualTo(1), "a lost answer is warned of once");
            StringAssert.Contains("next press is accepted", warnings[0]);
        }

        [Test]
        public async Task LostReleaseAnswer_OfAPressThatAwaitsTheAnswer_StillNeedsAReconnect()
        {
            using var session = Session((id, participant, ct) => Task.FromResult(new PttCommitResult(id,
                PttCommitStatus.Failed, reason: PttCommitTracker.CommitTimeoutReason, reconnectRequired: true)));
            session.TryPress("bot", false, null, 0);

            await session.ReleaseAsync();

            Assert.That(session.State, Is.EqualTo(PttState.Error));
            Assert.That(session.CanPress("bot"), Is.False);
        }

        [TestCase("ptt_send_failed", false)]
        [TestCase("session_closed", false)]
        [TestCase("stt_reset_failed", true)]
        public async Task OtherReleaseFailures_OfAPressThatAwaitsNoAnswer_StillStopPushToTalk(string reason,
            bool answered)
        {
            using var session = Session((id, participant, ct) => Task.FromResult(new PttCommitResult(id,
                answered ? PttCommitStatus.Committed : PttCommitStatus.Failed, reason: reason,
                reconnectRequired: true)));
            session.TryPress("bot", false, null, 0, awaitAnswer: false);

            PttCommitResult result = await session.ReleaseAsync();

            Assert.That(result.ReconnectRequired, Is.True);
            Assert.That(session.State, Is.EqualTo(PttState.Error));
            Assert.That(session.CanPress("bot"), Is.False);
        }

        [Test]
        public async Task Complete_SettlesThePendingRelease_AndItsLateAnswerChangesNothing()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new PttCommitTracker((id, participant, ct) => Task.CompletedTask, (ms, ct) =>
            { var tick = new TaskCompletionSource<bool>(); ticks.Enqueue(tick); return tick.Task; });
            tracker.Complete("not-pending", PttCommitStatus.Committed);

            Task<PttCommitResult> pending = tracker.CommitAsync("press-1", "bot", default);
            tracker.Complete("press-1", PttCommitStatus.Empty);
            tracker.Receive(Result("bot", "press-1", "committed"));

            PttCommitResult result = await pending;
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Empty));
            Assert.That(result.ReconnectRequired, Is.False);
            Task<PttCommitResult> next = tracker.CommitAsync("press-2", "bot", default);
            await Settle();
            Assert.That(next.IsFaulted, Is.False, "the settled release no longer holds the next one");
            tracker.Receive(Result("bot", "press-2", "committed"));
            Assert.That((await next).Status, Is.EqualTo(PttCommitStatus.Committed));
        }

        [TestCase("stt_reset_failed")]
        [TestCase("stt_reconnect_failed")]
        public void UnmuteErrorAck_EndsPressAsFailedAndRequiresReconnect(string reason)
        {
            var results = new List<PttCommitResult>();
            using var session = Session((id, participant, ct) =>
                Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));
            session.CommitCompleted += results.Add;
            Assert.That(session.TryPress("bot", false, null, 0), Is.True);

            session.ObserveUnmuteAnswer(SttAck(ServerCommandStatus.Failed, reason, new JObject { ["reason"] = reason }));

            Assert.That(session.State, Is.EqualTo(PttState.Error));
            Assert.That(session.Error, Is.EqualTo(reason));
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].Status, Is.EqualTo(PttCommitStatus.Failed));
            Assert.That(results[0].ReconnectRequired, Is.True);
            Assert.That(session.TryPress("bot", false, null, 0), Is.False);
        }

        [Test]
        public async Task UnmuteSupersededAndNeverConfirmed_CancelsPressWithoutReconnect()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);

            session.ObserveUnmuteAnswer(Superseded());
            Assert.That(session.State, Is.EqualTo(PttState.Capturing), "a superseded unmute is decided at the deadline");
            ticks.Dequeue().SetResult(true);
            await Until(() => session.State == PttState.Error);

            Assert.That(session.Error, Is.EqualTo("stt_unmute_superseded"));
            Assert.That(session.LastResult.ReconnectRequired, Is.False);
            Assert.That(warnings, Has.Count.EqualTo(1));
            Assert.That(session.TryPress("bot", false, null, 0), Is.True, "a cancelled press needs no reconnect");
        }

        [Test]
        public async Task UnmuteConfirmed_KeepsCapturingWithoutWarning()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);

            session.ObserveUnmuteAnswer(SttAck(ServerCommandStatus.Succeeded, null, new JObject { ["muted"] = false }));
            ticks.Dequeue().SetResult(true);
            await Settle();

            Assert.That(session.State, Is.EqualTo(PttState.Capturing));
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public async Task NoUnmuteAck_WarnsOnceAndKeepsCapturing()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);

            ticks.Dequeue().SetResult(true);
            await Until(() => warnings.Count == 1);

            Assert.That(session.State, Is.EqualTo(PttState.Capturing));
            Assert.That(warnings[0], Does.Contain("3000 ms"));
        }

        [Test]
        public async Task SttAckAfterRelease_DoesNotTouchTheFinishedPress()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);
            var answer = new TaskCompletionSource<ServerCommandResult>();
            session.ObserveUnmuteAnswer(answer.Task);
            await session.ReleaseAsync();

            answer.SetResult(SttAck(ServerCommandStatus.Failed, "stt_reconnect_failed",
                new JObject { ["reason"] = "stt_reconnect_failed" }).Result);
            await Settle();

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task PreviousPressUnmuteAnswerDuringNextPress_IsIgnored()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);
            var answer = new TaskCompletionSource<ServerCommandResult>();
            session.ObserveUnmuteAnswer(answer.Task);
            await session.ReleaseAsync();
            session.TryPress("bot", false, null, 0);

            answer.SetResult(SttAck(ServerCommandStatus.Failed, "stt_reconnect_failed",
                new JObject { ["reason"] = "stt_reconnect_failed" }).Result);
            await Settle();

            Assert.That(session.State, Is.EqualTo(PttState.Capturing));
        }

        [Test]
        public async Task UnmuteAckWithMalformedMuted_IsTreatedAsNoAnswer()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);

            Assert.DoesNotThrow(() => session.ObserveUnmuteAnswer(SttAck(ServerCommandStatus.Succeeded, null,
                new JObject { ["muted"] = new JObject { ["value"] = false } })));
            ticks.Dequeue().SetResult(true);
            await Until(() => warnings.Count == 1);

            Assert.That(session.State, Is.EqualTo(PttState.Capturing));
            Assert.That(warnings[0], Does.Contain("3000 ms"));
        }

        [Test]
        public async Task UnmuteSupersededWhileMicStillOpening_DecidesOnceTheMicOpens()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            var micOpen = new TaskCompletionSource<bool>();
            using var session = new PttReleaseCoordinator((participant, ct) => micOpen.Task,
                ct => Task.CompletedTask, (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)),
                warnings.Add, UnmuteDeadlineTicks(ticks));
            session.TryPress("bot", false, null, 0);
            Assert.That(session.State, Is.EqualTo(PttState.Preparing));

            session.ObserveUnmuteAnswer(Superseded());
            ticks.Dequeue().SetResult(true);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.Preparing),
                "the deadline must wait for the mic to finish opening before deciding");

            micOpen.SetResult(true);
            await Until(() => session.State == PttState.Error);

            Assert.That(session.Error, Is.EqualTo("stt_unmute_superseded"));
            Assert.That(session.LastResult.ReconnectRequired, Is.False);
            Assert.That(warnings, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UnmuteSupersededCancel_MutesServerSttOnce()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            var muteCalls = 0;
            using var session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask,
                (participant, ct) => { muteCalls++; return Task.CompletedTask; },
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)),
                warnings.Add,
                (ms, ct) =>
                {
                    var tick = new TaskCompletionSource<bool>();
                    ticks.Enqueue(tick);
                    return tick.Task;
                });
            session.TryPress("bot", false, null, 0);

            session.ObserveUnmuteAnswer(Superseded());
            ticks.Dequeue().SetResult(true);
            await Until(() => session.State == PttState.Error);

            Assert.That(muteCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task ReleaseDuringSupersededMuteAwait_DoesNotOverwriteReleaseCompletion()
        {
            var warnings = new List<string>();
            var states = new List<PttState>();
            var results = new List<PttCommitResult>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            var mute = new TaskCompletionSource<bool>();
            using var session = new PttReleaseCoordinator((participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask, (participant, ct) => mute.Task,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)),
                warnings.Add,
                (ms, ct) =>
                {
                    var tick = new TaskCompletionSource<bool>();
                    ticks.Enqueue(tick);
                    return tick.Task;
                });
            session.StateChanged += states.Add;
            session.CommitCompleted += results.Add;
            session.TryPress("bot", false, null, 0);
            Assert.That(session.State, Is.EqualTo(PttState.Capturing));

            session.ObserveUnmuteAnswer(Superseded());
            ticks.Dequeue().SetResult(true);
            await Settle();
            Assert.That(session.State, Is.EqualTo(PttState.Capturing), "the stale mute call is still pending");

            Task<PttCommitResult> release = session.ReleaseAsync();
            Assert.That(session.State, Is.EqualTo(PttState.Draining), "the press left Capturing while the stale mute call was still pending");

            mute.SetResult(true);
            PttCommitResult result = await release;
            await Settle();

            Assert.That(states.Contains(PttState.Error), Is.False);
            Assert.That(warnings, Is.Empty, "the press was released, not cancelled");
            Assert.That(session.Error, Is.Not.EqualTo("stt_unmute_superseded"));
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Empty));
            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public async Task DisposeWhilePreparingWithPendingOpenAndPendingDeadline_NoWarningOrThrow()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            var opening = new TaskCompletionSource<bool>();
            using var session = new PttReleaseCoordinator((participant, ct) => opening.Task,
                ct => Task.CompletedTask, (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)),
                warnings.Add, UnmuteDeadlineTicks(ticks));
            session.TryPress("bot", false, null, 0);
            Assert.That(session.State, Is.EqualTo(PttState.Preparing));

            ticks.Dequeue().SetResult(true);
            await Settle();

            session.Dispose();
            opening.SetResult(true);
            await Settle();

            Assert.That(warnings, Is.Empty);
            Assert.That(session.Error, Is.EqualTo("session_closed"),
                "the open timeout cancelled by Dispose must not replace the close reason");
        }

        [Test]
        public async Task PreviousPressDeadlineDuringNextPress_NoWarningOrStateChange()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);
            TaskCompletionSource<bool> firstPressTick = ticks.Dequeue();
            await session.ReleaseAsync();

            session.TryPress("bot", false, null, 0);
            PttState stateBeforeOldTick = session.State;

            firstPressTick.SetResult(true);
            await Settle();

            Assert.That(warnings, Is.Empty);
            Assert.That(session.State, Is.EqualTo(stateBeforeOldTick));
        }

        [Test]
        public async Task Dispose_CancelsDeadlineWatcher_NoWarningAfterDispose()
        {
            var warnings = new List<string>();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var session = AckSession(warnings, ticks);
            session.TryPress("bot", false, null, 0);
            TaskCompletionSource<bool> tick = ticks.Dequeue();

            session.Dispose();
            tick.SetResult(true);
            await Settle();

            Assert.That(warnings, Is.Empty);
        }

        // core-service handlers/rtvi_client_msg_handler.py _handle_stt_toggle.
        private static Task<ServerCommandResult> SttAck(ServerCommandStatus status, string reason, JObject extras) =>
            Task.FromResult(new ServerCommandResult("stt-toggle", status, reason, "character-1", "bot", extras));

        private static Task<ServerCommandResult> Superseded() =>
            SttAck(ServerCommandStatus.Succeeded, null, new JObject { ["muted"] = true });

        private static PttReleaseCoordinator AckSession(List<string> warnings,
            Queue<TaskCompletionSource<bool>> ticks) =>
            new((participant, ct) => Task.CompletedTask, ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Empty)),
                warnings.Add,
                (ms, ct) =>
                {
                    var tick = new TaskCompletionSource<bool>();
                    ticks.Enqueue(tick);
                    return tick.Task;
                });

        // Queues only the unmute deadline, so a capture held opening keeps its own timeout pending. Like the
        // production delay, every wait ends when its token is cancelled.
        private static Func<int, CancellationToken, Task> UnmuteDeadlineTicks(Queue<TaskCompletionSource<bool>> ticks) =>
            (ms, ct) =>
            {
                if (ms != PttReleaseCoordinator.UnmuteAckTimeoutMs) return Task.Delay(Timeout.Infinite, ct);
                var tick = new TaskCompletionSource<bool>();
                ct.Register(() => tick.TrySetCanceled());
                ticks.Enqueue(tick);
                return tick.Task;
            };

        private static async Task Settle()
        {
            for (int attempt = 0; attempt < 20; attempt++) await Task.Yield();
        }

        private static PttReleaseCoordinator Session(Func<string, string, CancellationToken, Task<PttCommitResult>> commit) =>
            new((participant, ct) => Task.CompletedTask, ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask, commit);

        private static async Task Until(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Yield();
            Assert.That(condition(), Is.True);
        }
    }
}
