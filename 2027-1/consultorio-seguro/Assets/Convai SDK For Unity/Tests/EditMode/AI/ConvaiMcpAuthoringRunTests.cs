using System;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpAuthoringRunTests
    {
        private ConvaiMcpSceneFixture _scene;

        [SetUp] public void SetUp() => _scene = ConvaiMcpSceneFixture.Begin();
        [TearDown] public void TearDown() => _scene.End();

        [Test]
        public void PlayModeRefusal_PrecedesResolutionAndPreservesToolPayload()
        {
            int group = Undo.GetCurrentGroup();
            object response = ConvaiMcpAuthoringRun.Run(true, () => throw new AssertionException("Planning must not run."),
                new[] { "Leave Play Mode." });

            Assert.That(JsonConvert.SerializeObject(response), Is.EqualTo(
                "{\"success\":false,\"message\":\"Scene authoring is not available in Play Mode. Exit Play Mode and try again.\",\"data\":{\"code\":\"PLAY_MODE_ACTIVE\",\"details\":{},\"nextSteps\":[\"Leave Play Mode.\"]}}"));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Assert.That(_scene.TestScene.rootCount, Is.Zero);

            // Most tools pass no data of their own and rely on this default.
            Assert.That(JsonConvert.SerializeObject(ConvaiMcpAuthoringRun.Run(true, () => throw new AssertionException("Planning must not run."))), Is.EqualTo(
                "{\"success\":false,\"message\":\"Scene authoring is not available in Play Mode. Exit Play Mode and try again.\",\"data\":{\"code\":\"PLAY_MODE_ACTIVE\",\"details\":{},\"nextSteps\":[]}}"));
        }

        [Test]
        public void Preview_LeavesObjectsDirtinessAndPreviousUndoUntouched()
        {
            var existing = new GameObject("Previous operation");
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Previous operation");
            Undo.RegisterCreatedObjectUndo(existing, "Previous operation");
            int group = Undo.GetCurrentGroup();
            bool dirty = _scene.TestScene.isDirty;
            bool objectDirty = EditorUtility.IsDirty(existing);
            int descriptions = 0;

            object response = ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(true, "Author feature", () => _scene.TestScene,
                    () => throw new AssertionException("Preview must not apply."), dryRun =>
                    {
                        descriptions++;
                        return Describe(dryRun);
                    }));

            Assert.That(JObject.FromObject(response)["data"]?.Value<bool>("dryRun"), Is.True);
            Assert.That(descriptions, Is.EqualTo(1));
            Assert.That(_scene.TestScene.rootCount, Is.EqualTo(1));
            Assert.That(_scene.TestScene.isDirty, Is.EqualTo(dirty));
            Assert.That(EditorUtility.IsDirty(existing), Is.EqualTo(objectDirty));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Previous operation"));
            Undo.PerformUndo();
            Assert.That(existing == null, Is.True, "Preview must not insert an undo entry.");
        }

        [TestCase(0)]
        [TestCase(1)]
        public void Apply_CollapsesNestedChangesIntoOneNamedUndo(int nameTiming)
        {
            var timing = (ConvaiMcpAuthoringRun.UndoNameTiming)nameTiming;
            var target = new GameObject("Target");
            string nameDuringApply = null;
            int descriptions = 0;
            object response = ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(false, "Author feature", () => _scene.TestScene, () =>
                {
                    nameDuringApply = Undo.GetCurrentGroupName();
                    Undo.AddComponent<BoxCollider>(target);
                    Undo.IncrementCurrentGroup();
                    Undo.RecordObject(target.transform, "Nested position");
                    target.transform.localPosition = Vector3.one;
                    Undo.FlushUndoRecordObjects();
                }, dryRun =>
                {
                    descriptions++;
                    return Describe(dryRun);
                }, timing));

            Assert.That(JObject.FromObject(response).Value<bool>("success"), Is.True);
            if (timing == ConvaiMcpAuthoringRun.UndoNameTiming.BeforeApply)
                Assert.That(nameDuringApply, Is.EqualTo("Author feature"));
            Assert.That(descriptions, Is.EqualTo(1));
            Assert.That(target.GetComponent<BoxCollider>(), Is.Not.Null);
            Assert.That(_scene.TestScene.isDirty, Is.True);
            if (timing == ConvaiMcpAuthoringRun.UndoNameTiming.AfterDirty)
                Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Author feature"));
            Undo.PerformUndo();
            Assert.That(target.GetComponent<BoxCollider>(), Is.Null);
            Assert.That(target.transform.localPosition, Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void FailedApply_RevertsOnlyItsGroupBeforeFormattingFailure()
        {
            var previous = new GameObject("Previous operation");
            Undo.IncrementCurrentGroup();
            Undo.RegisterCreatedObjectUndo(previous, "Previous operation");
            var target = new GameObject("Target");
            object response = ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(false, "Author feature", () =>
                    throw new AssertionException("Failed apply must not mark dirty."), () =>
                {
                    Undo.AddComponent<BoxCollider>(target);
                    throw new InvalidOperationException("Outer failure", new Exception("Inner failure"));
                }, _ => throw new AssertionException("Failed apply must not describe success."),
                failure: exception =>
                {
                    Assert.That(target.GetComponent<BoxCollider>(), Is.Null);
                    return ConvaiMcpAuthoringRun.Failure.Create("AUTHORING_FAILED", exception.Message);
                }));

            Assert.That(JsonConvert.SerializeObject(response), Is.EqualTo(
                "{\"success\":false,\"message\":\"Outer failure\",\"data\":{\"code\":\"AUTHORING_FAILED\",\"details\":{},\"nextSteps\":[]}}"));
            Assert.That(previous != null, Is.True);
            Undo.PerformUndo();
            Assert.That(previous == null, Is.True);
        }

        [Test]
        public void FailedApply_WithoutAFailureFormatter_ReturnsTheDefaultResponse()
        {
            var target = new GameObject("Target");
            object response = ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(false, "Author feature", () => _scene.TestScene, () =>
                {
                    Undo.AddComponent<BoxCollider>(target);
                    throw new InvalidOperationException("Apply failed");
                }, _ => throw new AssertionException("Failed apply must not describe success.")));

            Assert.That(JsonConvert.SerializeObject(response), Is.EqualTo(
                "{\"success\":false,\"message\":\"Apply failed\",\"data\":{\"code\":\"AUTHORING_FAILED\",\"details\":{},\"nextSteps\":[]}}"));
            Assert.That(target.GetComponent<BoxCollider>(), Is.Null);
        }

        [Test]
        public void NoOpAndRejectedPlans_DoNotCreateUndoGroups()
        {
            int group = Undo.GetCurrentGroup();
            var failure = ConvaiMcpAuthoringRun.Failure.Create("INVALID_TARGET", "Missing target.");
            Assert.That(JsonConvert.SerializeObject(ConvaiMcpAuthoringRun.Run(false, () => ConvaiMcpAuthoringRun.Stop(failure))),
                Is.EqualTo(JsonConvert.SerializeObject(failure.ToResponse())));
            object response = ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(false, "Unused", () =>
                    throw new AssertionException("No-op must not mark dirty."), null, Describe));
            Assert.That(JObject.FromObject(response)["data"]?.Value<bool>("dryRun"), Is.False);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
        }

        [Test]
        public void PlanningAndDescriptionExceptions_StayOutsideMutationCatch()
        {
            int group = Undo.GetCurrentGroup();
            Assert.Throws<InvalidOperationException>(() => ConvaiMcpAuthoringRun.Run(false, () => throw new InvalidOperationException("Planning")));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            var target = new GameObject("Target");
            Assert.Throws<InvalidOperationException>(() => ConvaiMcpAuthoringRun.Run(false, () =>
                ConvaiMcpAuthoringRun.Prepare(false, "Author feature", () => _scene.TestScene,
                    () => Undo.AddComponent<BoxCollider>(target),
                    _ => throw new InvalidOperationException("Description"))));
            Assert.That(target.GetComponent<BoxCollider>(), Is.Not.Null);
            Undo.PerformUndo();
            Assert.That(target.GetComponent<BoxCollider>(), Is.Null);
        }

        [Test]
        public void SuccessResultsKeepEveryCommonFieldInOrderAndNormalizeDefaults()
        {
            JObject bare = JObject.FromObject(ConvaiMcpAuthoringRun.Result.Success("Done", true, true).ToResponse());
            ConvaiAuthoringResultContractTests.AssertSuccessShape(bare, "default result");
            JObject data = (JObject)bare["data"];
            foreach (string key in new[] { "changes", "blockers", "requiredInputs", "warnings", "notes", "affectedInstanceIds", "nextSteps" })
                Assert.That(data[key], Is.Empty, key);
            foreach (string key in new[] { "readiness", "characterInstanceId", "componentInstanceId" })
                Assert.That(data[key].Type, Is.EqualTo(JTokenType.Null), key);
            Assert.That(data["details"], Is.Empty);
            Assert.That(data.Value<bool>("complete"), Is.True);
            Assert.That(data.Value<bool>("sceneDirty"), Is.EqualTo(_scene.TestScene.isDirty));
            Assert.That(data.Value<bool>("sceneSaved"), Is.False);

            var target = new GameObject("Selected character");
            var component = target.AddComponent<BoxCollider>();
            JObject rich = (JObject)JObject.FromObject(ConvaiMcpAuthoringRun.Result.Success("Blocked", false, true,
                changes: new[] { "Configure" }, blockers: new object[] { "Missing mesh" },
                requiredInputs: new[] { "meshInstanceIds" }, warnings: new[] { "Check mesh" }, notes: new[] { "Found rig" },
                readiness: new ConvaiMcpAuthoringRun.Readiness("Blocked", false, "Missing mesh", "Needs a face"),
                character: target, component: component, affectedInstanceIds: new long[] { 17, 5, 17, 5, 9 },
                details: new { preset = (object)null }, nextSteps: new[] { "Inspect" }).ToResponse())["data"];
            Assert.That(rich.Value<bool>("complete"), Is.False);
            Assert.That(rich["changes"]?.Values<string>(), Is.EqualTo(new[] { "Configure" }));
            Assert.That(rich["requiredInputs"]?.Values<string>(), Is.EqualTo(new[] { "meshInstanceIds" }));
            Assert.That(rich["warnings"]?.Values<string>(), Is.EqualTo(new[] { "Check mesh" }));
            Assert.That(rich["notes"]?.Values<string>(), Is.EqualTo(new[] { "Found rig" }));
            Assert.That(rich["affectedInstanceIds"]?.Values<long>(), Is.EqualTo(new long[] { 17, 5, 9 }));
            Assert.That(rich.Value<long>("characterInstanceId"), Is.EqualTo(ConvaiMcpEntityRef.ToToolId(target)));
            Assert.That(rich.Value<long>("componentInstanceId"), Is.EqualTo(ConvaiMcpEntityRef.ToToolId(component)));
            Assert.That(((JObject)rich["readiness"]).Properties().Select(p => p.Name),
                Is.EqualTo(new[] { "state", "isWorking", "blocker", "message" }));
            Assert.That(rich["details"]?["preset"]?.Type, Is.EqualTo(JTokenType.Null));
            Assert.That(rich["nextSteps"]?.Values<string>(), Is.EqualTo(new[] { "Inspect" }));
            Assert.That(JObject.FromObject(ConvaiMcpAuthoringRun.Result.Success("Pending", false, false).ToResponse())
                ["data"]?.Value<bool>("complete"), Is.False);
        }

        [Test]
        public void FailuresAlwaysCarryCodeDetailsAndNextStepsInOrder()
        {
            JObject empty = JObject.FromObject(ConvaiMcpAuthoringRun.Failure.Create("INVALID_TARGET", "Missing").ToResponse());
            ConvaiAuthoringResultContractTests.AssertFailureShape(empty, "default failure");
            Assert.That(empty["data"]?["details"], Is.Empty);
            Assert.That(empty["data"]?["nextSteps"], Is.Empty);
            JObject rich = JObject.FromObject(ConvaiMcpAuthoringRun.Failure.Create("INVALID_TARGET", "Missing",
                new { target = 17L }, new[] { "Inspect" }).ToResponse());
            ConvaiAuthoringResultContractTests.AssertFailureShape(rich, "detailed failure");
            Assert.That(rich.Value<string>("message"), Is.EqualTo("Missing"));
            Assert.That(rich["data"]?.Value<string>("code"), Is.EqualTo("INVALID_TARGET"));
            Assert.That(rich["data"]?["details"]?.Value<long>("target"), Is.EqualTo(17L));
            Assert.That(rich["data"]?["nextSteps"]?.Values<string>(), Is.EqualTo(new[] { "Inspect" }));
        }

        [Test]
        public void DescribeChecks_SuggestsTheFixThenTheOpenAction()
        {
            var checks = new[]
            {
                new ConvaiSetupFinding("fix", ConvaiModuleFindingSeverity.Warning, "Title", "Detail",
                    fixLabel: "Fix", openLabel: "Open"),
                new ConvaiSetupFinding("open", ConvaiModuleFindingSeverity.Warning, "Title", "Detail",
                    openLabel: "Open"),
                new ConvaiSetupFinding("empty", ConvaiModuleFindingSeverity.Warning, "Title", "Detail",
                    fixLabel: string.Empty, openLabel: "Open"),
                new ConvaiSetupFinding("none", ConvaiModuleFindingSeverity.Warning, "Title", "Detail")
            };
            JArray described = JArray.FromObject(ConvaiMcpAuthoringRun.DescribeChecks(checks));
            Assert.That(described[0].ToString(Formatting.None), Is.EqualTo(
                "{\"label\":\"Title\",\"detail\":\"Detail\",\"state\":\"Warning\",\"suggestedFix\":\"Fix\"}"));
            // The fix label, else the open label, else empty. An empty fix label is kept as it is.
            Assert.That(described.Select(check => check.Value<string>("suggestedFix")),
                Is.EqualTo(new[] { "Fix", "Open", "", "" }));
            Assert.That(ConvaiMcpAuthoringRun.DescribeChecks(null), Is.Empty);
        }

        private static ConvaiMcpAuthoringRun.Result Describe(bool dryRun) =>
            ConvaiMcpAuthoringRun.Result.Success(dryRun ? "Previewed" : "Applied", dryRun, false,
                changes: new[] { "Configure" }, blockers: new object[] { "meshInstanceIds" },
                requiredInputs: new[] { "meshInstanceIds" }, affectedInstanceIds: new long[] { 17 });
    }
}
