using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneTagging;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.SceneTagging
{
    /// <summary>
    ///     Window runs that meet slow, failing or changing conditions keep going and explain what happened.
    /// </summary>
    public sealed class SceneTaggerSessionRecoveryTests
    {
        private Scene _scene;
        private byte[] _png;
        private int _cubes;
        private readonly List<SceneTaggerRequest> _requests = new();

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            _png = texture.EncodeToPNG();
            Object.DestroyImmediate(texture);
            _cubes = 0; _requests.Clear();
        }

        [TearDown]
        public void TearDown() { if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene); }

        // Each cube gets its own scale and place, so no two rows share a capture or an analysis.
        private SceneTaggerRow Row(string name, bool captured = true)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            SceneManager.MoveGameObjectToScene(go, _scene);
            go.transform.position = Vector3.right * 3 * _cubes;
            go.transform.localScale = Vector3.one * (1 + .1f * _cubes++);
            SceneTaggerRow row = SceneTaggerDiscovery.Create(go, true);
            if (captured) { row.Evidence = new SceneTaggerEvidence { Png = _png }; row.PendingAnalysis = true; }
            return row;
        }

        private SceneTaggerSession Session(params SceneTaggerRow[] rows)
        {
            var session = new SceneTaggerSession
            {
                Credentials = () => ("fixture", "http://127.0.0.1"), Analyze = Describe,
                Capture = (_, _, _, _) => Task.FromResult(new SceneTaggerEvidence { Png = _png })
            };
            session.Settings.CharacterId = "fixture";
            session.Settings.Grouping = SceneTaggerGrouping.KeepSeparate;
            session.Rows.AddRange(rows);
            return session;
        }

        // Answers every target cell.
        private Task<SceneTaggerResponse> Describe(SceneTaggerRequest request, CancellationToken token)
        {
            _requests.Add(request);
            var response = new SceneTaggerResponse { HttpStatus = 200 };
            for (int i = 0; i < request.Cells.Length; i++)
                if (!request.Cells[i].ContextOnly)
                    response.Objects.Add(new SceneTaggerObjectResult { Index = i + 1, Id = request.Cells[i].Id, Name = "Object", Description = "A visible object.", Confidence = .9f });
            return Task.FromResult(response);
        }

        private Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> Status(int http) => (request, _) =>
        {
            _requests.Add(request);
            return Task.FromResult(new SceneTaggerResponse { HttpStatus = http, Error = "Vision returned HTTP " + http + "." });
        };

        [Test]
        public async Task SplitRetriesSendOnlyTheirTargets()
        {
            SceneTaggerRow[] targets = Enumerable.Range(0, 4).Select(i => Row("Target " + i)).ToArray();
            SceneTaggerRow neighbour = Row("Neighbour");
            neighbour.PendingAnalysis = false; neighbour.Status = SceneTaggerStatus.Ready; neighbour.Name = "Bench"; neighbour.Description = "A bench.";
            SceneTaggerSession session = Session(targets.Append(neighbour).ToArray());
            session.Analyze = (request, token) => _requests.Count == 0 ? Status(504)(request, token) : Describe(request, token);

            await session.RunAsync(targets);

            Assert.That(_requests.Select(r => r.Cells.Length), Is.EqualTo(new[] { 5, 2, 2 }), "The first sheet adds a nearby context cell; the smaller retries do not.");
            Assert.That(targets.Select(r => r.Status), Is.All.EqualTo(SceneTaggerStatus.Ready));
            Assert.That(session.Progress, Does.StartWith("Review ready"));
        }

        [Test]
        public async Task GatewayTimeoutsReadAsPlainLanguageOnRows()
        {
            SceneTaggerRow row = Row("Statue");
            SceneTaggerSession session = Session(row);
            session.Analyze = Status(504);

            await session.RunAsync(new[] { row });

            Assert.That(_requests, Has.Count.EqualTo(2), "One smaller retry per object.");
            Assert.That(row.Error, Does.StartWith("Convai Vision took too long"));
            Assert.That(row.Status, Is.EqualTo(SceneTaggerStatus.Attention));
            Assert.That(session.LastError, Is.Empty, "A timeout belongs to the object, not the run.");
            Assert.That(session.Progress, Does.StartWith("Review ready"));
        }

        [TestCase(401), TestCase(403)]
        public async Task AccountFailureStopsTheRunAndExplainsTheRemainingRows(int http)
        {
            SceneTaggerRow[] rows = Enumerable.Range(0, 17).Select(i => Row("Crate " + i)).ToArray();
            SceneTaggerSession session = Session(rows);
            session.Analyze = Status(http);

            await session.RunAsync(rows);

            // 17 rows need two Fast sheets. The fake answers synchronously, so the second sheet is never sent.
            Assert.That(_requests, Has.Count.EqualTo(1));
            Assert.That(session.LastError, Is.Not.Empty.And.Not.Contain("HTTP"));
            Assert.That(rows.Select(r => r.Error), Is.All.EqualTo(session.LastError));
            Assert.That(rows.Select(r => r.Status), Is.All.EqualTo(SceneTaggerStatus.Attention));
            Assert.That(session.State, Is.EqualTo(SceneTaggerState.NeedsAttention));
            Assert.That(session.Progress, Does.StartWith("Analysis stopped"));
        }

        [Test]
        public async Task ObjectDeletedDuringCaptureIsFlaggedAndTheRunContinues()
        {
            SceneTaggerRow deleted = Row("Deleted", false), kept = Row("Kept", false);
            SceneTaggerSession session = Session(deleted, kept);
            // What capture does when its object is destroyed or its scene closes mid-capture.
            session.Capture = (row, _, _, _) => row == deleted
                ? Task.FromException<SceneTaggerEvidence>(new OperationCanceledException("The captured scene object is no longer available."))
                : Task.FromResult(new SceneTaggerEvidence { Png = _png });

            await session.RunAsync(new[] { deleted, kept });

            Assert.That(session.Busy, Is.False);
            Assert.That(deleted.Status, Is.EqualTo(SceneTaggerStatus.Attention));
            Assert.That(deleted.Error, Does.Contain("deleted"));
            Assert.That(kept.Status, Is.EqualTo(SceneTaggerStatus.Ready), kept.Error);
            Assert.That(session.State, Is.EqualTo(SceneTaggerState.NeedsAttention));
            Assert.That(session.Progress, Does.StartWith("Review ready"));
        }

        [Test]
        public async Task QueuedRowsAreTheRunsTargetsStillWaiting()
        {
            SceneTaggerRow first = Row("First", false), second = Row("Second", false), other = Row("Not in run", false);
            SceneTaggerSession session = Session(first, second, other);
            var gate = new TaskCompletionSource<SceneTaggerEvidence>();
            session.Capture = (_, _, _, _) => gate.Task;

            Task run = session.RunAsync(new[] { first, second });
            Assert.That(session.IsQueued(first), Is.False, "Capturing, not waiting.");
            Assert.That(session.IsQueued(second), Is.True);
            Assert.That(session.IsQueued(other), Is.False);
            gate.SetResult(new SceneTaggerEvidence { Png = _png });
            await run;

            Assert.That(new[] { first, second, other }.Select(session.IsQueued), Is.All.False);
            Assert.That(second.Status, Is.EqualTo(SceneTaggerStatus.Ready), second.Error);
        }

        [Test]
        public async Task ObjectsOverTheNativeRendererLimitNeedAttentionBeforeCapture()
        {
            var root = new GameObject("Huge object");
            SceneManager.MoveGameObjectToScene(root, _scene);
            Mesh mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            for (int i = 0; i <= ConvaiSceneTagTarget.MaxRenderers; i++)
            {
                var piece = new GameObject("Piece " + i);
                piece.transform.SetParent(root.transform, false);
                piece.transform.localPosition = new Vector3(i % 64, i / 64, 0);
                piece.AddComponent<MeshFilter>().sharedMesh = mesh;
                piece.AddComponent<MeshRenderer>();
            }
            SceneTaggerRow row = SceneTaggerDiscovery.Create(root, true);
            SceneTaggerSession session = Session(row);
            int captures = 0;
            session.Capture = (_, _, _, _) => { captures++; return Task.FromResult(new SceneTaggerEvidence { Png = _png }); };

            await session.RunAsync(new[] { row });

            Assert.That(captures, Is.Zero);
            Assert.That(row.Status, Is.EqualTo(SceneTaggerStatus.Attention));
            Assert.That(row.Error, Does.Contain("Too many mesh parts").And.Contain((ConvaiSceneTagTarget.MaxRenderers + 1).ToString()));
        }

        [Test]
        public async Task CacheThatCannotBeSavedDoesNotFailTheRun()
        {
            // A directory where the temporary cache file goes makes the write fail, like a locked file on Windows.
            const string blocked = "Library/ConvaiSceneTagger/cache.json.tmp";
            if (File.Exists(blocked)) File.Delete(blocked);
            Directory.CreateDirectory(blocked);
            try
            {
                SceneTaggerRow row = Row("Cached");
                SceneTaggerSession session = Session(row);
                session.Settings.CacheEnabled = true;
                LogAssert.Expect(LogType.Warning, new Regex("metadata cache"));

                await session.RunAsync(new[] { row });

                Assert.That(session.State, Is.EqualTo(SceneTaggerState.ReviewReady));
                Assert.That(session.LastError, Is.Empty);
                Assert.That(row.Status, Is.EqualTo(SceneTaggerStatus.Ready));
            }
            finally { Directory.Delete(blocked, true); }
        }

        [Test]
        public void FailuresReadAsPlainLanguageWithoutServerText()
        {
            string Text(SceneTaggerResponse response) => SceneTaggerEngine.Describe(SceneTaggerEngine.Classify(response), response);
            Assert.That(Text(new SceneTaggerResponse { HttpStatus = 504, Error = "Vision returned HTTP 504." }),
                Does.StartWith("Convai Vision took too long").And.EndWith("(HTTP 504)"));
            Assert.That(Text(new SceneTaggerResponse { NativeStatus = SceneTaggerResponse.NativeRequestFailed, TimedOut = true }),
                Does.StartWith("Convai Vision took too long").And.Not.Contain("HTTP"));
            Assert.That(Text(new SceneTaggerResponse { HttpStatus = 500, Error = "Vision returned HTTP 500." }),
                Does.Not.Contain("Vision returned").And.EndWith("(HTTP 500)"));
        }

        [Test]
        public async Task RateLimitRetryReturnsTheStatusToWaiting()
        {
            var statuses = new List<string>();
            int calls = 0;
            await SceneTaggerEngine.RequestWithRetriesAsync((_, _) => Task.FromResult(new SceneTaggerResponse { HttpStatus = ++calls == 1 ? 429 : 200 }),
                new SceneTaggerRequest(), default, TimeSpan.Zero, statuses.Add);
            Assert.That(calls, Is.EqualTo(2));
            Assert.That(statuses, Has.Count.EqualTo(2));
            Assert.That(statuses.Last(), Is.EqualTo(SceneTaggerEngine.WaitingStatus), "The rate-limit wait message must not outlive the wait.");
        }
    }
}
