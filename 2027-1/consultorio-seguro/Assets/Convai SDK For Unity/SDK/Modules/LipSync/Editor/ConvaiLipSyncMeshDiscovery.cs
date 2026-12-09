using System.Collections.Generic;
using UnityEngine;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>Finds the meshes lip sync can drive under a character, head meshes first.</summary>
    internal static class ConvaiLipSyncMeshDiscovery
    {
        internal static List<SkinnedMeshRenderer> FindMeshes(Transform root)
        {
            var discovered = new List<SkinnedMeshRenderer>();
            foreach (SkinnedMeshRenderer mesh in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (mesh.sharedMesh == null || mesh.sharedMesh.blendShapeCount == 0) continue;

                discovered.Add(mesh);
            }

            discovered.Sort((a, b) =>
            {
                int scoreA = GetMeshPriority(a.name);
                int scoreB = GetMeshPriority(b.name);
                if (scoreA != scoreB) return scoreA.CompareTo(scoreB);

                return string.CompareOrdinal(a.name, b.name);
            });
            return discovered;
        }

        private static int GetMeshPriority(string meshName)
        {
            string lowerName = meshName.ToLowerInvariant();
            if (lowerName.Contains("cc_base_body") || lowerName.Contains("skinhead") ||
                lowerName.Contains("head") || lowerName.Contains("face"))
                return 0;

            if (lowerName.Contains("teeth") || lowerName.Contains("tooth")) return 1;

            if (lowerName.Contains("tongue")) return 2;

            return 3;
        }
    }
}
