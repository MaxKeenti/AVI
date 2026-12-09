using System;
using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using Convai.Transport.Native;
using LiveKit;
using LiveKit.Internal;
using LiveKit.Internal.FFI;
using LiveKit.Internal.FFI.Pools.Memory;
using LiveKit.Internal.Threading;
using LiveKit.Proto;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    public class LiveKitAudioProcessingTests
    {
        [Test]
        public void AudioProcessingModule_CleanupToleratesConstructionBeforeNativeHandleAssignment()
        {
            // A rejected NewApm response throws before _handle is assigned, but its finalizer still runs.
            var explicitDispose = (AudioProcessingModule)FormatterServices.GetUninitializedObject(typeof(AudioProcessingModule));
            var finalized = (AudioProcessingModule)FormatterServices.GetUninitializedObject(typeof(AudioProcessingModule));
            GC.SuppressFinalize(explicitDispose);
            GC.SuppressFinalize(finalized);

            Assert.DoesNotThrow(explicitDispose.Dispose);
            MethodInfo finalize = typeof(AudioProcessingModule).GetMethod("Finalize",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Assert.That(finalize, Is.Not.Null);
            Assert.DoesNotThrow(() => finalize.Invoke(finalized, null));
        }

        [Test]
        public void AudioBuffer_ReadDuration_ReturnsNullUntilEnoughTenMillisecondSamplesExist()
        {
            using var buffer = new AudioBuffer();

            buffer.Write(new float[200], 2, 48000);
            using AudioFrame insufficient = buffer.ReadDuration(AudioProcessingModule.ChunkSizeMs);
            Assert.That(insufficient, Is.Null);

            buffer.Write(new float[960], 2, 48000);
            using AudioFrame frame = buffer.ReadDuration(AudioProcessingModule.ChunkSizeMs);

            Assert.That(frame, Is.Not.Null);
            Assert.That(frame.NumChannels, Is.EqualTo(2));
            Assert.That(frame.SampleRate, Is.EqualTo(48000));
            Assert.That(frame.SamplesPerChannel, Is.EqualTo(480));
        }

        [Test]
        public void AudioBuffer_Clear_DropsBufferedSamples()
        {
            using var buffer = new AudioBuffer();

            buffer.Write(new float[960], 2, 48000);
            buffer.Clear();

            using AudioFrame frame = buffer.ReadDuration(AudioProcessingModule.ChunkSizeMs);
            Assert.That(frame, Is.Null);
        }

        // A zero-sample frame reaches native APM, which divides by sample_rate / 100 * channels and
        // aborts the process. AudioBuffer_ReadDuration_ReturnsNullUntilEnoughTenMillisecondSamplesExist
        // is the positive control for a valid format.
        [TestCase(1u, 0u)]
        [TestCase(0u, 48000u)]
        [TestCase(1u, 50u)]
        public void AudioBuffer_WriteWithUnusableFormat_NeverYieldsZeroSampleFrame(uint channels, uint sampleRate)
        {
            using var buffer = new AudioBuffer();
            var data = new float[480];
            Array.Fill(data, 0.1f);

            buffer.Write(data, channels, sampleRate);

            using AudioFrame frame = buffer.ReadDuration(AudioProcessingModule.ChunkSizeMs);
            Assert.That(frame, Is.Null);
            using AudioFrame tail = buffer.ReadPaddedRemainder(AudioProcessingModule.ChunkSizeMs);
            Assert.That(tail, Is.Null);
        }

        [Test]
        public void AudioProbe_AddedInEditMode_DoesNotRaiseAudioReadWithZeroSampleRate()
        {
            // In edit mode Unity delivers OnAudioFilterRead to a component without [ExecuteAlways],
            // but never runs its OnEnable, so the cached output sample rate stays 0.
            var go = new GameObject("AudioProbe edit mode sample rate test");
            try
            {
                var probe = go.AddComponent<AudioProbe>();
                Assert.That(GetPrivateField<int>(probe, "_sampleRate"), Is.Zero,
                    "Precondition: the probe has not cached a sample rate.");

                int zeroRateCalls = 0;
                probe.AudioRead += (_, _, sampleRate) =>
                {
                    if (sampleRate <= 0) Interlocked.Increment(ref zeroRateCalls);
                };
                probe.ClearAfterInvocation();
                var data = new float[] { 0.5f, -0.5f, 0.25f, -0.25f };

                MethodInfo onAudioFilterRead = typeof(AudioProbe).GetMethod(
                    "OnAudioFilterRead",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(onAudioFilterRead, Is.Not.Null);
                onAudioFilterRead.Invoke(probe, new object[] { data, 2 });

                Assert.That(zeroRateCalls, Is.Zero);
                Assert.That(data, Is.All.EqualTo(0f),
                    "ClearAfterInvocation must still silence the filter output when AudioRead is skipped.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void MicrophoneSource_OnAudioRead_StereoInput_ForwardsMonoFrame()
        {
            var source =
                (MicrophoneSource)FormatterServices.GetUninitializedObject(typeof(MicrophoneSource));
            GC.SuppressFinalize(source);

            float[] capturedSamples = null;
            int capturedChannels = 0;
            int capturedSampleRate = 0;
            Action<float[], int, int> captureReaders = (samples, channels, sampleRate) =>
            {
                capturedSamples = samples;
                capturedChannels = channels;
                capturedSampleRate = sampleRate;
            };

            float[] stereoSamples = { 1f, -1f, 0.5f, 0.5f };
            MethodInfo onAudioRead = typeof(MicrophoneSource).GetMethod(
                "OnAudioRead",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.That(onAudioRead, Is.Not.Null);
            onAudioRead.Invoke(source, new object[] { stereoSamples, 2, 16000, captureReaders });

            Assert.That(capturedChannels, Is.EqualTo(1));
            Assert.That(capturedSampleRate, Is.EqualTo(16000));
            Assert.That(capturedSamples, Is.EqualTo(new[] { 0f, 0.5f }));
        }

        [UnityTest]
        public IEnumerator RtcAudioSource_ProcessedAudioRead_ConvertsPublishedPcm16ToFloat()
        {
            InitializeFfi();
            using var source = new PushAudioSource();
            float[] capturedSamples = null;
            int capturedChannels = 0;
            int capturedSampleRate = 0;
            source.ProcessedAudioRead += (samples, channels, sampleRate) =>
            {
                capturedSamples = (float[])samples.Clone();
                capturedChannels = channels;
                capturedSampleRate = sampleRate;
            };
            var input = new float[160];
            for (int i = 0; i < input.Length; i++) input[i] = i % 3 - 1;
            source.Start();
            source.Emit(input);
            yield return WaitForDrain(source);

            Assert.That(capturedChannels, Is.EqualTo(1));
            Assert.That(capturedSampleRate, Is.EqualTo(16000));
            Assert.That(capturedSamples, Has.Length.EqualTo(160), "Observers receive the exact native 10 ms frame.");
            Assert.That(capturedSamples[0], Is.EqualTo(-1f));
            Assert.That(capturedSamples[1], Is.Zero);
            Assert.That(capturedSamples[2], Is.EqualTo(short.MaxValue / 32768f));
            Assert.That(input, Is.All.Zero, "Captured microphone input must be silenced locally.");
        }

        [Test]
        public void NativeMicrophoneSource_PcmObserver_SubscribesToProcessedAudioOnlyWhileNeeded()
        {
            var rtcSource =
                (MicrophoneSource)FormatterServices.GetUninitializedObject(typeof(MicrophoneSource));
            GC.SuppressFinalize(rtcSource);
            var nativeSource =
                (NativeMicrophoneSource)FormatterServices.GetUninitializedObject(typeof(NativeMicrophoneSource));
            SetPrivateField(nativeSource, "_underlyingSource", rtcSource);

            float[] capturedSamples = null;
            Action<float[], int, int> observer = (samples, _, _) => capturedSamples = samples;
            nativeSource.PcmFrame += observer;

            FieldInfo processedAudioRead = typeof(RtcAudioSource).GetField(
                "ProcessedAudioRead",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(processedAudioRead, Is.Not.Null);

            var callback = (Action<float[], int, int>)processedAudioRead.GetValue(rtcSource);
            Assert.That(callback, Is.Not.Null);

            float[] expected = { 0.25f, -0.25f };
            callback.Invoke(expected, 1, 16000);
            Assert.That(capturedSamples, Is.SameAs(expected));

            nativeSource.PcmFrame -= observer;
            Assert.That(processedAudioRead.GetValue(rtcSource), Is.Null);
        }

        [TestCase(1024, 48000, 30, 50, 123)]
        [TestCase(0, 0, 0, 50, 50)]
        [TestCase(0, 0, 0, 80, 80)]
        [TestCase(48000, 48000, 1000, 50, 500)]
        [TestCase(0, 0, -1000, 50, 0)]
        public void AudioProcessingDelayHint_AccountsForOutputQueueDeviceAndMeasuredReadBehind(
            int dspBufferSize, int sampleRate, int deviceLatencyMs, int readBehindMs, int expectedMs)
        {
            Assert.That(AudioProcessingDelayHint.EstimateMs(dspBufferSize, sampleRate, deviceLatencyMs, readBehindMs),
                Is.EqualTo(expectedMs));
        }

        [TestCase(16000, 1)]
        [TestCase(16000, 2)]
        [TestCase(24000, 1)]
        [TestCase(24000, 2)]
        [TestCase(44100, 1)]
        [TestCase(44100, 2)]
        [TestCase(48000, 1)]
        [TestCase(48000, 2)]
        public void PcmRingBuffer_PreservesPartialInputUntilOneWholeTenMillisecondFrame(int sampleRate, int channels)
        {
            int frameSamples = AudioProcessingModule.FrameSizeFor(sampleRate) * channels;
            var input = new short[frameSamples];
            for (int i = 0; i < input.Length; i++) input[i] = (short)(i - frameSamples / 2);
            var ring = new PcmRingBuffer(frameSamples * 2);
            int half = frameSamples / 2;
            ring.Write(input, 0, half);
            var output = new short[frameSamples];
            Assert.That(ring.TryDrain(output, frameSamples), Is.False);
            Assert.That(ring.Available, Is.EqualTo(half), "An incomplete drain must leave its PCM intact.");
            ring.Write(input, half, input.Length - half);
            Assert.That(ring.TryDrain(output, frameSamples), Is.True);
            Assert.That(output, Is.EqualTo(input));
            Assert.That(ring.Available, Is.Zero);
            ring.Write(input, 0, half);
            ring.Clear();
            Assert.That(ring.TryDrain(output, frameSamples), Is.False, "A capture reset must discard its partial frame.");
        }

        [Test]
        public void PcmRingBuffer_OverflowDropsOldestSamplesAndKeepsNewestBlock()
        {
            var ring = new PcmRingBuffer(4);
            ring.Write(new short[] { 1, 2, 3 }, 0, 3);
            Assert.That(ring.TryDrain(new short[2], 2), Is.True);
            ring.Write(new short[] { 4, 5, 6, 7 }, 0, 4);
            var output = new short[4];
            Assert.That(ring.TryDrain(output, 4), Is.True);
            Assert.That(output, Is.EqualTo(new short[] { 4, 5, 6, 7 }));
            Assert.That(ring.OverflowSamples, Is.EqualTo(1));
        }

        [Test]
        public void PcmRingBuffer_DspBlocksWrapWithoutChangingSampleOrder()
        {
            var ring = new PcmRingBuffer(4);
            ring.Write(new short[] { 1, 2, 3 }, 0, 3);
            Assert.That(ring.TryDrain(new short[2], 2), Is.True);
            ring.Write(new short[] { 4, 5, 6 }, 0, 3);
            var output = new short[4];
            Assert.That(ring.TryDrain(output, 4), Is.True);
            Assert.That(output, Is.EqualTo(new short[] { 3, 4, 5, 6 }));
            Assert.That(ring.OverflowSamples, Is.Zero);
        }

        [TestCase(16000, 160)]
        [TestCase(24000, 240)]
        [TestCase(44100, 441)]
        [TestCase(48000, 480)]
        public void AudioProcessingModule_ApiRatesHaveIntegerTenMillisecondFrames(int sampleRate, int expectedFrames)
        {
            Assert.That(AudioProcessingModule.IsSupportedApiRate(sampleRate), Is.True);
            Assert.That(AudioProcessingModule.FrameSizeFor(sampleRate), Is.EqualTo(expectedFrames));
        }

        [TestCase(0)]
        [TestCase(-48000)]
        [TestCase(11025)]
        [TestCase(22050)]
        public void AudioProcessingModule_RejectsApiRatesWithoutWholeSampleChunks(int sampleRate)
        {
            Assert.That(AudioProcessingModule.IsSupportedApiRate(sampleRate), Is.False);
        }

        [TestCase(-3f, short.MinValue)]
        [TestCase(-1f, short.MinValue)]
        [TestCase(-0.5f, (short)-16384)]
        [TestCase(0f, (short)0)]
        [TestCase(0.5f, (short)16384)]
        [TestCase(1f, short.MaxValue)]
        [TestCase(3f, short.MaxValue)]
        public void PcmConvert_ClampsAndRoundsCaptureSamples(float input, short expected)
        {
            Assert.That(PcmConvert.FloatToS16(input), Is.EqualTo(expected));
            Assert.That(PcmConvert.S16ToFloat(expected), Is.EqualTo(expected / 32768f));
        }

        [Test]
        public void AudioProcessor_ReadinessRequiresCaptureAudibleWarmupAndFreshRenderThenResets()
        {
            InitializeFfi();
            using var reference = new ReferenceFixture();
            using var processor = new AudioProcessor(new AudioProcessingOptions { EchoCancellation = true }, IgnoreFrame);
            processor.Start();
            reference.Refresh();
            Assert.That(processor.IsProcessingAvailable, Is.False, "Module creation is not capture success.");
            Assert.That(processor.IsEchoCancellationActive, Is.False, "Attachment alone is not a processed reference.");
            Assert.That(processor.TryProcessCapture(Tone(480), 1, 48000), Is.True);
            Assert.That(processor.IsProcessingAvailable, Is.True);
            FeedReference(processor, new float[480], 150);
            Assert.That(processor.IsEchoCancellationActive, Is.False, "Silent reference frames do not adapt an echo path.");
            Assert.That(processor.WasAudibleWithin(RtcAudioSource.EchoTailHoldMs), Is.False);
            FeedReference(processor, Tone(480), 149);
            Assert.That(processor.IsEchoCancellationActive, Is.False, "The entire audible warmup is required.");
            FeedReference(processor, Tone(480), 1);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
            Assert.That(processor.WasAudibleWithin(RtcAudioSource.EchoTailHoldMs), Is.True);

            SetPrivateField(processor, "_referenceTimestamp", TimestampMsAgo(501));
            Assert.That(processor.IsEchoCancellationActive, Is.False, "A stalled render feed must invalidate active AEC.");
            FeedReference(processor, Tone(480), 1);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
            processor.RequestReset();
            Assert.That(processor.IsProcessingAvailable, Is.False);
            Assert.That(processor.IsEchoCancellationActive, Is.False);
            Assert.That(processor.WasAudibleWithin(RtcAudioSource.EchoTailHoldMs), Is.False);
            Assert.That(processor.TryProcessCapture(Tone(480), 1, 48000), Is.True);
            FeedReference(processor, Tone(480), 150);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
            processor.Stop();
            Assert.That(processor.IsProcessingAvailable, Is.False);
            Assert.That(processor.IsEchoCancellationActive, Is.False);
            processor.Start();
            Assert.That(processor.IsEchoCancellationActive, Is.False, "Every new session requires a fresh warmup.");
        }

        [Test]
        public void AudioProcessor_ReferenceReplacementInvalidatesWarmupUntilTheNewTapConverges()
        {
            InitializeFfi();
            using var reference = new ReferenceFixture();
            using var processor = new AudioProcessor(new AudioProcessingOptions { EchoCancellation = true }, IgnoreFrame);
            processor.Start();
            reference.Refresh();
            processor.TryProcessCapture(Tone(480), 1, 48000);
            FeedReference(processor, Tone(480), 150);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
            int originalGeneration = PlayoutReference.Generation;
            reference.Restart();
            Assert.That(PlayoutReference.Generation, Is.GreaterThan(originalGeneration));
            processor.TryProcessCapture(Tone(480), 1, 48000);
            Assert.That(processor.IsEchoCancellationActive, Is.False, "The new listener tap cannot reuse the old echo path.");
            FeedReference(processor, Tone(480), 150);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
        }

        [Test]
        public void AudioProcessor_ReferenceBeforeResetRebuildCannotWarmTheReplacementModule()
        {
            InitializeFfi();
            using var reference = new ReferenceFixture();
            using var processor = new AudioProcessor(new AudioProcessingOptions { EchoCancellation = true }, IgnoreFrame);
            processor.Start();
            reference.Refresh();
            processor.TryProcessCapture(Tone(480), 1, 48000);
            FeedReference(processor, Tone(480), 150);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
            processor.RequestReset();
            FeedReference(processor, Tone(480), 150);
            Assert.That(processor.IsEchoCancellationActive, Is.False);
            Assert.That(processor.WasAudibleWithin(RtcAudioSource.EchoTailHoldMs), Is.False,
                "Reverse samples received before the module rebuild belong to the retired processing session.");
            processor.TryProcessCapture(Tone(480), 1, 48000);
            Assert.That(processor.IsProcessingAvailable, Is.True);
            Assert.That(processor.IsEchoCancellationActive, Is.False);
            FeedReference(processor, Tone(480), 149);
            Assert.That(processor.IsEchoCancellationActive, Is.False, "The replacement module requires its own full audible warmup.");
            FeedReference(processor, Tone(480), 1);
            Assert.That(processor.IsEchoCancellationActive, Is.True);
        }

        [Test]
        public void AudioProcessor_UnsupportedRateBypassesProcessingAndSupportedRateRecovers()
        {
            InitializeFfi();
            using var processor = new AudioProcessor(new AudioProcessingOptions { NoiseSuppression = true }, IgnoreFrame);
            processor.Start();
            Assert.That(processor.TryProcessCapture(Tone(480), 1, 48000), Is.True);
            Assert.That(processor.IsProcessingAvailable, Is.True);
            Assert.That(processor.TryProcessCapture(Tone(512), 1, 11025), Is.False);
            Assert.That(processor.IsProcessingAvailable, Is.False);
            Assert.That(processor.IsEchoCancellationActive, Is.False);
            Assert.That(processor.TryProcessCapture(Tone(480), 1, 48000), Is.True);
            Assert.That(processor.IsProcessingAvailable, Is.True);
        }

        [TestCase(480, 0, 48000)]
        [TestCase(480, 1, 0)]
        [TestCase(479, 2, 48000)]
        [TestCase(0, 1, 48000)]
        public void AudioProcessor_UnusableCaptureShapeCannotReachNativeProcessing(int samples, int channels, int sampleRate)
        {
            InitializeFfi();
            int frames = 0;
            using var processor = new AudioProcessor(new AudioProcessingOptions { NoiseSuppression = true },
                (pcm, count, rate) => frames++);
            processor.Start();
            Assert.That(processor.TryProcessCapture(new float[samples], channels, sampleRate), Is.False);
            Assert.That(processor.IsProcessingAvailable, Is.False);
            Assert.That(frames, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RtcAudioSource_UplinkHold_PreservesObserverPcmUntilAecWarmsUp()
        {
            InitializeFfi();
            using var reference = new ReferenceFixture();
            using var source = new PushAudioSource(new AudioProcessingOptions { EchoCancellation = true }, 48000);
            float[] observerPcm = null;
            source.ProcessedAudioRead += (samples, _, _) => observerPcm = (float[])samples.Clone();
            source.SetSpeakerPlaybackActive(true);
            source.Start();
            reference.Refresh();
            source.Emit(Tone(480), sampleRate: 48000);
            Assert.That(source.UplinkHeldFrameCount, Is.EqualTo(1));
            Assert.That(observerPcm, Has.Some.Matches<float>(sample => Math.Abs(sample) > 0.001f),
                "Local speech observers keep processed PCM while the published uplink is silenced.");
            var processor = GetRtcAudioSourceField<AudioProcessor>(source, "_processor");
            FeedReference(processor, Tone(480), 150);
            Assert.That(source.IsAcousticEchoCancellationActive, Is.True);
            source.Emit(Tone(480), sampleRate: 48000);
            Assert.That(source.UplinkHeldFrameCount, Is.EqualTo(1), "A warmed canceller releases the uplink hold.");
            yield return WaitForDrain(source);
        }

        [UnityTest]
        public IEnumerator RtcAudioSource_UplinkHold_ReleasesAfterSpeakerEchoTailAndWhenAecIsDisabled()
        {
            InitializeFfi();
            foreach (bool enableAec in new[] { false, true })
            {
                using var source = new PushAudioSource(new AudioProcessingOptions { EchoCancellation = enableAec }, 48000);
                source.Start();
                source.SetSpeakerPlaybackActive(true);
                source.SetSpeakerPlaybackActive(false);
                SetRtcAudioSourceField(source, "_speakerAudibleTimestamp", TimestampMsAgo(RtcAudioSource.EchoTailHoldMs + 100));
                source.Emit(Tone(480), sampleRate: 48000);
                Assert.That(source.UplinkHeldFrameCount, Is.Zero, "Old playback must not keep the uplink held.");
                yield return WaitForDrain(source);
            }
            Assert.That(RtcAudioSource.ShouldHoldUplink(false, false, true), Is.False);
        }

        private sealed class PushAudioSource : RtcAudioSource
        {
            public PushAudioSource(AudioProcessingOptions? processing = null, int sampleRate = 16000)
                : base(RtcAudioSourceType.AudioSourceMicrophone, (uint)sampleRate, 1, processing) { }
            public override event Action<float[], int, int> AudioRead;
            public void Emit(float[] samples, int channels = 1, int sampleRate = 16000) => AudioRead?.Invoke(samples, channels, sampleRate);
        }

        // Drive actual native capture and reference processing without opening a microphone or playing audio.
        private sealed class ReferenceFixture : IDisposable
        {
            private readonly GameObject _host = new GameObject("Synthetic AEC reference listener");
            private readonly PlayoutReference _tap;
            public ReferenceFixture()
            {
                _host.AddComponent<AudioListener>();
                _tap = _host.AddComponent<PlayoutReference>();
                if (GetPrivateField<AudioListener>(_tap, "_sceneAudioListener") == null) InvokeLifecycle("OnEnable");
            }
            public void Refresh() => InvokeLifecycle("RefreshDeliveryState");
            public void Restart() { InvokeLifecycle("OnDisable"); InvokeLifecycle("OnEnable"); }
            private void InvokeLifecycle(string method) => typeof(PlayoutReference)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_tap, null);
            public void Dispose()
            {
                InvokeLifecycle("OnDisable");
                UnityEngine.Object.DestroyImmediate(_host);
            }
        }

        private static void InitializeFfi()
        {
            FfiClient.Instance.Initialize();
            Assert.That(FfiClient.IsOperational, Is.True, "Published native FFI is required for this synthetic test.");
        }
        private static void IgnoreFrame(ReadOnlySpan<short> frame, int channels, int sampleRate) { }
        private static float[] Tone(int frames)
        {
            var samples = new float[frames];
            for (int i = 0; i < samples.Length; i++) samples[i] = 0.25f * (float)Math.Sin(2 * Math.PI * i / 48);
            return samples;
        }
        private static void FeedReference(AudioProcessor processor, float[] samples, int chunks)
        {
            var feed = (Action<float[], int, int>)Delegate.CreateDelegate(typeof(Action<float[], int, int>), processor,
                typeof(AudioProcessor).GetMethod("OnPlayoutAudio", BindingFlags.Instance | BindingFlags.NonPublic));
            for (int i = 0; i < chunks; i++) feed(samples, 1, 48000);
        }
        private static IEnumerator WaitForDrain(RtcAudioSource source)
        {
            var drain = source.StopAndDrainCaptureAsync();
            float deadline = Time.realtimeSinceStartup + 5;
            while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(drain.IsCompleted, Is.True, "Native capture callbacks did not complete.");
            Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
            Assert.That(drain.IsCanceled, Is.False);
        }
        private static long TimestampMsAgo(int ms) =>
            System.Diagnostics.Stopwatch.GetTimestamp() - ms * System.Diagnostics.Stopwatch.Frequency / 1000;
        private static T GetRtcAudioSourceField<T>(RtcAudioSource source, string fieldName) =>
            (T)typeof(RtcAudioSource).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(source);
        private static void SetRtcAudioSourceField(RtcAudioSource source, string fieldName, object value) =>
            typeof(RtcAudioSource).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(source, value);

        [Test]
        public void FfiRequestExtensions_Inject_ApmRequests_SetsExpectedOneOfField()
        {
            var newApmRequest = new FfiRequest();
            newApmRequest.Inject(new NewApmRequest());
            Assert.That(newApmRequest.NewApm, Is.Not.Null);

            var processRequest = new FfiRequest();
            processRequest.Inject(new ApmProcessStreamRequest());
            Assert.That(processRequest.ApmProcessStream, Is.Not.Null);

            var reverseRequest = new FfiRequest();
            reverseRequest.Inject(new ApmProcessReverseStreamRequest());
            Assert.That(reverseRequest.ApmProcessReverseStream, Is.Not.Null);

            var delayRequest = new FfiRequest();
            delayRequest.Inject(new ApmSetStreamDelayRequest());
            Assert.That(delayRequest.ApmSetStreamDelay, Is.Not.Null);
        }

        [Test]
        public void FfiRequestExtensions_EnsureClean_ThrowsWhenApmResponseFieldsArePresent()
        {
            var response = new FfiResponse { ApmSetStreamDelay = new ApmSetStreamDelayResponse() };
            Assert.Throws<InvalidOperationException>(() => response.EnsureClean());
        }

        [Test]
        public void AudioStream_Dispose_WhenAudioSourceAlreadyDestroyed_DoesNotThrow()
        {
            var go = new GameObject("Destroyed AudioStream source");
            AudioSource source = go.AddComponent<AudioSource>();
            UnityEngine.Object.DestroyImmediate(go);

            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            SetPrivateField(stream, "_audioSource", source);
            SetPrivateField(stream, "_lock", new object());

            Assert.That(source == null, Is.True);
            Assert.DoesNotThrow(stream.Dispose);
        }

        // Exercise the real disposal and callback entry points without making a native
        // release wait forever. The handle models a backend waiting for its callback.
        [Test]
        public void AudioStream_Dispose_AllowsNativeReleaseToDrainLateCallback()
        {
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            SetPrivateField(stream, "_lock", new object());
            SetPrivateField(stream, "_pendingFfiRequest", true);
            var read = (Action<float[], int, int>)Delegate.CreateDelegate(
                typeof(Action<float[], int, int>), stream,
                typeof(AudioStream).GetMethod("OnAudioRead", BindingFlags.Instance | BindingFlags.NonPublic));
            float[] output = { 1f, 1f };
            Exception callbackError = null;
            var callback = new Thread(() =>
            {
                try { read(output, 1, 48000); }
                catch (Exception error) { callbackError = error; }
            }) { IsBackground = true };
            bool completedDuringRelease = false;
            using var handle = new CallbackReleaseHandle(() =>
            {
                callback.Start();
                completedDuringRelease = callback.Join(TimeSpan.FromSeconds(2));
            });
            SetPrivateField(stream, "_handle", handle);
            int stopped = 0;
            SetPrivateField(stream, "_isStreamingActive", true);
            stream.PlaybackStopped += () => stopped++;

            stream.Dispose();
            bool drained = callback.Join(TimeSpan.FromSeconds(2));
            stream.Dispose();

            Assert.That(drained, Is.True, "The bounded callback must not outlive the test.");
            Assert.That(callbackError, Is.Null);
            Assert.That(completedDuringRelease, Is.True,
                "Native release must not hold the lock needed by an audio callback.");
            Assert.That(output, Is.EqualTo(new[] { 0f, 0f }));
            Assert.That(stream.PlaybackSnapshot.State, Is.EqualTo(AudioStreamPlaybackState.Disposed));
            Assert.That(stopped, Is.EqualTo(1));
            Assert.That(handle.ReleaseCount, Is.EqualTo(1));
        }

        [Test]
        public void AudioStream_Dispose_WhenStopSubscriberThrows_StillReleasesResources()
        {
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            SetPrivateField(stream, "_lock", new object());
            SetPrivateField(stream, "_isStreamingActive", true);
            using var handle = new CallbackReleaseHandle(() => { });
            SetPrivateField(stream, "_handle", handle);
            stream.PlaybackStopped += () => throw new InvalidOperationException("Stop observer failed");

            Assert.Throws<InvalidOperationException>(stream.Dispose);
            Assert.That(handle.ReleaseCount, Is.EqualTo(1));
            Assert.That(stream.PlaybackSnapshot.State, Is.EqualTo(AudioStreamPlaybackState.Disposed));
            Assert.DoesNotThrow(stream.Dispose);
        }

        [Test]
        public void AudioStream_Dispose_WinsAgainstCallbackAlreadyWaitingForLock()
        {
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            var gate = new object();
            SetPrivateField(stream, "_lock", gate);
            var read = (Action<float[], int, int>)Delegate.CreateDelegate(typeof(Action<float[], int, int>),
                stream, typeof(AudioStream).GetMethod("OnAudioRead", BindingFlags.Instance | BindingFlags.NonPublic));
            float[] output = { 1f, 1f };
            RunWaitingCallback(gate, () => read(output, 1, 48000), stream.Dispose);
            Assert.That(output, Is.EqualTo(new[] { 0f, 0f }));
            Assert.That(typeof(AudioStream).GetField("_pendingFfiRequest", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(stream), Is.False, "A waiting callback must not enqueue replacement work after disposal.");
        }

        [Test]
        public void AudioStream_FrameWaitingForLock_CannotWriteIntoReplacementStream()
        {
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            var gate = new object();
            using var first = new CallbackReleaseHandle(() => { });
            using var replacement = new CallbackReleaseHandle(() => { });
            using var buffer = new RingBuffer(32);
            SetPrivateField(stream, "_lock", gate);
            SetPrivateField(stream, "_handle", first);
            SetPrivateField(stream, "_buffer", buffer);
            SetPrivateField(stream, "_numChannels", 1u);
            var receive = (Action<AudioStreamEvent>)Delegate.CreateDelegate(typeof(Action<AudioStreamEvent>),
                stream, typeof(AudioStream).GetMethod("OnAudioStreamEvent", BindingFlags.Instance | BindingFlags.NonPublic));
            GCHandle samples = GCHandle.Alloc(new short[] { 123, 456 }, GCHandleType.Pinned);
            try
            {
                var frame = new AudioStreamEvent
                {
                    StreamHandle = 1,
                    FrameReceived = new AudioFrameReceived
                    {
                        Frame = new OwnedAudioFrameBuffer
                        {
                            Handle = new FfiOwnedHandle { Id = 0 },
                            Info = new AudioFrameBufferInfo
                            {
                                DataPtr = (ulong)samples.AddrOfPinnedObject().ToInt64(),
                                SampleRate = 48000, NumChannels = 1, SamplesPerChannel = 2
                            }
                        }
                    }
                };
                RunWaitingCallback(gate, () => receive(frame), () => SetPrivateField(stream, "_handle", replacement));
                Assert.That(buffer.AvailableRead(), Is.Zero, "The old frame must not enter replacement buffering.");
            }
            finally { samples.Free(); }
        }

        [Test]
        public void AudioStream_ReplacementCompletedAfterDisposal_ReleasesAbandonedHandleOutsideLock()
        {
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            var gate = new object();
            SetPrivateField(stream, "_lock", gate);
            stream.Dispose();
            bool releaseHeldLock = true;
            using var replacement = new CallbackReleaseHandle(() => releaseHeldLock = Monitor.IsEntered(gate));
            typeof(AudioStream).GetMethod("AdoptFfiStream", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(stream, new object[] { replacement, 1u, 48000u });
            Assert.That(replacement.ReleaseCount, Is.EqualTo(1));
            Assert.That(releaseHeldLock, Is.False);
            Assert.That(typeof(AudioStream).GetField("_handle", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(stream), Is.Null);
        }

        private static void RunWaitingCallback(object gate, Action callback, Action whileWaiting)
        {
            Exception error = null;
            var worker = new Thread(() =>
            {
                try { callback(); }
                catch (Exception exception) { error = exception; }
            }) { IsBackground = true };
            bool waiting;
            lock (gate)
            {
                worker.Start();
                // This worker has no other waits: WaitSleepJoin establishes it passed the
                // fast check and is blocked on this monitor, rather than relying on a delay.
                waiting = SpinWait.SpinUntil(
                    () => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(2));
                if (waiting) whileWaiting();
            }
            Assert.That(worker.Join(TimeSpan.FromSeconds(2)), Is.True, "The callback must drain.");
            Assert.That(waiting, Is.True, "The callback must reach the held monitor before mutation.");
            Assert.That(error, Is.Null);
        }

        private sealed class CallbackReleaseHandle : FfiHandle
        {
            private readonly Action _release;
            public int ReleaseCount { get; private set; }

            public CallbackReleaseHandle(Action release) : base(new IntPtr(1)) => _release = release;

            protected override bool ReleaseHandle()
            {
                ReleaseCount++;
                _release();
                return true;
            }
        }

        [Test]
        public void RingBuffer_WriteExact_WhenCapacityIsInsufficient_DoesNotWritePartialChunk()
        {
            using var buffer = new RingBuffer(8);

            Assert.That(buffer.WriteExact(new byte[] { 1, 2, 3, 4, 5, 6 }), Is.True);
            Assert.That(buffer.WriteExact(new byte[] { 7, 8, 9, 10 }), Is.False);
            Assert.That(buffer.AvailableRead(), Is.EqualTo(6));

            var actual = new byte[8];
            int read = buffer.Read(actual);
            Assert.That(read, Is.EqualTo(6));
            Assert.That(actual[..read], Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
        }

        [Test]
        public void AudioStream_PlaybackSnapshot_ExposesAbsoluteSourceClockAndHealthCounters()
        {
            PropertyInfo property = typeof(AudioStream).GetProperty(nameof(AudioStream.PlaybackSnapshot));

            Assert.That(property, Is.Not.Null);
            Assert.That(property.PropertyType, Is.EqualTo(typeof(AudioStreamPlaybackSnapshot)));
            Assert.That(Enum.GetNames(typeof(AudioStreamPlaybackState)),
                Is.EquivalentTo(new[] { "Idle", "Playing", "Underrun", "Disposed" }));
        }

        [Test]
        public void AudioStream_GetPcm16Magnitude_WhenSampleIsMinimumValue_DoesNotThrow()
        {
            Assert.That(AudioStream.GetPcm16Magnitude(short.MinValue), Is.EqualTo(32768));
            Assert.That(AudioStream.GetPcm16Magnitude(short.MaxValue), Is.EqualTo(32767));
            Assert.That(AudioStream.GetPcm16Magnitude(0), Is.Zero);
        }

        [Test]
        public void AudioStream_GetPeakAndFirstSignalFrame_FindsExactInterleavedStereoFrame()
        {
            short[] samples =
            {
                0, 0,
                100, -600,
                900, 0
            };

            int peak = AudioStream.GetPeakAndFirstSignalFrame(
                samples, samples.Length, 2, 500, out int firstSignalFrame);

            Assert.That(firstSignalFrame, Is.EqualTo(1));
            Assert.That(peak, Is.EqualTo(900));
        }

        [Test]
        public void AudioStream_GetPeakAndFirstSignalFrame_MonoSilenceDoesNotStartPlayback()
        {
            short[] samples = { 0, 100, -499, 499 };

            int peak = AudioStream.GetPeakAndFirstSignalFrame(
                samples, samples.Length, 1, 500, out int firstSignalFrame);

            Assert.That(firstSignalFrame, Is.EqualTo(-1));
            Assert.That(peak, Is.EqualTo(499));
        }

        [Test]
        public void AudioStream_GetPeakAndFirstSignalFrame_ThresholdCrossingIsInclusive()
        {
            short[] samples = { 0, -500, 1000 };

            int peak = AudioStream.GetPeakAndFirstSignalFrame(
                samples, samples.Length, 1, 500, out int firstSignalFrame);

            Assert.That(firstSignalFrame, Is.EqualTo(1));
            Assert.That(peak, Is.EqualTo(1000));
        }

        [Test]
        public void AudioStreamPlaybackSnapshot_EstimateRenderedSourceFrame_InterpolatesWithinCallback()
        {
            var snapshot = new AudioStreamPlaybackSnapshot(
                1480, 48000, 1, 1, 0, AudioStreamPlaybackState.Playing,
                1480, 480, 0, 0, 0,
                callbackSourceFrameStart: 1000,
                callbackSourceFrameCount: 480,
                callbackDspTime: 10d);

            Assert.That(snapshot.EstimateRenderedSourceFrame(10d), Is.EqualTo(1000));
            Assert.That(snapshot.EstimateRenderedSourceFrame(10.005d), Is.EqualTo(1240));
            Assert.That(snapshot.EstimateRenderedSourceFrame(11d), Is.EqualTo(1480));
        }

        [Test]
        public void AudioStreamPlaybackSnapshot_EstimateRenderedSourceFrame_FreezesDuringUnderrun()
        {
            var snapshot = new AudioStreamPlaybackSnapshot(
                1480, 48000, 1, 1, 0, AudioStreamPlaybackState.Underrun,
                1480, 480, 0, 0, 1,
                callbackSourceFrameStart: 1000,
                callbackSourceFrameCount: 480,
                callbackDspTime: 10d);

            Assert.That(snapshot.EstimateRenderedSourceFrame(11d), Is.EqualTo(1480));
        }

        [Test]
        public void AudioStream_RampFromFrame_PreservesPerChannelContinuity()
        {
            var samples = new short[] { 0, 0, 1000, -1000, 2000, -2000, 3000, -3000 };
            var sourceFrame = new short[] { 4000, -4000 };

            AudioStream.RampFromFrame(samples, samples.Length, 2, sourceFrame, 4);

            Assert.That(samples[0], Is.EqualTo(3000));
            Assert.That(samples[1], Is.EqualTo(-3000));
            Assert.That(samples[^2], Is.EqualTo(3000));
            Assert.That(samples[^1], Is.EqualTo(-3000));
        }

        [Test]
        public void AudioStream_EvaluatePlaybackGain_FadesQuicklyAndReachesExactTarget()
        {
            Assert.That(AudioStream.EvaluatePlaybackGain(1f, 0f, 0, 100), Is.EqualTo(1f));
            Assert.That(AudioStream.EvaluatePlaybackGain(1f, 0f, 50, 100), Is.EqualTo(0.25f));
            Assert.That(AudioStream.EvaluatePlaybackGain(1f, 0f, 100, 100), Is.Zero);
            Assert.That(AudioStream.EvaluatePlaybackGain(0f, 1f, 100, 100), Is.EqualTo(1f));
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(target, value);
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return (T)field.GetValue(target);
        }
    }

    public class LiveKitAudioDisposeFailureTests
    {
        [UnityTest]
        public IEnumerator Dispose_WhenFfiLookupThrows_StopsSourceAndReleasesEveryOwner()
        {
            yield return new EnterPlayMode();
            var host = new GameObject("Audio disposal regression");
            var clip = AudioClip.Create("Silent disposal fixture", 48000, 1, 48000, false);
            var source = host.AddComponent<AudioSource>();
            source.clip = clip;
            source.loop = true;
            source.Play();
            var probe = host.AddComponent<AudioProbe>();
            probe.ClearAfterInvocation();
            var stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
            GC.SuppressFinalize(stream);
            var pool = new CountingMemoryPool();
            var buffer = (RingBuffer)FormatterServices.GetUninitializedObject(typeof(RingBuffer));
            SetField(buffer, "_buffer", pool.Memory(32));
            using var handle = new CountingHandle();
            SetField(stream, "_lock", new object());
            SetField(stream, "_audioSource", source);
            SetField(stream, "_probe", probe);
            SetField(stream, "_buffer", buffer);
            SetField(stream, "_handle", handle);
            // Retired before the next audio callback: the probe itself is still a live muting owner.
            SetField(stream, "_pendingFfiRequest", true);
            var read = (AudioProbe.OnAudioDelegate)Delegate.CreateDelegate(
                typeof(AudioProbe.OnAudioDelegate), stream,
                typeof(AudioStream).GetMethod("OnAudioRead", BindingFlags.Instance | BindingFlags.NonPublic));
            probe.AudioRead += read;
            MonoBehaviourContext.OnApplicationPauseEvent += stream.OnApplicationPause;
            var configurationChanged = (AudioSettings.AudioConfigurationChangeHandler)Delegate.CreateDelegate(
                typeof(AudioSettings.AudioConfigurationChangeHandler), stream,
                typeof(AudioStream).GetMethod("OnAudioConfigurationChanged", BindingFlags.Instance | BindingFlags.NonPublic));
            AudioSettings.OnAudioConfigurationChanged += configurationChanged;
            FieldInfo singleton = typeof(FfiClient).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
            object original = singleton.GetValue(null);
            try
            {
                Assert.That(source.isPlaying, Is.True, "The source must be playing before disposal.");
                var failure = new InvalidOperationException("Synthetic FFI lookup failure");
                try
                {
                    singleton.SetValue(null, new Lazy<FfiClient>(() => throw failure));
                    Assert.That(Assert.Throws<InvalidOperationException>(stream.Dispose), Is.SameAs(failure));
                }
                finally
                {
                    singleton.SetValue(null, original);
                }

                Assert.That(source.isPlaying, Is.False);
                Assert.That(GetField(stream, "_probe"), Is.Null);
                Assert.That(GetField(probe, "AudioRead"), Is.Null, "Detach before deferred Unity destruction.");
                Assert.That(MonoBehaviourContext.OnApplicationPauseEvent?.GetInvocationList() ?? Array.Empty<Delegate>(),
                    Has.None.Matches<Delegate>(callback => ReferenceEquals(callback.Target, stream)));
                Assert.That(GetField(stream, "_buffer"), Is.Null);
                Assert.That(stream.PlaybackSnapshot.State, Is.EqualTo(AudioStreamPlaybackState.Disposed));
                Assert.DoesNotThrow(stream.Dispose);
                Assert.That(pool.ReleaseCount, Is.EqualTo(1));
                Assert.That(handle.ReleaseCount, Is.EqualTo(1));
                yield return null;
                Assert.That(probe == null, Is.True, "The muting probe must be destroyed on the next frame.");
            }
            finally
            {
                singleton.SetValue(null, original);
                MonoBehaviourContext.OnApplicationPauseEvent -= stream.OnApplicationPause;
                AudioSettings.OnAudioConfigurationChanged -= configurationChanged;
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (UnityEngine.Application.isPlaying) yield return new ExitPlayMode();
        }

        private static object GetField(object target, string name) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private sealed class CountingHandle : FfiHandle
        {
            internal int ReleaseCount;
            internal CountingHandle() : base(new IntPtr(1)) { }
            protected override bool ReleaseHandle() { ReleaseCount++; return true; }
        }

        private sealed class CountingMemoryPool : IMemoryPool
        {
            internal int ReleaseCount;
            public MemoryWrap Memory(int size) => new(new byte[size], size, this);
            public void Release(byte[] buffer) => ReleaseCount++;
        }
    }

}
