using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using LiveKit;
using LiveKit.Internal.FFI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    // Unity pans a 3D source's carrier clip before OnAudioFilterRead, so the block the probe
    // hands to AudioStream holds each output channel's pan gain. Anything else ahead of the probe
    // on that source (a one-shot, a filter) lands in the same block. These tests drive the real
    // callback with such blocks and check the stream is scaled by the pan gain alone, never
    // replaced by the carrier or modulated by what else the source plays.
    public class LiveKitAudioStreamSpatialCarrierTests
    {
        private const int Channels = 2;
        private const int SampleRate = 48000;
        private const int Frames = 256;
        private const short Half = 16384;
        // The stream warns only after 250 ms of continuous carrier loss: 47 blocks of 256 frames.
        private const int BlocksFor250Ms = (SampleRate / 4 + Frames - 1) / Frames;
        private static readonly Regex CarrierLostWarning = new("Cannot read panning");

        [TearDown]
        public void TearDown() => LogAssert.NoUnexpectedReceived();

        [Test]
        public void OnAudioRead_PannedCarrier_MultipliesBufferedStreamByPanGains()
        {
            short[] stream = new short[Frames * Channels];
            for (int i = 0; i < stream.Length; i++)
                stream[i] = (short)(1000 + i * 37);
            using var handle = new TestHandle();
            using var buffer = Queued(stream);
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            float[] data = Carrier(left: 0f, right: 1f);

            Read(audio, data);

            for (int frame = 0; frame < Frames; frame++)
            {
                int left = frame * Channels;
                Assert.That(data[left], Is.Zero, $"Left sample {frame} must take the 0 pan gain.");
                Assert.That(data[left + 1], Is.EqualTo(stream[left + 1] / 32768f).Within(1e-6f),
                    $"Right sample {frame} must be the stream sample, not the carrier.");
            }
        }

        [Test]
        public void OnAudioRead_PartialPanGains_ScaleEachChannelOnce()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            float[] data = Carrier(left: 0.25f, right: 0.75f);

            Read(audio, data);

            for (int frame = 0; frame < Frames; frame++)
            {
                Assert.That(data[frame * Channels], Is.EqualTo(0.5f * 0.25f).Within(1e-6f));
                Assert.That(data[frame * Channels + 1], Is.EqualTo(0.5f * 0.75f).Within(1e-6f));
            }
        }

        [Test]
        public void OnAudioRead_WhilePriming_OutputsSilenceNotCarrier()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Array.Empty<short>());
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: false);
            float[] data = Carrier(left: 0.7071f, right: 0.7071f);

            Read(audio, data);

            Assert.That(data, Has.All.EqualTo(0f));
        }

        [Test]
        public void OnAudioRead_BeforeNativeStreamExists_OutputsSilenceNotCarrier()
        {
            var audio = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(audio);
            SetPrivateField(audio, "_lock", new object());
            // Already requested, so the callback does not post FFI work from the test.
            SetPrivateField(audio, "_pendingFfiRequest", true);
            float[] data = Carrier(left: 0.7071f, right: 0.7071f);

            Read(audio, data);

            Assert.That(data, Has.All.EqualTo(0f));
        }

        [Test]
        public void OnAudioRead_OneShotOnTheSource_DoesNotModulateTheVoice()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            float[] data = Carrier(left: 0.25f, right: 0.75f);
            // A one-shot mixed into the carrier: loud, but it averages out over the block.
            for (int i = 0; i < data.Length; i++)
                data[i] += (i / Channels) % 2 == 0 ? 0.6f : -0.6f;

            Read(audio, data);

            for (int frame = 0; frame < Frames; frame++)
            {
                Assert.That(data[frame * Channels], Is.EqualTo(0.5f * 0.25f).Within(1e-5f));
                Assert.That(data[frame * Channels + 1], Is.EqualTo(0.5f * 0.75f).Within(1e-5f));
            }
        }

        [Test]
        public void OnAudioRead_FilterRaisesCarrierAboveOne_CapsGainAtUnity()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            // An echo or reverb filter builds the constant carrier up above 1.
            float[] data = Carrier(left: 1.6f, right: 1.6f);

            Read(audio, data);

            Assert.That(data, Has.All.EqualTo(0.5f).Within(1e-6f));
        }

        [Test]
        public void OnAudioRead_HighPassFilterRemovesCarrier_HoldsLastPanGainsAndWarnsOnce()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            LogAssert.Expect(LogType.Warning, CarrierLostWarning);

            Read(audio, Carrier(left: 0f, right: 1f));
            float[] filtered = Carrier(left: 0.01f, right: -0.01f);
            Read(audio, filtered);
            float[] stillFiltered = Carrier(left: 0f, right: 0f);
            Read(audio, stillFiltered);
            ReadLost(audio, BlocksFor250Ms - 2);

            foreach (float[] block in new[] { filtered, stillFiltered })
                for (int frame = 0; frame < Frames; frame++)
                {
                    Assert.That(block[frame * Channels], Is.Zero, "The left channel keeps its 0 pan gain.");
                    Assert.That(block[frame * Channels + 1], Is.EqualTo(0.5f).Within(1e-6f),
                        "The right channel keeps its full pan gain instead of going silent.");
                }
        }

        [Test]
        public void OnAudioRead_HighPassResidueAfterAGoodBlock_HoldsLastPanGainsAndWarnsOnce()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            LogAssert.Expect(LogType.Warning, CarrierLostWarning);

            Read(audio, Carrier(left: 0f, right: 1f));
            // A float high-pass filter settles to a small positive mean, not an exact zero.
            float[] residue = Carrier(left: 1e-5f, right: 1e-5f);
            Read(audio, residue);
            float[] stillResidue = Carrier(left: 1e-5f, right: 1e-5f);
            Read(audio, stillResidue);
            ReadLost(audio, BlocksFor250Ms - 2, 1e-5f, 1e-5f);

            foreach (float[] block in new[] { residue, stillResidue })
                for (int frame = 0; frame < Frames; frame++)
                {
                    Assert.That(block[frame * Channels], Is.Zero, "The left channel keeps its 0 pan gain.");
                    Assert.That(block[frame * Channels + 1], Is.EqualTo(0.5f).Within(1e-6f),
                        "The right channel keeps its full pan gain instead of the residue.");
                }
        }

        [Test]
        public void OnAudioRead_FilterResidueFromTheStart_PlaysTheVoiceAtUnityGainAndWarns()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            LogAssert.Expect(LogType.Warning, CarrierLostWarning);
            float[] data = Carrier(left: 2e-7f, right: 2e-7f);

            Read(audio, data);
            ReadLost(audio, BlocksFor250Ms - 1, 2e-7f, 2e-7f);

            Assert.That(data, Has.All.EqualTo(0.5f).Within(1e-6f));
        }

        [Test]
        public void OnAudioRead_QuietRealCarrierAtLowVolume_IsAcceptedWithoutWarning()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Quiet real carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                source.volume = 0.05f;
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                // Volume 0.05 and 0.01 distance attenuation: the carrier sums to only 5e-4.
                float[] data = Carrier(0.05f * 0.01f * 0.25f, 0.05f * 0.01f * 0.75f);

                Read(audio, data);

                for (int frame = 0; frame < Frames; frame++)
                {
                    Assert.That(data[frame * Channels], Is.EqualTo(0.5f * 0.01f * 0.25f * 0.05f).Within(1e-6f));
                    Assert.That(data[frame * Channels + 1], Is.EqualTo(0.5f * 0.01f * 0.75f * 0.05f).Within(1e-6f));
                }
                LogAssert.NoUnexpectedReceived();
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_CarrierLostAcrossBlocks_PostsOneWarningCheckAtATime()
        {
            using var handle = new TestHandle();
            // Silent PCM, so the only posts are carrier-loss checks rather than PlaybackStarted.
            using var buffer = Queued(Constant(0, blocks: 4));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Deferred carrier source");
            var context = new QueuedAudioTestContext();
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                SetPrivateField(audio, "_audioSource", source);
                SetPrivateField(audio, "_mainContext", context);
                ReadLost(audio, BlocksFor250Ms - 1);
                Assert.That(context.Pending, Is.Zero, "A loss shorter than 250 ms posts no check.");
                Read(audio, Carrier(0f, 0f));
                Read(audio, Carrier(0f, 0f));
                Assert.That(context.Pending, Is.EqualTo(1), "Lost blocks before the main thread runs share one check.");

                // The volume changed after the block was read, so the check is suppressed and reset.
                source.volume = 0.5f;
                context.RunAll();
                Read(audio, Carrier(0f, 0f));
                Assert.That(context.Pending, Is.EqualTo(1), "A suppressed check leaves the warning available.");

                source.volume = 1f;
                LogAssert.Expect(LogType.Warning, CarrierLostWarning);
                context.RunAll();
                Read(audio, Carrier(0f, 0f));
                Assert.That(context.Pending, Is.Zero, "Once warned, lost blocks post nothing.");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_CarrierMissingFromTheStart_PlaysTheVoiceAtUnityGain()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            LogAssert.Expect(LogType.Warning, CarrierLostWarning);
            float[] data = Carrier(left: 0f, right: 0f);

            Read(audio, data);
            ReadLost(audio, BlocksFor250Ms - 1);

            Assert.That(data, Has.All.EqualTo(0.5f).Within(1e-6f));
        }

        [Test]
        public void OnAudioRead_SilentBlocksBeforeTheCarrierStarts_DoNotWarn()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Array.Empty<short>());
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: false);

            // Just under 250 ms of silent blocks reach the probe before the carrier is rendered.
            ReadLost(audio, BlocksFor250Ms - 1);
            LogAssert.NoUnexpectedReceived();

            // Queue the voice only now, so the start-up blocks cannot use it up or push the
            // buffer past the drift-correction target.
            Assert.That(buffer.WriteExact(MemoryMarshal.AsBytes(Constant(Half, blocks: 8).AsSpan())), Is.True);
            Read(audio, Carrier(left: 0.7071f, right: 0.7071f));
            float[] data = Carrier(left: 0.7071f, right: 0.7071f);
            Read(audio, data);

            Assert.That(data, Has.All.EqualTo(0.5f * 0.7071f).Within(1e-5f),
                "The voice takes the real pan gains once the carrier plays.");
            LogAssert.NoUnexpectedReceived();

            // A loss that persists afterwards is still reported, once.
            LogAssert.Expect(LogType.Warning, CarrierLostWarning);
            ReadLost(audio, BlocksFor250Ms + 2);
        }

        [Test]
        public void OnAudioRead_CarrierReturnsWhileCheckQueued_DoesNotWarn()
        {
            using var handle = new TestHandle();
            // Silent PCM, so the only posts are carrier-loss checks rather than PlaybackStarted.
            using var buffer = Queued(Constant(0, blocks: 4));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Returning carrier source");
            var context = new QueuedAudioTestContext();
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                SetPrivateField(audio, "_audioSource", source);
                SetPrivateField(audio, "_mainContext", context);
                ReadLost(audio, BlocksFor250Ms);
                Assert.That(context.Pending, Is.EqualTo(1));

                Read(audio, Carrier(0.7071f, 0.7071f));
                context.RunAll();
                LogAssert.NoUnexpectedReceived();

                // The latch was cleared, and the loss counter restarted with the good block.
                ReadLost(audio, BlocksFor250Ms - 1);
                Assert.That(context.Pending, Is.Zero, "A new loss must last 250 ms again.");
                Read(audio, Carrier(0f, 0f));
                Assert.That(context.Pending, Is.EqualTo(1), "A later sustained loss can still warn.");
                LogAssert.Expect(LogType.Warning, CarrierLostWarning);
                context.RunAll();
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_PanChange_RampsAcrossTheNextBlock()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 2));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            Read(audio, Carrier(left: 0f, right: 1f));
            float[] data = Carrier(left: 1f, right: 0f);

            Read(audio, data);

            for (int frame = 0; frame < Frames; frame++)
            {
                float progress = (frame + 1f) / Frames;
                Assert.That(data[frame * Channels], Is.EqualTo(0.5f * progress).Within(1e-5f));
                Assert.That(data[frame * Channels + 1], Is.EqualTo(0.5f * (1f - progress)).Within(1e-5f));
            }
        }

        [Test]
        public void OnAudioRead_SpatializerPluginPans_OutputsTheStreamUnscaled()
        {
            short[] stream = new short[Frames * Channels];
            for (int i = 0; i < stream.Length; i++)
                stream[i] = (short)(1000 + i * 37);
            using var handle = new TestHandle();
            using var buffer = Queued(stream);
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            SetPrivateField(audio, "_spatializerPans", true);
            float[] data = Carrier(left: 0f, right: 1f);

            Read(audio, data);

            for (int i = 0; i < data.Length; i++)
                Assert.That(data[i], Is.EqualTo(stream[i] / 32768f).Within(1e-6f));
        }

        [TestCase(0.05f)]
        [TestCase(0.001f)]
        public void OnAudioRead_QuietSourceGainRemainsIndependentOfPanAndFilterRecovery(float volume)
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Quiet carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                source.volume = 0.5f;
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                Read(audio, Carrier(0.125f, 0.375f));
                source.volume = volume;
                probe.TrackSourceGain(source);
                float[] quiet = Carrier(volume * 0.25f, volume * 0.75f);
                Read(audio, quiet);
                LogAssert.Expect(LogType.Warning, CarrierLostWarning);
                float[] filtered = Carrier(0f, 0f);
                Read(audio, filtered);
                ReadLost(audio, BlocksFor250Ms - 1);

                foreach (float[] block in new[] { quiet, filtered })
                    for (int frame = 0; frame < Frames; frame++)
                    {
                        Assert.That(block[frame * Channels], Is.EqualTo(0.5f * 0.25f * volume).Within(1e-6f));
                        Assert.That(block[frame * Channels + 1], Is.EqualTo(0.5f * 0.75f * volume).Within(1e-6f));
                    }
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_PositiveQuietCarrierIsAcceptedBeforeTheMainThreadGainCacheUpdates()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Changing carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                source.volume = 0.5f;
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                Read(audio, Carrier(0.125f, 0.375f));

                // Unity's carrier already has the new .05 gain; the LateUpdate cache still holds .5.
                source.volume = 0.05f;
                float[] changing = Carrier(0.0125f, 0.0375f);
                Read(audio, changing);
                Assert.That(changing[changing.Length - 2], Is.EqualTo(0.00625f).Within(1e-6f));
                Assert.That(changing[changing.Length - 1], Is.EqualTo(0.01875f).Within(1e-6f));
                float[] quiet = Carrier(0.0125f, 0.0375f);
                Read(audio, quiet);
                for (int frame = 0; frame < Frames; frame++)
                {
                    Assert.That(quiet[frame * Channels], Is.EqualTo(0.00625f).Within(1e-6f));
                    Assert.That(quiet[frame * Channels + 1], Is.EqualTo(0.01875f).Within(1e-6f));
                }
                LogAssert.NoUnexpectedReceived();
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OnAudioRead_ZeroVolumeOrMuteDrainsSilentlyWithoutLosingDirection(bool mute)
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Silent carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                source.volume = 0.5f;
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                Read(audio, Carrier(0f, 0.5f));
                source.mute = mute;
                if (!mute) source.volume = 0f;
                probe.TrackSourceGain(source);
                float[] silent = Carrier(0f, 0f);
                Read(audio, silent);
                Assert.That(silent, Has.All.EqualTo(0f));
                Assert.That(buffer.AvailableRead(), Is.EqualTo(Frames * Channels * sizeof(short)),
                    "The silent block must consume its queued voice samples.");

                source.mute = false;
                source.volume = 0.1f;
                probe.TrackSourceGain(source);
                LogAssert.Expect(LogType.Warning, CarrierLostWarning);
                float[] filteredAfterUnmute = Carrier(0f, 0f);
                Read(audio, filteredAfterUnmute);
                ReadLost(audio, BlocksFor250Ms - 1);
                for (int frame = 0; frame < Frames; frame++)
                {
                    Assert.That(filteredAfterUnmute[frame * Channels], Is.Zero);
                    Assert.That(filteredAfterUnmute[frame * Channels + 1], Is.EqualTo(0.05f).Within(1e-6f));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_SpatializerBypassesPanButStillAppliesSourceGain()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 1));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Spatializer carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                source.volume = 0.05f;
                AudioProbe probe = host.AddComponent<AudioProbe>();
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                SetPrivateField(audio, "_spatializerPans", true);
                float[] data = Carrier(0f, 0f);

                Read(audio, data);

                Assert.That(data, Has.All.EqualTo(0.025f).Within(1e-6f));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void OnAudioRead_MuteBeforeCacheRefreshDoesNotConsumeTheCarrierLossWarning()
        {
            using var handle = new TestHandle();
            using var buffer = Queued(Constant(Half, blocks: 3));
            AudioStream audio = CreatePlayingStream(handle, buffer, primed: true);
            var host = new GameObject("Muting carrier source");
            try
            {
                AudioSource source = host.AddComponent<AudioSource>();
                AudioProbe probe = host.AddComponent<AudioProbe>();
                probe.TrackSourceGain(source);
                SetPrivateField(audio, "_probe", probe);
                SetPrivateField(audio, "_audioSource", source);
                SetPrivateField(audio, "_mainContext", new InlineAudioTestContext());
                Read(audio, Carrier(0f, 1f));
                // Unity has muted the source; the cached gain is still 1, so the loss check runs.
                source.mute = true;
                ReadLost(audio, BlocksFor250Ms);
                LogAssert.NoUnexpectedReceived();

                source.mute = false;
                LogAssert.Expect(LogType.Warning, CarrierLostWarning);
                Read(audio, Carrier(0f, 0f));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        private sealed class InlineAudioTestContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback callback, object state) => callback(state);
        }

        private sealed class QueuedAudioTestContext : SynchronizationContext
        {
            private readonly Queue<(SendOrPostCallback Callback, object State)> _posted = new();

            public int Pending => _posted.Count;

            public override void Post(SendOrPostCallback callback, object state) => _posted.Enqueue((callback, state));

            public void RunAll()
            {
                while (_posted.Count > 0)
                {
                    var (callback, state) = _posted.Dequeue();
                    callback(state);
                }
            }
        }

        private static short[] Constant(short value, int blocks)
        {
            var samples = new short[Frames * Channels * blocks];
            Array.Fill(samples, value);
            return samples;
        }

        private static RingBuffer Queued(short[] samples)
        {
            var buffer = new RingBuffer(Channels * SampleRate * 2 * sizeof(short));
            Assert.That(buffer.WriteExact(MemoryMarshal.AsBytes(samples.AsSpan())), Is.True);
            return buffer;
        }

        // Builds the state a stream has once its native stream and ring buffer exist.
        // GetUninitializedObject skips field initializers, so unity playback gain is set here.
        private static AudioStream CreatePlayingStream(FfiHandle handle, RingBuffer buffer, bool primed)
        {
            var audio = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(audio);
            int blockLength = Frames * Channels;

            SetPrivateField(audio, "_lock", new object());
            SetPrivateField(audio, "_handle", handle);
            SetPrivateField(audio, "_ffiNumChannels", (uint)Channels);
            SetPrivateField(audio, "_ffiSampleRate", (uint)SampleRate);
            SetPrivateField(audio, "_buffer", buffer);
            SetPrivateField(audio, "_numChannels", (uint)Channels);
            SetPrivateField(audio, "_sampleRate", (uint)SampleRate);
            SetPrivateField(audio, "_tempBuffer", new short[blockLength]);
            SetPrivateField(audio, "_crossfadeScratch", new short[128 * Channels]);
            SetPrivateField(audio, "_lastOutputFrame", new short[Channels]);
            SetPrivateField(audio, "_playbackGain", 1f);
            SetPrivateField(audio, "_isPrimed", primed);
            return audio;
        }

        private static float[] Carrier(float left, float right)
        {
            var data = new float[Frames * Channels];
            for (int frame = 0; frame < Frames; frame++)
            {
                data[frame * Channels] = left;
                data[frame * Channels + 1] = right;
            }
            return data;
        }

        private static void ReadLost(AudioStream audio, int blocks, float left = 0f, float right = 0f)
        {
            for (int i = 0; i < blocks; i++)
                Read(audio, Carrier(left, right));
        }

        private static void Read(AudioStream audio, float[] data)
        {
            var read = (AudioProbe.OnAudioDelegate)Delegate.CreateDelegate(
                typeof(AudioProbe.OnAudioDelegate), audio,
                typeof(AudioStream).GetMethod("OnAudioRead", BindingFlags.Instance | BindingFlags.NonPublic));
            read(data, Channels, SampleRate);
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }

        private sealed class TestHandle : FfiHandle
        {
            public TestHandle() : base(new IntPtr(1)) { }
            protected override bool ReleaseHandle() => true;
        }
    }
}
