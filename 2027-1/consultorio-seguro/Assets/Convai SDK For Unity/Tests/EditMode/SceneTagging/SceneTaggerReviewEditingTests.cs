using Convai.Editor.SceneTagging;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.SceneTagging
{
    public sealed class SceneTaggerReviewEditingTests
    {
        [Test] public void SearchKeepsAnEditingRowVisibleUntilSelectionChanges()
        {
            var row = new SceneTaggerRow { Name = "Copper statue", Description = "A small sculpture", Note = "Refine the head" };
            string snapshot = SceneTaggerReview.SearchText(row);
            row.Name = "Bronze figure"; row.Description = "A bust"; row.Note = "";
            Assert.That(SceneTaggerReview.Matches(row, "copper", snapshot), Is.True);
            Assert.That(SceneTaggerReview.Matches(row, "sculpture", snapshot), Is.True);
            Assert.That(SceneTaggerReview.Matches(row, "refine", snapshot), Is.True);
            Assert.That(SceneTaggerReview.Matches(row, "bronze", snapshot), Is.True);
            Assert.That(SceneTaggerReview.Matches(row, "unrelated", snapshot), Is.False);
            Assert.That(SceneTaggerReview.Matches(row, "copper"), Is.False);
        }

        private Scene _scene;
        [SetUp] public void Setup() => _scene = EditorSceneManager.NewPreviewScene();
        [TearDown] public void Cleanup() { if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene); }
        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, _scene);
            return go;
        }

        [Test] public void QueuedRowsWaitInsteadOfShowingStaleRecovery()
        {
            var row = new SceneTaggerRow { Target = Spawn("Chair"), Status = SceneTaggerStatus.Candidate };
            Assert.That(SceneTaggerReview.Status(row), Is.EqualTo("Not Analyzed"));
            Assert.That(SceneTaggerReview.Recovery(row), Does.Contain("Exploration stopped").And.Contain("Auto Recapture & Analyze"));
            Assert.That(SceneTaggerReview.Status(row, queued: true), Is.EqualTo("Waiting"));
            Assert.That(SceneTaggerReview.Recovery(row, queued: true), Does.Not.Contain("Exploration stopped"));
            Assert.That(SceneTaggerReview.EvidencePlaceholder(row, queued: true), Does.Not.Contain("exploration stopped"));
            row.Status = SceneTaggerStatus.Analyzing;
            Assert.That(SceneTaggerReview.Status(row, queued: true), Is.EqualTo("Processing"));
        }

        [Test] public void RetryCoversFailedRowsThatAreStillReachable()
        {
            var row = new SceneTaggerRow { Target = Spawn("Chair"), Status = SceneTaggerStatus.Attention, Error = "Vision timed out." };
            Assert.That(SceneTaggerReview.Retryable(row), Is.True);
            row.Status = SceneTaggerStatus.Analyzing;
            Assert.That(SceneTaggerReview.Retryable(row), Is.False, "already running");
            row.Status = SceneTaggerStatus.Skipped;
            Assert.That(SceneTaggerReview.Retryable(row), Is.False, "skipped is not a failure");
            row.Status = SceneTaggerStatus.Attention;
            UnityEngine.Object.DestroyImmediate(row.Target);
            Assert.That(SceneTaggerReview.Retryable(row), Is.False, "object missing");
        }

        [Test] public void DisplayPathShowsHierarchyNamesWithoutSiblingIndices()
        {
            GameObject room = Spawn("Room"), table = Spawn("Table");
            table.transform.SetParent(room.transform);
            Assert.That(SceneTaggerReview.DisplayPath(table), Is.EqualTo("Room/Table"));
        }

        [Test] public void SummaryTitleFollowsTheRunOutcome()
        {
            Assert.That(SceneTaggerReview.SummaryTitle(SceneTaggerState.ReviewReady), Is.EqualTo("Analysis Complete"));
            Assert.That(SceneTaggerReview.SummaryTitle(SceneTaggerState.NeedsAttention), Is.EqualTo("Analysis Finished With Problems"));
            Assert.That(SceneTaggerReview.SummaryTitle(SceneTaggerState.Cancelled), Is.EqualTo("Analysis Cancelled"));
        }
    }
}
