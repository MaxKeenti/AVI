using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.AI;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneMetadata;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Scene Auto Tagger MCP tools, with test doubles for capture, Convai Vision and credentials.
    /// </summary>
    public sealed class ConvaiMcpSceneTaggerToolTests
    {
        private const string CharacterId = "4c1e7d0a-2f6b-4a8e-9c3d-5b7a1e2f3c4d";
        private ConvaiMcpSceneFixture _fixture;
        private byte[] _png;
        private Func<(string key, string url)> _credentials;
        private Action _loadCore;
        private Func<SceneTaggerRequest, CancellationToken, Task<SceneTaggerResponse>> _analyze;
        private Func<SceneTaggerRow, SceneTaggerSettings, uint, CancellationToken, Task<SceneTaggerEvidence>> _capture;
        private Func<Camera, CancellationToken, Task<byte[]>> _captureView;
        private Camera _capturedCamera;
        private TimeSpan _throttle;
        private TaskCompletionSource<bool> _gate;
        private int _requests, _cubes;

        [SetUp]
        public void SetUp()
        {
            _fixture = ConvaiMcpSceneFixture.Begin();
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            _png = texture.EncodeToPNG();
            Object.DestroyImmediate(texture);
            _credentials = ConvaiSceneTagger.Credentials; _loadCore = ConvaiSceneTagger.LoadCore;
            _analyze = ConvaiSceneTagger.Analyze; _capture = ConvaiSceneTagger.Capture; _throttle = ConvaiSceneTagger.ThrottleDelay;
            _captureView = ConvaiSceneTagger.CaptureView;
            ConvaiSceneTagger.Credentials = () => ("test-key", "https://example.invalid");
            ConvaiSceneTagger.LoadCore = () => { };
            ConvaiSceneTagger.ThrottleDelay = TimeSpan.Zero;
            ConvaiSceneTagger.Capture = (_, _, _, _) => Task.FromResult(new SceneTaggerEvidence { Png = _png });
            ConvaiSceneTagger.CaptureView = (camera, _) => { _capturedCamera = camera; return Task.FromResult(_png); };
            ConvaiSceneTagger.Analyze = Describe;
            _gate = null; _requests = 0; _cubes = 0; _capturedCamera = null;
        }

        [TearDown]
        public void TearDown()
        {
            // Never leave a run waiting: the next test could not start one.
            _gate?.TrySetResult(true);
            ConvaiSceneTagger.Credentials = _credentials; ConvaiSceneTagger.LoadCore = _loadCore;
            ConvaiSceneTagger.Analyze = _analyze; ConvaiSceneTagger.Capture = _capture; ConvaiSceneTagger.ThrottleDelay = _throttle;
            ConvaiSceneTagger.CaptureView = _captureView;
            _fixture.End();
        }

        [Test]
        public void FindListsSceneObjectsWithoutUploading()
        {
            GameObject lamp = Cube("Lamp"), chair = Cube("Chair");

            JObject scan = Json(ConvaiMcpTools.FindSceneTagCandidates(new ConvaiFindSceneTagCandidatesRequest
            {
                ExcludePlainShapes = false,
                MinimumRelevance = 0
            }));
            JObject selected = Json(ConvaiMcpTools.FindSceneTagCandidates(new ConvaiFindSceneTagCandidatesRequest
            {
                ObjectInstanceIds = new[] { Id(chair) }
            }));

            Assert.That(scan.Value<bool>("success"), Is.True, scan.ToString());
            Assert.That(Ids(scan, "data.candidates"), Is.SupersetOf(new[] { Id(lamp), Id(chair) }));
            Assert.That(scan.SelectToken("data.candidates[0].existing")!.Type, Is.EqualTo(JTokenType.Null));
            Assert.That(Ids(selected, "data.candidates"), Is.EqualTo(new[] { Id(chair) }), "Listed objects skip the scan's filters.");
            Assert.That(_requests, Is.Zero);

            JObject filtered = Json(ConvaiMcpTools.FindSceneTagCandidates(new ConvaiFindSceneTagCandidatesRequest()));
            Assert.That(filtered.SelectToken("data.candidates")!, Is.Empty, "Cubes are plain shapes.");
            Assert.That(filtered.Value<string>("message"), Does.Contain("excludePlainShapes=false"),
                "An empty result names the parameter to change, not the window's setting.");
        }

        [Test]
        public async Task TagChangesNothingAndApplyWritesTheReviewedText()
        {
            GameObject lamp = Cube("Lamp"), chair = Cube("Chair");

            JObject tagged = Json(await ConvaiMcpTools.TagSceneObjects(new ConvaiTagSceneObjectsRequest
            {
                CharacterId = CharacterId,
                Targets = new[] { Target(lamp), Target(chair) }
            }));

            Assert.That(tagged.Value<bool>("success"), Is.True, tagged.ToString());
            Assert.That(tagged.SelectToken("data.state")!.Value<string>(), Is.EqualTo("Completed"));
            Assert.That(Ids(tagged, "data.objects"), Is.EqualTo(new[] { Id(lamp), Id(chair) }));
            Assert.That(tagged.SelectToken("data.objects")!.Select(o => o.Value<string>("status")), Is.All.EqualTo("Tagged"));
            Assert.That(lamp.GetComponent<ConvaiWorldObject>(), Is.Null, "Tagging changes nothing.");
            string runId = tagged.SelectToken("data.runId")!.Value<string>();
            string proposed = tagged.SelectToken("data.objects[0].description")!.Value<string>();
            var edit = new[] { new ConvaiSceneTagEditInput { InstanceId = Id(lamp), Name = "Reading lamp" } };

            JObject preview = Json(ConvaiMcpTools.ApplySceneTags(new ConvaiApplySceneTagsRequest { RunId = runId, Objects = edit }));
            Assert.That(preview.SelectToken("data.dryRun")!.Value<bool>(), Is.True, preview.ToString());
            Assert.That(preview.SelectToken("data.objects[0].name")!.Value<string>(), Is.EqualTo("Reading lamp"));
            Assert.That(lamp.GetComponent<ConvaiWorldObject>(), Is.Null, "The preview writes nothing.");

            JObject applied = Json(ConvaiMcpTools.ApplySceneTags(new ConvaiApplySceneTagsRequest
            {
                RunId = runId, Objects = edit, DryRun = false
            }));
            Assert.That(applied.Value<bool>("success"), Is.True, applied.ToString());
            Assert.That(applied.SelectToken("data.objects[0].outcome")!.Value<string>(), Is.EqualTo("Applied"));
            ConvaiWorldObject metadata = lamp.GetComponent<ConvaiWorldObject>();
            Assert.That(metadata.ObjectName, Is.EqualTo("Reading lamp"));
            Assert.That(metadata.ObjectDescription, Is.EqualTo(proposed), "An omitted description keeps the proposed one.");
            Assert.That(chair.GetComponent<ConvaiWorldObject>(), Is.Null, "Only listed objects are applied.");
        }

        [Test]
        public async Task RunLevelFailuresComeBackAsCodes()
        {
            ConvaiSceneTagger.Credentials = () => ("", "");

            JObject response = Json(await ConvaiMcpTools.TagSceneObjects(new ConvaiTagSceneObjectsRequest
            {
                CharacterId = CharacterId,
                Targets = new[] { Target(Cube("Lamp")) }
            }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response.SelectToken("data.code")!.Value<string>(), Is.EqualTo("MISSING_API_KEY"));
            Assert.That(response.SelectToken("data.details.objects[0].status")!.Value<string>(), Is.EqualTo("NotAnalyzed"));
            Assert.That(_requests, Is.Zero);
        }

        [Test]
        public async Task OneRunAtATimeAndARunCanBeCancelled()
        {
            _gate = new TaskCompletionSource<bool>();
            ConvaiTagSceneObjectsRequest Request() => new()
            {
                CharacterId = CharacterId, Targets = new[] { Target(Cube("Lamp")) }, WaitSeconds = 0
            };

            JObject started = Json(await ConvaiMcpTools.TagSceneObjects(Request()));
            Assert.That(started.SelectToken("data.state")!.Value<string>(), Is.EqualTo("Running"), started.ToString());
            string runId = started.SelectToken("data.runId")!.Value<string>();

            JObject second = Json(await ConvaiMcpTools.TagSceneObjects(Request()));
            Assert.That(second.SelectToken("data.code")!.Value<string>(), Is.EqualTo("RUN_IN_PROGRESS"));
            Assert.That(second.SelectToken("data.details.runId")!.Value<string>(), Is.EqualTo(runId));

            await ConvaiMcpTools.GetSceneTagRun(new ConvaiGetSceneTagRunRequest { RunId = runId, Cancel = true, WaitSeconds = 0 });
            _gate.SetResult(true); // The request in flight finishes, then the run stops.
            JObject cancelled = Json(await ConvaiMcpTools.GetSceneTagRun(new ConvaiGetSceneTagRunRequest { RunId = runId, WaitSeconds = 10 }));

            Assert.That(cancelled.SelectToken("data.code")!.Value<string>(), Is.EqualTo("RUN_CANCELLED"), cancelled.ToString());
            Assert.That(Code(ConvaiMcpTools.ApplySceneTags(new ConvaiApplySceneTagsRequest { RunId = runId })), Is.EqualTo("RUN_NOT_APPLICABLE"));
            Assert.That(Code(await ConvaiMcpTools.GetSceneTagRun(new ConvaiGetSceneTagRunRequest { RunId = "missing" })), Is.EqualTo("RUN_NOT_FOUND"));
        }

        [Test]
        public async Task DescribeSceneViewChecksTheCameraThenDraftsADescription()
        {
            GameObject lamp = Cube("Lamp");
            JObject notACamera = Json(await ConvaiMcpTools.DescribeSceneView(new ConvaiDescribeSceneViewRequest
            {
                CharacterId = CharacterId, CameraInstanceId = Id(lamp)
            }));
            Assert.That(notACamera.SelectToken("data.code")!.Value<string>(), Is.EqualTo("CAMERA_NOT_FOUND"), notACamera.ToString());
            Assert.That(_requests, Is.Zero);

            var view = new GameObject("View Camera");
            Camera camera = view.AddComponent<Camera>();
            JObject described = Json(await ConvaiMcpTools.DescribeSceneView(new ConvaiDescribeSceneViewRequest
            {
                CharacterId = CharacterId, CameraInstanceId = Id(view)
            }));

            Assert.That(described.Value<bool>("success"), Is.True, described.ToString());
            Assert.That(described.SelectToken("data.state")!.Value<string>(), Is.EqualTo("Completed"));
            Assert.That(described.SelectToken("data.kind")!.Value<string>(), Is.EqualTo("DescribeView"));
            Assert.That(described.SelectToken("data.name")!.Value<string>(), Is.EqualTo("Object 1"));
            Assert.That(described.SelectToken("data.description")!.Value<string>(), Is.EqualTo("Description 1"));
            Assert.That(_capturedCamera, Is.SameAs(camera), "The GameObject's camera is captured.");
            Assert.That(_requests, Is.EqualTo(1));

            // Entering Play Mode ends runs, as RUN_NOT_FOUND says, even with domain reload off.
            string runId = described.SelectToken("data.runId")!.Value<string>();
            ConvaiMcpTools.EndSceneTagRuns();
            Assert.That(Code(await ConvaiMcpTools.GetSceneTagRun(new ConvaiGetSceneTagRunRequest { RunId = runId })), Is.EqualTo("RUN_NOT_FOUND"));
        }

        // Answers every target cell with a name derived from its position.
        private async Task<SceneTaggerResponse> Describe(SceneTaggerRequest request, CancellationToken token)
        {
            _requests++;
            if (_gate != null) await _gate.Task;
            var response = new SceneTaggerResponse { HttpStatus = 200 };
            for (int i = 0; i < request.Cells.Length; i++)
                if (!request.Cells[i].ContextOnly)
                    response.Objects.Add(new SceneTaggerObjectResult
                    {
                        Index = i + 1, Id = request.Cells[i].Id, Name = "Object " + (i + 1),
                        Description = "Description " + (i + 1), Confidence = .9f
                    });
            return response;
        }

        // Each cube gets its own scale: identical geometry is captured and analyzed once.
        private GameObject Cube(string name)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = Vector3.right * 3 * _cubes;
            go.transform.localScale = Vector3.one * (1 + .1f * _cubes++);
            return go;
        }

        private static long Id(GameObject go) => ConvaiMcpEntityRef.ToToolId(go);

        private static ConvaiSceneTagTargetInput Target(GameObject go) => new() { InstanceId = Id(go) };

        private static long[] Ids(JObject response, string path) =>
            response.SelectToken(path)!.Select(item => item.Value<long>("instanceId")).ToArray();

        private static string Code(object response) => Json(response).SelectToken("data.code")?.Value<string>();

        private static JObject Json(object response) => JObject.FromObject(response);
    }
}
