using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneMetadata;
using Convai.Runtime.SceneTagging;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     The Scene Auto Tagger for assistants: find objects worth tagging, have Convai Vision name and describe them,
    ///     then apply the reviewed text as World Objects. All work goes through <see cref="ConvaiSceneTagger" />.
    /// </summary>
    /// <remarks>
    ///     A large run outlasts an MCP client's tool timeout, so runs continue in the background: the starting call
    ///     waits a bounded time and <c>Convai.GetSceneTagRun</c> waits again. Runs and their results last for this
    ///     Editor session only; a script reload or entering Play Mode ends them.
    /// </remarks>
    internal static partial class ConvaiMcpTools
    {

        // Below the 60-second tool timeout some MCP clients use, so a waiting call returns before the client gives up.
        internal const float DefaultSceneTagWaitSeconds = 40f;
        private const float MaxSceneTagWaitSeconds = 50f;
        private const int KeptSceneTagRuns = 8;

        private static readonly List<SceneTagRun> SceneTagRuns = new();

        // Domain reload can be off for Play Mode, so the list would outlive it; end runs here as the tools say.
        [InitializeOnLoadMethod]
        private static void EndSceneTagRunsOnPlayMode() => EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.ExitingEditMode) EndSceneTagRuns();
        };

        internal static void EndSceneTagRuns()
        {
            foreach (SceneTagRun run in SceneTagRuns) run.Cancel.Cancel();
            SceneTagRuns.Clear();
        }

        public static object FindSceneTagCandidates(ConvaiFindSceneTagCandidatesRequest request)
        {
            request ??= new ConvaiFindSceneTagCandidatesRequest();
            if (EditorApplication.isPlayingOrWillChangePlaymode) return SceneTaggerPlayModeFailure();

            long[] ids = request.ObjectInstanceIds ?? Array.Empty<long>();
            var selection = new List<GameObject>(ids.Length);
            foreach (long id in ids)
            {
                GameObject go = ResolveSceneObject(id);
                if (!go) return FeatureFailure("OBJECT_NOT_FOUND", $"Instance ID {id} is not a GameObject in a loaded scene.");
                selection.Add(go);
            }

            var settings = new SceneTaggerSettings
            {
                SelectedOnly = ids.Length > 0,
                IncludeTagged = request.IncludeTagged,
                ExcludeBasicShapes = request.ExcludePlainShapes,
                CandidateLimit = Mathf.Clamp(request.Limit, 1, ConvaiSceneTagRequest.MaxTargets)
            };
            if (request.MinimumRelevance.HasValue) settings.Relevance = Mathf.Clamp01(request.MinimumRelevance.Value);

            List<SceneTaggerRow> rows;
            SceneTaggerDiscoveryReport report;
            try { rows = SceneTaggerDiscovery.Discover(settings, out report, selection); }
            catch (InvalidOperationException exception) { return FeatureFailure("SCENE_TAGGER_UNAVAILABLE", exception.Message); }

            return Success(
                rows.Count == 0 ? NoSceneTagCandidatesMessage(report, ids.Length > 0) : $"Found {rows.Count} objects to tag in '{report.SceneName}'.",
                new
                {
                    scene = report.SceneName,
                    candidates = rows.Select(row => new
                    {
                        instanceId = ConvaiMcpEntityRef.ToToolId(row.Target),
                        name = row.Target.name,
                        path = HierarchyPath(row.Target.transform),
                        rendererCount = row.Renderers.Length,
                        relevance = Math.Round(row.Significance, 2),
                        plainShape = row.ExcludedBasicShape,
                        existing = ExistingSceneTag(row.Target)
                    }).ToArray(),
                    skipped = new
                    {
                        alreadyTagged = report.AlreadyTagged,
                        plainShapes = report.BasicShapes,
                        belowRelevance = report.BelowRelevance
                    }
                });
        }

        public static async Task<object> TagSceneObjects(ConvaiTagSceneObjectsRequest request)
        {
            request ??= new ConvaiTagSceneObjectsRequest();
            if (!TryPrepareSceneTagRun(request.CharacterInstanceId, request.CharacterId, out string characterId, out object failure))
                return failure;

            var tagRequest = new ConvaiSceneTagRequest
            {
                CharacterId = characterId,
                SceneDescription = request.SceneDescription ?? "",
                Focus = request.Focus ?? "",
                Quality = request.Quality,
                IncludeLowInformation = request.IncludeLowInformation
            };
            foreach (ConvaiSceneTagTargetInput target in request.Targets ?? Array.Empty<ConvaiSceneTagTargetInput>())
            {
                long id = target?.InstanceId ?? 0;
                GameObject anchor = ResolveSceneObject(id);
                if (!anchor) return FeatureFailure("OBJECT_NOT_FOUND", $"Instance ID {id} is not a GameObject in a loaded scene.");
                // Results are keyed by the GameObject's ID, even when the caller passed a component's.
                tagRequest.Targets.Add(new ConvaiSceneTagTarget(ConvaiMcpEntityRef.ToToolId(anchor).ToString(), anchor, null, target.Note));
            }

            return await StartSceneTagRun("Tag", (token, progress) => ConvaiSceneTagger.TagAsync(tagRequest, progress, token),
                request.WaitSeconds);
        }

        public static async Task<object> GetSceneTagRun(ConvaiGetSceneTagRunRequest request)
        {
            request ??= new ConvaiGetSceneTagRunRequest();
            SceneTagRun run = FindSceneTagRun(request.RunId, out object failure);
            if (run == null) return failure;
            // A vision request already in flight finishes before the run stops.
            if (request.Cancel) run.Cancel.Cancel();
            return await WaitForSceneTagRun(run, request.WaitSeconds);
        }

        public static object ApplySceneTags(ConvaiApplySceneTagsRequest request)
        {
            request ??= new ConvaiApplySceneTagsRequest();
            if (EditorApplication.isPlayingOrWillChangePlaymode) return SceneTaggerPlayModeFailure();
            SceneTagRun run = FindSceneTagRun(request.RunId, out object failure);
            if (run == null) return failure;
            if (!(run.Work is Task<ConvaiSceneTagResult> tag) || tag.Status != TaskStatus.RanToCompletion)
                return FeatureFailure("RUN_NOT_APPLICABLE",
                    $"Run {run.Id} is not a finished tagging run. Wait for it with Convai.GetSceneTagRun.");

            IReadOnlyList<ConvaiSceneTagObjectResult> results = tag.Result.Objects;
            var items = new List<ConvaiSceneTagObjectResult>();
            if (request.Objects == null || request.Objects.Length == 0)
                items.AddRange(results.Where(result => result.IsTagged));
            else
                foreach (ConvaiSceneTagEditInput edit in request.Objects)
                {
                    string id = (edit?.InstanceId ?? 0).ToString();
                    ConvaiSceneTagObjectResult result = results.FirstOrDefault(candidate => candidate.Id == id);
                    if (result == null)
                        return FeatureFailure("OBJECT_NOT_IN_RUN", $"Instance ID {id} was not a target of run {run.Id}.");
                    if (items.Any(item => item.Id == id))
                        return FeatureFailure("DUPLICATE_OBJECT", $"Instance ID {id} is listed more than once.");
                    items.Add(edit.Name == null && edit.Description == null
                        ? result
                        : result.WithText(edit.Name ?? result.Name, edit.Description ?? result.Description));
                }
            if (items.Count == 0)
                return FeatureFailure("NOTHING_TO_APPLY", $"Run {run.Id} has no tagged objects to apply.");

            if (request.DryRun)
                return Success(
                    $"Previewed applying {items.Count} objects from run {run.Id}. Nothing changed.",
                    new { dryRun = true, runId = run.Id, objects = items.Select(PreviewSceneTag).ToArray() });

            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(items, new ConvaiSceneTagApplyOptions
            {
                IncludeSpatialContext = request.IncludeSpatialContext,
                EnableGaze = request.EnableGaze,
                CreateActionTargets = request.CreateActionTargets
            });
            return Success(
                $"Applied {applied.AppliedCount} of {items.Count} objects in one Undo step. The scene is not saved.",
                new
                {
                    dryRun = false,
                    runId = run.Id,
                    applied = applied.AppliedCount,
                    objects = applied.Items.Select(item => new
                    {
                        instanceId = long.Parse(item.Id),
                        gameObject = SceneObjectName(item.Id),
                        outcome = item.Outcome.ToString()
                    }).ToArray(),
                    sceneDirty = SceneManager.GetActiveScene().isDirty,
                    sceneSaved = false,
                    nextSteps = new[]
                    {
                        "Tag objects reported as ObjectChanged again; they moved or changed since capture.",
                        "Run Convai.ValidateSetup, then save the scene to keep the World Objects."
                    }
                });
        }

        public static async Task<object> DescribeSceneView(ConvaiDescribeSceneViewRequest request)
        {
            request ??= new ConvaiDescribeSceneViewRequest();
            Camera camera = null;
            if (request.CameraInstanceId != 0)
            {
                UnityEngine.Object value = ConvaiMcpEntityRef.Resolve(request.CameraInstanceId);
                camera = value is GameObject go ? go.GetComponent<Camera>() : value as Camera;
                if (!camera)
                    return FeatureFailure("CAMERA_NOT_FOUND",
                        $"Instance ID {request.CameraInstanceId} is not a Camera or a GameObject with one.");
            }
            if (!TryPrepareSceneTagRun(request.CharacterInstanceId, request.CharacterId, out string characterId, out object failure))
                return failure;

            return await StartSceneTagRun("DescribeView",
                (token, _) => ConvaiSceneTagger.DescribeViewAsync(characterId, camera, token), request.WaitSeconds);
        }

        private sealed class SceneTagRun
        {
            internal SceneTagRun(string kind) => Kind = kind;
            internal readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            internal readonly string Kind;
            internal readonly CancellationTokenSource Cancel = new();
            internal Task Work;
            internal ConvaiSceneTagProgress? Progress;
        }

        private static bool TryPrepareSceneTagRun(
            long characterInstanceId, string characterId, out string resolvedCharacterId, out object failure)
        {
            resolvedCharacterId = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                failure = SceneTaggerPlayModeFailure();
                return false;
            }
            // One run at a time, so a client that retries after its own timeout does not upload the scene twice.
            SceneTagRun running = SceneTagRuns.FirstOrDefault(run => !run.Work.IsCompleted);
            if (running != null)
            {
                failure = Failure("RUN_IN_PROGRESS",
                    $"Scene Auto Tagger run {running.Id} is still running. Wait for it or cancel it with Convai.GetSceneTagRun.",
                    new { runId = running.Id });
                return false;
            }
            if (!TryResolveMemoryCharacter(characterInstanceId, characterId, out MemoryCharacter character, out failure))
                return false;
            resolvedCharacterId = character.CharacterId;
            return true;
        }

        private static async Task<object> StartSceneTagRun(
            string kind, Func<CancellationToken, IProgress<ConvaiSceneTagProgress>, Task> start, float waitSeconds)
        {
            var run = new SceneTagRun(kind);
            run.Work = start(run.Cancel.Token, new Progress<ConvaiSceneTagProgress>(progress => run.Progress = progress));
            SceneTagRuns.Add(run);
            // Finished runs stay available to Apply until newer runs push them out.
            while (SceneTagRuns.Count > KeptSceneTagRuns && SceneTagRuns.FirstOrDefault(old => old.Work.IsCompleted) is { } oldest)
                SceneTagRuns.Remove(oldest);
            return await WaitForSceneTagRun(run, waitSeconds);
        }

        private static async Task<object> WaitForSceneTagRun(SceneTagRun run, float waitSeconds)
        {
            float wait = Mathf.Clamp(waitSeconds, 0f, MaxSceneTagWaitSeconds);
            if (!run.Work.IsCompleted && wait > 0f)
                await Task.WhenAny(run.Work, Task.Delay(TimeSpan.FromSeconds(wait)));
            return SceneTagRunResponse(run);
        }

        private static SceneTagRun FindSceneTagRun(string runId, out object failure)
        {
            SceneTagRun run = SceneTagRuns.FirstOrDefault(candidate => candidate.Id == runId?.Trim());
            failure = run != null
                ? null
                : FeatureFailure("RUN_NOT_FOUND",
                    $"No Scene Auto Tagger run '{runId}'. Runs last for this Editor session, end on a script reload or " +
                    $"entering Play Mode, and only the last {KeptSceneTagRuns} are kept. Start it again.");
            return run;
        }

        private static object SceneTagRunResponse(SceneTagRun run)
        {
            Task work = run.Work;
            if (!work.IsCompleted)
            {
                ConvaiSceneTagProgress? progress = run.Progress;
                return Success(
                    $"Run {run.Id} is still running. Call Convai.GetSceneTagRun with runId \"{run.Id}\" to wait for it.",
                    new
                    {
                        runId = run.Id,
                        kind = run.Kind,
                        state = "Running",
                        progress = progress.HasValue
                            ? new { phase = progress.Value.Phase.ToString(), completed = progress.Value.Completed, total = progress.Value.Total }
                            : null
                    });
            }
            if (work.IsCanceled)
                return Failure("RUN_CANCELLED",
                    $"Run {run.Id} was cancelled, by request, a script reload or entering Play Mode. Start it again.",
                    new { runId = run.Id, kind = run.Kind, state = "Cancelled" });
            if (work.IsFaulted)
                return Failure("RUN_FAILED", work.Exception?.GetBaseException().Message,
                    new { runId = run.Id, kind = run.Kind, state = "Failed" });

            return work switch
            {
                Task<ConvaiSceneTagResult> tag => TagRunResponse(run, tag.Result),
                Task<ConvaiSceneDescriptionResult> view => DescribeRunResponse(run, view.Result),
                _ => throw new InvalidOperationException($"Unknown Scene Auto Tagger run kind {run.Kind}.")
            };
        }

        private static object TagRunResponse(SceneTagRun run, ConvaiSceneTagResult result)
        {
            int tagged = result.Objects.Count(item => item.IsTagged);
            var nextSteps = new List<string>();
            if (tagged > 0)
                nextSteps.Add("Review the names and descriptions with the user, then preview Convai.ApplySceneTags with " +
                              "this runId. Pass corrected text there, or tag an object again with a note.");
            if (result.Objects.Any(item => item.Status == ConvaiSceneTagObjectStatus.LowInformation))
                nextSteps.Add("Objects with little visual detail were not sent; tag them again with includeLowInformation=true.");
            if (result.Objects.Any(item => item.Status is ConvaiSceneTagObjectStatus.CaptureFailed or ConvaiSceneTagObjectStatus.AnalysisFailed))
                nextSteps.Add("Tag the failed objects again; smaller requests usually succeed.");

            var data = new
            {
                runId = run.Id,
                kind = run.Kind,
                state = "Completed",
                tagged,
                notTagged = result.Objects.Count - tagged,
                objects = result.Objects.Select(item => new
                {
                    instanceId = long.Parse(item.Id),
                    gameObject = SceneObjectName(item.Id),
                    status = item.Status.ToString(),
                    failure = item.Failure == ConvaiSceneTagFailure.None ? null : item.Failure.ToString(),
                    name = item.Name,
                    description = item.Description,
                    confidence = Math.Round(item.Confidence, 2),
                    message = item.Message
                }).ToArray(),
                nextSteps
            };
            return result.Succeeded
                ? Success($"Tagged {tagged} of {result.Objects.Count} objects. Nothing in the scene changed.", data)
                : Failure(SceneTagFailureCode(result.Failure), result.Message, data);
        }

        private static object DescribeRunResponse(SceneTagRun run, ConvaiSceneDescriptionResult result)
        {
            var data = new
            {
                runId = run.Id,
                kind = run.Kind,
                state = "Completed",
                name = result.Name,
                description = result.Description,
                confidence = Math.Round(result.Confidence, 2)
            };
            return result.Succeeded
                ? Success("Drafted a scene description. Review it, then pass it as sceneDescription to Convai.TagSceneObjects.", data)
                : Failure(SceneTagFailureCode(result.Failure), result.Message, data);
        }

        private static object PreviewSceneTag(ConvaiSceneTagObjectResult item)
        {
            GameObject target = ResolveSceneObject(long.Parse(item.Id));
            string name = SceneTaggerText.Normalize(item.Name, ConvaiWorldObject.MaxNameLength);
            string description = SceneTaggerText.Normalize(item.Description, ConvaiWorldObject.MaxDescriptionLength);
            bool keepsAuthored = target && target.TryGetComponent(out ConvaiWorldObject metadata) && IsAuthoredByHand(target, metadata);
            return new
            {
                instanceId = long.Parse(item.Id),
                gameObject = target ? target.name : null,
                status = item.Status.ToString(),
                name,
                description,
                shortened = name.Length < item.Name.Trim().Length || description.Length < item.Description.Trim().Length,
                note = !item.IsTagged ? "Not tagged; nothing is written."
                    : name.Length == 0 || description.Length == 0 ? "Empty name or description; nothing is written."
                    : keepsAuthored ? "Its World Object text was written by hand and is kept."
                    : null
            };
        }

        // The window's empty message names its own settings; this one names the tool's parameters.
        private static string NoSceneTagCandidatesMessage(SceneTaggerDiscoveryReport report, bool listed)
        {
            if (listed)
                return "None of the listed objects can be tagged. They must be active with enabled mesh renderers, " +
                       "and not part of a Convai character or player.";
            var hints = new List<string>();
            if (report.AlreadyTagged > 0) hints.Add($"{report.AlreadyTagged} already tagged (pass includeTagged=true)");
            if (report.BasicShapes > 0) hints.Add($"{report.BasicShapes} plain shapes (pass excludePlainShapes=false)");
            if (report.BelowRelevance > 0) hints.Add($"{report.BelowRelevance} below minimum relevance (lower minimumRelevance)");
            return hints.Count == 0
                ? $"No objects with active mesh renderers to tag in '{report.SceneName}'. Characters and players are never tagged."
                : $"No objects to tag in '{report.SceneName}': {string.Join("; ", hints)}. Or pass objectInstanceIds.";
        }

        private static object ExistingSceneTag(GameObject target) =>
            target.TryGetComponent(out ConvaiWorldObject metadata)
                ? new
                {
                    name = metadata.ObjectName,
                    description = metadata.ObjectDescription,
                    authoredByHand = IsAuthoredByHand(target, metadata)
                }
                : null;

        // Same rule as the apply service: metadata the tagger did not write, or that was edited since, is never replaced.
        private static bool IsAuthoredByHand(GameObject target, ConvaiWorldObject metadata) =>
            !target.TryGetComponent(out ConvaiAutoTagOwnership ownership) || ownership.Metadata != metadata ||
            !ownership.MetadataUnchanged;

        private static GameObject ResolveSceneObject(long id)
        {
            UnityEngine.Object value = id == 0 ? null : ConvaiMcpEntityRef.Resolve(id);
            GameObject go = value is Component component ? component.gameObject : value as GameObject;
            return go && go.scene.IsValid() && go.scene.isLoaded ? go : null;
        }

        private static string SceneObjectName(string toolId)
        {
            GameObject go = ResolveSceneObject(long.Parse(toolId));
            return go ? go.name : null;
        }

        private static string HierarchyPath(Transform transform) =>
            transform.parent ? HierarchyPath(transform.parent) + "/" + transform.name : transform.name;

        private static string SceneTagFailureCode(ConvaiSceneTagFailure failure) =>
            Regex.Replace(failure.ToString(), "(?<=[a-z])(?=[A-Z])", "_").ToUpperInvariant();

        private static object SceneTaggerPlayModeFailure() =>
            FeatureFailure("PLAY_MODE_ACTIVE", "The Scene Auto Tagger works in Edit Mode. Exit Play Mode first.");
    }

    /// <summary>Input for <c>Convai.FindSceneTagCandidates</c>.</summary>
    [ConvaiMcpTool("Convai.FindSceneTagCandidates")]
    public sealed class ConvaiFindSceneTagCandidatesRequest
    {
        public long[] ObjectInstanceIds { get; set; }
        public bool IncludeTagged { get; set; }
        public bool ExcludePlainShapes { get; set; } = true;
        public float? MinimumRelevance { get; set; }
        [ConvaiMcpParameter(Minimum = 1, Maximum = 300)]
        public int Limit { get; set; } = 100;
    }

    /// <summary>One object for <c>Convai.TagSceneObjects</c>.</summary>
    public sealed class ConvaiSceneTagTargetInput
    {
        [ConvaiMcpParameter(Required = true)]
        public long InstanceId { get; set; }
        public string Note { get; set; }
    }

    /// <summary>Input for <c>Convai.TagSceneObjects</c>.</summary>
    [ConvaiMcpTool("Convai.TagSceneObjects")]
    public sealed class ConvaiTagSceneObjectsRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public ConvaiSceneTagTargetInput[] Targets { get; set; }
        public long CharacterInstanceId { get; set; }
        public string CharacterId { get; set; }
        public string SceneDescription { get; set; }
        public string Focus { get; set; }
        public ConvaiSceneTagQuality Quality { get; set; }
        public bool IncludeLowInformation { get; set; }
        [ConvaiMcpParameter(Minimum = 0, Maximum = 50)]
        public float WaitSeconds { get; set; } = ConvaiMcpTools.DefaultSceneTagWaitSeconds;
    }

    /// <summary>Input for <c>Convai.GetSceneTagRun</c>.</summary>
    [ConvaiMcpTool("Convai.GetSceneTagRun")]
    public sealed class ConvaiGetSceneTagRunRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public string RunId { get; set; }
        [ConvaiMcpParameter(Minimum = 0, Maximum = 50)]
        public float WaitSeconds { get; set; } = ConvaiMcpTools.DefaultSceneTagWaitSeconds;
        public bool Cancel { get; set; }
    }

    /// <summary>One object, with optional corrected text, for <c>Convai.ApplySceneTags</c>.</summary>
    public sealed class ConvaiSceneTagEditInput
    {
        [ConvaiMcpParameter(Required = true)]
        public long InstanceId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
    }

    /// <summary>Input for <c>Convai.ApplySceneTags</c>.</summary>
    [ConvaiMcpTool("Convai.ApplySceneTags")]
    public sealed class ConvaiApplySceneTagsRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public string RunId { get; set; }
        public ConvaiSceneTagEditInput[] Objects { get; set; }
        public bool IncludeSpatialContext { get; set; } = true;
        public bool EnableGaze { get; set; } = true;
        public bool CreateActionTargets { get; set; } = true;
        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.DescribeSceneView</c>.</summary>
    [ConvaiMcpTool("Convai.DescribeSceneView")]
    public sealed class ConvaiDescribeSceneViewRequest
    {
        public long CharacterInstanceId { get; set; }
        public string CharacterId { get; set; }
        public long CameraInstanceId { get; set; }
        [ConvaiMcpParameter(Minimum = 0, Maximum = 50)]
        public float WaitSeconds { get; set; } = ConvaiMcpTools.DefaultSceneTagWaitSeconds;
    }
}
