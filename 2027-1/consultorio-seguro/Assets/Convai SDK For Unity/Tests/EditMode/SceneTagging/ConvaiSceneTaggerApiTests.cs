using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneMetadata;
using Convai.Runtime.SceneTagging;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.SceneTagging
{
    /// <summary>
    ///     Public Scene Auto Tagger API with test doubles for the native Core, capture and credentials.
    /// </summary>
    public sealed class ConvaiSceneTaggerApiTests
    {
        private const string CharacterId = "4c1e7d0a-2f6b-4a8e-9c3d-5b7a1e2f3c4d";
        private Scene _scene;
        private byte[] _png;
        private Func<(string key, string url)> _credentials;
        private Action _loadCore;
        private Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> _analyze;
        private Func<SceneTaggerRow, SceneTaggerSettings, uint, CancellationToken, Task<SceneTaggerEvidence>> _capture;
        private TimeSpan _throttle;
        private Func<Camera, CancellationToken, Task<byte[]>> _captureView;
        private readonly List<SceneTaggerRequest> _requests = new();
        private readonly List<SceneTaggerRow> _captured = new();

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            _png = texture.EncodeToPNG();
            Object.DestroyImmediate(texture);
            _credentials = ConvaiSceneTagger.Credentials; _loadCore = ConvaiSceneTagger.LoadCore;
            _analyze = ConvaiSceneTagger.Analyze; _capture = ConvaiSceneTagger.Capture; _throttle = ConvaiSceneTagger.ThrottleDelay;
            _captureView = ConvaiSceneTagger.CaptureView;
            ConvaiSceneTagger.Credentials = () => ("test-key", "https://example.invalid");
            ConvaiSceneTagger.LoadCore = () => { };
            ConvaiSceneTagger.ThrottleDelay = TimeSpan.Zero;
            SceneTaggerSettings.CellSizeOverride = 64; // still fits the two-digit cell number label
            ConvaiSceneTagger.Capture = (row, _, _, _) => { _captured.Add(row); return Task.FromResult(new SceneTaggerEvidence { Png = _png }); };
            ConvaiSceneTagger.Analyze = Describe;
            _requests.Clear(); _captured.Clear(); _cubes = 0;
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiSceneTagger.Credentials = _credentials; ConvaiSceneTagger.LoadCore = _loadCore;
            ConvaiSceneTagger.Analyze = _analyze; ConvaiSceneTagger.Capture = _capture; ConvaiSceneTagger.ThrottleDelay = _throttle;
            ConvaiSceneTagger.CaptureView = _captureView;
            SceneTaggerSettings.CellSizeOverride = null;
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
        }

        // Answers every target cell, in reverse order, with a name derived from the cell position.
        private Task<SceneTaggerResponse> Describe(SceneTaggerRequest request, CancellationToken token)
        {
            _requests.Add(request);
            var response = new SceneTaggerResponse { HttpStatus = 200 };
            for (int i = request.Cells.Length - 1; i >= 0; i--)
                if (!request.Cells[i].ContextOnly)
                    response.Objects.Add(new SceneTaggerObjectResult { Index = i + 1, Id = request.Cells[i].Id, Name = "Object " + (i + 1), Description = "Description " + (i + 1), Confidence = .9f });
            return Task.FromResult(response);
        }

        private Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> Status(int http, int native = 0) => (request, _) =>
        {
            _requests.Add(request);
            return Task.FromResult(new SceneTaggerResponse { HttpStatus = http, NativeStatus = native, CanRetryTransport = native == SceneTaggerResponse.NativeRequestFailed });
        };

        private int _cubes;

        // Each cube gets its own scale: identical geometry is deliberately captured and analyzed once.
        private GameObject Cube(string name, Vector3 position = default)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            SceneManager.MoveGameObjectToScene(go, _scene);
            go.transform.position = position;
            go.transform.localScale = Vector3.one * (1 + .1f * _cubes++);
            return go;
        }

        private static ConvaiSceneTagRequest Request(params ConvaiSceneTagTarget[] targets)
        {
            var request = new ConvaiSceneTagRequest { CharacterId = CharacterId };
            foreach (ConvaiSceneTagTarget target in targets) request.Targets.Add(target);
            return request;
        }

        [Test]
        public async Task TagAsyncReturnsResultsByCallerIdWithoutChangingTheScene()
        {
            GameObject lamp = Cube("Lamp"), chair = Cube("Chair", Vector3.right * 3);
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("lamp-1", lamp), new ConvaiSceneTagTarget("chair-1", chair)));

            Assert.That(result.Succeeded, Is.True, result.Message);
            Assert.That(result.Objects.Select(o => o.Id), Is.EqualTo(new[] { "lamp-1", "chair-1" }));
            Assert.That(result.Objects.Select(o => o.Status), Is.All.EqualTo(ConvaiSceneTagObjectStatus.Tagged));
            Assert.That(result.Objects.Select(o => o.Name), Is.EqualTo(new[] { "Object 1", "Object 2" }), "Results map back by cell even when the response is out of order.");
            Assert.That(_requests.Single().Cells.Select(c => c.Id), Has.None.EqualTo("lamp-1").And.None.EqualTo("chair-1"), "Caller IDs are never sent.");
            Assert.That(lamp.GetComponent<ConvaiWorldObject>(), Is.Null);
            Assert.That(chair.GetComponent<ConvaiAutoTagOwnership>(), Is.Null);
            Assert.That(_scene.GetRootGameObjects(), Has.Length.EqualTo(2), "TagAsync adds nothing to the scene.");
        }

        [Test]
        public async Task RequestCarriesGuidanceAndQualityDecidesTheSheetSize()
        {
            SceneTaggerSettings.CellSizeOverride = null;
            ConvaiSceneTagRequest request = Request(new ConvaiSceneTagTarget("a", Cube("A")));
            request.SceneDescription = "A small museum gallery"; request.Focus = "Function"; request.Quality = ConvaiSceneTagQuality.Accurate;
            await ConvaiSceneTagger.TagAsync(request);
            SceneTaggerRequest sent = _requests.Single();
            Assert.That(sent.CharacterId, Is.EqualTo(CharacterId));
            Assert.That(sent.SceneDescription, Is.EqualTo("A small museum gallery"));
            Assert.That(sent.Focus, Is.EqualTo("Function"));
            Assert.That(sent.ApiKey, Is.EqualTo("test-key"));
            var sheet = new Texture2D(2, 2);
            try { Assert.That(sheet.LoadImage(sent.Png), Is.True); Assert.That(sheet.width, Is.EqualTo(3 * 512), "Accurate uses a 3x3 grid of 512px cells."); }
            finally { Object.DestroyImmediate(sheet); }
        }

        [TestCase(401, 0, ConvaiSceneTagFailure.Unauthorized)]
        [TestCase(403, 0, ConvaiSceneTagFailure.UsageLimitReached)]
        [TestCase(0, SceneTaggerResponse.NativeTransportUnavailable, ConvaiSceneTagFailure.NativeCoreUnavailable)]
        [TestCase(0, SceneTaggerResponse.NativeUnsupportedAbi, ConvaiSceneTagFailure.NativeCoreUnavailable)]
        public async Task AccountLevelFailuresStopTheRunAfterOneRequest(int http, int native, ConvaiSceneTagFailure expected)
        {
            ConvaiSceneTagger.Analyze = Status(http, native);
            // 17 targets need two Fast sheets (16 cells each). The fake answers synchronously, so the first sheet's
            // failure is known before the second starts and it is never sent. In a real run, sheets already in flight
            // (up to four) still finish; only sheets not yet started are skipped.
            ConvaiSceneTagTarget[] targets = Enumerable.Range(0, 17).Select(i => new ConvaiSceneTagTarget("t" + i, Cube("Crate " + i, Vector3.right * i * 2))).ToArray();
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(targets));

            Assert.That(result.Failure, Is.EqualTo(expected));
            Assert.That(result.Message, Is.Not.Empty);
            Assert.That(_requests, Has.Count.EqualTo(1));
            Assert.That(result.Objects.Take(16).Select(o => o.Failure), Is.All.EqualTo(expected));
            Assert.That(result.Objects.Take(16).Select(o => o.Status), Is.All.EqualTo(ConvaiSceneTagObjectStatus.AnalysisFailed));
            Assert.That(result.Objects[16].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.NotAnalyzed));
        }

        [TestCase(429, 0, ConvaiSceneTagFailure.RateLimited, 4)]
        [TestCase(500, 0, ConvaiSceneTagFailure.ServiceError, 2)]
        [TestCase(400, 0, ConvaiSceneTagFailure.InvalidRequest, 1)]
        [TestCase(0, SceneTaggerResponse.NativeRequestFailed, ConvaiSceneTagFailure.NetworkError, 2)]
        [TestCase(0, 3, ConvaiSceneTagFailure.ServiceError, 1)]
        public async Task RequestFailuresAreTypedPerObject(int http, int native, ConvaiSceneTagFailure expected, int calls)
        {
            ConvaiSceneTagger.Analyze = Status(http, native);
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", Cube("A"))));

            Assert.That(result.Succeeded, Is.True, "Only account-level failures stop the run.");
            Assert.That(result.Objects[0].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.AnalysisFailed));
            Assert.That(result.Objects[0].Failure, Is.EqualTo(expected));
            Assert.That(result.Objects[0].IsTagged, Is.False);
            Assert.That(_requests, Has.Count.EqualTo(calls), "429 waits and resends three times; server and transport failures retry once in a smaller group.");
        }

        [Test]
        public async Task SplitRetriesAfterAServerTimeoutSendOnlyTheirTargets()
        {
            ConvaiSceneTagger.Analyze = (request, token) => _requests.Count == 0 ? Status(504)(request, token) : Describe(request, token);
            ConvaiSceneTagTarget[] targets = Enumerable.Range(0, 17).Select(i => new ConvaiSceneTagTarget("t" + i, Cube("Crate " + i, Vector3.right * i * 2))).ToArray();
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(targets));

            Assert.That(result.Objects.Select(o => o.Status), Is.All.EqualTo(ConvaiSceneTagObjectStatus.Tagged));
            // The fake answers synchronously: the first sheet and its retries finish before the second sheet starts.
            Assert.That(_requests.Select(r => r.Cells.Length), Is.EqualTo(new[] { 16, 8, 8, 16 }),
                "First attempts fill the sheet with context cells; the halves sent after a 504 carry their targets only.");
        }

        [Test]
        public async Task AnObjectDeletedDuringCaptureFailsAloneWithoutCancellingTheRun()
        {
            GameObject kept = Cube("Kept"), deleted = Cube("Deleted", Vector3.right * 3);
            // What capture does when its object is destroyed or its scene closes mid-capture.
            ConvaiSceneTagger.Capture = (row, _, _, _) => row.Target == deleted
                ? Task.FromException<SceneTaggerEvidence>(new OperationCanceledException("The captured scene object is no longer available."))
                : Task.FromResult(new SceneTaggerEvidence { Png = _png });
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("kept", kept), new ConvaiSceneTagTarget("deleted", deleted)));

            Assert.That(result.Succeeded, Is.True, result.Message);
            Assert.That(result.Objects[0].IsTagged, Is.True);
            Assert.That(result.Objects[1].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.CaptureFailed));
            Assert.That(result.Objects[1].Message, Does.Contain("deleted"));
            Assert.That(SceneTaggerRuns.Count, Is.Zero);
        }

        [Test]
        public async Task MismatchedResponseIsInvalidResponseAfterOneRetry()
        {
            ConvaiSceneTagger.Analyze = (request, _) =>
            {
                _requests.Add(request);
                var response = new SceneTaggerResponse { HttpStatus = 200 };
                response.Objects.Add(new SceneTaggerObjectResult { Index = 1, Id = "someone-else", Name = "Wrong", Description = "Wrong", Confidence = .5f });
                return Task.FromResult(response);
            };
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", Cube("A"))));
            Assert.That(result.Objects[0].Failure, Is.EqualTo(ConvaiSceneTagFailure.InvalidResponse));
            Assert.That(result.Objects[0].Name, Is.Empty);
            Assert.That(_requests, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task InvalidRequestsAreRejectedBeforeCaptureOrNetwork()
        {
            GameObject cube = Cube("A"), other = Cube("Other", Vector3.right * 3);
            var cases = new List<ConvaiSceneTagRequest>
            {
                Request(),
                Request(new ConvaiSceneTagTarget("a", cube), new ConvaiSceneTagTarget("a", Cube("B"))),
                Request(new ConvaiSceneTagTarget("", cube)),
                Request(new ConvaiSceneTagTarget("a", null)),
                Request(new ConvaiSceneTagTarget("a", cube, new Renderer[0])),
                new ConvaiSceneTagRequest { CharacterId = "not-a-uuid", Targets = { new ConvaiSceneTagTarget("a", cube) } },
                Request(new ConvaiSceneTagTarget("a", cube), new ConvaiSceneTagTarget("b", cube)),
                Request(new ConvaiSceneTagTarget("a", cube, new[] { other.GetComponent<Renderer>() }), new ConvaiSceneTagTarget("b", Cube("C"), new[] { other.GetComponent<Renderer>() })),
                Request(new ConvaiSceneTagTarget("a", cube), new ConvaiSceneTagTarget("b", Cube("D"), new[] { cube.GetComponent<Renderer>() })),
                Request(new ConvaiSceneTagTarget("a", cube, note: new string('n', ConvaiSceneTagTarget.MaxNoteLength + 1))),
                new ConvaiSceneTagRequest { CharacterId = CharacterId, Focus = new string('f', ConvaiSceneTagRequest.MaxFocusLength + 1), Targets = { new ConvaiSceneTagTarget("a", cube) } }
            };
            foreach (ConvaiSceneTagRequest request in cases)
            {
                ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(request);
                Assert.That(result.Failure, Is.EqualTo(ConvaiSceneTagFailure.InvalidRequest));
                Assert.That(result.Message, Is.Not.Empty);
                Assert.That(result.Objects, Is.Empty);
            }
            Assert.That(_captured, Is.Empty);
            Assert.That(_requests, Is.Empty);
            try { await ConvaiSceneTagger.TagAsync(null); Assert.Fail("Expected ArgumentNullException."); }
            catch (ArgumentNullException) { }
        }

        [Test]
        public async Task MissingKeyAndUnavailableCoreAreTypedRunFailures()
        {
            ConvaiSceneTagRequest request = Request(new ConvaiSceneTagTarget("a", Cube("A")));
            ConvaiSceneTagger.Credentials = () => ("", "https://example.invalid");
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(request);
            Assert.That(result.Failure, Is.EqualTo(ConvaiSceneTagFailure.MissingApiKey));
            Assert.That(result.Objects.Single().Status, Is.EqualTo(ConvaiSceneTagObjectStatus.NotAnalyzed));

            ConvaiSceneTagger.Credentials = () => ("test-key", "https://example.invalid");
            ConvaiSceneTagger.LoadCore = () => throw new InvalidOperationException("Scene Tagger library checksum mismatch.");
            result = await ConvaiSceneTagger.TagAsync(request);
            Assert.That(result.Failure, Is.EqualTo(ConvaiSceneTagFailure.NativeCoreUnavailable));
            Assert.That(result.Message, Does.Contain("checksum"));
            Assert.That(_captured, Is.Empty);
        }

        [Test]
        public async Task CaptureOutcomesAreReportedPerObject()
        {
            GameObject plain = Cube("Plain"), broken = Cube("Broken", Vector3.right * 3), inactive = Cube("Inactive", Vector3.left * 3);
            inactive.SetActive(false);
            ConvaiSceneTagger.Capture = (row, _, _, _) => row.Target == broken
                ? Task.FromException<SceneTaggerEvidence>(new InvalidOperationException("Render failed"))
                : Task.FromResult(new SceneTaggerEvidence { Png = _png, LowInformation = true, Failure = "No useful visual detail." });
            ConvaiSceneTagRequest request = Request(new ConvaiSceneTagTarget("plain", plain), new ConvaiSceneTagTarget("broken", broken), new ConvaiSceneTagTarget("inactive", inactive));

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(request);
            Assert.That(result.Objects.Select(o => o.Status), Is.EqualTo(new[] { ConvaiSceneTagObjectStatus.LowInformation, ConvaiSceneTagObjectStatus.CaptureFailed, ConvaiSceneTagObjectStatus.NotEligible }));
            Assert.That(result.Objects[1].Message, Is.EqualTo("Render failed"));
            Assert.That(_requests, Is.Empty);

            request.IncludeLowInformation = true;
            result = await ConvaiSceneTagger.TagAsync(request);
            Assert.That(result.Objects[0].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.Tagged));

            // An image that cannot be decoded for the contact sheet is a per-object failure, not an exception.
            ConvaiSceneTagger.Capture = (_, _, _, _) => Task.FromResult(new SceneTaggerEvidence { Png = new byte[] { 1, 2, 3 } });
            result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("corrupt", Cube("Corrupt", Vector3.back * 3))));
            Assert.That(result.Objects[0].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.CaptureFailed));
            Assert.That(result.Objects[0].Message, Does.Contain("could not be prepared"));
        }

        [Test]
        public async Task ExplicitRenderersOfAnotherTargetAreNotCapturedByAParentTarget()
        {
            GameObject desk = Cube("Desk"), lamp = Cube("Lamp");
            lamp.transform.SetParent(desk.transform); lamp.transform.localPosition = Vector3.up * 2;
            var lampAnchor = new GameObject("Lamp object");
            SceneManager.MoveGameObjectToScene(lampAnchor, _scene);
            await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("desk", desk), new ConvaiSceneTagTarget("lamp", lampAnchor, new[] { lamp.GetComponent<Renderer>() })));
            Assert.That(_captured.Single(r => r.Target == desk).Renderers, Is.EqualTo(new[] { desk.GetComponent<Renderer>() }));
            Assert.That(_captured.Single(r => r.Target == lampAnchor).Renderers, Is.EqualTo(new[] { lamp.GetComponent<Renderer>() }));
        }

        [Test]
        public async Task ApplyKeepsLogicalGroupsBuiltInTheWindow()
        {
            GameObject member = Cube("Grouped chair");
            member.AddComponent<ConvaiAutoTagOwnership>().LogicalGroupId = "window-group";
            var groupObject = new GameObject("Convai group: Chairs");
            SceneManager.MoveGameObjectToScene(groupObject, _scene);
            var group = groupObject.AddComponent<ConvaiLogicalObjectGroup>();
            group.Metadata.ObjectName = "Chairs"; group.Metadata.ObjectDescription = "A row of chairs.";
            groupObject.AddComponent<ConvaiAutoTagOwnership>().LogicalGroupId = "window-group";

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("chair", member)));
            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(result.Objects);

            Assert.That(applied.Items.Single().Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.LogicalGroupPreserved));
            Assert.That(group.Metadata.ObjectName, Is.EqualTo("Chairs"), "One object's text must not replace the group's shared description.");
            Assert.That(member.GetComponent<ConvaiWorldObject>(), Is.Null);
        }

        [Test]
        public async Task ApplyKeepsAWindowGroupCreatedAfterTagging()
        {
            GameObject chair = Cube("Chair"), other = Cube("Other chair", Vector3.right * 3);
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("chair", chair)));
            SceneTaggerRow[] members = { SceneTaggerDiscovery.Create(chair, true), SceneTaggerDiscovery.Create(other, true) };
            foreach (SceneTaggerRow member in members)
            {
                member.Name = "Chairs"; member.Description = "A row of chairs.";
                member.LogicalGroupId = "new-window-group"; member.Status = SceneTaggerStatus.Ready;
            }
            SceneTaggerApplyService.Apply(new List<List<SceneTaggerRow>> { members.ToList() }, new SceneTaggerSettings());
            var owner = chair.GetComponent<ConvaiAutoTagOwnership>();
            Assert.That(owner.LogicalGroupId, Is.EqualTo("new-window-group"));
            Assert.That(chair.GetComponent<Convai.Runtime.Actions.ConvaiActionTarget>(), Is.Null);

            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(result.Objects);

            Assert.That(applied.Items.Single().Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.LogicalGroupPreserved));
            Assert.That(owner.LogicalGroupId, Is.EqualTo("new-window-group"));
            Assert.That(owner.Metadata.ObjectName, Is.EqualTo("Chairs"));
            Assert.That(owner.Metadata.ObjectDescription, Is.EqualTo("A row of chairs."));
            Assert.That(chair.GetComponent<Convai.Runtime.Actions.ConvaiActionTarget>(), Is.Null);
        }

        [Test]
        public async Task IdenticalObjectsAreCapturedAndAnalyzedOnceAndShareTheResult()
        {
            GameObject first = Cube("Chair A"), second = Cube("Chair B", Vector3.right * 3), other = Cube("Table", Vector3.left * 3);
            second.transform.localScale = first.transform.localScale;
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", first), new ConvaiSceneTagTarget("b", second), new ConvaiSceneTagTarget("c", other)));

            Assert.That(_captured.Select(r => r.Target), Is.EqualTo(new[] { first, other }));
            Assert.That(_requests.Single().Cells.Count(c => !c.ContextOnly), Is.EqualTo(2));
            Assert.That(result.Objects[1].Name, Is.EqualTo(result.Objects[0].Name));
            Assert.That(result.Objects[1].Description, Is.EqualTo(result.Objects[0].Description));
            Assert.That(result.Objects.Select(o => o.IsTagged), Is.All.True);
            Assert.That(ConvaiSceneTagger.Apply(result.Objects).AppliedCount, Is.EqualTo(3), "Each copy applies to its own anchor.");
            Assert.That(second.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo(first.GetComponent<ConvaiWorldObject>().ObjectName));
        }

        [Test]
        public async Task NestedAnchorsDoNotCaptureEachOthersMeshes()
        {
            GameObject shelf = Cube("Shelf"), vase = Cube("Vase");
            vase.transform.SetParent(shelf.transform); vase.transform.localPosition = Vector3.up * 2;
            await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("shelf", shelf), new ConvaiSceneTagTarget("vase", vase)));
            Assert.That(_captured.Single(r => r.Target == shelf).Renderers, Is.EqualTo(new[] { shelf.GetComponent<Renderer>() }));
            Assert.That(_captured.Single(r => r.Target == vase).Renderers, Is.EqualTo(new[] { vase.GetComponent<Renderer>() }));
        }

        [Test]
        public async Task ExplicitRendererGroupIsCapturedAndStillAppliesAfterValidation()
        {
            var table = new GameObject("Table");
            SceneManager.MoveGameObjectToScene(table, _scene);
            GameObject top = Cube("Table top"), leg = Cube("Table leg", Vector3.down * 1.5f), unrelated = Cube("Unrelated", Vector3.right * 4);
            top.transform.SetParent(table.transform);
            Renderer[] group = { top.GetComponent<Renderer>(), leg.GetComponent<Renderer>() };

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("table", table, group)));
            Assert.That(_captured.Single().Renderers, Is.EquivalentTo(group));
            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(result.Objects);

            Assert.That(applied.Items.Single().Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.Applied), "An explicit group must survive Apply's change check.");
            Assert.That(table.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo("Object 1"));
            Assert.That(unrelated.GetComponent<ConvaiWorldObject>(), Is.Null);
        }

        [Test]
        public async Task ApplyWritesEditedTextInOneUndoStepAndReportsEachOutcome()
        {
            GameObject lamp = Cube("Lamp"), moved = Cube("Moved", Vector3.right * 3), authored = Cube("Authored", Vector3.left * 3), skipped = Cube("Skipped", Vector3.forward * 3);
            ConvaiSceneTagger.Capture = (row, _, _, _) => Task.FromResult(row.Target == skipped
                ? new SceneTaggerEvidence { Png = _png, LowInformation = true, Failure = "No useful visual detail." }
                : new SceneTaggerEvidence { Png = _png });
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("lamp", lamp),
                new ConvaiSceneTagTarget("moved", moved), new ConvaiSceneTagTarget("authored", authored), new ConvaiSceneTagTarget("skipped", skipped)));
            moved.transform.position += Vector3.up;
            var metadata = authored.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = "Hand-written"; metadata.ObjectDescription = "Authored by a designer.";

            ConvaiSceneTagObjectResult[] edited = result.Objects.ToArray();
            edited[0] = edited[0].WithText("Brass desk lamp", "A brass desk lamp with a green shade.");
            ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(edited);

            Assert.That(applied.Items.Select(i => i.Id), Is.EqualTo(new[] { "lamp", "moved", "authored", "skipped" }));
            Assert.That(applied.Items.Select(i => i.Outcome), Is.EqualTo(new[]
            {
                ConvaiSceneTagApplyOutcome.Applied, ConvaiSceneTagApplyOutcome.ObjectChanged,
                ConvaiSceneTagApplyOutcome.AuthoredMetadataPreserved, ConvaiSceneTagApplyOutcome.NotTagged
            }));
            Assert.That(applied.AppliedCount, Is.EqualTo(1));
            Assert.That(lamp.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo("Brass desk lamp"));
            Assert.That(lamp.GetComponent<ConvaiAutoTagOwnership>(), Is.Not.Null);
            Assert.That(metadata.ObjectName, Is.EqualTo("Hand-written"));
            Assert.That(moved.GetComponent<ConvaiWorldObject>(), Is.Null);

            Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
            Assert.That(lamp.GetComponent<ConvaiWorldObject>(), Is.Null, "Apply is one Undo step.");
            Assert.That(lamp.GetComponent<ConvaiAutoTagOwnership>(), Is.Null);
        }

        [Test]
        public async Task TagAsyncReturnsFullTextAndApplyShortensItToTheMetadataLimits()
        {
            string longDescription = string.Join(" ", Enumerable.Repeat("A long grounded sentence about the object.", 12));
            ConvaiSceneTagger.Analyze = (request, _) =>
            {
                var response = new SceneTaggerResponse { HttpStatus = 200 };
                response.Objects.Add(new SceneTaggerObjectResult { Index = 1, Id = request.Cells[0].Id, Name = "  Reading lamp  ", Description = longDescription, Confidence = .8f });
                return Task.FromResult(response);
            };
            GameObject lamp = Cube("Lamp");
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("lamp", lamp)));

            Assert.That(longDescription.Length, Is.GreaterThan(ConvaiWorldObject.MaxDescriptionLength));
            Assert.That(result.Objects[0].Description, Is.EqualTo(longDescription), "TagAsync returns the service's text in full.");
            Assert.That(result.Objects[0].Name, Is.EqualTo("Reading lamp"));
            Assert.That(ConvaiSceneTagger.Apply(result.Objects).Items[0].Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.Applied));
            string applied = lamp.GetComponent<ConvaiWorldObject>().ObjectDescription;
            Assert.That(applied.Length, Is.LessThanOrEqualTo(ConvaiWorldObject.MaxDescriptionLength));
            Assert.That(longDescription, Does.StartWith(applied));
        }

        [Test]
        public async Task ApplyRejectsEmptyTextAndForeignResults()
        {
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", Cube("A"))));
            Assert.That(ConvaiSceneTagger.Apply(new[] { result.Objects[0].WithText(" ", "Fine.") }).Items[0].Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.InvalidText));
            Assert.That(ConvaiSceneTagger.Apply(new[] { result.Objects[0].WithText("Fine", "") }).Items[0].Outcome, Is.EqualTo(ConvaiSceneTagApplyOutcome.InvalidText));
            Assert.Throws<ArgumentException>(() => ConvaiSceneTagger.Apply(new[] { result.Objects[0], result.Objects[0] }));
            Assert.Throws<ArgumentNullException>(() => ConvaiSceneTagger.Apply(null));
            var foreign = new ConvaiSceneTagObjectResult("x", ConvaiSceneTagObjectStatus.Tagged, ConvaiSceneTagFailure.None, "Name", "Description", 1, "", null);
            Assert.Throws<ArgumentException>(() => ConvaiSceneTagger.Apply(new[] { foreign }), "A tagged result without a capture cannot be applied.");
        }

        [Test]
        public async Task IdenticalObjectsWithDifferentExistingMetadataAreAnalyzedSeparately()
        {
            GameObject first = Cube("Sign A"), second = Cube("Sign B", Vector3.right * 3);
            second.transform.localScale = first.transform.localScale;
            var metadata = second.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = "Exit sign"; metadata.ObjectDescription = "A green exit sign.";
            await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", first), new ConvaiSceneTagTarget("b", second)));
            Assert.That(_captured, Has.Count.EqualTo(1));
            Assert.That(_requests.Single().Cells.Count(c => !c.ContextOnly), Is.EqualTo(2), "Each cell's previous text is part of what is sent, so it splits the analysis.");
        }

        [Test]
        public async Task MultilineMetadataAndNotesRemainSeparateAnalysisInputs()
        {
            GameObject first = Cube("Sign A"), second = Cube("Sign B", Vector3.right * 3);
            second.transform.localScale = first.transform.localScale;
            var firstMetadata = first.AddComponent<ConvaiWorldObject>();
            var secondMetadata = second.AddComponent<ConvaiWorldObject>();
            firstMetadata.ObjectName = secondMetadata.ObjectName = "Sign";
            firstMetadata.ObjectDescription = "First line\nSecond line";
            secondMetadata.ObjectDescription = "First line";

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(
                new ConvaiSceneTagTarget("a", first, note: "Third line"),
                new ConvaiSceneTagTarget("b", second, note: "Second line\nThird line")));

            Assert.That(_captured, Has.Count.EqualTo(1));
            SceneTaggerCell[] cells = _requests.Single().Cells.Where(c => !c.ContextOnly).ToArray();
            Assert.That(cells, Has.Length.EqualTo(2));
            Assert.That(cells.Select(c => c.Description), Is.EqualTo(new[] { "First line\nSecond line", "First line" }));
            Assert.That(cells.Select(c => c.Note), Is.EqualTo(new[] { "Third line", "Second line\nThird line" }));
            Assert.That(result.Objects.Select(o => o.Name), Is.EqualTo(new[] { "Object 1", "Object 2" }));
        }

        [Test]
        public async Task TagAsyncRejectsGeometryChangedMidRunAndCorrectionsThatChangeNothing()
        {
            GameObject moved = Cube("Moved"), noted = Cube("Noted", Vector3.right * 3);
            var metadata = noted.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = "Object 2"; metadata.ObjectDescription = "Description 2";
            ConvaiSceneTagger.Analyze = (request, token) => { moved.transform.position += Vector3.up; return Describe(request, token); };

            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(
                new ConvaiSceneTagTarget("moved", moved), new ConvaiSceneTagTarget("noted", noted, note: "This is a lantern.")));

            Assert.That(_requests, Has.Count.EqualTo(1));
            Assert.That(result.Objects[0].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.CaptureFailed), "The answer describes the object as it was captured.");
            Assert.That(result.Objects[1].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.AnalysisFailed));
            Assert.That(result.Objects[1].Message, Does.Contain("correction did not change"));
        }

        [Test]
        public async Task NotesAreSentAndKeepOtherwiseIdenticalObjectsApart()
        {
            GameObject left = Cube("Lamp A"), right = Cube("Lamp B", Vector3.right * 3);
            right.transform.localScale = left.transform.localScale;
            ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(Request(
                new ConvaiSceneTagTarget("left", left),
                new ConvaiSceneTagTarget("right", right, note: "This is a reading lamp, not a microphone.")));

            Assert.That(_captured, Has.Count.EqualTo(1), "Identical geometry is still captured once.");
            SceneTaggerCell[] cells = _requests.Single().Cells.Where(c => !c.ContextOnly).ToArray();
            Assert.That(cells, Has.Length.EqualTo(2), "A note changes the answer, so that object is analyzed separately.");
            Assert.That(cells.Select(c => c.Note), Is.EqualTo(new[] { "", "This is a reading lamp, not a microphone." }));
            Assert.That(result.Objects.Select(o => o.IsTagged), Is.All.True);
        }

        [Test]
        public async Task ObjectsOverTheNativeRendererLimitAreRefusedBeforeCapture()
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
            ConvaiSceneTagResult tagged = await ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("huge", root)));
            Assert.That(tagged.Objects[0].Status, Is.EqualTo(ConvaiSceneTagObjectStatus.NotEligible));
            Assert.That(tagged.Objects[0].Message, Does.Contain(ConvaiSceneTagTarget.MaxRenderers.ToString()));
            Assert.That(_captured, Is.Empty);
        }

        [Test]
        public async Task DescribeViewSendsTheCameraImageAsASceneContextRequest()
        {
            var cameraObject = new GameObject("Describe camera");
            SceneManager.MoveGameObjectToScene(cameraObject, _scene);
            var camera = cameraObject.AddComponent<Camera>();
            Camera captured = null;
            ConvaiSceneTagger.CaptureView = (c, _) => { captured = c; return Task.FromResult(_png); };
            try
            {
                ConvaiSceneDescriptionResult result = await ConvaiSceneTagger.DescribeViewAsync(CharacterId, camera);
                Assert.That(captured, Is.SameAs(camera));
                Assert.That(_requests.Single().SceneContext, Is.True);
                Assert.That(result.Succeeded, Is.True, result.Message);
                Assert.That(result.Description, Is.EqualTo("Description 1"));

                ConvaiSceneTagger.CaptureView = (_, _) => Task.FromException<byte[]>(new InvalidOperationException("The capture camera was closed."));
                Assert.That((await ConvaiSceneTagger.DescribeViewAsync(CharacterId, camera)).Failure, Is.EqualTo(ConvaiSceneTagFailure.CaptureFailed));
                Assert.That((await ConvaiSceneTagger.DescribeViewAsync("not-a-uuid", camera)).Failure, Is.EqualTo(ConvaiSceneTagFailure.InvalidRequest));

                // A draft is one request, so a server failure is reported without resending it.
                ConvaiSceneTagger.CaptureView = (_, _) => Task.FromResult(_png);
                ConvaiSceneTagger.Analyze = Status(500);
                _requests.Clear();
                Assert.That((await ConvaiSceneTagger.DescribeViewAsync(CharacterId, camera)).Failure, Is.EqualTo(ConvaiSceneTagFailure.ServiceError));
                Assert.That(_requests, Has.Count.EqualTo(1));
            }
            finally { ConvaiSceneTagger.CaptureView = SceneTaggerCaptureService.CaptureSceneViewAsync; }
        }

        [Test]
        public async Task DescribeViewAcceptsWhatTheWindowAcceptsAndCapsTheDraft()
        {
            var cameraObject = new GameObject("Describe camera");
            SceneManager.MoveGameObjectToScene(cameraObject, _scene);
            var camera = cameraObject.AddComponent<Camera>();
            ConvaiSceneTagger.CaptureView = (_, _) => Task.FromResult(_png);
            string longDraft = string.Join(" ", Enumerable.Repeat("A quiet gallery with benches and framed paintings.", 30));
            ConvaiSceneTagger.Analyze = (request, _) =>
            {
                var response = new SceneTaggerResponse { HttpStatus = 200 };
                // No name and an out-of-range confidence: the window still uses the description.
                response.Objects.Add(new SceneTaggerObjectResult { Index = 1, Id = request.Cells[0].Id, Name = "", Description = longDraft, Confidence = float.NaN });
                return Task.FromResult(response);
            };
            ConvaiSceneDescriptionResult result = await ConvaiSceneTagger.DescribeViewAsync(CharacterId, camera);

            Assert.That(result.Succeeded, Is.True, result.Message);
            Assert.That(longDraft.Length, Is.GreaterThan(ConvaiSceneTagRequest.MaxSceneDescriptionLength));
            Assert.That(result.Description.Length, Is.LessThanOrEqualTo(ConvaiSceneTagRequest.MaxSceneDescriptionLength));
            Assert.That(longDraft, Does.StartWith(result.Description));
            Assert.That(result.Confidence, Is.Zero);

            ConvaiSceneTagger.Analyze = Describe;
            var request = new ConvaiSceneTagRequest { CharacterId = CharacterId, SceneDescription = result.Description, Targets = { new ConvaiSceneTagTarget("a", Cube("A")) } };
            Assert.That((await ConvaiSceneTagger.TagAsync(request)).Succeeded, Is.True, "A draft can be passed back as SceneDescription.");
        }

        [Test]
        public async Task CancellingTheWindowDoesNotCancelAnApiRunButAReloadDoes()
        {
            // A busy window session and an API run, both waiting on the vision service.
            var windowGate = new TaskCompletionSource<SceneTaggerResponse>();
            SceneTaggerRow windowRow = SceneTaggerDiscovery.Create(Cube("Window object", Vector3.left * 3), true);
            windowRow.Evidence = new SceneTaggerEvidence { Png = _png };
            var window = new SceneTaggerSession { Credentials = () => ("test-key", "https://example.invalid"), Analyze = (_, _) => windowGate.Task };
            window.Settings.CharacterId = CharacterId;
            window.Rows.Add(windowRow);
            Task windowRun = window.RunAsync(new[] { windowRow });
            Assert.That(window.Busy, Is.True);

            var gate = new TaskCompletionSource<SceneTaggerResponse>();
            ConvaiSceneTagger.Analyze = (request, _) => { _requests.Add(request); return gate.Task; };
            Task<ConvaiSceneTagResult> run = ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", Cube("A"))));
            while (_requests.Count == 0) await Task.Yield();
            window.Cancel();
            Assert.That(window.State, Is.EqualTo(SceneTaggerState.Cancelled), "The window run was really cancelled.");
            Assert.That(SceneTaggerRuns.Count, Is.EqualTo(1));
            windowGate.SetResult(new SceneTaggerResponse { HttpStatus = 200 });
            await windowRun;
            gate.SetResult(await Describe(_requests[0], default));
            Assert.That((await run).Objects[0].IsTagged, Is.True, "The API run finished despite the window cancel.");
            Assert.That(SceneTaggerRuns.Count, Is.Zero, "Finished runs unregister.");

            gate = new TaskCompletionSource<SceneTaggerResponse>(); _requests.Clear();
            run = ConvaiSceneTagger.TagAsync(Request(new ConvaiSceneTagTarget("a", Cube("B"))));
            while (_requests.Count == 0) await Task.Yield();
            SceneTaggerRuns.CancelAll(); // What a script reload or entering Play Mode does.
            gate.SetResult(new SceneTaggerResponse { HttpStatus = 200 });
            Assert.That(await Cancelled(run), Is.True);
            Assert.That(SceneTaggerRuns.Count, Is.Zero);
        }

        // NUnit's ThrowsAsync blocks the main thread, which deadlocks on a pending Editor continuation.
        private static async Task<bool> Cancelled(Task run)
        {
            try { await run; return false; }
            catch (OperationCanceledException) { return true; }
        }

        [Test]
        public async Task CallerCancellationThrowsAndProgressCoversBothPhases()
        {
            var reports = new List<ConvaiSceneTagProgress>();
            var progress = new SynchronousProgress(reports.Add);
            ConvaiSceneTagRequest request = Request(new ConvaiSceneTagTarget("a", Cube("A")), new ConvaiSceneTagTarget("b", Cube("B", Vector3.right * 3)));
            await ConvaiSceneTagger.TagAsync(request, progress);
            Assert.That(reports.First().Phase, Is.EqualTo(ConvaiSceneTagPhase.Capturing));
            Assert.That(reports.Last(), Is.EqualTo(new ConvaiSceneTagProgress(ConvaiSceneTagPhase.Analyzing, 2, 2)));

            using var cancellation = new CancellationTokenSource();
            ConvaiSceneTagger.Capture = (_, _, _, _) => { cancellation.Cancel(); return Task.FromResult(new SceneTaggerEvidence { Png = _png }); };
            Assert.That(await Cancelled(ConvaiSceneTagger.TagAsync(request, null, cancellation.Token)), Is.True);
            Assert.That(SceneTaggerRuns.Count, Is.Zero);
        }

        [Test]
        public async Task DocumentedExampleTagsAndAppliesObjects()
        {
            GameObject bench = Cube("Bench"), statue = Cube("Statue", Vector3.right * 3);
            await SceneObjectTagger.TagAndApplyAsync(CharacterId, bench, statue);
            Assert.That(bench.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo("Object 1"));
            Assert.That(statue.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo("Object 2"));
        }

        [Test]
        public void DocumentedExampleMatchesTheCompiledCopy()
        {
            string package = Convai.Editor.ConvaiSdkLocation.AssetRoot;
            string doc = System.IO.File.ReadAllText(package + "Documentation/scene-auto-tagger.md").Replace("\r\n", "\n");
            int section = doc.IndexOf("## Use it from code", StringComparison.Ordinal);
            int start = doc.IndexOf("```csharp\n", section, StringComparison.Ordinal) + "```csharp\n".Length;
            string documented = doc.Substring(start, doc.IndexOf("```", start, StringComparison.Ordinal) - start);
            string compiled = System.IO.File.ReadAllText(package + "Tests/EditMode/SceneTagging/DocumentationExample/SceneObjectTagger.cs").Replace("\r\n", "\n");
            // The compiled copy wraps the example in a namespace for the Asset Store validator; the doc shows it without one.
            const string wrapper = "namespace Convai.Tests.EditMode.SceneTagging\n{\n";
            int open = compiled.IndexOf(wrapper, StringComparison.Ordinal);
            int body = open + wrapper.Length;
            Assert.That(section, Is.GreaterThan(0));
            Assert.That(open, Is.GreaterThan(0), "SceneObjectTagger.cs should wrap the example in its namespace.");
            string unwrapped = compiled.Substring(0, open) + System.Text.RegularExpressions.Regex.Replace(
                compiled.Substring(body, compiled.LastIndexOf("}\n", StringComparison.Ordinal) - body), "^    ", "",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.That(documented, Is.EqualTo(unwrapped), "Keep the documented example and SceneObjectTagger.cs identical apart from the namespace.");
        }

        [UnityTest, Explicit("Uploads a generated fixture image to the configured Convai Vision endpoint."), Category("LiveBackend"), Category("LiveValidation")]
        public IEnumerator LiveTagAsyncNamesAndAppliesARealObject()
        {
            Convai.Runtime.Configuration.ConvaiSettings settings = Convai.Runtime.Configuration.ConvaiSettings.Instance;
            if (string.IsNullOrWhiteSpace(settings?.ApiKey)) Assert.Inconclusive("Live qualification needs project credentials.");
            var options = Convai.Runtime.Configuration.ConvaiRestOptionsFactory.CreateCharacterApiOptions(settings);
            string characterId;
            using (var client = new Convai.CharacterApi.ConvaiCharacterApiClient(options))
            {
                var catalog = client.Characters.ListAsync(1, 0);
                while (!catalog.IsCompleted) yield return null;
                Assert.That(catalog.IsFaulted, Is.False, "The account character catalog request failed.");
                characterId = catalog.Result.Items?.FirstOrDefault()?.CharacterId;
            }
            Assert.That(characterId, Is.Not.Null.And.Not.Empty, "Account character catalog returned no character.");
            // Real Core, capture and network: restore the production seams SetUp replaced.
            ConvaiSceneTagger.Credentials = _credentials; ConvaiSceneTagger.LoadCore = _loadCore;
            ConvaiSceneTagger.Analyze = _analyze; ConvaiSceneTagger.Capture = _capture; ConvaiSceneTagger.ThrottleDelay = _throttle;

            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = "Red box";
            SceneManager.MoveGameObjectToScene(box, _scene);
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var material = new Material(Shader.Find(!pipeline ? "Standard" : pipeline.renderPipelineShaderTag == "HDRenderPipeline" ? "HDRP/Lit" : "Universal Render Pipeline/Lit")) { color = Color.red };
            box.GetComponent<Renderer>().sharedMaterial = material;
            try
            {
                var request = new ConvaiSceneTagRequest { CharacterId = characterId, IncludeLowInformation = true };
                request.Targets.Add(new ConvaiSceneTagTarget("red-box", box));
                Task<ConvaiSceneTagResult> run = ConvaiSceneTagger.TagAsync(request);
                while (!run.IsCompleted) yield return null;
                ConvaiSceneTagResult result = run.Result;
                ConvaiSceneTagObjectResult item = result.Objects.Single();
                Debug.Log($"[SceneTaggerLive] failure={result.Failure} status={item.Status} objectFailure={item.Failure} name='{item.Name}' confidence={item.Confidence:0.00} description='{item.Description}' message='{item.Message}'");
                Assert.That(result.Succeeded, Is.True, result.Message);
                Assert.That(item.IsTagged, Is.True, item.Message);
                Assert.That(box.GetComponent<ConvaiWorldObject>(), Is.Null, "TagAsync must not change the scene.");
                Assert.That(ConvaiSceneTagger.Apply(result.Objects, new ConvaiSceneTagApplyOptions { EnableGaze = false }).AppliedCount, Is.EqualTo(1));
                Assert.That(box.GetComponent<ConvaiWorldObject>().ObjectName, Is.EqualTo(SceneTaggerText.Normalize(item.Name, ConvaiWorldObject.MaxNameLength)));

            }
            finally { Object.DestroyImmediate(material); }
        }

        private sealed class SynchronousProgress : IProgress<ConvaiSceneTagProgress>
        {
            private readonly Action<ConvaiSceneTagProgress> _report;
            internal SynchronousProgress(Action<ConvaiSceneTagProgress> report) => _report = report;
            public void Report(ConvaiSceneTagProgress value) => _report(value);
        }
    }
}
