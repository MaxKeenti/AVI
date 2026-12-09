using Convai.Editor.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Components;
using Convai.Runtime.SceneMetadata;
using Convai.Runtime.SceneTagging;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Convai.Editor.SceneTagging
{
    /// <summary>
    ///     Scene Auto Tagger from code: captures scene objects, asks Convai Vision to name and describe them, and applies
    ///     accepted results as <see cref="ConvaiWorldObject" />. It can also draft a scene description from a view.
    ///     This is the same pipeline the <b>Convai &gt; Scene Auto Tagger</b> window uses.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Editor only, on Windows and macOS. Call from the main thread in Edit Mode and <c>await</c> the task;
    ///         never block on <c>Task.Result</c>, because capture waits for Editor frames.
    ///     </para>
    ///     <para>
    ///         <see cref="TagAsync" /> never changes the scene. Apply results with <see cref="Apply" />, which records
    ///         one Undo step. Runs are independent of the window: cancelling one does not affect the other.
    ///     </para>
    /// </remarks>
    public static class ConvaiSceneTagger
    {
        internal static Func<(string key, string url)> Credentials = SceneTaggerEngine.ProjectCredentials;
        internal static Action LoadCore = () => _ = SceneTaggerCoreAdapter.Instance;
        internal static Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> Analyze =
            (request, token) => SceneTaggerCoreAdapter.Instance.AnalyzeAsync(request, token);
        internal static Func<SceneTaggerRow, SceneTaggerSettings, uint, CancellationToken, Task<SceneTaggerEvidence>> Capture = SceneTaggerEngine.CaptureAsync;
        internal static Func<Camera, CancellationToken, Task<byte[]>> CaptureView = SceneTaggerCaptureService.CaptureSceneViewAsync;
        internal static TimeSpan ThrottleDelay = SceneTaggerEngine.ThrottleDelay;
        private const int Concurrency = 4;

        /// <summary>
        ///     Captures each target and asks Convai Vision for a name and description. The scene is not modified.
        /// </summary>
        /// <param name="request">Objects to tag and the guidance for the vision model.</param>
        /// <param name="progress">Optional progress receiver. Reports arrive on the main thread.</param>
        /// <param name="cancellationToken">
        ///     Cancels the run. A vision request that is already in flight finishes before the task completes.
        /// </param>
        /// <returns>
        ///     A result with one entry per target, in request order. Run-level problems (invalid request, missing API
        ///     key, unavailable native libraries, an invalid key or exhausted plan) are reported in
        ///     <see cref="ConvaiSceneTagResult.Failure" />, not thrown.
        /// </returns>
        /// <exception cref="ArgumentNullException"><paramref name="request" /> is <c>null</c>.</exception>
        /// <exception cref="InvalidOperationException">Called off the main thread, or in or entering Play Mode.</exception>
        /// <exception cref="OperationCanceledException">
        ///     The run was cancelled by <paramref name="cancellationToken" />, a script reload, or entering Play Mode.
        /// </exception>
        public static async Task<ConvaiSceneTagResult> TagAsync(ConvaiSceneTagRequest request,
            IProgress<ConvaiSceneTagProgress> progress = null, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            CheckEditorState(nameof(TagAsync));
            cancellationToken.ThrowIfCancellationRequested();

            ConvaiSceneTagTarget[] targets = request.Targets.ToArray();
            string invalid = Validate(request, targets);
            if (invalid != null) return new ConvaiSceneTagResult(ConvaiSceneTagFailure.InvalidRequest, invalid, null);
            SceneTaggerSettings settings = Settings(request.CharacterId, request.SceneDescription, request.Focus, request.Quality);

            (ConvaiSceneTagFailure failure, string message) = Prepare(out (string key, string url) credentials);
            if (failure != ConvaiSceneTagFailure.None) return Stopped(targets, failure, message);

            CancellationTokenSource run = SceneTaggerRuns.Begin(cancellationToken);
            try { return await RunAsync(targets, settings, request.IncludeLowInformation, credentials, progress, run.Token); }
            finally { SceneTaggerRuns.End(run); }
        }

        /// <summary>
        ///     Captures what a camera sees and asks Convai Vision for a short name and a description of the environment
        ///     as a whole, for example to draft <see cref="ConvaiSceneTagRequest.SceneDescription" />. This is what the
        ///     window's <b>Draft From Scene View</b> does. The scene is not modified.
        /// </summary>
        /// <param name="characterId">Convai character whose knowledge and voice shape the description.</param>
        /// <param name="camera">Camera to capture, or <c>null</c> for the last active Scene view.</param>
        /// <param name="cancellationToken">
        ///     Cancels the call. A vision request that is already in flight finishes before the task completes.
        /// </param>
        /// <returns>The description draft, or a typed failure.</returns>
        /// <exception cref="InvalidOperationException">Called off the main thread, or in or entering Play Mode.</exception>
        /// <exception cref="OperationCanceledException">
        ///     The call was cancelled by <paramref name="cancellationToken" />, a script reload, or entering Play Mode.
        /// </exception>
        public static async Task<ConvaiSceneDescriptionResult> DescribeViewAsync(string characterId, Camera camera = null, CancellationToken cancellationToken = default)
        {
            CheckEditorState(nameof(DescribeViewAsync));
            cancellationToken.ThrowIfCancellationRequested();
            string invalid = ValidateGuidance(characterId, "", "");
            if (invalid != null) return Described(ConvaiSceneTagFailure.InvalidRequest, invalid);
            camera = camera ? camera : SceneView.lastActiveSceneView ? SceneView.lastActiveSceneView.camera : null;
            if (!camera) return Described(ConvaiSceneTagFailure.InvalidRequest, "Open a Scene view or pass a camera to describe.");

            (ConvaiSceneTagFailure failure, string message) = Prepare(out (string key, string url) credentials);
            if (failure != ConvaiSceneTagFailure.None) return Described(failure, message);

            CancellationTokenSource run = SceneTaggerRuns.Begin(cancellationToken);
            try
            {
                byte[] png;
                try { png = await CaptureView(camera, run.Token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception) { return Described(ConvaiSceneTagFailure.CaptureFailed, exception.Message); }
                run.Token.ThrowIfCancellationRequested();
                (SceneTaggerObjectResult item, ConvaiSceneTagFailure draftFailure, string draftMessage) =
                    await SceneTaggerEngine.DraftSceneContextAsync(Analyze, png, characterId.Trim(), credentials, ThrottleDelay, null, run.Token);
                if (item == null) return Described(draftFailure, draftMessage);
                // Capped to the scene description limit so the draft can be passed back as ConvaiSceneTagRequest.SceneDescription.
                float confidence = float.IsFinite(item.Confidence) ? Mathf.Clamp01(item.Confidence) : 0;
                return new ConvaiSceneDescriptionResult(ConvaiSceneTagFailure.None, "", (item.Name ?? "").Trim(),
                    SceneTaggerText.Normalize(item.Description, SceneTaggerText.SceneContextLimit), confidence);
            }
            finally { SceneTaggerRuns.End(run); }
        }

        /// <summary>
        ///     Writes tagged results to their anchors as <see cref="ConvaiWorldObject" />, in one Undo step.
        /// </summary>
        /// <param name="results">
        ///     Results from <see cref="TagAsync" />, optionally edited with <see cref="ConvaiSceneTagObjectResult.WithText" />.
        /// </param>
        /// <param name="options">What else to configure on each object. <c>null</c> uses the defaults.</param>
        /// <returns>One outcome per result, in input order.</returns>
        /// <remarks>
        ///     Existing metadata that was authored by hand is never overwritten. An object whose geometry, transform or
        ///     materials changed since it was captured is refused; tag it again. Names longer than
        ///     <see cref="ConvaiWorldObject.MaxNameLength" /> and descriptions longer than
        ///     <see cref="ConvaiWorldObject.MaxDescriptionLength" /> are shortened to fit. Scenes are marked dirty,
        ///     not saved.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="results" /> or one of its items is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">A result was not produced by <see cref="TagAsync" /> in this Editor session.</exception>
        /// <exception cref="InvalidOperationException">Called in or entering Play Mode.</exception>
        public static ConvaiSceneTagApplyResult Apply(IEnumerable<ConvaiSceneTagObjectResult> results, ConvaiSceneTagApplyOptions options = null)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play Mode before applying scene tags.");
            ConvaiSceneTagObjectResult[] items = results.ToArray();
            if (items.Any(item => item == null)) throw new ArgumentNullException(nameof(results), "Results cannot contain null.");
            if (items.Any(item => item.IsTagged && !(item.Handle is SceneTaggerRow)))
                throw new ArgumentException("Apply accepts only results returned by ConvaiSceneTagger.TagAsync in this Editor session.", nameof(results));
            if (items.Where(item => item.IsTagged).GroupBy(item => item.Handle).Any(group => group.Count() > 1))
                throw new ArgumentException("Each tagged object can appear only once per Apply call.", nameof(results));
            options ??= new ConvaiSceneTagApplyOptions();

            var outcomes = new ConvaiSceneTagApplyOutcome[items.Length];
            var rows = new List<SceneTaggerRow>();
            HashSet<string> groupIds = WindowGroupIds(items.Where(item => item.IsTagged).Select(item => (SceneTaggerRow)item.Handle));
            for (int i = 0; i < items.Length; i++)
            {
                ConvaiSceneTagObjectResult item = items[i];
                if (!item.IsTagged) { outcomes[i] = ConvaiSceneTagApplyOutcome.NotTagged; continue; }
                // Same fitting as the window: trim, then shorten to the metadata limits without splitting a surrogate pair.
                string name = SceneTaggerText.Normalize(item.Name, ConvaiWorldObject.MaxNameLength);
                string description = SceneTaggerText.Normalize(item.Description, ConvaiWorldObject.MaxDescriptionLength);
                if (name.Length == 0 || description.Length == 0) { outcomes[i] = ConvaiSceneTagApplyOutcome.InvalidText; continue; }
                var row = (SceneTaggerRow)item.Handle;
                // One object's text must never replace the shared description of a group built in the window.
                string currentGroupId = row.Target ? row.Target.GetComponent<ConvaiAutoTagOwnership>()?.LogicalGroupId : null;
                if (!string.IsNullOrEmpty(currentGroupId) && groupIds.Contains(currentGroupId))
                { outcomes[i] = ConvaiSceneTagApplyOutcome.LogicalGroupPreserved; continue; }
                row.Name = name; row.Description = description;
                row.Included = true; row.PendingAnalysis = false; row.Note = "";
                row.Status = SceneTaggerStatus.Ready; row.Error = ""; row.ApplyConflict = SceneTaggerApplyConflict.None;
                if (string.IsNullOrEmpty(row.LogicalGroupId)) row.LogicalGroupId = Guid.NewGuid().ToString("N");
                rows.Add(row);
            }
            var settings = new SceneTaggerSettings { Spatial = options.IncludeSpatialContext, Gaze = options.EnableGaze, Actions = options.CreateActionTargets };
            if (rows.Count > 0) SceneTaggerApplyService.Apply(rows.Select(row => new List<SceneTaggerRow> { row }).ToList(), settings);

            var applied = new List<ConvaiSceneTagApplyItem>(items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                ConvaiSceneTagApplyOutcome outcome = outcomes[i];
                if (items[i].IsTagged && outcome == ConvaiSceneTagApplyOutcome.Applied)
                    outcome = ((SceneTaggerRow)items[i].Handle) switch
                    {
                        { Status: SceneTaggerStatus.Applied } => ConvaiSceneTagApplyOutcome.Applied,
                        { ApplyConflict: SceneTaggerApplyConflict.AuthoredMetadata } => ConvaiSceneTagApplyOutcome.AuthoredMetadataPreserved,
                        { ApplyConflict: SceneTaggerApplyConflict.EditedCompanion or SceneTaggerApplyConflict.GroupEdited } => ConvaiSceneTagApplyOutcome.EditedComponentsPreserved,
                        _ => ConvaiSceneTagApplyOutcome.ObjectChanged
                    };
                applied.Add(new ConvaiSceneTagApplyItem(items[i].Id, outcome));
            }
            return new ConvaiSceneTagApplyResult(applied);
        }

        private static HashSet<string> WindowGroupIds(IEnumerable<SceneTaggerRow> rows) => new(rows
            .Where(row => row.Target && row.Target.scene.IsValid() && row.Target.scene.isLoaded).Select(row => row.Target.scene).Distinct()
            .SelectMany(scene => scene.GetRootGameObjects()).SelectMany(root => root.GetComponentsInChildren<ConvaiLogicalObjectGroup>(true))
            .Select(group => group.TryGetComponent(out ConvaiAutoTagOwnership owner) ? owner.LogicalGroupId : null)
            .Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);

        private static string Validate(ConvaiSceneTagRequest request, ConvaiSceneTagTarget[] targets)
        {
            string invalid = ValidateGuidance(request.CharacterId, request.SceneDescription, request.Focus);
            if (invalid != null) return invalid;
            if (targets.Length == 0) return "Add at least one target.";
            if (targets.Length > ConvaiSceneTagRequest.MaxTargets) return $"A request accepts up to {ConvaiSceneTagRequest.MaxTargets} targets. Split the objects into several requests.";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < targets.Length; i++)
            {
                ConvaiSceneTagTarget target = targets[i];
                if (target == null) return $"Targets[{i}] is null.";
                invalid = ValidateTarget(target, $"Targets[{i}]");
                if (invalid != null) return invalid;
                if (!ids.Add(target.Id)) return $"Target Id '{target.Id}' is used more than once.";
            }
            // Targets never share meshes or anchors: each anchor receives one piece of metadata.
            var anchors = new Dictionary<GameObject, string>();
            foreach (ConvaiSceneTagTarget target in targets)
                if (!anchors.TryAdd(target.Anchor, target.Id)) return $"Targets '{anchors[target.Anchor]}' and '{target.Id}' use the same anchor.";
            var claimed = new Dictionary<Renderer, string>();
            foreach (ConvaiSceneTagTarget target in targets.Where(t => t.Renderers != null))
            foreach (Renderer renderer in target.Renderers.Distinct())
            {
                if (!claimed.TryAdd(renderer, target.Id)) return $"Renderer '{renderer.name}' is listed by targets '{claimed[renderer]}' and '{target.Id}'.";
                if (anchors.TryGetValue(renderer.gameObject, out string owner) && owner != target.Id && targets.First(t => t.Id == owner).Renderers == null)
                    return $"Renderer '{renderer.name}' is on the anchor of target '{owner}', which already includes it. List it in one target only.";
            }
            return null;
        }

        private static string ValidateGuidance(string characterId, string sceneDescription, string focus)
        {
            if (!Guid.TryParse(characterId?.Trim(), out _)) return "Set CharacterId to the ID of a Convai character.";
            if ((sceneDescription?.Length ?? 0) > ConvaiSceneTagRequest.MaxSceneDescriptionLength)
                return $"SceneDescription is longer than {ConvaiSceneTagRequest.MaxSceneDescriptionLength} characters.";
            if ((focus?.Length ?? 0) > ConvaiSceneTagRequest.MaxFocusLength) return $"Focus is longer than {ConvaiSceneTagRequest.MaxFocusLength} characters.";
            return null;
        }

        private static string ValidateTarget(ConvaiSceneTagTarget target, string label)
        {
            if (string.IsNullOrWhiteSpace(target.Id)) return $"{label} has no Id.";
            if (!target.Anchor) return $"Target '{target.Id}' has no Anchor, or it was destroyed.";
            if (target.Renderers != null && (target.Renderers.Count == 0 || target.Renderers.Any(r => !r)))
                return $"Target '{target.Id}' has an empty renderer set or a destroyed renderer.";
            if (target.Note.Length > ConvaiSceneTagTarget.MaxNoteLength)
                return $"Target '{target.Id}' has a Note longer than {ConvaiSceneTagTarget.MaxNoteLength} characters.";
            return null;
        }

        private static void CheckEditorState(string operation)
        {
            if (!InternalEditorUtility.CurrentThreadIsMainThread()) throw new InvalidOperationException($"Call ConvaiSceneTagger.{operation} from the Unity main thread.");
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play Mode before using the Scene Auto Tagger.");
        }

        private static SceneTaggerSettings Settings(string characterId, string sceneDescription, string focus, ConvaiSceneTagQuality quality) => new()
        {
            CharacterId = characterId.Trim(), SceneDescription = sceneDescription ?? "", Focus = focus ?? "",
            Quality = quality
        };

        private static (ConvaiSceneTagFailure failure, string message) Prepare(out (string key, string url) credentials)
        {
            credentials = Credentials();
            if (string.IsNullOrWhiteSpace(credentials.key))
                return (ConvaiSceneTagFailure.MissingApiKey, "Save a Convai API key in " + ConvaiEditorMenu.SettingsPage + ".");
            // Any load failure (platform, missing file, checksum, ABI or lock mismatch) leaves the Core unusable.
            try { LoadCore(); }
            catch (Exception exception) { return (ConvaiSceneTagFailure.NativeCoreUnavailable, exception.Message); }
            return (ConvaiSceneTagFailure.None, "");
        }

        private static string TooManyRenderers(SceneTaggerRow row) => row.Renderers.Length > ConvaiSceneTagTarget.MaxRenderers
            ? $"The object has {row.Renderers.Length} renderers; one capture accepts up to {ConvaiSceneTagTarget.MaxRenderers}. Split it into several targets."
            : null;

        private static ConvaiSceneDescriptionResult Described(ConvaiSceneTagFailure failure, string message) => new(failure, message, "", "", 0);

        private static ConvaiSceneTagResult Stopped(IEnumerable<ConvaiSceneTagTarget> targets, ConvaiSceneTagFailure failure, string message) =>
            new(failure, message, targets.Select(t => new ConvaiSceneTagObjectResult(t.Id, ConvaiSceneTagObjectStatus.NotAnalyzed, ConvaiSceneTagFailure.None, "", "", 0, message, null)).ToArray());

        private sealed class Entry
        {
            internal ConvaiSceneTagTarget Target;
            internal SceneTaggerRow Row;
            internal ConvaiSceneTagObjectStatus Status = ConvaiSceneTagObjectStatus.NotAnalyzed;
            internal ConvaiSceneTagFailure Failure;
            internal string Name = "", Description = "", Message = "";
            internal float Confidence;
        }

        private static async Task<ConvaiSceneTagResult> RunAsync(ConvaiSceneTagTarget[] targets, SceneTaggerSettings settings, bool includeLowInformation,
            (string key, string url) credentials, IProgress<ConvaiSceneTagProgress> progress, CancellationToken token)
        {
            Entry[] entries = targets.Select(t => new Entry { Target = t }).ToArray();
            // Targets bound each other, so a parent target does not also capture a child target's anchor
            // subtree or any renderer another target lists explicitly.
            var anchors = new HashSet<GameObject>(targets.Select(t => t.Anchor)
                .Concat(targets.Where(t => t.Renderers != null).SelectMany(t => t.Renderers).Select(r => r.gameObject)));
            foreach (Entry entry in entries)
            {
                string reason = Ineligible(entry.Target);
                entry.Row = reason == null ? SceneTaggerDiscovery.Create(entry.Target.Anchor, true, entry.Target.Renderers == null ? anchors : null, entry.Target.Renderers?.ToArray()) : null;
                reason ??= entry.Row == null ? "The object has no measurable mesh geometry." : TooManyRenderers(entry.Row);
                if (reason != null) { entry.Row = null; entry.Status = ConvaiSceneTagObjectStatus.NotEligible; entry.Message = reason; continue; }
                entry.Row.Note = entry.Target.Note;
            }

            var pending = new List<Entry>();
            var representatives = new Dictionary<string, SceneTaggerEvidence>(StringComparer.Ordinal);
            Entry[] eligible = entries.Where(e => e.Row != null).ToArray();
            for (int i = 0; i < eligible.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new ConvaiSceneTagProgress(ConvaiSceneTagPhase.Capturing, i, eligible.Length));
                Entry entry = eligible[i];
                try
                {
                    if (!representatives.TryGetValue(entry.Row.Fingerprint, out SceneTaggerEvidence evidence))
                        representatives[entry.Row.Fingerprint] = evidence = await Capture(entry.Row, settings, eligible.Length == 1 ? 1u : 0u, token);
                    entry.Row.Evidence = evidence;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                // Capture also cancels itself when its object is destroyed; that ends only this object, not the run.
                catch (OperationCanceledException) { entry.Status = ConvaiSceneTagObjectStatus.CaptureFailed; entry.Message = SceneTaggerEngine.DeletedDuringCapture; continue; }
                catch (Exception exception) { entry.Status = ConvaiSceneTagObjectStatus.CaptureFailed; entry.Message = exception.Message; continue; }
                token.ThrowIfCancellationRequested();
                SceneTaggerEvidence captured = entry.Row.Evidence;
                if (!string.IsNullOrEmpty(captured.Failure) && !(captured.LowInformation && includeLowInformation))
                {
                    entry.Status = captured.LowInformation ? ConvaiSceneTagObjectStatus.LowInformation : ConvaiSceneTagObjectStatus.CaptureFailed;
                    entry.Message = captured.Failure;
                    continue;
                }
                pending.Add(entry);
            }
            progress?.Report(new ConvaiSceneTagProgress(ConvaiSceneTagPhase.Capturing, eligible.Length, eligible.Length));

            // Identical geometry shares one capture above. It shares one analysis only when the text each cell sends
            // (the anchor's existing metadata and the note) matches too, because that text changes the answer.
            var groups = pending.GroupBy(e => (e.Row.Fingerprint, e.Row.Name, e.Row.Description, e.Row.Note)).ToArray();
            var unique = groups.Select(g => g.First()).ToList();
            var run = new BatchRun(unique, settings, credentials);
            int analyzed = 0;
            progress?.Report(new ConvaiSceneTagProgress(ConvaiSceneTagPhase.Analyzing, 0, pending.Count));
            int capacity = settings.Grid * settings.Grid;
            using (var slots = new SemaphoreSlim(Concurrency))
            {
                var jobs = new List<Task>();
                for (int start = 0; start < unique.Count; start += capacity)
                    jobs.Add(ProcessWithSlot(unique.Skip(start).Take(capacity).ToArray()));
                await Task.WhenAll(jobs);

                async Task ProcessWithSlot(Entry[] batch)
                {
                    await slots.WaitAsync(token);
                    try { await SceneTaggerEngine.AnalyzeBatchAsync(run, batch.Select(e => e.Row).ToArray(), token); }
                    finally
                    {
                        slots.Release();
                        analyzed += groups.Where(g => batch.Contains(g.First())).Sum(g => g.Count());
                        progress?.Report(new ConvaiSceneTagProgress(ConvaiSceneTagPhase.Analyzing, analyzed, pending.Count));
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            foreach (var group in groups)
            {
                Entry source = group.First();
                foreach (Entry copy in group.Skip(1))
                {
                    if (source.Status == ConvaiSceneTagObjectStatus.Tagged && !SceneTaggerDiscovery.Validate(copy.Row))
                    { copy.Status = ConvaiSceneTagObjectStatus.CaptureFailed; copy.Message = BatchRun.ObjectChanged; continue; }
                    copy.Status = source.Status; copy.Failure = source.Failure; copy.Message = source.Message;
                    copy.Name = source.Name; copy.Description = source.Description; copy.Confidence = source.Confidence;
                }
            }

            var objects = entries.Select(e => new ConvaiSceneTagObjectResult(e.Target.Id, e.Status, e.Failure, e.Name, e.Description, e.Confidence,
                e.Message, e.Status == ConvaiSceneTagObjectStatus.Tagged ? e.Row : null)).ToArray();
            // Results keep only what Apply needs; images are released with the run.
            foreach (Entry entry in entries) if (entry.Row != null) entry.Row.Evidence = null;
            return new ConvaiSceneTagResult(run.StopFailure, run.StopMessage, objects);
        }

        /// <summary>Records each analysed target on its entry. Batches left unsent after a stop stay NotAnalyzed.</summary>
        private sealed class BatchRun : SceneTaggerBatchRun
        {
            private readonly Dictionary<SceneTaggerRow, Entry> _entries;

            internal BatchRun(IEnumerable<Entry> entries, SceneTaggerSettings settings, (string key, string url) credentials)
                : base(settings, credentials, ConvaiSceneTagger.Analyze, ConvaiSceneTagger.ThrottleDelay) => _entries = entries.ToDictionary(e => e.Row);

            internal override IEnumerable<SceneTaggerRow> ContextCandidates => _entries.Keys;

            internal override void Matched(SceneTaggerRow row, SceneTaggerObjectResult result)
            {
                Entry entry = _entries[row];
                entry.Status = ConvaiSceneTagObjectStatus.Tagged;
                entry.Failure = ConvaiSceneTagFailure.None;
                entry.Message = "";
                // Full text goes back to the caller; only Apply fits it to ConvaiWorldObject limits.
                entry.Name = result.Name.Trim();
                entry.Description = result.Description.Trim();
                entry.Confidence = Mathf.Clamp01(result.Confidence);
            }

            internal override void Failed(SceneTaggerRow row, ConvaiSceneTagFailure failure, string message)
            {
                Entry entry = _entries[row];
                entry.Status = ConvaiSceneTagObjectStatus.AnalysisFailed;
                entry.Failure = failure;
                entry.Message = message;
            }

            internal const string ObjectChanged = "The object moved or changed during analysis. Tag it again.";

            internal override void GeometryChanged(SceneTaggerRow row) => Captured(row, ObjectChanged);

            internal override void PrepareFailed(SceneTaggerRow row, string message) => Captured(row, message);

            private void Captured(SceneTaggerRow row, string message)
            {
                Entry entry = _entries[row];
                entry.Status = ConvaiSceneTagObjectStatus.CaptureFailed;
                entry.Failure = ConvaiSceneTagFailure.None;
                entry.Message = message;
            }
        }

        private static string Ineligible(ConvaiSceneTagTarget target)
        {
            GameObject anchor = target.Anchor;
            if (!anchor.scene.IsValid() || !anchor.scene.isLoaded || EditorUtility.IsPersistent(anchor)) return "The anchor is not in a loaded scene.";
            if (!anchor.activeInHierarchy) return "The anchor is inactive.";
            if (anchor.GetComponentInParent<ConvaiCharacter>() || anchor.GetComponentInParent<ConvaiPlayer>()) return "Convai characters and players are not tagged.";
            if (target.Renderers != null)
            {
                Renderer unusable = target.Renderers.FirstOrDefault(r => !SceneTaggerDiscovery.EligibleRenderer(r) || r.gameObject.scene != anchor.scene);
                if (unusable) return $"Renderer '{unusable.name}' is disabled, has no mesh, or is in another scene.";
            }
            return null;
        }
    }

    /// <summary>
    ///     What <see cref="ConvaiSceneTagger.Apply" /> configures besides the name and description.
    /// </summary>
    public sealed class ConvaiSceneTagApplyOptions
    {
        /// <summary>Include the object's position relative to the character in its context. Default <c>true</c>.</summary>
        public bool IncludeSpatialContext { get; set; } = true;

        /// <summary>Let characters look at the object. Default <c>true</c>.</summary>
        public bool EnableGaze { get; set; } = true;

        /// <summary>Add a <c>ConvaiActionTarget</c> so characters can act on the object. Default <c>true</c>.</summary>
        public bool CreateActionTargets { get; set; } = true;
    }

    /// <summary>
    ///     What happened to one result in <see cref="ConvaiSceneTagger.Apply" />.
    /// </summary>
    public enum ConvaiSceneTagApplyOutcome
    {
        /// <summary>The metadata was written.</summary>
        Applied = 0,

        /// <summary>Nothing was written because the result is not tagged.</summary>
        NotTagged = 1,

        /// <summary>The name or description is empty. Longer text is not an error: Apply shortens it to fit.</summary>
        InvalidText = 2,

        /// <summary>The object moved or changed since it was captured, or was removed. Tag it again.</summary>
        ObjectChanged = 3,

        /// <summary>The object already has metadata that was authored by hand. It was kept.</summary>
        AuthoredMetadataPreserved = 4,

        /// <summary>A component generated by an earlier apply was edited by hand. It was kept.</summary>
        EditedComponentsPreserved = 5,

        /// <summary>
        ///     The object belongs to a logical group created in the Scene Auto Tagger window, which shares one description.
        ///     The group was kept; edit it in the window.
        /// </summary>
        LogicalGroupPreserved = 6
    }

    /// <summary>
    ///     Outcome of <see cref="ConvaiSceneTagger.Apply" /> for one result.
    /// </summary>
    public sealed class ConvaiSceneTagApplyItem
    {
        internal ConvaiSceneTagApplyItem(string id, ConvaiSceneTagApplyOutcome outcome)
        {
            Id = id;
            Outcome = outcome;
        }

        /// <summary>The target's caller-owned ID.</summary>
        public string Id { get; }

        /// <summary>What happened.</summary>
        public ConvaiSceneTagApplyOutcome Outcome { get; }
    }

    /// <summary>
    ///     Result of <see cref="ConvaiSceneTagger.Apply" />.
    /// </summary>
    public sealed class ConvaiSceneTagApplyResult
    {
        internal ConvaiSceneTagApplyResult(IReadOnlyList<ConvaiSceneTagApplyItem> items) => Items = items;

        /// <summary>One entry per input result, in input order.</summary>
        public IReadOnlyList<ConvaiSceneTagApplyItem> Items { get; }

        /// <summary>Number of results whose metadata was written.</summary>
        public int AppliedCount => Items.Count(item => item.Outcome == ConvaiSceneTagApplyOutcome.Applied);
    }
}
