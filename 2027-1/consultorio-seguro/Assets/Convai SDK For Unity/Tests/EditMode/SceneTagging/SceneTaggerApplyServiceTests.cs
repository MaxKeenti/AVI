using System.Collections.Generic;
using System.Linq;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneMetadata;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.SceneTagging
{
    public sealed class SceneTaggerApplyServiceTests
    {
        private Scene _scene;

        [SetUp] public void Setup() => _scene = EditorSceneManager.NewPreviewScene();
        [TearDown] public void Cleanup() { if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene); }

        [TestCase(1, 0, 0, "Applied 1 object. Save the scene to keep the changes.")]
        [TestCase(2, 0, 1, "Applied 2 objects and generated 1 standing point. Save the scene to keep the changes.")]
        [TestCase(3, 2, 4, "Applied 3 objects, generated 4 standing points and skipped 2 conflicts. Save the scene to keep the changes.")]
        [TestCase(0, 1, 0, "Nothing applied; skipped 1 conflict.")]
        public void SummaryPluralizesAndOmitsZeroCounts(int applied, int conflicts, int points, string expected) =>
            Assert.That(SceneTaggerApplyService.Summary(applied, conflicts, points), Is.EqualTo(expected));

        [Test] public void NewGroupRootSitsAtItsMembersCentre()
        {
            SceneTaggerRow first = Ready(Cube("First chair", new Vector3(2, 0, 0))), second = Ready(Cube("Second chair", new Vector3(6, 0, 4)));
            first.LogicalGroupId = second.LogicalGroupId = "chairs";
            SceneTaggerApplyService.Apply(new() { new() { first, second } }, new SceneTaggerSettings { Gaze = false });
            ConvaiLogicalObjectGroup group = _scene.GetRootGameObjects().SelectMany(g => g.GetComponents<ConvaiLogicalObjectGroup>()).Single();
            Assert.That(Vector3.Distance(group.transform.position, new Vector3(4, 0, 2)), Is.LessThan(.001f));
            Assert.That(first.Target.transform.position, Is.EqualTo(new Vector3(2, 0, 0)), "Members keep their world positions.");
        }

        [Test] public void ApplyWarnsWhenActionTargetsApproachTheMessageLimit()
        {
            List<List<SceneTaggerRow>> rows = Enumerable.Range(0, 40).Select(i =>
            {
                SceneTaggerRow row = Ready(Cube("Exhibit " + i, Vector3.zero));
                row.Name = "Exhibit " + i;
                row.Description = new string('x', 300);
                return new List<SceneTaggerRow> { row };
            }).ToList();
            string summary;
            // Apply also logs the payload warning that the summary carries.
            using (QuietConsole.HideWarnings()) summary = SceneTaggerApplyService.Apply(rows, new SceneTaggerSettings { Gaze = false });
            Assert.That(summary, Does.StartWith("Applied 40 objects.").And.Contain("40 action targets may exceed the message size limit"));
        }

        private GameObject Cube(string name, Vector3 position)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = position;
            SceneManager.MoveGameObjectToScene(go, _scene);
            return go;
        }

        private static SceneTaggerRow Ready(GameObject go)
        {
            SceneTaggerRow row = SceneTaggerDiscovery.Create(go, true);
            row.Name = "Red box"; row.Description = "A red box."; row.Status = SceneTaggerStatus.Ready;
            return row;
        }
    }
}
