using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.Logging;
using Convai.Modules.BodyAnimation;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Core.Layers;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Runtime.Components;
using Convai.Runtime.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyAnimation
{
    /// <summary>
    ///     Coverage for the by-name action request record behind the Live tab's "Last Action
    ///     Request" card and the warnings for actions that never become visible: an action name the
    ///     set does not have, and an action accepted at zero strength.
    /// </summary>
    /// <remarks>
    ///     <c>BuildRuntime</c> is a no-op outside Play Mode, so the controller tests fake the
    ///     "runtime built" state through the same private fields <c>BodyAnimationLifecycleTests</c>
    ///     uses.
    /// </remarks>
    public sealed class BodyAnimationActionRequestTests
    {
        private readonly List<Object> _cleanup = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _cleanup.Count - 1; i >= 0; i--)
                if (_cleanup[i] != null) Object.DestroyImmediate(_cleanup[i]);
            _cleanup.Clear();
        }

        // ------------------------------------------------------------------ request log

        [Test]
        public void Log_Record_AssignsIncreasingSequences_AndKeepsCountingAfterClear()
        {
            var log = new BodyAnimationActionRequestLog();

            BodyAnimationActionRequest first = log.Record("wave", BodyAnimationActionRequestOutcome.NotInAnimationSet);
            BodyAnimationActionRequest second = log.Record("bow", BodyAnimationActionRequestOutcome.Deferred);
            log.Clear();
            BodyAnimationActionRequest third = log.Record("nod", BodyAnimationActionRequestOutcome.Deferred);

            Assert.Greater(second.Sequence, first.Sequence);
            Assert.Greater(third.Sequence, second.Sequence,
                "A request recorded after a clear must never reuse a sequence a consumer may have cached.");
            Assert.AreEqual("nod", log.Last.RequestedName);
        }

        [Test]
        public void Log_Clear_ForgetsTheLastRequest()
        {
            var log = new BodyAnimationActionRequestLog();
            log.Record("wave", BodyAnimationActionRequestOutcome.NotInAnimationSet);

            log.Clear();

            Assert.AreEqual(BodyAnimationActionRequestOutcome.None, log.Last.Outcome);
            Assert.AreEqual(0, log.Last.Sequence);
        }

        [Test]
        public void Log_ShouldReportInvisible_OncePerAction_UntilCleared()
        {
            var log = new BodyAnimationActionRequestLog();
            BodyAnimationActionRequest invisible =
                log.Record("wave", BodyAnimationActionRequestOutcome.Accepted, "Wave", 0f);

            Assert.IsTrue(log.ShouldReportInvisible(in invisible));
            Assert.IsFalse(log.ShouldReportInvisible(in invisible), "The warning is once per action, not per request.");

            log.Clear();
            Assert.IsTrue(log.ShouldReportInvisible(in invisible), "A rebuilt runtime reports it again.");
        }

        [Test]
        public void Log_ShouldReportInvisible_IsFalseForVisibleOrRejectedRequests()
        {
            var log = new BodyAnimationActionRequestLog();
            BodyAnimationActionRequest visible =
                log.Record("wave", BodyAnimationActionRequestOutcome.Accepted, "Wave", 0.6f);
            BodyAnimationActionRequest rejected =
                log.Record("wave", BodyAnimationActionRequestOutcome.NotInAnimationSet);

            Assert.IsFalse(log.ShouldReportInvisible(in visible));
            Assert.IsFalse(log.ShouldReportInvisible(in rejected),
                "Only an accepted request can play invisibly; a rejected one never played at all.");
        }

        // ------------------------------------------------------------------ peak strength

        [Test]
        public void ResolvePeakStrength_IsActionStrengthTimesTargetWeightTimesMultiplier()
        {
            ConvaiBodyAnimationConfig config = CreateConfig(actionStrength: 0.5f);
            ActionEntry entry = CreateAction("wave");
            entry.SetTargetWeight(0.8f);

            Assert.AreEqual(0.5f * 0.8f * 1.5f, ActionLayer.ResolvePeakStrength(config, entry, 1.5f), 1e-6f);
        }

        [Test]
        public void ResolvePeakStrength_TreatsAnUnsetMultiplierAsOne()
        {
            ConvaiBodyAnimationConfig config = CreateConfig(actionStrength: 1f);
            ActionEntry entry = CreateAction("wave");

            Assert.AreEqual(1f, ActionLayer.ResolvePeakStrength(config, entry, 0f), 1e-6f,
                "ActionPlayOptions.WeightMultiplier defaults to 0, which must mean 'not set'.");
            Assert.AreEqual(1f, ActionLayer.ResolvePeakStrength(config, entry, -2f), 1e-6f);
        }

        [Test]
        public void ResolvePeakStrength_IsZeroWhenActionStrengthIsZero()
        {
            ConvaiBodyAnimationConfig config = CreateConfig(actionStrength: 0f);

            Assert.AreEqual(0f, ActionLayer.ResolvePeakStrength(config, CreateAction("wave"), 1f));
        }

        // ------------------------------------------------------------------ set names

        [Test]
        public void DescribeActionNames_ListsPlayableActionsInOrder_AndSummarizesTheRest()
        {
            ConvaiBodyAnimationSet set = CreateSet(
                CreateAction("Wave"), CreateAction("Bow"), CreateAction("Shrug"), CreateAction("Nod"));

            Assert.AreEqual("Wave, Bow and 2 more", set.DescribeActionNames(2));
            Assert.AreEqual("Wave, Bow, Shrug, Nod", set.DescribeActionNames(8));
        }

        [Test]
        public void DescribeActionNames_SkipsActionsTheLookupCannotResolve()
        {
            var noClip = new ActionEntry();
            noClip.Initialize("Ghost", null, ActionMaskMode.UpperBody);
            ConvaiBodyAnimationSet set = CreateSet(noClip, CreateAction("Wave"));

            Assert.AreEqual("Wave", set.DescribeActionNames(8));
        }

        [Test]
        public void DescribeActionNames_ReportsNoneForASetWithoutActions()
        {
            Assert.AreEqual("(none)", CreateSet().DescribeActionNames(8));
        }

        // ------------------------------------------------------------------ controller

        [Test]
        public void PlayAction_BeforeBuild_IsRecordedAsDeferred()
        {
            ConvaiBodyAnimationController controller = CreateController();

            controller.PlayAction("wave");

            Assert.AreEqual(BodyAnimationActionRequestOutcome.Deferred, controller.LastActionRequest.Outcome);
            Assert.AreEqual("wave", controller.LastActionRequest.RequestedName);
        }

        [Test]
        public void PlayAction_NameNotInSet_IsRecorded_AndTheWarningListsTheSetsActions()
        {
            ConvaiBodyAnimationController controller = CreateController();
            SetField(controller, "profile", CreateProfile(CreateSet(CreateAction("Wave"), CreateAction("Bow"))));
            var trace = new ModuleTrace("ActionRequestTest", LogCategory.Animation) { Verbosity = TraceVerbosity.Off };
            FakeBuiltForActions(controller, trace);
            try
            {
                BodyAnimationActionHandle handle = controller.PlayAction("Gesture");

                Assert.IsTrue(handle.Failed);
                Assert.AreEqual(BodyAnimationActionRequestOutcome.NotInAnimationSet, controller.LastActionRequest.Outcome);
                StringAssert.Contains("Actions in the set: Wave, Bow", LastTraceMessage(trace),
                    "The warning must say what the set does have, or the user is left guessing.");
            }
            finally
            {
                ClearFakedBuildState(controller);
            }
        }

        [Test]
        public void PlayAction_WithNoAnimationSet_IsRecordedAsNoAnimationSet()
        {
            ConvaiBodyAnimationController controller = CreateController();
            FakeBuiltForActions(controller, new ModuleTrace("ActionRequestTest", LogCategory.Animation));
            try
            {
                controller.PlayAction("wave");

                Assert.AreEqual(BodyAnimationActionRequestOutcome.NoAnimationSet, controller.LastActionRequest.Outcome);
            }
            finally
            {
                ClearFakedBuildState(controller);
            }
        }

        [Test]
        public void PlayActionAt_WithoutAnAnchor_IsRecordedAsMissingAnchor()
        {
            ConvaiBodyAnimationController controller = CreateController();

            controller.PlayActionAt(null, "wave");

            Assert.AreEqual(BodyAnimationActionRequestOutcome.MissingAnchor, controller.LastActionRequest.Outcome);
        }

        [Test]
        public void PlayActionAt_BeforeBuild_IsRecordedAsDeferred()
        {
            ConvaiBodyAnimationController controller = CreateController();
            var anchor = new GameObject("BodyAnimationActionRequestTestAnchor");
            _cleanup.Add(anchor);

            controller.PlayActionAt(anchor.transform, "wave");

            Assert.AreEqual(BodyAnimationActionRequestOutcome.Deferred, controller.LastActionRequest.Outcome);
        }

        [Test]
        public void PlayActionAt_WithoutLocomotion_IsRecordedAsNoLocomotion()
        {
            ConvaiBodyAnimationController controller = CreateController();
            var anchor = new GameObject("BodyAnimationActionRequestTestAnchor");
            _cleanup.Add(anchor);
            FakeBuiltForActions(controller, CreateQuietTrace());
            SetField(controller, "_locomotionLayer", new LocomotionLayer());
            try
            {
                controller.PlayActionAt(anchor.transform, "wave");

                Assert.AreEqual(BodyAnimationActionRequestOutcome.NoLocomotion, controller.LastActionRequest.Outcome);
            }
            finally
            {
                SetField(controller, "_locomotionLayer", null);
                ClearFakedBuildState(controller);
            }
        }

        [Test]
        public void DeferredRequest_ThatExpires_IsRecordedAsExpired()
        {
            ConvaiBodyAnimationController controller = CreateController();
            controller.PlayAction("wave");
            SetField(controller, "_deferredQueuedAt", float.NegativeInfinity);
            FakeBuiltForActions(controller, CreateQuietTrace());
            try
            {
                typeof(ConvaiBodyAnimationController)
                    .GetMethod("ReplayDeferredRequestIfAny", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(controller, null);

                Assert.AreEqual(BodyAnimationActionRequestOutcome.Expired, controller.LastActionRequest.Outcome,
                    "A request the graph never picked up must not keep saying it is queued.");
                Assert.AreEqual("wave", controller.LastActionRequest.RequestedName);
            }
            finally
            {
                ClearFakedBuildState(controller);
            }
        }

        // ------------------------------------------------------------------ tracker

        [Test]
        public void AcceptedAtZeroActionStrength_IsRecordedAsInvisible_AndWarnsOnceNamingActionStrength()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ConvaiBodyAnimationConfig config = CreateConfig(actionStrength: 0f);
            ActionEntry wave = CreateAction("Wave");
            ModuleTrace trace = CreateQuietTrace();

            tracker.RecordAccepted(trace, "PlayAction", "wave", wave, config, null, 0f);
            int entriesAfterFirst = TraceCount(trace);
            tracker.RecordAccepted(trace, "PlayAction", "wave", wave, config, null, 0f);

            BodyAnimationActionRequest request = tracker.Last;
            Assert.AreEqual(BodyAnimationActionRequestOutcome.Accepted, request.Outcome);
            Assert.AreEqual("Wave", request.ActionName);
            Assert.IsTrue(request.PlaysInvisibly);
            StringAssert.Contains("Action Strength is", LastTraceMessage(trace),
                "The warning must name the setting that hides the action.");
            Assert.AreEqual(entriesAfterFirst, TraceCount(trace),
                "Repeating the same invisible action must not repeat the warning.");
        }

        [Test]
        public void AcceptedAtZeroTargetWeight_WarningNamesTheEntrysTargetWeight()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ActionEntry wave = CreateAction("Wave");
            wave.SetTargetWeight(0f);
            ModuleTrace trace = CreateQuietTrace();

            tracker.RecordAccepted(trace, "PlayAction", "wave", wave, CreateConfig(actionStrength: 1f), CreateSet(wave), 0f);

            StringAssert.Contains("Target Weight is", LastTraceMessage(trace),
                "The warning must name the setting that hides the action.");
            StringAssert.Contains("Test Set", LastTraceMessage(trace), "The warning must name the set to edit.");
        }

        [Test]
        public void AcceptedAtFullStrength_IsVisible_AndDoesNotWarn()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ModuleTrace trace = CreateQuietTrace();

            tracker.RecordAccepted(trace, "PlayAction", "wave", CreateAction("Wave"), CreateConfig(actionStrength: 1f), null, 0f);

            Assert.IsFalse(tracker.Last.PlaysInvisibly);
            Assert.AreEqual(1f, tracker.Last.PeakStrength, 1e-6f);
            Assert.AreEqual(0, TraceCount(trace));
        }

        [Test]
        public void RecordPlayed_WithoutAHandle_IsRecordedAsBlockedByTheActiveAction_WithoutWarning()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ModuleTrace trace = CreateQuietTrace();

            tracker.RecordPlayed(trace, "PlayAction", "wave", CreateAction("Wave"), null, "Bow",
                CreateConfig(actionStrength: 0f), null, 0f);

            Assert.AreEqual(BodyAnimationActionRequestOutcome.BlockedByActiveAction, tracker.Last.Outcome);
            Assert.AreEqual("Bow", tracker.Last.ActionName, "A blocked request names the action that blocked it.");
            Assert.AreEqual(0, TraceCount(trace), "A refused action never played, so it cannot play invisibly.");
        }

        [Test]
        public void AcceptedWithABlendCurveEndingAtZero_IsInvisible_AndTheWarningNamesBlendEasing()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ConvaiBodyAnimationConfig config = CreateConfig(actionStrength: 1f);
            SetBlendCurve(config, AnimationCurve.Linear(0f, 0f, 1f, 0f));
            ModuleTrace trace = CreateQuietTrace();

            tracker.RecordAccepted(trace, "PlayAction", "wave", CreateAction("Wave"), config, null, 0f);

            Assert.IsTrue(tracker.Last.PlaysInvisibly,
                "The layer weight is the blend curve's value times the strength, so a curve ending at 0 hides it.");
            StringAssert.Contains("Blend Easing", LastTraceMessage(trace));
        }

        [Test]
        public void RecordApproaching_NamesTheResolvedAction_AndIsNotAPlay()
        {
            var tracker = new BodyAnimationActionRequestTracker();

            tracker.RecordApproaching("wave", CreateAction("Wave"));

            Assert.AreEqual(BodyAnimationActionRequestOutcome.Approaching, tracker.Last.Outcome);
            Assert.AreEqual("Wave", tracker.Last.ActionName);
            Assert.IsFalse(tracker.Last.PlaysInvisibly, "Nothing has played yet, so nothing can be invisible.");
        }

        [Test]
        public void ExpireDeferred_ChangesOnlyADeferredLastRequest()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            tracker.Record("wave", BodyAnimationActionRequestOutcome.Deferred);

            tracker.ExpireDeferred();
            Assert.AreEqual(BodyAnimationActionRequestOutcome.Expired, tracker.Last.Outcome);
            Assert.AreEqual("wave", tracker.Last.RequestedName);

            tracker.Record("bow", BodyAnimationActionRequestOutcome.NotInAnimationSet);
            tracker.ExpireDeferred();
            Assert.AreEqual(BodyAnimationActionRequestOutcome.NotInAnimationSet, tracker.Last.Outcome,
                "Only a request still waiting in the deferred slot can expire.");
        }

        [Test]
        public void TryResolve_MatchesTheNameIgnoringCase_WithoutRecordingAnOutcome()
        {
            var tracker = new BodyAnimationActionRequestTracker();
            ModuleTrace trace = CreateQuietTrace();
            ConvaiBodyAnimationSet set = CreateSet(CreateAction("Wave"));

            Assert.IsTrue(tracker.TryResolve(trace, "PlayAction", "wave", set, out ActionEntry entry));
            Assert.AreEqual("Wave", entry.ActionName);
            Assert.AreEqual(BodyAnimationActionRequestOutcome.None, tracker.Last.Outcome,
                "Resolution alone is not an outcome; the caller records what Play did with it.");
            Assert.AreEqual(0, TraceCount(trace));
        }

        [Test]
        public void Teardown_ClearsTheLastRequest()
        {
            ConvaiBodyAnimationController controller = CreateController();
            controller.PlayAction("wave");
            Assert.AreEqual(BodyAnimationActionRequestOutcome.Deferred, controller.LastActionRequest.Outcome,
                "Sanity: a request was recorded.");

            controller.enabled = false;

            Assert.AreEqual(BodyAnimationActionRequestOutcome.None, controller.LastActionRequest.Outcome);
        }

        // ------------------------------------------------------------------ Live tab copy

        [Test]
        public void LiveDescription_ForAnInvisibleAction_PointsAtActionStrengthAndTargetWeight()
        {
            var request = new BodyAnimationActionRequest(
                "wave", BodyAnimationActionRequestOutcome.Accepted, "Wave", 0f, 1);

            string text = BodyAnimationEditorStrings.DescribeActionRequest(in request);

            StringAssert.Contains("Action Strength", text);
            StringAssert.Contains("Target Weight", text);
            Assert.IsTrue(BodyAnimationEditorStrings.IsActionRequestProblem(in request));
        }

        [Test]
        public void LiveDescription_ProblemFlag_MatchesEachOutcome()
        {
            Assert.IsFalse(IsProblem(BodyAnimationActionRequestOutcome.None, 0f));
            Assert.IsFalse(IsProblem(BodyAnimationActionRequestOutcome.Accepted, 1f));
            Assert.IsFalse(IsProblem(BodyAnimationActionRequestOutcome.Deferred, 0f));
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.NotInAnimationSet, 0f));
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.NoAnimationSet, 0f));
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.BlockedByActiveAction, 0f));
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.MissingAnchor, 0f));
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.NoLocomotion, 0f));
            Assert.IsFalse(IsProblem(BodyAnimationActionRequestOutcome.Approaching, 0f),
                "Walking to the anchor is progress, not a problem.");
            Assert.IsTrue(IsProblem(BodyAnimationActionRequestOutcome.Expired, 0f));
        }

        [Test]
        public void LiveDescription_DescribesEveryOutcome()
        {
            foreach (BodyAnimationActionRequestOutcome outcome in
                     System.Enum.GetValues(typeof(BodyAnimationActionRequestOutcome)))
            {
                if (outcome == BodyAnimationActionRequestOutcome.None)
                    continue;

                var request = new BodyAnimationActionRequest("wave", outcome, "Wave", 1f, 1);
                Assert.AreNotEqual(BodyAnimationEditorStrings.LiveLastActionNone,
                    BodyAnimationEditorStrings.DescribeActionRequest(in request),
                    $"{outcome} has no Live description, so the card would claim nothing was requested.");
            }
        }

        private static bool IsProblem(BodyAnimationActionRequestOutcome outcome, float peakStrength)
        {
            var request = new BodyAnimationActionRequest("wave", outcome, "Wave", peakStrength, 1);
            return BodyAnimationEditorStrings.IsActionRequestProblem(in request);
        }

        // ------------------------------------------------------------------ helpers

        private ConvaiBodyAnimationController CreateController()
        {
            var root = new GameObject("BodyAnimationActionRequestTestCharacter");
            _cleanup.Add(root);
            // Without a Convai character the controller disables itself in OnEnable.
            root.AddComponent<ConvaiCharacter>();
            return root.AddComponent<ConvaiBodyAnimationController>();
        }

        private ConvaiBodyAnimationConfig CreateConfig(float actionStrength)
        {
            ConvaiBodyAnimationConfig config = ConvaiBodyAnimationConfig.CreateDefault();
            _cleanup.Add(config);
            typeof(ConvaiBodyAnimationConfig)
                .GetField("_actionLayerWeight", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(config, actionStrength);
            return config;
        }

        private static void SetBlendCurve(ConvaiBodyAnimationConfig config, AnimationCurve curve) =>
            typeof(ConvaiBodyAnimationConfig)
                .GetField("_blendCurve", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(config, curve);

        private ActionEntry CreateAction(string name)
        {
            var clip = new AnimationClip { name = name };
            _cleanup.Add(clip);
            var entry = new ActionEntry();
            entry.Initialize(name, clip, ActionMaskMode.UpperBody);
            return entry;
        }

        private ConvaiBodyAnimationProfile CreateProfile(ConvaiBodyAnimationSet set)
        {
            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            _cleanup.Add(profile);
            profile.Initialize(set, null);
            return profile;
        }

        private ConvaiBodyAnimationSet CreateSet(params ActionEntry[] actions)
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            _cleanup.Add(set);
            set.InitializeContent("Test Set", null, null, new List<ActionEntry>(actions), null);
            return set;
        }

        private static ModuleTrace CreateQuietTrace() =>
            new("ActionRequestTest", LogCategory.Animation) { Verbosity = TraceVerbosity.Off };

        private static FieldInfo Field(string name) =>
            typeof(ConvaiBodyAnimationController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        private static void SetField(ConvaiBodyAnimationController controller, string name, object value) =>
            Field(name).SetValue(controller, value);

        private static void FakeBuiltForActions(ConvaiBodyAnimationController controller, ModuleTrace trace)
        {
            SetField(controller, "_runtimeBuilt", true);
            SetField(controller, "_trace", trace);
            SetField(controller, "_actionLayer", new ActionLayer());
        }

        private static void ClearFakedBuildState(ConvaiBodyAnimationController controller)
        {
            SetField(controller, "_runtimeBuilt", false);
            SetField(controller, "_trace", null);
            SetField(controller, "_actionLayer", null);
        }

        private static int TraceCount(ModuleTrace trace) => trace.CopyRecentEntries(new List<TraceEntry>());

        private static string LastTraceMessage(ModuleTrace trace)
        {
            var entries = new List<TraceEntry>();
            trace.CopyRecentEntries(entries);
            return entries.Count > 0 ? entries[entries.Count - 1].Message : string.Empty;
        }
    }
}
