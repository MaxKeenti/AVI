using System.Threading.Tasks;
using Convai.Runtime.SceneTagging;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "FindSceneTagCandidates", "Lists the active scene's objects that the Scene Auto Tagger would name and describe, ranked by relevance, with any World Object text they already have. Read-only; uploads nothing. Pass the instance IDs to Convai.TagSceneObjects.")]
        private static Task<object> FindSceneTagCandidates(
            [CliArg("objectInstanceIds", "Check only these GameObjects, like the window's Selected Objects; relevance and plain-shape filters do not apply. Omit to scan the active scene.")] string[] objectInstanceIds = null,
            [CliArg("includeTagged", "Also list objects that already have a World Object, to tag them again. Default: false.")] bool? includeTagged = null,
            [CliArg("excludePlainShapes", "Skip plain engine shapes such as cubes and planes. Default: true.")] bool? excludePlainShapes = null,
            [CliArg("minimumRelevance", "Skip objects below this relevance, from 0 to 1. Omit for the window's default.")] double? minimumRelevance = null,
            [CliArg("limit", "Most objects to return, most relevant first. Default: 100. Minimum: 1. Maximum: 300.")] int? limit = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.FindSceneTagCandidates(ConvaiPipelineRequest.Create<ConvaiFindSceneTagCandidatesRequest>(
                    new { minimumRelevance, objectInstanceIds, includeTagged, excludePlainShapes, limit })));

        [CliCommand("Convai", "TagSceneObjects", "Starts a Scene Auto Tagger run: captures each object and asks Convai Vision for a name and description shaped by the character. Changes nothing in the scene. Uploads captured images and the guidance text to Convai Vision; call only when the user asked to tag or describe the scene. Waits up to waitSeconds; if the result says Running, call Convai.GetSceneTagRun with its runId. Apply with Convai.ApplySceneTags.")]
        private static Task<object> TagSceneObjects(
            [CliArg("targets", "Objects to tag. Each one is every active mesh under the GameObject, stopping at children that are World Objects or other targets, and receives its own World Object. At least 1 items. At most 300 items.", Required = true)] TagSceneObjectsTargetInput[] targets,
            [CliArg("characterInstanceId", "ConvaiCharacter GameObject instance ID whose knowledge and voice shape the text. 0 uses the only character in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("characterId", "Convai character ID, for a character that is not in the scene. Overrides characterInstanceId.")] string characterId = null,
            [CliArg("sceneDescription", "Optional description of the whole scene, up to 800 characters, for example \"a small museum gallery\". Convai.DescribeSceneView drafts one.")] string sceneDescription = null,
            [CliArg("focus", "Optional guidance for every description, up to 400 characters, for example \"function and material\".")] string focus = null,
            [CliArg("quality", "Fast sends up to 16 objects per vision request. Accurate sends larger images, up to 9 per request, and reads fine detail better. Default: Fast.")] ConvaiSceneTagQuality? quality = null,
            [CliArg("includeLowInformation", "Also analyze objects whose capture shows little detail, such as a plain box. Default: false.")] bool? includeLowInformation = null,
            [CliArg("waitSeconds", "Seconds to wait for the run before returning. A run still going is reported as Running and continues; wait again with Convai.GetSceneTagRun. Default: 40. Minimum: 0. Maximum: 50.")] double? waitSeconds = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.TagSceneObjects(ConvaiPipelineRequest.Create<ConvaiTagSceneObjectsRequest>(
                    new { targets, characterId, sceneDescription, focus, characterInstanceId, quality,
                        includeLowInformation, waitSeconds })));

        [CliCommand("Convai", "GetSceneTagRun", "Waits for, reads, or cancels a run started by Convai.TagSceneObjects or Convai.DescribeSceneView. Returns the results when the run has finished. Changes nothing in the scene.")]
        private static Task<object> GetSceneTagRun(
            [CliArg("runId", "runId returned by Convai.TagSceneObjects or Convai.DescribeSceneView.", Required = true)] string runId,
            [CliArg("waitSeconds", "Seconds to wait for the run before returning. A run still going is reported as Running and continues; wait again with Convai.GetSceneTagRun. Default: 40. Minimum: 0. Maximum: 50.")] double? waitSeconds = null,
            [CliArg("cancel", "Stop the run. Objects already analyzed are not kept. Default: false.")] bool? cancel = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.GetSceneTagRun(ConvaiPipelineRequest.Create<ConvaiGetSceneTagRunRequest>(
                    new { runId, waitSeconds, cancel })));

        [CliCommand("Convai", "ApplySceneTags", "Previews or writes a finished tagging run's names and descriptions as World Objects (ConvaiWorldObject), with optional action and gaze targets, in one Undo step. Hand-authored metadata is kept, and objects that changed since capture are refused. Previews by default; dryRun=false applies. Never saves the scene.")]
        private static Task<object> ApplySceneTags(
            [CliArg("runId", "runId of a finished Convai.TagSceneObjects run.", Required = true)] string runId,
            [CliArg("objects", "Objects to apply, with optional corrected text. Omit to apply every tagged object of the run. Text longer than 64 (name) or 320 (description) characters is shortened to fit.")] ApplySceneTagsObjectInput[] objects = null,
            [CliArg("includeSpatialContext", "Include each object's position relative to the character. Default: true.")] bool? includeSpatialContext = null,
            [CliArg("enableGaze", "Let characters look at the objects. Default: true.")] bool? enableGaze = null,
            [CliArg("createActionTargets", "Add action targets so characters can act on the objects. Default: true.")] bool? createActionTargets = null,
            [CliArg("dryRun", "Preview without changing the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ApplySceneTags(ConvaiPipelineRequest.Create<ConvaiApplySceneTagsRequest>(
                    new { runId, objects, includeSpatialContext, enableGaze, createActionTargets, dryRun })));

        [CliCommand("Convai", "DescribeSceneView", "Drafts a short name and a description of the environment a camera or the last active Scene view shows, for Convai.TagSceneObjects' sceneDescription. Changes nothing in the scene. Uploads captured images and the guidance text to Convai Vision; call only when the user asked to tag or describe the scene. Waits up to waitSeconds; if the result says Running, call Convai.GetSceneTagRun with its runId.")]
        private static Task<object> DescribeSceneView(
            [CliArg("characterInstanceId", "ConvaiCharacter GameObject instance ID whose knowledge and voice shape the text. 0 uses the only character in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("characterId", "Convai character ID, for a character that is not in the scene. Overrides characterInstanceId.")] string characterId = null,
            [CliArg("cameraInstanceId", "Camera or camera GameObject instance ID. 0 uses the last active Scene view. Default: 0.")] string cameraInstanceId = null,
            [CliArg("waitSeconds", "Seconds to wait for the run before returning. A run still going is reported as Running and continues; wait again with Convai.GetSceneTagRun. Default: 40. Minimum: 0. Maximum: 50.")] double? waitSeconds = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.DescribeSceneView(ConvaiPipelineRequest.Create<ConvaiDescribeSceneViewRequest>(
                    new { characterId, characterInstanceId, cameraInstanceId, waitSeconds })));

    }
}
