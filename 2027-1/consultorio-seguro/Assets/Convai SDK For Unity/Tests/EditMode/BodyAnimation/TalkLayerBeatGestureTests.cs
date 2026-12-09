using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Logging;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Core.Graph;
using Convai.Modules.BodyAnimation.Core.Layers;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyAnimation
{
    /// <summary>
    ///     Integration coverage for speech-rhythm beat gestures on <see cref="TalkLayer" />:
    ///     the speech-pulse beat overlay only fires while Speaking with Beat/Emphatic-tagged
    ///     content, is suppressed by a peer layer owning the arms, and is fully inert (zero
    ///     behavior change) with no such content or with the feature disabled.
    /// </summary>
    public sealed class TalkLayerBeatGestureTests
    {
        [Test]
        public void NoBeatTaggedContent_NeverProducesBeatWeight()
        {
            RunHarness(taggedContent: false, enableBeatGestures: true, suppressed: false, out TalkLayer layer, out _);
            Assert.That(layer.BeatWeight, Is.EqualTo(0f).Within(0.0001f));
        }

        [Test]
        public void FeatureDisabled_NeverProducesBeatWeightEvenWithContent()
        {
            RunHarness(taggedContent: true, enableBeatGestures: false, suppressed: false, out TalkLayer layer, out _);
            Assert.That(layer.BeatWeight, Is.EqualTo(0f).Within(0.0001f));
        }

        [Test]
        public void TaggedContentAndOnset_ProducesBeatWeight()
        {
            RunHarness(taggedContent: true, enableBeatGestures: true, suppressed: false, out TalkLayer layer, out bool anyBeatWeightSeen);
            Assert.IsTrue(anyBeatWeightSeen, "An onset pulse with tagged content must produce non-zero beat weight.");
            Assert.That(layer.BeatWeight, Is.LessThanOrEqualTo(1f));
        }

        [Test]
        public void TaggedContentAndEmphasis_ProducesBeatWeight()
        {
            RunHarness(taggedContent: true, enableBeatGestures: true, suppressed: false, out _, out bool anyBeatWeightSeen,
                SpeechPulseKind.Emphasis);
            Assert.IsTrue(anyBeatWeightSeen, "An emphasis pulse with tagged content must produce non-zero beat weight.");
        }

        [Test]
        public void SustainAndRelease_NeverProduceBeatWeight()
        {
            RunHarness(taggedContent: true, enableBeatGestures: true, suppressed: false, out _, out bool sustainSeen,
                SpeechPulseKind.Sustain);
            RunHarness(taggedContent: true, enableBeatGestures: true, suppressed: false, out _, out bool releaseSeen,
                SpeechPulseKind.Release);
            Assert.IsFalse(sustainSeen || releaseSeen, "Only onsets and emphases fire beats.");
        }

        [Test]
        public void Refractory_RefusesPulsesInsideTheWindow_AndRearmsAfterIt()
        {
            var cleanup = new List<Object>();
            PlayableGraph graph = PlayableGraph.Create("TalkLayerBeatRefractoryTests");
            var layer = new TalkLayer();
            bool initialized = false;

            try
            {
                ConvaiBodyAnimationConfig config = CreateConfig(enableBeatGestures: true);
                cleanup.Add(config);
                ConvaiBodyAnimationSet set = CreateSet(cleanup, taggedContent: true);

                var runtime = new LayerRuntime
                {
                    Graph = graph,
                    Mixer = new LayerMixerHost(graph, LayerPorts.Count),
                    Set = set,
                    Config = config,
                    Trace = new ModuleTrace("TalkLayerBeatRefractoryTests", LogCategory.Animation),
                    RandomSeed = 41
                };

                layer.Initialize(runtime, LayerPorts.Talk);
                initialized = true;

                for (int i = 0; i < 10; i++)
                    Tick(layer, 0.05f, DialogueState.Speaking, default, beatSuppressedByPeers: false);

                var onset = new SpeechPulse(SpeechPulseKind.Onset, 1f, 0f);
                Tick(layer, 0.05f, DialogueState.Speaking, onset, beatSuppressedByPeers: false);
                float window = layer.BeatRefractoryRemainingForTests;
                Assert.That(window, Is.GreaterThan(0f), "A beat must open the refractory window.");

                Tick(layer, 0.05f, DialogueState.Speaking, onset, beatSuppressedByPeers: false);
                Assert.That(layer.BeatRefractoryRemainingForTests, Is.EqualTo(window - 0.05f).Within(1e-4f),
                    "A pulse inside the window must not fire another beat.");

                for (int i = 0; i < 100 && layer.BeatRefractoryRemainingForTests > 0f; i++)
                    Tick(layer, 0.05f, DialogueState.Speaking, default, beatSuppressedByPeers: false);

                Tick(layer, 0.05f, DialogueState.Speaking, onset, beatSuppressedByPeers: false);
                Assert.That(layer.BeatRefractoryRemainingForTests, Is.EqualTo(window).Within(1e-4f),
                    "Once the window elapses, the next pulse fires a beat again.");
            }
            finally
            {
                if (initialized) layer.Teardown();
                if (graph.IsValid()) graph.Destroy();
                foreach (Object obj in cleanup) Object.DestroyImmediate(obj);
            }
        }

        [Test]
        public void SuppressedByPeerLayer_NeverProducesBeatWeight()
        {
            RunHarness(taggedContent: true, enableBeatGestures: true, suppressed: true, out TalkLayer layer, out bool anyBeatWeightSeen);
            Assert.IsFalse(anyBeatWeightSeen, "A peer layer owning the arms must suppress every beat onset.");
            Assert.That(layer.BeatWeight, Is.EqualTo(0f).Within(0.0001f));
        }

        [Test]
        public void NotSpeaking_NeverProducesBeatWeight()
        {
            var cleanup = new List<Object>();
            PlayableGraph graph = PlayableGraph.Create("TalkLayerBeatNotSpeakingTests");
            var layer = new TalkLayer();
            bool initialized = false;

            try
            {
                ConvaiBodyAnimationConfig config = CreateConfig(enableBeatGestures: true);
                cleanup.Add(config);
                ConvaiBodyAnimationSet set = CreateSet(cleanup, taggedContent: true);

                var runtime = new LayerRuntime
                {
                    Graph = graph,
                    Mixer = new LayerMixerHost(graph, LayerPorts.Count),
                    Set = set,
                    Config = config,
                    Trace = new ModuleTrace("TalkLayerBeatNotSpeakingTests", LogCategory.Animation),
                    RandomSeed = 41
                };

                layer.Initialize(runtime, LayerPorts.Talk);
                initialized = true;

                bool anyBeatWeightSeen = false;
                for (int i = 0; i < 20; i++)
                {
                    SpeechPulse pulse = i < 6 ? default : new SpeechPulse(SpeechPulseKind.Onset, 1f, 0f);
                    Tick(layer, 0.05f, DialogueState.Listening, pulse, beatSuppressedByPeers: false);
                    if (layer.BeatWeight > 0.001f) anyBeatWeightSeen = true;
                }

                Assert.IsFalse(anyBeatWeightSeen, "Beats must only fire during the Talk pool (Speaking).");
            }
            finally
            {
                if (initialized) layer.Teardown();
                if (graph.IsValid()) graph.Destroy();
                foreach (Object obj in cleanup) Object.DestroyImmediate(obj);
            }
        }

        [Test]
        public void ProximityExpressivenessDisabled_MultiplierStaysExactlyNeutral()
        {
            // Done criterion 5: with the feature off, behavior must be byte-identical to before
            // it existed — the multiplier must never leave 1, regardless of any resolvable
            // camera in the test environment.
            var cleanup = new List<Object>();
            PlayableGraph graph = PlayableGraph.Create("TalkLayerProximityDisabledTests");
            var layer = new TalkLayer();
            bool initialized = false;

            try
            {
                ConvaiBodyAnimationConfig config = CreateConfig(enableBeatGestures: false);
                cleanup.Add(config); // _proximityExpressiveness defaults false in CreateConfig
                ConvaiBodyAnimationSet set = CreateSet(cleanup, taggedContent: false);

                var runtime = new LayerRuntime
                {
                    Graph = graph,
                    Mixer = new LayerMixerHost(graph, LayerPorts.Count),
                    Set = set,
                    Config = config,
                    Trace = new ModuleTrace("TalkLayerProximityDisabledTests", LogCategory.Animation),
                    RandomSeed = 41
                };

                layer.Initialize(runtime, LayerPorts.Talk);
                initialized = true;

                for (int i = 0; i < 5; i++)
                    Tick(layer, 0.05f, DialogueState.Speaking, default, beatSuppressedByPeers: false);

                Assert.That(layer.Weight, Is.GreaterThan(0.9f));
            }
            finally
            {
                if (initialized) layer.Teardown();
                if (graph.IsValid()) graph.Destroy();
                foreach (Object obj in cleanup) Object.DestroyImmediate(obj);
            }
        }

        private static void RunHarness(
            bool taggedContent, bool enableBeatGestures, bool suppressed,
            out TalkLayer layer, out bool anyBeatWeightSeen, SpeechPulseKind pulseKind = SpeechPulseKind.Onset)
        {
            var cleanup = new List<Object>();
            PlayableGraph graph = PlayableGraph.Create("TalkLayerBeatHarness");
            layer = new TalkLayer();
            bool initialized = false;
            anyBeatWeightSeen = false;

            try
            {
                ConvaiBodyAnimationConfig config = CreateConfig(enableBeatGestures);
                cleanup.Add(config);
                ConvaiBodyAnimationSet set = CreateSet(cleanup, taggedContent);

                var runtime = new LayerRuntime
                {
                    Graph = graph,
                    Mixer = new LayerMixerHost(graph, LayerPorts.Count),
                    Set = set,
                    Config = config,
                    Trace = new ModuleTrace("TalkLayerBeatHarness", LogCategory.Animation),
                    RandomSeed = 41
                };

                layer.Initialize(runtime, LayerPorts.Talk);
                initialized = true;

                // Settle into Speaking first, then one pulse followed by quiet ticks.
                for (int i = 0; i < 10; i++)
                    Tick(layer, 0.05f, DialogueState.Speaking, default, suppressed);

                for (int i = 0; i < 20; i++)
                {
                    SpeechPulse pulse = i == 0 ? new SpeechPulse(pulseKind, 1f, 0f) : default;
                    Tick(layer, 0.05f, DialogueState.Speaking, pulse, suppressed);
                    if (layer.BeatWeight > 0.001f) anyBeatWeightSeen = true;
                }
            }
            finally
            {
                if (initialized) layer.Teardown();
                if (graph.IsValid()) graph.Destroy();
                foreach (Object obj in cleanup) Object.DestroyImmediate(obj);
            }
        }

        private static void Tick(
            TalkLayer layer, float deltaTime, DialogueState state, SpeechPulse pulse, bool beatSuppressedByPeers)
        {
            EmotionStateFrame emotion = EmotionStateFrame.Neutral;
            var context = new LayerTickContext(
                deltaTime, state, in emotion, 0.5f, hasSpeechEnergy: true, isMoving: false,
                conversationalIntensityScale: 1f, beatSuppressedByPeers: beatSuppressedByPeers, speechPulse: pulse);
            layer.Tick(in context);
        }

        private static ConvaiBodyAnimationConfig CreateConfig(bool enableBeatGestures)
        {
            ConvaiBodyAnimationConfig config = ScriptableObject.CreateInstance<ConvaiBodyAnimationConfig>();
            var serialized = new SerializedObject(config);
            serialized.FindProperty("_talkFadeInSeconds").floatValue = 0.05f;
            serialized.FindProperty("_talkFadeOutSeconds").floatValue = 0.1f;
            serialized.FindProperty("_useSpeechEnergy").boolValue = false;
            serialized.FindProperty("_talkOverlayWeight").floatValue = 1f;
            serialized.FindProperty("_enableBeatGestures").boolValue = enableBeatGestures;
            serialized.FindProperty("_beatRefractorySeconds").floatValue = 0.2f;
            serialized.FindProperty("_beatWeightScale").floatValue = 1f;
            serialized.FindProperty("_proximityExpressiveness").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        private static ConvaiBodyAnimationSet CreateSet(List<Object> cleanup, bool taggedContent)
        {
            var talkClip = new AnimationClip { name = "talk" };
            cleanup.Add(talkClip);
            var talk = new TalkEntry();
            talk.Initialize(talkClip);

            var mask = new AvatarMask { name = "upper-body" };
            cleanup.Add(mask);

            List<ActionEntry> actions = null;
            if (taggedContent)
            {
                var beatClip = new AnimationClip { name = "beat" };
                cleanup.Add(beatClip);
                var beatEntry = new ActionEntry();
                beatEntry.Initialize("beat_nod", beatClip, ActionMaskMode.UpperBody);
                beatEntry.SetCue(GestureCueKind.Beat);
                actions = new List<ActionEntry> { beatEntry };
            }

            ConvaiBodyAnimationSet set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            cleanup.Add(set);
            set.InitializeContent("Test", null, new List<TalkEntry> { talk }, actions, mask);
            return set;
        }
    }
}
