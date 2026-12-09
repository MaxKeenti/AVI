using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Serialization;
using LiveKit;
using LiveKit.Internal.FFI;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    public class LiveKitPlayoutReferenceTests
    {
        private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
        private const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<GameObject> _objects = new List<GameObject>();
        private readonly float[] _manualFrame = new float[6];
        private object _savedConsumer;
        private object _savedInstance;
        private object _savedDelivering;
        private object _savedGeneration;

        [SetUp]
        public void SetUp()
        {
            _savedConsumer = Field("AudioRead").GetValue(null);
            _savedInstance = Field("_instance").GetValue(null);
            _savedDelivering = Field("_isDelivering").GetValue(null);
            _savedGeneration = Field("_generation").GetValue(null);
            typeof(PlayoutReference).GetMethod("ResetStaticState", StaticPrivate).Invoke(null, null);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _objects) UnityEngine.Object.DestroyImmediate(go);
            _objects.Clear();
            Field("AudioRead").SetValue(null, _savedConsumer);
            Field("_instance").SetValue(null, _savedInstance);
            Field("_isDelivering").SetValue(null, _savedDelivering);
            Field("_generation").SetValue(null, _savedGeneration);
        }

        [Test]
        public void ListenerHandoff_OnlySelectedReferenceDeliversAndUpdatesHealth()
        {
            PlayoutReference first = CreateReference("First listener", out AudioListener firstListener);
            PlayoutReference second = CreateReference("Second listener", out AudioListener secondListener);
            int callbacks = 0;
            SetConsumer((samples, _, _) => { if (ReferenceEquals(samples, _manualFrame)) callbacks++; });
            firstListener.enabled = true;
            Select(first);
            int firstGeneration = PlayoutReference.Generation;

            firstListener.enabled = false;
            secondListener.enabled = true;
            Select(second);
            Refresh(first);

            Assert.That(PlayoutReference.Generation, Is.GreaterThan(firstGeneration));
            Assert.That(PlayoutReference.IsDelivering, Is.True,
                "An inactive previous listener must not overwrite the selected listener's health.");
            Deliver(first);
            Deliver(second);
            Assert.That(callbacks, Is.EqualTo(1));
        }

        [Test]
        public void TwoEnabledListeners_OnlySelectedReferenceFeedsTheProcessor()
        {
            PlayoutReference first = CreateReference("Selected listener", out AudioListener firstListener);
            PlayoutReference second = CreateReference("Unselected listener", out AudioListener secondListener);
            int callbacks = 0;
            SetConsumer((samples, _, _) => { if (ReferenceEquals(samples, _manualFrame)) callbacks++; });
            firstListener.enabled = true;
            secondListener.enabled = true;
            Select(first);
            int generation = PlayoutReference.Generation;
            Refresh(second);

            Deliver(first);
            Deliver(second);

            Assert.That(callbacks, Is.EqualTo(1), "A second tap must not double the reference or warm-up duration.");
            Assert.That(PlayoutReference.Generation, Is.EqualTo(generation));
            Assert.That(PlayoutReference.IsDelivering, Is.True);
        }

        [Test]
        public void SelectedListenerDisabled_ImmediatelyInvalidatesReferenceGeneration()
        {
            PlayoutReference reference = CreateReference("Disabled listener", out AudioListener listener);
            SetConsumer((_, _, _) => { });
            listener.enabled = true;
            Select(reference);
            int generation = PlayoutReference.Generation;

            listener.enabled = false;
            Refresh(reference);

            Assert.That(PlayoutReference.IsDelivering, Is.False);
            Assert.That(PlayoutReference.Generation, Is.GreaterThan(generation));
        }

        [Test]
        public void ReferenceGenerationChanges_ReadinessBecomesInactiveBeforeNextCapture()
        {
            FieldInfo initialized = typeof(FfiClient).GetField("initialized", StaticPrivate);
            FieldInfo disposed = typeof(FfiClient).GetField("_isDisposed", StaticPrivate);
            object wasInitialized = initialized.GetValue(null);
            object wasDisposed = disposed.GetValue(null);
            try
            {
                // Set only the health flags; this property test never creates a module or sends an FFI request.
                initialized.SetValue(null, true);
                disposed.SetValue(null, false);
                var processor = (AudioProcessor)FormatterServices.GetUninitializedObject(typeof(AudioProcessor));
                SetField(processor, "_echoCancellation", true);
                SetField(processor, "_running", true);
                SetField(processor, "_captureSucceeded", true);
                SetField(processor, "_referenceSucceeded", true);
                SetField(processor, "_warmMs", AudioProcessor.WarmupMs);
                SetField(processor, "_referenceTimestamp", Stopwatch.GetTimestamp());
                SetField(processor, "_referenceGeneration", PlayoutReference.Generation);
                Field("_isDelivering").SetValue(null, true);
                Assert.That(processor.IsEchoCancellationActive, Is.True);

                Field("_generation").SetValue(null, PlayoutReference.Generation + 1);

                Assert.That(processor.IsEchoCancellationActive, Is.False,
                    "A replacement listener must rewarm even before another capture callback arrives.");
            }
            finally
            {
                initialized.SetValue(null, wasInitialized);
                disposed.SetValue(null, wasDisposed);
            }
        }

        private PlayoutReference CreateReference(string name, out AudioListener listener)
        {
            var go = new GameObject(name);
            _objects.Add(go);
            listener = go.AddComponent<AudioListener>();
            listener.enabled = false;
            var reference = go.AddComponent<PlayoutReference>();
            SetField(reference, "_sceneAudioListener", listener);
            return reference;
        }

        private static FieldInfo Field(string name) => typeof(PlayoutReference).GetField(name, StaticPrivate);
        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, InstancePrivate).SetValue(target, value);
        private static void SetConsumer(PlayoutReference.PlayoutAudioDelegate consumer) => Field("AudioRead").SetValue(null, consumer);
        private static void Select(PlayoutReference reference) =>
            typeof(PlayoutReference).GetMethod("SelectReference", StaticPrivate).Invoke(null, new object[] { reference });
        private static void Refresh(PlayoutReference reference) =>
            typeof(PlayoutReference).GetMethod("RefreshDeliveryState", InstancePrivate).Invoke(reference, null);
        private void Deliver(PlayoutReference reference) =>
            typeof(PlayoutReference).GetMethod("OnAudioFilterRead", InstancePrivate).Invoke(reference, new object[] { _manualFrame, 2 });
    }
}
