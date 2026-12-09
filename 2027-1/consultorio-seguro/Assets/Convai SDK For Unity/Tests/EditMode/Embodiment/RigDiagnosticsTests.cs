using static Convai.Tests.EditMode.Fixtures.RigBindingTestAssets;
using Convai.Modules.Gaze.Editor;
using Convai.Modules.Gaze.Components;
using System.Collections.Generic;
using Convai.Modules.Emotion.Compilation;
using Convai.Modules.Emotion.Outputs;
using Convai.Modules.Emotion.Profiles;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Embodiment.Face;
using Convai.Runtime.Embodiment.Rig;
using Convai.Runtime.Embodiment.ProceduralPose;
using Convai.Runtime.Configuration;
using Convai.Runtime.Logging;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Embodiment
{
    /// <summary>
    ///     Diagnostics contract for the shared rig infrastructure: a setup gap is reported once and
    ///     then the character goes quiet.
    /// </summary>
    /// <remarks>
    ///     Rig lookups sit on write paths that embodiment modules call every frame. A report that
    ///     is not deduplicated does not just fill the console — it builds an interpolated string on
    ///     every frame it repeats, which breaks the zero-steady-state-allocation rule for anything
    ///     on a per-frame path.
    /// </remarks>
    public sealed class RigDiagnosticsTests
    {
        private readonly List<GameObject> _spawned = new();
        private readonly List<Object> _ownedAssets = new();

        private ConvaiSettings _settings;
        private LogLevel _originalGlobalLevel;
        private LogLevelOverride[] _originalCategoryOverrides;

        // These tests assert that a diagnostic reaches the console exactly once, so the logger has to
        // be able to emit in the first place. Verbosity is project state, so it is forced here and
        // restored afterwards rather than assumed.
        [SetUp]
        public void SetUp()
        {
            _settings = ConvaiSettings.Instance;
            if (_settings == null) return;

            _originalGlobalLevel = _settings.GlobalLogLevel;
            _originalCategoryOverrides = CloneOverrides(_settings.CategoryOverrides);
            _settings.SetGlobalLogLevel(LogLevel.Trace);
            _settings.SetCategoryOverrides(System.Array.Empty<LogLevelOverride>());
            LoggingConfig.InvalidateCache();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _spawned.Count; i++)
            {
                if (_spawned[i] != null) Object.DestroyImmediate(_spawned[i]);
            }

            _spawned.Clear();
            foreach (Object asset in _ownedAssets) if (asset != null) Object.DestroyImmediate(asset);
            _ownedAssets.Clear();

            if (_sink != null)
            {
                ConvaiLogger.UnregisterSink(_sink);
                _sink = null;
            }

            if (_settings == null) return;

            _settings.SetGlobalLogLevel(_originalGlobalLevel);
            _settings.SetCategoryOverrides(CloneOverrides(_originalCategoryOverrides));
            LoggingConfig.InvalidateCache();
        }

        private static LogLevelOverride[] CloneOverrides(System.Collections.Generic.IReadOnlyList<LogLevelOverride> source)
        {
            if (source == null) return System.Array.Empty<LogLevelOverride>();
            var copy = new LogLevelOverride[source.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = source[i];
            return copy;
        }

        /// <summary>
        ///     Collects what the logger actually emitted, so a test can count reports rather than
        ///     assert that one reached Unity's console.
        /// </summary>
        /// <remarks>
        ///     These tests are about how MANY times something is reported, and the console is the
        ///     wrong instrument for that: it shows the first message and says nothing about the
        ///     ninety-nine behind it. Counting at the sink measures the property under test directly.
        /// </remarks>
        private sealed class CapturingLogSink : ILogSink
        {
            private readonly List<string> _messages = new();
            internal IReadOnlyList<string> Messages => _messages;

            public string Name => nameof(CapturingLogSink);
            public bool IsEnabled { get; private set; } = true;

            public bool IsEnabledFor(LogLevel level, LogCategory category) => IsEnabled;
        public void Write(in LogEntry entry) => _messages.Add(entry.Message ?? string.Empty);
            public void Flush() { }
            public void SetEnabled(bool enabled) => IsEnabled = enabled;
            public void Dispose() { }

            internal int CountContaining(string fragment)
            {
                int count = 0;
                for (int i = 0; i < _messages.Count; i++)
                {
                    if (_messages[i].Contains(fragment)) count++;
                }

                return count;
            }
        }

        private CapturingLogSink _sink;

        private CapturingLogSink StartCapturing()
        {
            _sink = new CapturingLogSink();
            ConvaiLogger.RegisterSink(_sink);
            return _sink;
        }

        private GameObject NewObject(string objectName)
        {
            var go = new GameObject(objectName);
            _spawned.Add(go);
            return go;
        }

        // ── StandardRigBinding: an unresolvable bone or blendshape says so, once ─────

        [Test]
        public void MissingBone_IsReportedOnceAndThenResolvesFromCache()
        {
            GameObject host = NewObject("Character");
            var binding = host.AddComponent<StandardRigBinding>();
            binding.Rebuild();

            CapturingLogSink sink = StartCapturing();

            Assert.IsFalse(
                binding.TryGetBone(StandardBone.Head, out Transform bone),
                "A bare GameObject has no humanoid rig, so the head bone cannot resolve.");
            Assert.IsNull(bone);

            // Every later lookup answers from the cached miss without reporting again.
            for (int frame = 0; frame < 30; frame++)
                binding.TryGetBone(StandardBone.Head, out _);

            Assert.AreEqual(
                1,
                sink.CountContaining("Head"),
                "A missing bone must name itself once, then stay quiet however often it is asked for.");
        }

        [Test]
        public void MissingBlendshape_IsReportedOnceAndThenResolvesFromCache()
        {
            GameObject host = NewObject("Character");
            var binding = host.AddComponent<StandardRigBinding>();
            binding.Rebuild();

            CapturingLogSink sink = StartCapturing();

            Assert.IsFalse(
                binding.TryGetBlendshape(StandardBlendshape.JawOpen, out SkinnedMeshRenderer mesh, out int index),
                "A character with no face mesh cannot resolve a blendshape.");
            Assert.IsNull(mesh);
            Assert.AreEqual(-1, index);

            for (int frame = 0; frame < 30; frame++)
                binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _);

            Assert.AreEqual(
                1,
                sink.CountContaining("JawOpen"),
                "A missing blendshape must name itself once, then answer from the cached miss.");
        }

        [Test]
        public void MissingShapes_AggregateAtNestedBindingBoundary_AndDeduplicateRebuilds()
        {
            StandardRigBinding binding = NewMappedBinding("AggregateCharacter");
            CapturingLogSink sink = StartCapturing();
            for (int repeat = 0; repeat < 2; repeat++)
            {
                using (binding.BeginBlendshapeBinding())
                {
                    binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _);
                    using (binding.BeginBlendshapeBinding())
                        binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _);
                    Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(repeat == 0 ? 0 : 1));
                }
                binding.Rebuild();
            }
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(1));
            Assert.That(sink.Messages[0], Does.Contain("EyeBlinkLeft, JawOpen"));
            Assert.That(binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _), Is.False);
            binding.TryGetBone(StandardBone.Head, out _);
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(1));
            Assert.That(sink.CountContaining("'Head' bone"), Is.EqualTo(1));
        }

        [Test]
        public void ChangedMesh_ReportsTheCurrentMissingSet_AndReopensAfterFullResolution()
        {
            StandardRigBinding binding = NewMappedBinding("ChangingCharacter", StandardBlendshape.JawOpen);
            var renderer = binding.GetComponent<SkinnedMeshRenderer>();
            CapturingLogSink sink = StartCapturing();
            using (binding.BeginBlendshapeBinding())
            {
                Assert.That(binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _), Is.True);
                Assert.That(binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _), Is.False);
            }
            renderer.sharedMesh = NewShapeMesh(StandardBlendshape.EyeBlinkLeft);
            binding.Rebuild();
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(2));
            Assert.That(sink.Messages[sink.Messages.Count - 1], Does.Contain("JawOpen").And.Not.Contain("EyeBlinkLeft"));
            Assert.That(binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _), Is.True);
            Assert.That(binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _), Is.False);

            renderer.sharedMesh = NewShapeMesh(StandardBlendshape.EyeBlinkLeft, StandardBlendshape.JawOpen);
            binding.Rebuild();
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(2), "Fully resolved bindings emit nothing.");
            renderer.sharedMesh = NewShapeMesh();
            binding.Rebuild();
            binding.Rebuild();
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(3));
            Assert.That(sink.Messages[sink.Messages.Count - 1], Does.Contain("EyeBlinkLeft, JawOpen"));
        }

        [Test]
        public void IdenticalMissingSets_OnIndependentCharacters_EachReportOnce()
        {
            StandardRigBinding first = NewMappedBinding("FirstCharacter");
            StandardRigBinding second = NewMappedBinding("SecondCharacter");
            CapturingLogSink sink = StartCapturing();
            foreach (StandardRigBinding binding in new[] { first, second, first, second })
                using (binding.BeginBlendshapeBinding())
                    binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _);
            Assert.That(sink.CountContaining("[FirstCharacter] Missing blendshapes"), Is.EqualTo(1));
            Assert.That(sink.CountContaining("[SecondCharacter] Missing blendshapes"), Is.EqualTo(1));
        }

        // The recipe drives BrowInnerUp and MouthSmileLeft only; every other semantic is bound but
        // never written, so its absence must not be reported.
        [TestCase("complete", 0, null)]
        [TestCase("onlyUndrivenMissing", 0, null)]
        [TestCase("drivenMissing", 1, "Missing blendshapes (2): BrowInnerUp, MouthSmileLeft.")]
        public void EmotionBinding_ReportsOnlyMissingShapesARecipeDrives(
            string rig, int expectedWarnings, string expectedMessage)
        {
            var semantics = (StandardBlendshape[])System.Enum.GetValues(typeof(StandardBlendshape));
            StandardBlendshape[] meshShapes = rig switch
            {
                "complete" => semantics,
                // EyeBlinkLeft is present but undriven: it must still bind, as it did before.
                "onlyUndrivenMissing" => new[]
                {
                    StandardBlendshape.BrowInnerUp, StandardBlendshape.MouthSmileLeft, StandardBlendshape.EyeBlinkLeft
                },
                _ => System.Array.Empty<StandardBlendshape>()
            };
            var model = new CompiledEmotionModel(new[] { "Happy" }, new[]
            {
                new CompiledExpressionRecipe(0, 0.2f, 0f, 0.5f, 1f, new[]
                {
                    new EmotionExpressionChannel(StandardBlendshape.BrowInnerUp, EmotionFacialRegion.Brow, 40f),
                    new EmotionExpressionChannel(StandardBlendshape.MouthSmileLeft, EmotionFacialRegion.Mouth, 60f)
                })
            });
            StandardRigBinding binding = NewMappedBinding("EmotionCharacter", meshShapes);
            var compositor = binding.gameObject.AddComponent<FacialBlendshapeCompositorHost>();
            var output = new SemanticBlendshapeEmotionOutput();
            CapturingLogSink sink = StartCapturing();
            output.Bind(binding, binding, compositor, model);
            output.Bind(binding, binding, compositor, model);
            Assert.That(output.ResolvedSemanticCount, Is.EqualTo(meshShapes.Length));
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(expectedWarnings));
            if (expectedMessage != null)
                Assert.That(sink.Messages[0], Does.Contain(expectedMessage).And.Not.Contain("EyeBlinkLeft"));
            output.Unbind();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DisabledWarnings_LeaveNewOrChangedMissingSetsPending(bool previouslyReported)
        {
            StandardRigBinding binding = NewMappedBinding("DeferredCharacter");
            CapturingLogSink sink = StartCapturing();
            if (previouslyReported) binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _);
            int previousCount = sink.CountContaining("Missing blendshapes");
            _settings.SetCategoryOverrides(new[] { new LogLevelOverride(LogCategory.Character, LogLevel.Error) });
            LoggingConfig.InvalidateCache();
            binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _);
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(previousCount));

            _settings.SetCategoryOverrides(System.Array.Empty<LogLevelOverride>());
            LoggingConfig.InvalidateCache();
            binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _);
            binding.TryGetBlendshape(StandardBlendshape.EyeBlinkLeft, out _, out _);
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(previousCount + 1));
            Assert.That(sink.Messages[sink.Messages.Count - 1], Does.Contain("EyeBlinkLeft"));
        }

        [Test]
        public void GazeSetupInspection_DoesNotReportOrRegisterMissingShapes()
        {
            StandardRigBinding binding = NewMappedBinding("InspectedCharacter");
            binding.gameObject.SetActive(false);
            var controller = binding.gameObject.AddComponent<ConvaiGazeController>();
            CapturingLogSink sink = StartCapturing();
            GazeSetupInput input = GazeSetupTroubleshooter.GatherFrom(controller, null, false);
            Assert.That(input.EyeLookShapeCount, Is.Zero);
            Assert.That(input.HasCompleteEyeLookBackend, Is.False);
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.Zero);
            binding.TryGetBlendshape(StandardBlendshape.JawOpen, out _, out _);
            Assert.That(sink.CountContaining("Missing blendshapes"), Is.EqualTo(1));
            Assert.That(sink.Messages[sink.Messages.Count - 1], Does.Contain("JawOpen").And.Not.Contain("EyeLook"));
        }

        private StandardRigBinding NewMappedBinding(string name, params StandardBlendshape[] shapes)
        {
            GameObject host = NewObject(name);
            var renderer = host.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = NewShapeMesh(shapes);
            var map = ScriptableObject.CreateInstance<CustomRigConventionMap>();
            _ownedAssets.Add(map);
            var mappings = new List<CustomRigConventionMap.BlendshapeMapping>();
            foreach (StandardBlendshape semantic in System.Enum.GetValues(typeof(StandardBlendshape)))
                mappings.Add(new CustomRigConventionMap.BlendshapeMapping(semantic, semantic.ToString()));
            SetPrivateField(map, "blendshapes", mappings);
            var binding = host.AddComponent<StandardRigBinding>();
            SetPrivateField(binding, "conventionOverride", RigConvention.Custom);
            SetPrivateField(binding, "customConventionMap", map);
            SetPrivateField(binding, "facialMeshes", new List<SkinnedMeshRenderer> { renderer });
            binding.Rebuild();
            return binding;
        }

        private Mesh NewShapeMesh(params StandardBlendshape[] shapes)
        {
            var names = new string[shapes.Length];
            for (int i = 0; i < shapes.Length; i++) names[i] = shapes[i].ToString();
            Mesh mesh = CreateMeshWithBlendshapes(names);
            _ownedAssets.Add(mesh);
            return mesh;
        }

        /// <summary>
        ///     Transform rotation writes may round-trip exactly or be renormalized, depending on
        ///     the editor patch and host. The guard must restore its own write in either case by
        ///     recording the post-write value read from the transform.
        /// </summary>
        [Test]
        public void TransformRoundTrip_PreservesPoseAndGuardRestoresAxisAngleWrite()
        {
            Transform bone = NewObject("Bone").transform;

            // Positions round-trip exactly.
            var positions = new[]
            {
                Vector3.zero,
                new Vector3(0.125f, -2.5f, 13.75f),
                new Vector3(1e-5f, -1e-5f, 1e-5f)
            };

            foreach (Vector3 written in positions)
            {
                bone.localPosition = written;
                Vector3 read = bone.localPosition;

                Assert.AreEqual(written.x, read.x, $"x drifted for {written}");
                Assert.AreEqual(written.y, read.y, $"y drifted for {written}");
                Assert.AreEqual(written.z, read.z, $"z drifted for {written}");
            }

            // Euler-built rotations round-trip exactly.
            var exactRotations = new[]
            {
                Quaternion.identity,
                Quaternion.Euler(12.5f, -47.25f, 3.125f),
                Quaternion.Euler(0.0001f, 179.9999f, -0.0001f)
            };

            foreach (Quaternion written in exactRotations)
            {
                bone.localRotation = written;
                Quaternion read = bone.localRotation;

                Assert.AreEqual(written.x, read.x, $"x drifted for {written}");
                Assert.AreEqual(written.y, read.y, $"y drifted for {written}");
                Assert.AreEqual(written.z, read.z, $"z drifted for {written}");
                Assert.AreEqual(written.w, read.w, $"w drifted for {written}");
            }

            // Do not assume a Unity version implies a nonzero rounding error. Both exact and
            // near-exact round-trips are supported; a material change in any component is not.
            Quaternion preWrite = bone.localRotation;
            Quaternion writtenAxisAngle = Quaternion.AngleAxis(23.7f, new Vector3(0.3f, -0.8f, 0.51f).normalized);
            bone.localRotation = writtenAxisAngle;
            Quaternion readBack = bone.localRotation;
            Quaternion secondRead = bone.localRotation;
            for (int component = 0; component < 4; component++)
                Assert.AreEqual(readBack[component], secondRead[component],
                    $"Quaternion component {component} changed between consecutive reads.");
            for (int component = 0; component < 4; component++)
                Assert.That(Mathf.Abs(writtenAxisAngle[component] - readBack[component]), Is.LessThan(1e-6f),
                    $"Quaternion component {component} changed beyond float rounding.");

            var guard = new AnimatedAdditivePoseGuard();
            guard.Record(bone, preWrite);
            guard.RestoreStaleWrites();
            for (int component = 0; component < 4; component++)
                Assert.AreEqual(preWrite[component], bone.localRotation[component],
                    $"The guard must restore its own axis-angle write (component {component}).");

        }
    }
}
