using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneTagging;
using Convai.Modules.Gaze.Providers;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Embodiment
{
    [InitializeOnLoad]
    internal static class SceneTaggerEmbodimentIntegration
    {
        static SceneTaggerEmbodimentIntegration() => SceneTaggerApplyService.ConfigureCompanions += Configure;
        private static void Configure(GameObject target, ConvaiAutoTagOwnership owner, SceneTaggerSettings settings)
        {
            if (!settings.Gaze) return;
            if (!target.GetComponent<ConvaiGazeTarget>())
                SceneTaggerApplyService.Own(owner, Undo.AddComponent<ConvaiGazeTarget>(target));
        }
    }
}
