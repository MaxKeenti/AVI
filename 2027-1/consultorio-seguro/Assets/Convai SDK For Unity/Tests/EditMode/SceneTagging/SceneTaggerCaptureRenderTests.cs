using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.SceneTagging
{
    // Real renders through the active pipeline's isolated studio capture.
    public sealed class SceneTaggerCaptureRenderTests
    {
        private Scene _scene;
        private readonly List<Object> _assets = new();
        [SetUp] public void Setup() => _scene = EditorSceneManager.NewPreviewScene();
        [TearDown] public void Cleanup()
        {
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
            foreach (Object asset in _assets) if (asset) Object.DestroyImmediate(asset);
            _assets.Clear();
        }
        private GameObject Cube(float size = 1)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.transform.localScale = Vector3.one * size;
            SceneManager.MoveGameObjectToScene(go, _scene);
            return go;
        }

        [UnityTest] public IEnumerator GeometryMaskLinesUpWithColourRows()
        {
            SceneTaggerRow row = SceneTaggerDiscovery.Create(Cube(), true);
            using var capture = new SceneTaggerCaptureService(row, 128);
            capture.Pan = new Vector2(0, -.45f); // Aim below the cube so it only fills one half of the frame.
            Task<SceneTaggerPixels> read = capture.ReadAsync(CancellationToken.None);
            while (!read.IsCompleted) yield return null;
            SceneTaggerPixels pixels = read.GetAwaiter().GetResult();
            int masked = 0, lower = 0, matched = 0;
            for (int i = 0; i < pixels.Mask.Length; i++)
            {
                if (pixels.Mask[i] == 0) continue;
                masked++;
                if (i / pixels.Width < pixels.Height / 2) lower++;
                // Pixel 0 is a frame corner, which stays background.
                int difference = Mathf.Abs(pixels.Rgba[i * 4] - pixels.Rgba[0]) + Mathf.Abs(pixels.Rgba[i * 4 + 1] - pixels.Rgba[1]) +
                    Mathf.Abs(pixels.Rgba[i * 4 + 2] - pixels.Rgba[2]);
                if (difference > 24) matched++;
            }
            Assert.That(masked, Is.GreaterThan(500));
            Assert.That(Mathf.Max(lower, masked - lower), Is.GreaterThan(masked * .95f), "The fixture must occupy one half of the frame.");
            Assert.That(matched, Is.GreaterThan(masked * .9f), "Mask rows must line up with the rendered geometry, not its vertical mirror.");
        }

        [UnityTest] public IEnumerator StudioRigLightsTheCaptureAndSceneLightsNeverReachIt()
        {
            SceneTaggerRow row = SceneTaggerDiscovery.Create(Cube(), true);
            SceneTaggerPixels before;
            using (var capture = new SceneTaggerCaptureService(row, 128))
            {
                Task<SceneTaggerPixels> read = capture.ReadAsync(CancellationToken.None);
                while (!read.IsCompleted) yield return null;
                before = read.GetAwaiter().GetResult();
            }
            Assert.That(SceneTaggerImageQuality.Measure(before).Readable, Is.True, "The always-on key and fill must light an unlit scene.");

            var go = new GameObject("Red scene light"); SceneManager.MoveGameObjectToScene(go, _scene);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Point; light.color = Color.red; light.intensity = 50; light.range = 20;
            go.transform.position = new Vector3(0, .5f, 2);
            SceneTaggerPixels after;
            using (var capture = new SceneTaggerCaptureService(row, 128))
            {
                Task<SceneTaggerPixels> read = capture.ReadAsync(CancellationToken.None);
                while (!read.IsCompleted) yield return null;
                after = read.GetAwaiter().GetResult();
            }
            double difference = before.Rgba.Zip(after.Rgba, (a, b) => Mathf.Abs(a - b)).Average();
            Assert.That(difference, Is.LessThan(1.5), "Scene lights must not illuminate the isolated capture.");
        }

        [UnityTest] public IEnumerator StudioLightingDoesNotDependOnSubjectSize()
        {
            var medians = new List<float>();
            foreach (float size in new[] { 1f, 10f })
            {
                using var capture = new SceneTaggerCaptureService(SceneTaggerDiscovery.Create(Cube(size), true), 128);
                Task<SceneTaggerPixels> read = capture.ReadAsync(CancellationToken.None);
                while (!read.IsCompleted) yield return null;
                medians.Add(SceneTaggerImageQuality.Measure(read.GetAwaiter().GetResult()).MedianLuminance);
            }
            Assert.That(medians[0], Is.GreaterThan(32));
            Assert.That(medians[1], Is.EqualTo(medians[0]).Within(8), "Light distance, range and intensity must scale with the subject.");
        }

        [UnityTest] public IEnumerator FlatArtworkSuppressionOnlyTouchesPreviewCopies()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var material = new Material(Shader.Find(!pipeline ? "Standard" : pipeline.renderPipelineShaderTag == "HDRenderPipeline" ? "HDRP/Lit" : "Universal Render Pipeline/Lit"));
            _assets.Add(material);
            GameObject go = Cube();
            go.GetComponent<Renderer>().sharedMaterial = material;
            string authored = EditorJsonUtility.ToJson(material);
            SceneTaggerRow row = SceneTaggerDiscovery.Create(go, true);
            row.Evidence = new SceneTaggerEvidence { LightingPolicy = 1, LocalDirection = new Vector3(0, .15f, 1).normalized };
            using (var capture = new SceneTaggerCaptureService(row, 128))
            {
                Task<SceneTaggerPixels> read = capture.ReadAsync(CancellationToken.None);
                while (!read.IsCompleted) yield return null;
                Assert.That(SceneTaggerImageQuality.Measure(read.GetAwaiter().GetResult()).HasGeometry, Is.True);
            }
            Assert.That(go.GetComponent<Renderer>().sharedMaterial, Is.SameAs(material));
            Assert.That(EditorJsonUtility.ToJson(material), Is.EqualTo(authored), "Highlight and reflection suppression must not edit the source material.");
        }

        [TestCase(200f, .5f)]
        [TestCase(150f, .5525f)]
        [TestCase(20f, 1f)]
        public void PlanarExposureStepFollowsHighlightHeadroom(float p90, float stops) =>
            Assert.That(SceneTaggerLightingPolicy.ComputePlanarDiffuseExposureBias(new SceneTaggerImageQuality { P90Luminance = p90 }), Is.EqualTo(stops).Within(.01f));

        [Test] public void SevereDarkKeyRecoveryNeedsRevealedStructureAndSparesFlatArtwork()
        {
            var dark = new SceneTaggerImageQuality { ForegroundSamples = 1000, ForegroundFraction = .3f, P25Luminance = 10, MedianLuminance = 18, P90Luminance = 60, ToneSpan = 50, InteriorDetail = 3 };
            var revealed = new SceneTaggerImageQuality { ForegroundSamples = 1000, ForegroundFraction = .3f, P25Luminance = 12, MedianLuminance = 30, P90Luminance = 140, ToneSpan = 120, InteriorDetail = 6 };
            Assert.That(SceneTaggerLightingPolicy.PreferSevereDarkDimensionalKeyRecovery(dark, revealed, false, false), Is.True);
            Assert.That(SceneTaggerLightingPolicy.PreferSevereDarkDimensionalKeyRecovery(dark, revealed, true, false), Is.False, "Flat non-metal artwork stays specular-free.");
            Assert.That(SceneTaggerLightingPolicy.PreferSevereDarkDimensionalKeyRecovery(dark, revealed, true, true), Is.True);
            revealed.ShoulderFraction = .2f;
            Assert.That(SceneTaggerLightingPolicy.PreferSevereDarkDimensionalKeyRecovery(dark, revealed, false, false), Is.False, "Clipped highlights are rejected.");
        }

        // Scores measured on the validation scene: book stack side .775/.767 vs top .794; table side .529 vs top .796.
        [TestCase(.775f, .767f, .794f, 0)]
        [TestCase(.529f, .526f, .796f, 2)]
        public void StraightDownViewYieldsToNearTieSideView(float front, float back, float top, int expected)
        {
            var directions = new[] { new Vector3(0, .15f, .99f), new Vector3(0, .15f, -.99f), Vector3.up };
            Assert.That(SceneTaggerCaptureService.PreferSideView(2, directions, new[] { front, back, top }), Is.EqualTo(expected));
            Assert.That(SceneTaggerCaptureService.PreferSideView(1, directions, new[] { front, back, top }), Is.EqualTo(1), "Side picks are kept.");
        }
    }
}
