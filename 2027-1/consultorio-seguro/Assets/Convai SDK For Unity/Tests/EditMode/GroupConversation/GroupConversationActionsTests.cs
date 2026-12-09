using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Protocol.Messages;
using Convai.Shared.Actions;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     A member's action batches in a group conversation (contract §2.6, U-4): the feedback relay reports each as
    ///     one activity, started once it has run a moment and always finished, with its status, fact, answer and
    ///     delivery.
    /// </summary>
    public class GroupConversationActionsTests
    {
        private const string RoomId = "room-1";

        private readonly List<GameObject> _spawned = new();
        private readonly List<(int Milliseconds, Action Fire)> _timers = new();
        private RecordingGroupSender _sender;
        private GroupConversationSession _session;
        private ActiveRoomScope _room;
        private ConvaiCharacter _ryan;
        private ConvaiActionDispatcher _dispatcher;
        private ConvaiActionFeedbackRelay _relay;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("GroupActionsTests_Ryan");
            _spawned.Add(go);
            _ryan = go.AddComponent<ConvaiCharacter>();
            _ryan.Configure("char-ryan", "Ryan");
            _dispatcher = go.AddComponent<ConvaiActionDispatcher>();
            _relay = go.AddComponent<ConvaiActionFeedbackRelay>();
            _relay.Delay = (milliseconds, _) =>
            {
                var elapsed = new TaskCompletionSource<bool>();
                _timers.Add((milliseconds, () => elapsed.TrySetResult(true)));
                return elapsed.Task;
            };

            _sender = new RecordingGroupSender();
            _session = new GroupConversationSession(RoomId, new[] { new GroupMember("m-ryan", "char-ryan", _ryan) },
                _sender, new RecordingGroupAudio(), new EventHub(new ImmediateUnityScheduler()));
            _room = new ActiveRoomScope();
            _room.SetGroupConversationSession(_session);
        }

        [TearDown]
        public void TearDown()
        {
            _room.Dispose();
            _session.Dispose();
            foreach (GameObject go in _spawned)
                if (go != null) Object.DestroyImmediate(go);
            _spawned.Clear();
            // NUnit reuses one fixture instance for every test, so timers left by one test would fire in the next.
            _timers.Clear();
        }

        [Test]
        public void LongBatch_AnnouncesItsActivity_ThenFinishesItUnderTheSameId()
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            ConvaiActionInvocation inspect = Step("Inspect", "Valve 2", stepIndex: 1);

            _dispatcher.OnStepStarted.Invoke(walk);
            Assert.That(_sender.Messages, Is.Empty, "nothing is announced before the batch has run a moment");
            Assert.AreEqual(ConvaiActionFeedbackRelay.ActivityStartedDelayMs, _timers.Single().Milliseconds);

            _timers.Single().Fire();
            Complete(walk, ConvaiActionExecutionResult.Succeeded());
            _dispatcher.OnStepStarted.Invoke(inspect);
            Complete(inspect, ConvaiActionExecutionResult.Succeeded());
            EndBatch(ConvaiActionBatchEndReason.Completed);

            Assert.AreEqual(1, _timers.Count, "only the batch's first step opens an activity");
            Assert.That(_sender.Types, Is.EqualTo(new[] { "character-event", "character-event" }));
            JObject started = DataOf(_sender.Messages[0]);
            string activityId = started.Value<string>("activity_id");
            Assert.That(Guid.TryParse(activityId, out _), Is.True);
            AssertData(_sender.Messages[0], new JObject
            {
                ["room_session_id"] = RoomId, ["membership_id"] = "m-ryan", ["kind"] = "activity-started",
                ["activity_id"] = activityId, ["description"] = "walking to Valve 2"
            });
            AssertData(_sender.Messages[1], new JObject
            {
                ["room_session_id"] = RoomId, ["membership_id"] = "m-ryan", ["kind"] = "activity-finished",
                ["activity_id"] = activityId, ["status"] = "succeeded",
                ["fact"] = "You completed: Walk To (Valve 2), Inspect (Valve 2).", ["delivery"] = "remember"
            });
        }

        [Test]
        public void InstantBatch_SendsOnlyItsFinish()
        {
            ConvaiActionInvocation nod = Step("Nod");

            _dispatcher.OnStepStarted.Invoke(nod);
            Complete(nod, ConvaiActionExecutionResult.Succeeded());
            EndBatch(ConvaiActionBatchEndReason.Completed);
            _timers.Single().Fire();

            Assert.AreEqual("activity-finished", DataOf(_sender.Messages.Single()).Value<string>("kind"),
                "a batch over before the delay is reported only when it finishes");
        }

        [TestCase(false, "succeeded", ConvaiActionExecutionStatus.Succeeded, ConvaiActionExecutionStatus.Succeeded)]
        [TestCase(true, "failed", ConvaiActionExecutionStatus.Failed)]
        [TestCase(true, "failed", ConvaiActionExecutionStatus.TimedOut)]
        [TestCase(false, "failed", ConvaiActionExecutionStatus.Unhandled)]
        [TestCase(true, "cancelled", ConvaiActionExecutionStatus.Canceled)]
        [TestCase(true, "partial", ConvaiActionExecutionStatus.Succeeded, ConvaiActionExecutionStatus.Failed)]
        [TestCase(true, "partial", ConvaiActionExecutionStatus.Succeeded, ConvaiActionExecutionStatus.Canceled)]
        [TestCase(false, "partial", ConvaiActionExecutionStatus.Succeeded, ConvaiActionExecutionStatus.Failed)]
        [TestCase(false, "partial", ConvaiActionExecutionStatus.Succeeded, ConvaiActionExecutionStatus.Unhandled)]
        public void FinishedStatus_FollowsHowTheBatchEnded(bool aborted, string expected,
            params ConvaiActionExecutionStatus[] steps)
        {
            for (int i = 0; i < steps.Length; i++)
            {
                ConvaiActionInvocation step = Step("Walk To", "Valve 2", stepIndex: i);
                _dispatcher.OnStepStarted.Invoke(step);
                Complete(step, Result(steps[i]));
            }

            EndBatch(aborted ? ConvaiActionBatchEndReason.Aborted : ConvaiActionBatchEndReason.Completed);

            Assert.AreEqual(expected, DataOf(_sender.Messages.Single()).Value<string>("status"));
        }

        [TestCase(ConvaiActionAnswerDelivery.RememberOnly, ConvaiActionFeedbackMode.NarrateInCharacter, "remember")]
        [TestCase(ConvaiActionAnswerDelivery.MentionIfRelevant, ConvaiActionFeedbackMode.SilentContext, "mention")]
        [TestCase(ConvaiActionAnswerDelivery.TellThePlayer, ConvaiActionFeedbackMode.Off, "tell")]
        [TestCase(ConvaiActionAnswerDelivery.UseCharacterSetting, ConvaiActionFeedbackMode.SilentContext, "remember")]
        [TestCase(ConvaiActionAnswerDelivery.UseCharacterSetting, ConvaiActionFeedbackMode.Off, "remember")]
        [TestCase(ConvaiActionAnswerDelivery.UseCharacterSetting, ConvaiActionFeedbackMode.NarrateInCharacter, "tell")]
        [TestCase(ConvaiActionAnswerDelivery.UseCharacterSetting, ConvaiActionFeedbackMode.ScriptedSpeech, "tell")]
        public void FinishedDelivery_IsTheActionsOwnSetting_OrElseTheRelayMode(
            ConvaiActionAnswerDelivery answerDelivery, ConvaiActionFeedbackMode relayMode, string expected)
        {
            _relay.SuccessFeedbackMode = relayMode;
            ConvaiActionInvocation read = Step("Read Gauge", "Valve 2", answerDelivery: answerDelivery);

            _dispatcher.OnStepStarted.Invoke(read);
            Complete(read, ConvaiActionExecutionResult.Answered("140 psi"));
            EndBatch(ConvaiActionBatchEndReason.Completed);

            Assert.AreEqual(expected, DataOf(_sender.Messages.Single()).Value<string>("delivery"));
        }

        [Test]
        public void FeedbackModeOff_StillFinishesTheActivity_ButComposesNothing()
        {
            _relay.SuccessFeedbackMode = ConvaiActionFeedbackMode.Off;
            _relay.FailureFeedbackMode = ConvaiActionFeedbackMode.Off;
            var composed = new List<string>();
            _relay.OnFeedbackComposed += (fact, _) => composed.Add(fact);
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");

            _dispatcher.OnStepStarted.Invoke(walk);
            _timers.Single().Fire();
            Complete(walk, ConvaiActionExecutionResult.Succeeded());
            EndBatch(ConvaiActionBatchEndReason.Completed);

            JObject finished = DataOf(_sender.Messages.Last());
            Assert.AreEqual("activity-finished", finished.Value<string>("kind"),
                "busy clears on the server only when the activity finishes");
            Assert.AreEqual("remember", finished.Value<string>("delivery"));
            Assert.That(composed, Is.Empty);
        }

        [Test]
        public void AnsweredStep_CarriesItsAnswer()
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            ConvaiActionInvocation read = Step("Read Gauge", "Valve 2", stepIndex: 1,
                answerDelivery: ConvaiActionAnswerDelivery.TellThePlayer);

            _dispatcher.OnStepStarted.Invoke(walk);
            Complete(walk, ConvaiActionExecutionResult.Succeeded());
            _dispatcher.OnStepStarted.Invoke(read);
            Complete(read, ConvaiActionExecutionResult.Answered("140 psi"));
            EndBatch(ConvaiActionBatchEndReason.Completed);

            JObject finished = DataOf(_sender.Messages.Single());
            Assert.AreEqual("140 psi", finished.Value<string>("answer"));
            Assert.AreEqual("tell", finished.Value<string>("delivery"));
            StringAssert.StartsWith("You completed: Walk To (Valve 2).", finished.Value<string>("fact"));
        }

        [TestCase(ConvaiActionExecutionStatus.Succeeded, "partial")]
        [TestCase(ConvaiActionExecutionStatus.Canceled, "cancelled")]
        public void BatchThatNeverEnded_IsFinishedWhenTheNextOneStarts(ConvaiActionExecutionStatus walked,
            string expected)
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);
            Complete(walk, Result(walked));

            _dispatcher.OnStepStarted.Invoke(Step("Return To Start"));

            JObject finished = DataOf(_sender.Messages.Single());
            Assert.AreEqual("activity-finished", finished.Value<string>("kind"));
            Assert.AreEqual(expected, finished.Value<string>("status"));
            Assert.AreEqual(2, _timers.Count, "the next batch opens its own activity");
        }

        [Test]
        public void DisablingTheRelayMidBatch_FinishesItsActivity()
        {
            _dispatcher.OnStepStarted.Invoke(Step("Walk To", "Valve 2"));

            _relay.enabled = false;
            _timers.Single().Fire();

            JObject finished = DataOf(_sender.Messages.Single());
            Assert.AreEqual("activity-finished", finished.Value<string>("kind"),
                "the batch's own end event comes after the relay stopped listening");
            Assert.AreEqual("cancelled", finished.Value<string>("status"));
        }

        [TestCase(true, "partial")]
        [TestCase(false, "cancelled")]
        public void BatchEndedWithoutReport_FinishesItsActivity(bool walked, string expected)
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);
            if (walked) Complete(walk, ConvaiActionExecutionResult.Succeeded());

            EndBatch(ConvaiActionBatchEndReason.EndedWithoutReport);

            JObject finished = DataOf(_sender.Messages.Single());
            Assert.AreEqual("activity-finished", finished.Value<string>("kind"),
                "a batch cancelled between its steps must not leave the member busy");
            Assert.AreEqual(expected, finished.Value<string>("status"));
        }

        [Test]
        public void BatchEndedWithoutReport_BeforeItsFirstStep_SendsNothingMore()
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);
            Complete(walk, ConvaiActionExecutionResult.Canceled());
            EndBatch(ConvaiActionBatchEndReason.Aborted);

            // The next batch is cancelled in its speech gate, before any step opens an activity.
            EndBatch(ConvaiActionBatchEndReason.EndedWithoutReport);

            Assert.AreEqual("cancelled", DataOf(_sender.Messages.Single()).Value<string>("status"));
        }

        [Test]
        public void FinishedThatFailsToSend_IsSentOnceMore()
        {
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);
            _timers.Single().Fire();
            Complete(walk, ConvaiActionExecutionResult.Succeeded());
            _sender.FailuresLeft = 2;

            EndBatch(ConvaiActionBatchEndReason.Completed);
            Assert.AreEqual(ConvaiActionFeedbackRelay.FinishedResendDelayMs, _timers.Last().Milliseconds);
            _timers.Last().Fire();

            Assert.That(_sender.Types, Is.EqualTo(new[] { "character-event", "character-event", "character-event" }));
            AssertData(_sender.Messages[2], DataOf(_sender.Messages[1]));
            Assert.AreEqual(_sender.Messages[1].Id, _sender.Messages[2].Id,
                "retrying reuses the envelope id, so the server applies the finish once");
            Assert.AreEqual("activity-finished", DataOf(_sender.Messages[2]).Value<string>("kind"));
            Assert.AreEqual(2, _timers.Count, "a finish that fails again is not sent a third time");
        }

        [Test]
        public void FailedFinish_DoesNotRetryAfterANewerActivityStartedOrFinished()
        {
            ConvaiActionInvocation first = Step("Nod");
            _dispatcher.OnStepStarted.Invoke(first);
            Complete(first, ConvaiActionExecutionResult.Succeeded());
            _sender.FailuresLeft = 1;
            EndBatch(ConvaiActionBatchEndReason.Completed);
            Action retry = _timers.Last().Fire;

            ConvaiActionInvocation next = Step("Wave");
            _dispatcher.OnStepStarted.Invoke(next);
            retry();
            Assert.That(_sender.Messages, Has.Count.EqualTo(1), "an old finish cannot clear the new activity");
            Complete(next, ConvaiActionExecutionResult.Succeeded());
            EndBatch(ConvaiActionBatchEndReason.Completed);
            retry();
            Assert.That(_sender.Messages, Has.Count.EqualTo(2), "finishing the new activity does not revive the old retry");
        }

        [Test]
        public void StartedThatFailsToSend_IsNotSentAgain()
        {
            _sender.FailuresLeft = 1;
            _dispatcher.OnStepStarted.Invoke(Step("Walk To", "Valve 2"));

            _timers.Single().Fire();

            Assert.AreEqual(1, _timers.Count, "the activity's finish still clears the busy state");
        }

        [Test]
        public void FinishedThatFailsToSend_IsDroppedOnceTheGroupConversationEnded()
        {
            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                ConvaiActionInvocation nod = Step("Nod");
                _dispatcher.OnStepStarted.Invoke(nod);
                Complete(nod, ConvaiActionExecutionResult.Succeeded());
                _sender.FailuresLeft = 1;
                EndBatch(ConvaiActionBatchEndReason.Completed);

                Assert.AreEqual(ConvaiActionFeedbackRelay.FinishedResendDelayMs, _timers.Last().Milliseconds);
                _room.SetGroupConversationSession(null);
                _timers.Last().Fire();

                Assert.AreEqual(1, _sender.Messages.Count);
                string[] warnings = sink.Entries
                    .Where(entry => entry.Level == LogLevel.Warning && entry.Category == LogCategory.Actions &&
                                    entry.Message.StartsWith("[ConvaiActionFeedbackRelay]", StringComparison.Ordinal))
                    .Select(entry => entry.Message).ToArray();
                Assert.That(warnings.Any(message => message.Contains(nameof(InvalidOperationException))), Is.True,
                    "The initial send failure must reach the sink so the warning check is not vacuous.");
                Assert.That(warnings.Any(message => message.Contains(nameof(ObjectDisposedException))), Is.False,
                    "The relay must drop the retry before it tries sending through the disposed session.");
            }
            finally
            {
                ConvaiLogger.UnregisterSink(sink);
            }
        }

        [Test]
        public void BatchThatOutlivesTheGroupConversation_ReportsAsItWouldOutsideOne()
        {
            var composed = new List<string>();
            _relay.OnFeedbackComposed += (fact, _) => composed.Add(fact);
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);

            _room.SetGroupConversationSession(null);
            Complete(walk, ConvaiActionExecutionResult.Succeeded());
            EndBatch(ConvaiActionBatchEndReason.Completed);

            Assert.That(_sender.Messages, Is.Empty);
            Assert.That(composed, Is.EqualTo(new[] { "You completed: Walk To (Valve 2)." }),
                "the fact of a batch that ended after the group conversation is delivered, not dropped");
        }

        [Test]
        public void BargeInAfterTheGroupConversationEnded_ReportsOnlyTheInterruption()
        {
            var composed = new List<string>();
            _relay.OnFeedbackComposed += (fact, _) => composed.Add(fact);
            ConvaiActionInvocation walk = Step("Walk To", "Valve 2");
            _dispatcher.OnStepStarted.Invoke(walk);

            _room.SetGroupConversationSession(null);
            Raise(_dispatcher, nameof(ConvaiActionDispatcher.OnCancelledByUserSpeech), "Walk To");
            Complete(walk, ConvaiActionExecutionResult.Canceled());
            EndBatch(ConvaiActionBatchEndReason.Aborted);

            Assert.That(composed, Is.EqualTo(new[] { "You stopped Walk To because the player spoke." }));
        }

        [Test]
        public void DroppedCommand_FinishesAsFailedWithoutAStart_UnlessItsFeedbackIsOff()
        {
            InvokeDropped();
            Assert.That(_sender.Messages, Is.Empty, "dropped-command feedback is off by default");

            _relay.DroppedCommandFeedbackMode = ConvaiActionFeedbackMode.SilentContext;
            InvokeDropped();

            JObject finished = DataOf(_sender.Messages.Single());
            Assert.AreEqual("activity-finished", finished.Value<string>("kind"));
            Assert.AreEqual("failed", finished.Value<string>("status"));
            Assert.AreEqual("remember", finished.Value<string>("delivery"));
            Assert.AreEqual("You were unable to Open Hatch: there is no hatch you can act on.",
                finished.Value<string>("fact"));
            Assert.That(_timers, Is.Empty);
        }

        [TestCase("Walk To", "Valve 2", "walking to Valve 2")]
        [TestCase("Return To Start", null, "returning to their post")]
        [TestCase("Follow The Player", null, "following the player")]
        [TestCase("Lead Player", "Control Room", "leading the player to Control Room")]
        [TestCase("Inspect", "Pressure Valve 2", "inspecting Pressure Valve 2")]
        [TestCase("Wave", null, "waving")]
        [TestCase("Scan Environment", null, "scanning environment")]
        [TestCase("Open Hatch", null, "opening hatch")]
        [TestCase("See", "Ryan", "seeing Ryan")]
        public void ActivityPhrase_IsPresentProgressive(string action, string target, string expected) =>
            Assert.AreEqual(expected, ActivityPhrase.For(action, target));

        private ConvaiActionInvocation Step(string action, string target = null, int stepIndex = 0,
            ConvaiActionAnswerDelivery answerDelivery = ConvaiActionAnswerDelivery.UseCharacterSetting)
        {
            var definition = new ConvaiActionDefinition { ActionName = action, AnswerDelivery = answerDelivery };
            ConvaiResolvedActionTarget resolved = target == null
                ? null
                : ConvaiResolvedActionTarget.FromObject(new ConvaiActionObjectDefinition { Name = target });
            return new ConvaiActionInvocation(new ConvaiActionCommand(action, target), definition, resolved, _ryan, 0,
                stepIndex);
        }

        private void Complete(ConvaiActionInvocation step, ConvaiActionExecutionResult result) =>
            _dispatcher.OnStepCompleted.Invoke(new ConvaiActionStepReport(step, result, false, string.Empty));

        private static ConvaiActionExecutionResult Result(ConvaiActionExecutionStatus status) => status switch
        {
            ConvaiActionExecutionStatus.Succeeded => ConvaiActionExecutionResult.Succeeded(),
            ConvaiActionExecutionStatus.TimedOut => ConvaiActionExecutionResult.TimedOut(),
            ConvaiActionExecutionStatus.Canceled => ConvaiActionExecutionResult.Canceled(),
            ConvaiActionExecutionStatus.Unhandled => ConvaiActionExecutionResult.Unhandled(),
            _ => ConvaiActionExecutionResult.Failed("stuck")
        };

        // The relay hears of drops only in Play Mode, so the diagnostic is handed to it directly.
        private void InvokeDropped()
        {
            var drops = new ConvaiActionDropCollector(true);
            drops.Add(new ConvaiActionDropReport(ConvaiActionDropReason.UnknownOrUnexecutableAction, "Open Hatch",
                "hatch", string.Empty, "No action named 'Open Hatch'."));
            MethodInfo handler = typeof(ConvaiActionFeedbackRelay).GetMethod("HandleCommandsDropped",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(handler);
            handler.Invoke(_relay,
                new object[] { ConvaiActionResponseFilterDiagnostic.Create("char-ryan", string.Empty, 0, drops) });
        }

        private void EndBatch(ConvaiActionBatchEndReason reason) =>
            Raise(_dispatcher, nameof(ConvaiActionDispatcher.BatchEnded), reason);

        // An event is raised only by its own type, so the test reads its backing delegate.
        private static void Raise(object target, string eventName, params object[] args)
        {
            FieldInfo field = target.GetType().GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected event {eventName} on {target.GetType().Name}");
            ((Delegate)field.GetValue(target))?.DynamicInvoke(args);
        }

        private static JObject DataOf(RTVISendMessageBase message) =>
            (JObject)JObject.Parse(JsonConvert.SerializeObject(message))["data"];

        private static void AssertData(RTVISendMessageBase message, JObject expected)
        {
            JObject actual = DataOf(message);
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"{message.Type} was {actual.ToString(Formatting.None)}, expected {expected.ToString(Formatting.None)}");
        }
    }
}
