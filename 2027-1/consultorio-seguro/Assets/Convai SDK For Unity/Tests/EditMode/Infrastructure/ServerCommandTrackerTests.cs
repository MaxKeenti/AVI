using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     core-service answers a command with a server-response that repeats no request id; these pin how an answer
    ///     finds the command it belongs to.
    /// </summary>
    public class ServerCommandTrackerTests
    {
        [TestCase("context-update")]
        [TestCase("vision-status")]
        [TestCase("vision-trigger")]
        public void KeyedAnswer_CompletesTheCommandWithThatKey(string commandType)
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> first = tracker.Track(commandType, "participant-a", "char-a", "update-1");
            Task<ServerCommandResult> second = tracker.Track(commandType, "participant-a", "char-a", "update-2");

            Assert.IsTrue(tracker.Receive(Answer(commandType, "participant-a", "success",
                new JObject { ["update_id"] = "update-2" })));

            Assert.IsFalse(first.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Succeeded, second.Result.Status);
            Assert.AreEqual("char-a", second.Result.CharacterId);
        }

        [TestCase("vision-status")]
        [TestCase("vision-trigger")]
        public void VisionAnswer_WithoutOwnUpdateId_CannotCompleteAnotherClientsCommand(string type)
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            var pending = tracker.Track(type, "participant-a", "char-a", "my-update");
            Assert.IsFalse(tracker.Receive(Answer(type, "participant-a", "error")));
            Assert.IsFalse(tracker.Receive(Answer(type, "participant-a", "success",
                new JObject { ["update_id"] = "another-client-update" })));
            Assert.IsFalse(pending.IsCompleted);
        }

        [Test]
        public void AnswerWithoutKey_CompletesTheOldestCommand()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> first = tracker.Track("update-scene-metadata", "participant-a", "char-a", null);
            Task<ServerCommandResult> second = tracker.Track("update-scene-metadata", "participant-a", "char-a", null);

            tracker.Receive(Answer("update-scene-metadata", "participant-a", "success"));

            Assert.IsTrue(first.IsCompleted);
            Assert.IsFalse(second.IsCompleted);
        }

        [Test]
        public void AnswerFromAnotherCharacterOrForAnotherCommand_LeavesTheCommandWaiting()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> pending = tracker.Track("update-template-keys", "participant-a", "char-a", null);

            Assert.IsFalse(tracker.Receive(Answer("update-template-keys", "participant-b", "success")));
            Assert.IsFalse(tracker.Receive(Answer("update-scene-metadata", "participant-a", "success")));
            Assert.IsFalse(pending.IsCompleted);
        }

        [Test]
        public void ErrorAnswer_FailsWithTheServersReason()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> pending = tracker.Track("trigger-message", "participant-a", "char-a", "open_gate");

            tracker.Receive(Answer("trigger-message", "participant-a", "error",
                new JObject { ["trigger_name"] = "open_gate", ["reason"] = "usage_limit" }));

            Assert.AreEqual(ServerCommandStatus.Failed, pending.Result.Status);
            Assert.AreEqual("usage_limit", pending.Result.Reason);
        }

        [Test]
        public async Task NoAnswer_IsSentOnceMoreThenReportedUnanswered()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            var warnings = new List<string>();
            using var tracker = new ServerCommandTracker(Tick(ticks), warnings.Add);
            int resends = 0;
            Task<ServerCommandResult> pending = tracker.Track("update-template-keys", "participant-a", "char-a", null,
                () =>
                {
                    resends++;
                    return Task.FromResult(true);
                });

            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);
            await Until(() => ticks.Count == 1);
            Assert.AreEqual(1, resends);
            ticks.Dequeue().SetResult(true);

            ServerCommandResult result = await pending;
            Assert.AreEqual(ServerCommandStatus.Unanswered, result.Status);
            Assert.AreEqual(1, resends, "a command is sent again once");
            Assert.That(warnings.Single(),
                Does.Contain("update-template-keys").And.Contain("char-a").And.Contain("within 5 s"));
        }

        [Test]
        public async Task NoAnswer_WithoutResend_IsReportedUnansweredAfterOneTimeout()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new ServerCommandTracker(Tick(ticks));
            Task<ServerCommandResult> pending = tracker.Track("trigger-message", "participant-a", "char-a", "open_gate");

            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);

            Assert.AreEqual(ServerCommandStatus.Unanswered, (await pending).Status);
            Assert.AreEqual(0, ticks.Count);
        }

        [Test]
        public async Task ResendThatCannotGoOut_IsReportedUnansweredWithoutASecondWait()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new ServerCommandTracker(Tick(ticks));
            Task<ServerCommandResult> pending = tracker.Track("update-template-keys", "participant-a", "char-a", null,
                () => Task.FromResult(false));

            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);

            Assert.AreEqual(ServerCommandStatus.Unanswered, (await pending).Status);
            Assert.AreEqual(0, ticks.Count);
        }

        [Test]
        public async Task ResentCommandAnsweredOnce_LeavesTheNextAnswerToTheNextCommand()
        {
            var ticks = new Queue<TaskCompletionSource<bool>>();
            using var tracker = new ServerCommandTracker(Tick(ticks));
            Task<ServerCommandResult> first = tracker.Track("update-template-keys", "participant-a", "char-a", null,
                () => Task.FromResult(true));
            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);
            await Until(() => ticks.Count == 1);

            // The first send was dropped, so only the re-send is answered.
            Assert.IsTrue(tracker.Receive(Answer("update-template-keys", "participant-a", "success")));
            Task<ServerCommandResult> next = tracker.Track("update-template-keys", "participant-a", "char-a", null);
            Assert.IsTrue(tracker.Receive(Answer("update-template-keys", "participant-a", "success")));

            Assert.AreEqual(ServerCommandStatus.Succeeded, first.Result.Status);
            Assert.IsTrue(next.IsCompleted, "the answered command no longer waits, so it takes no later answer");
            Assert.AreEqual(ServerCommandStatus.Succeeded, next.Result.Status);
        }

        [Test]
        public void Trigger_WaitsLongerForItsAnswerThanOtherCommands()
        {
            var waits = new List<int>();
            using var tracker = new ServerCommandTracker((milliseconds, cancellationToken) =>
            {
                waits.Add(milliseconds);
                return Task.Delay(Timeout.Infinite, cancellationToken);
            });

            tracker.Track("trigger-message", "participant-a", "char-a", "open_gate");
            tracker.Track("update-template-keys", "participant-a", "char-a", null);

            Assert.That(waits, Is.EqualTo(new[]
            {
                ServerCommandTracker.TriggerAnswerTimeoutMs, ServerCommandTracker.AnswerTimeoutMs
            }));
        }

        [Test]
        public void KeyedContextAnswer_DoesNotCompleteAnUpdateSentWithoutAKey()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> keyless = tracker.Track("context-update", "participant-a", "char-a", null);

            // Another player's update: the server repeats an update_id only when the command carried one.
            Assert.IsFalse(tracker.Receive(Answer("context-update", "participant-a", "success",
                new JObject { ["update_id"] = "unity-char-a-other-1" })));

            Assert.IsFalse(keyless.IsCompleted);
            Assert.IsTrue(tracker.Receive(Answer("context-update", "participant-a", "success")));
            Assert.IsTrue(keyless.IsCompleted);
        }

        [Test]
        public void GroupCommandAnswer_IsMatchedByItsEnvelopeId_WhicheverMemberRelaysIt()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> first = tracker.Track("character-context-update", string.Empty, "char-b", "env-1");
            Task<ServerCommandResult> second = tracker.Track("character-context-update", string.Empty, "char-a", "env-2");

            Assert.IsFalse(tracker.Receive(Answer("character-context-update", "participant-a", "success",
                new JObject { ["command_id"] = "another-clients-command" })));
            Assert.IsTrue(tracker.Receive(Answer("character-context-update", "participant-a", "success",
                new JObject { ["command_id"] = "env-2" })));

            Assert.IsFalse(first.IsCompleted, "not completed oldest-first by another command's answer");
            Assert.AreEqual(ServerCommandStatus.Succeeded, second.Result.Status);
            Assert.AreEqual("char-a", second.Result.CharacterId, "the member sent to, not the relaying participant");
        }

        [Test]
        public async Task GroupCommandRefusal_WaitsForAnotherMembersAcceptance_ThenStands()
        {
            var waits = new List<(int Ms, TaskCompletionSource<bool> Elapsed)>();
            using var tracker = new ServerCommandTracker((milliseconds, cancellationToken) =>
            {
                var elapsed = new TaskCompletionSource<bool>();
                cancellationToken.Register(() => elapsed.TrySetCanceled());
                waits.Add((milliseconds, elapsed));
                return elapsed.Task;
            });
            int refusalWindowMs =
                (int)(Convai.Runtime.GroupConversation.GroupConversationSession.PressRefusalWindowSeconds * 1000);
            Task<ServerCommandResult> accepted = tracker.Track("scene-event", string.Empty, string.Empty, "env-1");
            Task<ServerCommandResult> refused = tracker.Track("scene-event", string.Empty, string.Empty, "env-2");

            foreach (string id in new[] { "env-1", "env-2", "env-2" })
                Assert.IsTrue(tracker.Receive(Answer("scene-event", "participant-a", "error",
                    new JObject { ["command_id"] = id, ["code"] = "coordinator_unavailable" })));
            Assert.IsTrue(tracker.Receive(Answer("scene-event", "participant-b", "success",
                new JObject { ["command_id"] = "env-1" })));
            Assert.AreEqual(ServerCommandStatus.Succeeded, accepted.Result.Status);
            Assert.IsFalse(refused.IsCompleted, "another member may still report it accepted");

            foreach ((int ms, TaskCompletionSource<bool> elapsed) in waits.ToArray())
                if (ms == refusalWindowMs) elapsed.TrySetResult(true);
            await Until(() => refused.IsCompleted);

            Assert.AreEqual(ServerCommandStatus.Failed, refused.Result.Status);
            Assert.AreEqual("coordinator_unavailable", refused.Result.Reason);
        }

        [Test]
        public void StopAnswer_IsMatchedByItsStopId_AndAFinalizingAnswerEndsNothing()
        {
            using var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> stop = tracker.Track("force-user-stopped-speaking", "participant-a", "char-a",
                "stop-1");

            Assert.IsFalse(tracker.Receive(Answer("force-user-stopped-speaking", "participant-a", "success",
                new JObject { ["stop_id"] = "push-to-talk-release" })), "another stop's answer");
            Assert.IsFalse(tracker.Receive(Answer("force-user-stopped-speaking", "participant-a", "error",
                new JObject { ["stop_id"] = "stop-1", ["reason"] = "stt_finalization_pending" })));
            Assert.IsFalse(stop.IsCompleted, "the server answers again once the earlier capture is final");

            Assert.IsTrue(tracker.Receive(Answer("force-user-stopped-speaking", "participant-a", "success",
                new JObject { ["stop_id"] = "stop-1" })));
            Assert.AreEqual(ServerCommandStatus.Succeeded, stop.Result.Status);
        }

        [Test]
        public void Track_OnADisposedTracker_IsReportedUnansweredAtOnce()
        {
            var tracker = new ServerCommandTracker(NeverElapses);
            tracker.Dispose();

            Task<ServerCommandResult> pending = tracker.Track("update-template-keys", "participant-a", "char-a", null);

            Assert.IsTrue(pending.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Unanswered, pending.Result.Status);
        }

        [Test]
        public void Dispose_ReportsWaitingCommandsUnanswered()
        {
            var tracker = new ServerCommandTracker(NeverElapses);
            Task<ServerCommandResult> pending = tracker.Track("update-template-keys", "participant-a", "char-a", null);

            tracker.Dispose();

            Assert.AreEqual(ServerCommandStatus.Unanswered, pending.Result.Status);
        }

        [Test]
        public void UnsentStatus_TellsAHeldOrRefusedSendFromOneWaitingForItsAnswer()
        {
            var waiting = new TaskCompletionSource<ServerCommandResult>();

            Assert.IsNull(ServerCommandResult.UnsentStatus(ConvaiOperationFor(waiting.Task)));
            Assert.AreEqual(ServerCommandStatus.NotTarget, ServerCommandResult.UnsentStatus(ConvaiOperationFor(
                Task.FromResult(new ServerCommandResult("trigger-message", ServerCommandStatus.NotTarget)))));
            Assert.IsNull(ServerCommandResult.UnsentStatus(ConvaiOperationFor(
                Task.FromResult(new ServerCommandResult("trigger-message", ServerCommandStatus.Succeeded)))));
            Assert.AreEqual(ServerCommandStatus.NotConnected, ServerCommandResult.UnsentStatus(null));
        }

        [Test]
        public void AnswerFields_AreTypedAndNullWhenTheServerLeavesThemOut()
        {
            ServerCommandResultReceived full = Answer("player-speech-start", "participant-a", "success", new JObject
            {
                ["command_id"] = "press-1", ["generation"] = 3, ["membership_id"] = "membership-a",
                ["code"] = "no_target", ["stop_id"] = "release-1", ["muted"] = false,
                ["update_id"] = "update-1", ["trigger_name"] = "door", ["downgraded"] = true,
                ["downgrade_reason"] = "bot_busy", ["requested_run_llm"] = "auto"
            });
            ServerCommandResultReceived empty = Answer("trigger-message", "participant-a", "success", null);

            Assert.AreEqual("press-1", full.CommandId);
            Assert.AreEqual(3, full.Generation);
            Assert.AreEqual("membership-a", full.MembershipId);
            Assert.AreEqual("no_target", full.Code);
            Assert.AreEqual("release-1", full.StopId);
            Assert.AreEqual(false, full.Muted);
            Assert.AreEqual("update-1", full.UpdateId);
            Assert.AreEqual("door", full.TriggerName);
            Assert.AreEqual(true, full.Downgraded);
            Assert.AreEqual("bot_busy", full.DowngradeReason);
            Assert.AreEqual("auto", full.RequestedRunLlm);
            Assert.IsNull(empty.CommandId);
            Assert.IsNull(empty.Generation);
            Assert.IsNull(empty.Muted);
            Assert.IsNull(empty.TriggerName);
            Assert.IsNull(empty.Downgraded);
            Assert.IsNull(empty.RequestedRunLlm);
        }

        private static Convai.Runtime.Core.Async.IConvaiOperation<ServerCommandResult> ConvaiOperationFor(
            Task<ServerCommandResult> task) =>
            Convai.Runtime.Core.Async.ConvaiOperation<ServerCommandResult>.FromTask(task);

        private static readonly Func<int, CancellationToken, Task> NeverElapses =
            (milliseconds, cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

        private static Func<int, CancellationToken, Task> Tick(Queue<TaskCompletionSource<bool>> ticks) =>
            (milliseconds, cancellationToken) =>
            {
                var tick = new TaskCompletionSource<bool>();
                ticks.Enqueue(tick);
                return tick.Task;
            };

        private static ServerCommandResultReceived Answer(string commandType, string participantId, string status,
            JObject extras = null) =>
            ServerCommandResultReceived.Create(commandType, status, string.Empty, extras ?? new JObject(),
                string.Empty, participantId);

        private static async Task Until(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Yield();
            Assert.That(condition(), Is.True);
        }
    }
}
