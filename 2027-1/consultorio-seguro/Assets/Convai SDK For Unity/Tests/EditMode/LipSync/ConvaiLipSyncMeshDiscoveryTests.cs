using System.Collections.Generic;
using System.Linq;
using Convai.Modules.LipSync.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.LipSync
{
    public sealed class ConvaiLipSyncMeshDiscoveryTests
    {
        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void FindMeshes_SkipsMeshesWithoutBlendshapes_AndPutsHeadMeshesFirst()
        {
            var root = new GameObject("Character");
            _created.Add(root);
            AddRenderer(root, "Body", true);
            AddRenderer(root, "Shoes", false);
            AddRenderer(root, "Teeth", true);
            AddRenderer(root, "Head", true);

            List<SkinnedMeshRenderer> meshes = ConvaiLipSyncMeshDiscovery.FindMeshes(root.transform);

            Assert.That(meshes.Select(mesh => mesh.name), Is.EqualTo(new[] { "Head", "Teeth", "Body" }));
        }

        private void AddRenderer(GameObject root, string name, bool withBlendshape)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform);
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            if (withBlendshape)
            {
                var deltas = new Vector3[3];
                mesh.AddBlendShapeFrame("jawOpen", 100f, deltas, deltas, deltas);
            }

            _created.Add(mesh);
            child.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
        }
    }
}
