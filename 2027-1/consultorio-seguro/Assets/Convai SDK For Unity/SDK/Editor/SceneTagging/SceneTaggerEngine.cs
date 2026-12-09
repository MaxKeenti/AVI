using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Runtime.SceneMetadata;
using Convai.Runtime.SceneTagging;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Editor.SceneTagging
{
    /// <summary>
    ///     Request, retry and response-matching steps shared by the Scene Auto Tagger window and
    ///     <see cref="ConvaiSceneTagger" />. Review state (revisions, retakes, notes) stays with the caller.
    /// </summary>
    internal static class SceneTaggerEngine
    {
        internal static readonly TimeSpan ThrottleDelay = TimeSpan.FromSeconds(20);
        internal const string WaitingStatus = "Waiting for Convai Vision…";
        internal const string DeletedDuringCapture = "The object was deleted or its scene was closed during capture.";

        internal static (string key, string url) ProjectCredentials()
        {
            ConvaiSettings settings = ConvaiSettings.Instance;
            return (settings?.ApiKey, ConvaiRestOptionsFactory.ResolveRestBaseUrl(
                settings?.ApiEnvironment ?? ConvaiApiEnvironment.Production, settings?.RestBaseUrlOverride));
        }

        internal static SceneTaggerRequest BuildRequest(IReadOnlyList<SceneTaggerRow> rows, int targetCount, SceneTaggerSettings settings, string apiKey, string baseUrl) => new()
        {
            ApiKey = apiKey, BaseUrl = baseUrl, CharacterId = settings.CharacterId, SceneDescription = settings.SceneDescription, Focus = settings.Focus,
            Png = ComposeSheet(rows, settings), Cells = rows.Select((r, i) => new SceneTaggerCell
            { Id = r.Id, ContextOnly = i >= targetCount, Name = r.Name, Description = r.Description, Note = i < targetCount ? r.Note : "" }).ToArray()
        };

        internal static async Task<SceneTaggerResponse> RequestWithRetriesAsync(Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> analyze,
            SceneTaggerRequest request, CancellationToken token, TimeSpan throttleDelay, Action<string> status)
        {
            int throttles = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                SceneTaggerResponse response = await analyze(request, token);
                if (response.HttpStatus != 429 || throttles++ >= 3) return response;
                status?.Invoke($"Convai Vision is rate limited. Retrying in {throttleDelay.TotalSeconds:0} seconds…");
                await Task.Delay(throttleDelay, token);
                status?.Invoke(WaitingStatus);
            }
        }

        /// <summary>
        ///     Server and transport failures that a smaller batch may survive. The same request is never resent: a 5xx
        ///     can follow model work, and a transport failure may have reached the service.
        /// </summary>
        internal static bool CanSplitRetry(SceneTaggerResponse response) => response.HttpStatus >= 500 || response.HttpStatus == 0 && response.CanRetryTransport;

        /// <summary>Failures that would repeat for every request of the run, so later requests are not sent.</summary>
        internal static bool StopsRun(ConvaiSceneTagFailure failure) =>
            failure is ConvaiSceneTagFailure.Unauthorized or ConvaiSceneTagFailure.UsageLimitReached or ConvaiSceneTagFailure.NativeCoreUnavailable;

        /// <summary>Plain-language text for a failed response. Never includes server bodies or credentials.</summary>
        internal static string Describe(ConvaiSceneTagFailure failure, SceneTaggerResponse response) => failure switch
        {
            // The gateway in front of Vision answers 504 after about 30 seconds; a smaller sheet answers sooner.
            _ when response.TimedOut || response.HttpStatus is 502 or 503 or 504 =>
                "Convai Vision took too long to answer. Retry this object; smaller batches usually succeed." + (response.HttpStatus > 0 ? $" (HTTP {response.HttpStatus})" : ""),
            ConvaiSceneTagFailure.Unauthorized => "Convai rejected the API key, or the key has no access to this character.",
            ConvaiSceneTagFailure.UsageLimitReached => "The Convai plan's usage limit is reached.",
            ConvaiSceneTagFailure.RateLimited => "Convai Vision stayed rate limited after three retries. Try again in a minute.",
            ConvaiSceneTagFailure.InvalidRequest => response.HttpStatus == 0
                ? "The native client rejected the request before sending it."
                : $"Convai Vision rejected the request. (HTTP {response.HttpStatus})",
            ConvaiSceneTagFailure.NativeCoreUnavailable => response.Error ?? "The Scene Auto Tagger native libraries are unavailable.",
            // Native status 7 covers both no response and an answer the native client could not read.
            ConvaiSceneTagFailure.NetworkError => "No usable answer arrived: Convai could not be reached, or its answer could not be read. Check the network connection and try again.",
            _ => response.HttpStatus > 0 ? $"Convai Vision could not process the request. Try again in a moment. (HTTP {response.HttpStatus})"
                : response.Error ?? "Convai Vision request failed."
        };

        /// <summary>
        ///     Asks Convai Vision to describe a whole view. Returns the one matching entry with a description, or
        ///     <c>null</c> with the failure and its plain-language text.
        /// </summary>
        internal static async Task<(SceneTaggerObjectResult item, ConvaiSceneTagFailure failure, string message)> DraftSceneContextAsync(
            Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> analyze, byte[] png, string characterId,
            (string key, string url) credentials, TimeSpan throttleDelay, Action<string> status, CancellationToken token)
        {
            const string id = "scene-context";
            var request = new SceneTaggerRequest
            {
                SceneContext = true, ApiKey = credentials.key, BaseUrl = credentials.url, CharacterId = characterId, Png = png,
                Cells = new[] { new SceneTaggerCell { Id = id } }
            };
            SceneTaggerResponse response;
            try { response = await RequestWithRetriesAsync(analyze, request, token, throttleDelay, status); }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception) { return (null, ConvaiSceneTagFailure.InvalidResponse, "The vision response could not be read: " + exception.Message); }
            token.ThrowIfCancellationRequested();
            if (response.HttpStatus < 200 || response.HttpStatus >= 300)
            {
                ConvaiSceneTagFailure failure = Classify(response);
                return (null, failure, Describe(failure, response));
            }
            // Name and confidence are optional for a draft; only the description is required.
            SceneTaggerObjectResult[] matches = response.Objects.Where(o => o.Index == 1 && o.Id == id).ToArray();
            return matches.Length == 1 && !string.IsNullOrWhiteSpace(matches[0].Description)
                ? (matches[0], ConvaiSceneTagFailure.None, "")
                : (null, ConvaiSceneTagFailure.InvalidResponse, "The response did not describe the image that was sent.");
        }

        /// <summary>
        ///     Sends one contact sheet for <paramref name="targets" /> and reports each target to <paramref name="run" />.
        ///     A first attempt that fails on the server or transport is retried once in smaller groups, and targets missing
        ///     from a successful answer are retried once on their own.
        /// </summary>
        internal static async Task AnalyzeBatchAsync(SceneTaggerBatchRun run, SceneTaggerRow[] targets, CancellationToken token, bool recover = true)
        {
            run.Begin(targets);
            try
            {
                if (run.StopFailure != ConvaiSceneTagFailure.None) { run.NotSent(targets); return; }
                var rows = targets.ToList();
                // The first attempt fills free cells with the nearest other rows as context only. Retries send their
                // targets alone, so the sheet and the answer stay small. Validation is costly, so it runs in distance
                // order only until the sheet is full.
                if (recover)
                {
                    Vector3 center = targets.Aggregate(Vector3.zero, (sum, r) => sum + r.Bounds.center) / targets.Length;
                    rows.AddRange(run.ContextCandidates.Where(r => !targets.Contains(r))
                        .OrderBy(r => (r.Bounds.center - center).sqrMagnitude).ThenBy(r => r.Id, StringComparer.Ordinal)
                        .Where(SceneTaggerDiscovery.Validate).Take(run.Settings.Grid * run.Settings.Grid - rows.Count));
                }
                SceneTaggerRequest request;
                try { request = BuildRequest(rows, targets.Length, run.Settings, run.Credentials.key, run.Credentials.url); }
                catch (Exception exception)
                {
                    foreach (SceneTaggerRow row in targets.Where(run.IsCurrent)) run.PrepareFailed(row, "The captured image could not be prepared: " + exception.Message);
                    return;
                }
                run.Sending(targets);
                try
                {
                    SceneTaggerResponse response = await RequestWithRetriesAsync(run.Analyze, request, token, run.ThrottleDelay, run.ShowStatus);
                    token.ThrowIfCancellationRequested();
                    if (recover && CanSplitRetry(response))
                    {
                        run.ShowStatus(targets.Length > 1 ? "Convai Vision did not answer. Retrying smaller groups once…" : "Convai Vision did not answer. Retrying once…");
                        // One server/transport retry per target. Smaller groups shorten response generation; they run
                        // one after another inside the caller's concurrency slot.
                        run.Requeue(targets);
                        int size = Math.Max(1, (targets.Length + 1) / 2);
                        for (int start = 0; start < targets.Length; start += size)
                            await AnalyzeBatchAsync(run, targets.Skip(start).Take(size).ToArray(), token, false);
                        run.ShowStatus(WaitingStatus);
                        return;
                    }
                    bool success = response.HttpStatus >= 200 && response.HttpStatus < 300;
                    ConvaiSceneTagFailure failure = success ? ConvaiSceneTagFailure.InvalidResponse : Classify(response);
                    string error = success ? "The response did not match this object." : Describe(failure, response);
                    if (!success && StopsRun(failure)) run.Stop(failure, error);
                    var missing = new List<SceneTaggerRow>();
                    for (int i = 0; i < targets.Length; i++)
                    {
                        SceneTaggerRow row = targets[i];
                        if (!run.IsCurrent(row)) continue;
                        if (!SceneTaggerDiscovery.Validate(row)) { run.GeometryChanged(row); continue; }
                        SceneTaggerObjectResult result = Match(response, i + 1, row.Id);
                        if (result == null) { run.Failed(row, failure, error); if (success) missing.Add(row); continue; }
                        // A note asks for a different answer; the same name and description again is not a correction.
                        if (!string.IsNullOrWhiteSpace(row.Note) && SceneTaggerText.Normalize(result.Name, ConvaiWorldObject.MaxNameLength) == row.Name &&
                            SceneTaggerText.Normalize(result.Description, ConvaiWorldObject.MaxDescriptionLength) == row.Description)
                        { run.Failed(row, ConvaiSceneTagFailure.InvalidResponse, "The correction did not change the name or description. Refine or clear the note and try again."); continue; }
                        run.Matched(row, result);
                    }
                    if (recover && missing.Count > 0) await AnalyzeBatchAsync(run, missing.ToArray(), token, false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    foreach (SceneTaggerRow row in targets.Where(run.IsCurrent)) run.Failed(row, ConvaiSceneTagFailure.InvalidResponse, "The vision response could not be read: " + exception.Message);
                }
            }
            finally { run.End(targets); }
        }

        internal static async Task<SceneTaggerEvidence> CaptureAsync(SceneTaggerRow row, SceneTaggerSettings settings, uint flags, CancellationToken token)
        {
            using var capture = new SceneTaggerCaptureService(row, 384);
            return await capture.CaptureAsync(settings, token, flags);
        }

        /// <summary>
        ///     The single, well-formed object the service returned for sheet cell <paramref name="index" /> (1-based) with
        ///     echo ID <paramref name="id" />, or <c>null</c> when the response is not a success or does not match exactly.
        /// </summary>
        internal static SceneTaggerObjectResult Match(SceneTaggerResponse response, int index, string id)
        {
            if (response.HttpStatus < 200 || response.HttpStatus >= 300) return null;
            var matches = response.Objects.Where(o => o.Index == index).ToArray();
            if (matches.Length != 1 || matches[0].Id != id || response.Objects.Count(o => o.Id == id) != 1) return null;
            SceneTaggerObjectResult result = matches[0];
            return string.IsNullOrWhiteSpace(result.Name) || string.IsNullOrWhiteSpace(result.Description) ||
                !float.IsFinite(result.Confidence) || result.Confidence < 0 || result.Confidence > 1 ? null : result;
        }

        /// <summary>Maps a failed response to its public failure type. Responses carry no server body text.</summary>
        internal static ConvaiSceneTagFailure Classify(SceneTaggerResponse response) => response.HttpStatus switch
        {
            0 when response.NativeStatus is SceneTaggerResponse.NativeTransportUnavailable or SceneTaggerResponse.NativeUnsupportedAbi
                or SceneTaggerResponse.NativeInternalError => ConvaiSceneTagFailure.NativeCoreUnavailable,
            0 when response.NativeStatus == SceneTaggerResponse.NativeInvalidArgument => ConvaiSceneTagFailure.InvalidRequest,
            0 when response.NativeStatus == SceneTaggerResponse.NativeRequestFailed => ConvaiSceneTagFailure.NetworkError,
            0 => ConvaiSceneTagFailure.ServiceError,
            400 or 413 => ConvaiSceneTagFailure.InvalidRequest,
            401 => ConvaiSceneTagFailure.Unauthorized,
            403 => ConvaiSceneTagFailure.UsageLimitReached,
            429 => ConvaiSceneTagFailure.RateLimited,
            >= 200 and < 300 => ConvaiSceneTagFailure.InvalidResponse,
            _ => ConvaiSceneTagFailure.ServiceError
        };

        internal static byte[] ComposeSheet(IReadOnlyList<SceneTaggerRow> rows, SceneTaggerSettings settings)
        {
            int side = settings.Grid * settings.CellSize;
            var sheet = new Texture2D(side, side, TextureFormat.RGBA32, false);
            var clear = new Color32[side * side];
            for (int i = 0; i < clear.Length; i++) clear[i] = new Color32(30, 30, 30, 255);
            sheet.SetPixels32(clear);
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    try
                    {
                        if (!source.LoadImage(rows[i].Evidence.Png)) throw new InvalidDataException("Saved image could not be decoded.");
                        int x = i % settings.Grid * settings.CellSize, y = side - (i / settings.Grid + 1) * settings.CellSize;
                        Color32[] cell = ResizePixels(source, settings.CellSize);
                        DrawNumber(cell, settings.CellSize, i + 1);
                        sheet.SetPixels32(x, y, settings.CellSize, settings.CellSize, cell);
                    }
                    finally { Object.DestroyImmediate(source); }
                }
                sheet.Apply();
                return sheet.EncodeToPNG();
            }
            finally { Object.DestroyImmediate(sheet); }
        }
        private static Color32[] ResizePixels(Texture2D source, int size)
        {
            var pixels = new Color32[size * size];
            Color32[] input = source.GetPixels32();
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float sx = Mathf.Clamp((x + .5f) * source.width / size - .5f, 0, source.width - 1);
                float sy = Mathf.Clamp((y + .5f) * source.height / size - .5f, 0, source.height - 1);
                int x0 = (int)sx, y0 = (int)sy, x1 = Mathf.Min(x0 + 1, source.width - 1), y1 = Mathf.Min(y0 + 1, source.height - 1);
                pixels[y * size + x] = Color32.Lerp(Color32.Lerp(input[y0 * source.width + x0], input[y0 * source.width + x1], sx - x0),
                    Color32.Lerp(input[y1 * source.width + x0], input[y1 * source.width + x1], sx - x0), sy - y0);
            }
            return pixels;
        }
        private static readonly string[] Digits = { "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001", "111100111001111", "111100111101111", "111001010010010", "111101111101111", "111101111001111" };
        private static void DrawNumber(Color32[] pixels, int side, int number)
        {
            string text = number.ToString();
            for (int y = side - 32; y < side; y++) for (int x = 0; x < text.Length * 20 + 12; x++) pixels[y * side + x] = new Color32(0, 0, 0, 255);
            for (int d = 0; d < text.Length; d++) for (int y = 0; y < 5; y++) for (int x = 0; x < 3; x++)
                if (Digits[text[d] - '0'][y * 3 + x] == '1')
                    for (int dy = 0; dy < 4; dy++) for (int dx = 0; dx < 4; dx++) pixels[(side - 6 - y * 4 - dy) * side + 6 + d * 20 + x * 4 + dx] = new Color32(255, 255, 255, 255);
        }
    }

    /// <summary>
    ///     One analysis run: what <see cref="SceneTaggerEngine.AnalyzeBatchAsync" /> sends, and how its caller records each
    ///     target. Review state, text normalisation and caching stay with the caller.
    /// </summary>
    internal abstract class SceneTaggerBatchRun
    {
        internal readonly SceneTaggerSettings Settings;
        internal readonly (string key, string url) Credentials;
        internal readonly Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> Analyze;
        internal readonly TimeSpan ThrottleDelay;

        protected SceneTaggerBatchRun(SceneTaggerSettings settings, (string key, string url) credentials,
            Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> analyze, TimeSpan throttleDelay)
        {
            Settings = settings; Credentials = credentials; Analyze = analyze; ThrottleDelay = throttleDelay;
        }

        /// <summary>The failure that would repeat for every later request, so they are not sent. <c>None</c> while the run continues.</summary>
        internal ConvaiSceneTagFailure StopFailure { get; private set; }
        internal string StopMessage { get; private set; } = "";

        internal void Stop(ConvaiSceneTagFailure failure, string message)
        {
            if (StopFailure != ConvaiSceneTagFailure.None) return;
            StopFailure = failure; StopMessage = message;
            OnStopped();
        }

        /// <summary>Rows of this run that may fill free sheet cells as context.</summary>
        internal abstract IEnumerable<SceneTaggerRow> ContextCandidates { get; }
        internal abstract void Matched(SceneTaggerRow row, SceneTaggerObjectResult result);
        internal abstract void Failed(SceneTaggerRow row, ConvaiSceneTagFailure failure, string message);
        /// <summary>The object moved or changed after capture, so the answer no longer describes it.</summary>
        internal abstract void GeometryChanged(SceneTaggerRow row);
        internal virtual void PrepareFailed(SceneTaggerRow row, string message) => Failed(row, ConvaiSceneTagFailure.InvalidRequest, message);
        /// <summary>False when the row changed while its request was in flight; its answer is then dropped.</summary>
        internal virtual bool IsCurrent(SceneTaggerRow row) => true;
        internal virtual void Begin(SceneTaggerRow[] targets) { }
        internal virtual void NotSent(SceneTaggerRow[] targets) { }
        internal virtual void Sending(SceneTaggerRow[] targets) { }
        internal virtual void Requeue(SceneTaggerRow[] targets) { }
        internal virtual void End(SceneTaggerRow[] targets) { }
        internal virtual void ShowStatus(string text) { }
        protected virtual void OnStopped() { }
    }

    /// <summary>
    ///     Cancels every in-flight Scene Auto Tagger run when the Editor can no longer continue one: before a script
    ///     reload, when entering Play Mode, and when Unity is asked to quit while native requests are active.
    /// </summary>
    [InitializeOnLoad]
    internal static class SceneTaggerRuns
    {
        private static readonly HashSet<CancellationTokenSource> Active = new();

        static SceneTaggerRuns()
        {
            AssemblyReloadEvents.beforeAssemblyReload += CancelAll;
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingEditMode) CancelAll(); };
        }

        internal static int Count => Active.Count;

        internal static CancellationTokenSource Begin(CancellationToken caller)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(caller);
            Active.Add(source);
            return source;
        }

        internal static void End(CancellationTokenSource source)
        {
            Active.Remove(source);
            source.Dispose();
        }

        internal static void CancelAll()
        {
            foreach (CancellationTokenSource source in Active.ToArray()) source.Cancel();
        }
    }
}
