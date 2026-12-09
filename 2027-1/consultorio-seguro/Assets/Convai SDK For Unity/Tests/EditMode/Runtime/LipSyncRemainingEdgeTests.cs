using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.Embodiment.Face;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class LipSyncRemainingEdgeTests
    {
        [Test]
        public void MixedMalformedRowsAreDroppedWithoutCompressingTheValidTimeline()
        {
            var buffer = new FrameRingBuffer();
            buffer.SetChannelLayout(new[] { "A", "B" });
            buffer.AppendFrames(new[]
            {
                new[] { .2f, .4f }, null, Array.Empty<float>(), new[] { .9f },
                new[] { .1f, .2f, .3f }, new[] { float.NaN, .2f },
                new[] { .2f, float.PositiveInfinity }, new[] { .6f, .8f }
            }, 0, 60);
            Assert.That(buffer.FrameCount, Is.EqualTo(2));
            Assert.That(buffer.EndTime, Is.EqualTo(7f / 60).Within(.00001f));
            Assert.That(buffer.TryGetFrameWindow(buffer.EndTime, out _, out float[] end, out _, out _, out _), Is.True);
            Assert.That(end, Is.EqualTo(new[] { .6f, .8f }));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void NonFiniteRowsCannotPoisonInterpolationOrTheFade(float invalid)
        {
            var engine = CreateEngine();
            engine.BeginStream(new[] { "A", "B" }, 60);
            engine.FeedFramesAt(new[] { new[] { .4f, .6f }, new[] { invalid, .5f }, new[] { .8f, .2f } }, 0);
            engine.NotifyAudioPlaybackStarted();
            Assert.That(engine.Tick(1d / 60, .02f), Is.True);
            Assert.That(engine.OutputValues.All(IsBoundedFinite), Is.True);
            engine.StopSmooth();
            for (int i = 0; i < 20; i++) engine.Tick(1d / 60, .02f);
            Assert.That(engine.State, Is.EqualTo(PlaybackState.Idle));
            Assert.That(engine.OutputValues, Is.All.Zero);
        }

        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NegativeInfinity)]
        [TestCase(double.MaxValue)]
        public void InvalidFrameOriginCannotChangeIngressDuration(double invalid)
        {
            var engine = CreateEngine();
            engine.BeginStream(new[] { "A" }, 60);
            engine.FeedFramesAt(new[] { new[] { .4f }, new[] { .6f } }, invalid);
            Assert.That(engine.TotalIngressDuration, Is.Zero);
            engine.NotifyAudioPlaybackStarted();
            Assert.That(engine.Tick(0, .02f), Is.False);
            Assert.That(engine.OutputValues, Is.All.Zero);
        }

        [TestCase(1d)]
        [TestCase(1200d)]
        public void SparseLargeGapPreservesEndpointsAndFiniteInterpolatedValues(double gap)
        {
            var engine = CreateEngine();
            engine.BeginStream(new[] { "A", "B" }, 60);
            engine.FeedFramesAt(Enumerable.Range(0, 4).Select(_ => new[] { .8f, .2f }).ToArray(), 0);
            engine.FeedFramesAt(Enumerable.Range(0, 4).Select(_ => new[] { .2f, .8f }).ToArray(), gap);
            engine.NotifyAudioPlaybackStarted();
            Assert.That(engine.Tick(.02, .02f), Is.True);
            Assert.That(engine.OutputValues[0], Is.EqualTo(.8f).Within(.001f));
            Assert.That(engine.Tick(gap / 2, .02f), Is.True);
            Assert.That(engine.OutputValues.All(IsBoundedFinite), Is.True);
            Assert.That(engine.Tick(gap + .02, .02f), Is.True);
            Assert.That(engine.OutputValues[0], Is.EqualTo(.2f).Within(.001f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnotherWriterCanDriveTheMouthAfterFadeCompletes(bool writerUsesCompositor)
        {
            var objects = new List<Object>();
            LipSyncRuntimeController controller = null;
            try
            {
                var root = new GameObject("Fade ownership fixture"); objects.Add(root);
                var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
                objects.Add(mesh);
                mesh.AddBlendShapeFrame("jawOpen", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
                var renderer = root.AddComponent<SkinnedMeshRenderer>(); renderer.sharedMesh = mesh;
                var map = ScriptableObject.CreateInstance<ConvaiLipSyncMapAsset>(); objects.Add(map);
                var serialized = new SerializedObject(map);
                serialized.FindProperty("_allowUnmappedPassthrough").boolValue = true;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                FacialBlendshapeCompositorHost host = root.AddComponent<FacialBlendshapeCompositorHost>();
                var flush = (Action)typeof(FacialBlendshapeCompositorHost)
                    .GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate(typeof(Action), host);
                controller = new LipSyncRuntimeController();
                controller.EnsureInitialized(renderer.transform, new LipSyncRuntimeConfig(
                    LipSyncProfileId.ARKit, map, new[] { renderer }, fadeOutDuration: .1f,
                    smoothingFactor: 0, timeOffsetSeconds: 0, maxBufferedSeconds: 3,
                    minResumeHeadroomSeconds: 0, fadeInDuration: 0), map);
                controller.Engine.BeginStream(new[] { "jawOpen" }, 60);
                controller.Engine.FeedFramesAt(Enumerable.Range(0, 8).Select(_ => new[] { .8f }).ToArray(), 0);
                controller.Engine.NotifyAudioPlaybackStarted();
                controller.Tick(.02f); flush();
                Assert.That(renderer.GetBlendShapeWeight(0), Is.GreaterThan(0));
                controller.Engine.StopSmooth();
                for (int i = 0; i < 30; i++) { controller.Tick(.02f); flush(); }
                Assert.That(controller.EngineState, Is.EqualTo(PlaybackState.Idle));
                var source = new Source(renderer);
                for (int i = 0; i < 60; i++)
                {
                    if (!writerUsesCompositor) renderer.SetBlendShapeWeight(0, 37);
                    else host.SubmitLayer(source, FacialBlendshapeLayers.EmotionMouth,
                        new[] { new BlendshapeTargetKey(renderer, 0) }, new[] { 37f }, 1);
                    controller.Tick(.02f); flush();
                }
                Assert.That(renderer.GetBlendShapeWeight(0), Is.GreaterThan(20),
                    "Idle lip-sync must allow another facial writer to reclaim the mouth.");
            }
            finally
            {
                controller?.Dispose();
                foreach (Object item in objects) if (item != null) Object.DestroyImmediate(item);
            }
        }

        private static LipSyncPlaybackEngine CreateEngine() => new(new LipSyncEngineConfig(
            timeOffsetSeconds: 0, smoothingFactor: 0, fadeInDuration: 0, fadeOutDuration: .1f,
            minResumeHeadroomSeconds: 0));
        private static bool IsBoundedFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0 && value <= 1;
        private sealed class Source : IFacialBlendshapeSource
        {
            internal Source(Component owner) => SourceComponent = owner;
            public Component SourceComponent { get; }
            public string SourceName => "Fixture emotion";
        }
    }
}
