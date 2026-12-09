using System.Linq;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneTagging;
using UnityEngine;

namespace Convai.Tests.EditMode.SceneTagging
{
    public static class SceneObjectTagger
    {
        public static async Task TagAndApplyAsync(string characterId, params GameObject[] objects)
        {
            var request = new ConvaiSceneTagRequest
            {
                CharacterId = characterId,
                SceneDescription = "A small museum gallery",
                Focus = "What visitors can learn from each object",
            };
            for (int i = 0; i < objects.Length; i++)
                request.Targets.Add(new ConvaiSceneTagTarget("object-" + i, objects[i]));

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(request);
            if (!result.Succeeded)
            {
                Debug.LogError($"Tagging stopped ({result.Failure}): {result.Message}");
                return;
            }
            foreach (ConvaiSceneTagObjectResult item in result.Objects.Where(o => !o.IsTagged))
                Debug.LogWarning($"{item.Id} was not tagged ({item.Status}, {item.Failure}): {item.Message}");

            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(result.Objects);
            Debug.Log($"Applied {applied.AppliedCount} of {objects.Length} objects. Save the scene to keep them.");
        }
    }
}
