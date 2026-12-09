using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Convai.Transport.Native;
using LiveKit;
using LiveKit.Internal.FFI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    public class NativeCaptureDrainTests
    {
        private GameObject _listener;

        [SetUp]
        public void SetUp()
        {
            FfiClient.Instance.Initialize();
            Assert.That(FfiClient.IsOperational, Is.True, "A real native FFI is required for the drain test.");
            _listener = new GameObject("PTT drain audio listener");
            _listener.AddComponent<AudioListener>();
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_listener);

        private sealed class Source : RtcAudioSource
        {
            private readonly int _sampleRate;
            private readonly int _channels;
            public Source(bool processAudio, int sampleRate = 48000, int channels = 1)
                : this(new AudioProcessingOptions { EchoCancellation = processAudio, NoiseSuppression = processAudio }, sampleRate, channels) { }
            public Source(AudioProcessingOptions processing, int sampleRate = 48000, int channels = 1)
                : base(RtcAudioSourceType.AudioSourceMicrophone, (uint)sampleRate, (uint)channels, processing)
            {
                _sampleRate = sampleRate;
                _channels = channels;
            }
            public override event Action<float[], int, int> AudioRead;
            public void Emit(int frames, float value = 0.25f) => CapturePendingEmission(frames, value)();
            public void Emit(float[] samples) => AudioRead?.Invoke(samples, _channels, _sampleRate);
            public Action CapturePendingEmission(int frames, float value)
            {
                var samples = new float[frames * _channels];
                Array.Fill(samples, value);
                Action<float[], int, int> callback = AudioRead;
                return () => callback?.Invoke(samples, _channels, _sampleRate);
            }
            public void SuspendForHardwareRestart() => SuspendCapture();
            public void ResumeAfterHardwareRestart() => ResumeCapture();
        }

        [UnityTest]
        public IEnumerator DrainWaitsForRealNativeCallbacksAndClosesCaptureBoundary()
        {
            using var source = new Source(false);
            int observed = 0;
            source.ProcessedAudioRead += (samples, channels, rate) => observed += samples.Length;
            source.Start();
            source.Emit(480);
            source.Emit(480);
            var drain = source.StopAndDrainCaptureAsync();
            Assert.That(source.StopAndDrainCaptureAsync(), Is.SameAs(drain));
            source.Emit(480);
            float deadline = Time.realtimeSinceStartup + 5;
            while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(drain.IsCompleted, Is.True, "Native capture callbacks did not finish.");
            Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
            Assert.That(observed, Is.EqualTo(960), "Samples after the cutoff must not be accepted.");
        }

        [Test]
        public void PrerecordedFrameBuffer_SplitsDspDataIntoTenMillisecondFrames_AndPadsTail()
        {
            const int channels = 2;
            const int sampleRate = 48000;
            const int frameSamples = sampleRate / 100 * channels;
            float[] input = Enumerable.Repeat(0.25f, 1024 * channels).ToArray();
            var frames = new List<float[]>();
            var buffer = new NativeAudioFrameBuffer();

            void Capture(float[] samples, int actualChannels, int actualRate)
            {
                Assert.That(actualChannels, Is.EqualTo(channels));
                Assert.That(actualRate, Is.EqualTo(sampleRate));
                frames.Add((float[])samples.Clone());
            }

            buffer.Write(input, channels, sampleRate, Capture);
            buffer.Flush(Capture);

            Assert.That(frames, Has.Count.EqualTo(3));
            Assert.That(frames.All(frame => frame.Length == frameSamples), Is.True);
            float[] observed = frames.SelectMany(frame => frame).ToArray();
            Assert.That(observed.Take(input.Length).All(sample => Math.Abs(sample - 0.25f) < 0.0001f), Is.True);
            Assert.That(observed.Skip(input.Length).All(sample => sample == 0f), Is.True,
                "Only the final frame's padding may be silent.");
        }

        [UnityTest]
        public IEnumerator DrainFramesUnprocessedMicrophoneBlocksAtDeviceRates()
        {
            foreach (int sampleRate in new[] { 44100, 48000 })
            foreach (int channels in new[] { 1, 2 })
            {
                using var source = new Source(false, sampleRate, channels);
                var frames = new List<float[]>();
                source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
                source.Start();
                source.Emit(1024, 0.25f);
                var drain = source.StopAndDrainCaptureAsync();
                source.Emit(1024, -0.25f);
                float deadline = Time.realtimeSinceStartup + 5;
                while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;

                Assert.That(drain.IsCompleted, Is.True, "Native capture callbacks did not finish.");
                Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
                Assert.That(frames, Has.Count.EqualTo(3),
                    "Two complete 10 ms frames and one padded tail must be submitted; post-drain input must be ignored.");
                int samplesPerFrame = sampleRate / 100 * channels;
                foreach (float[] frame in frames)
                    Assert.That(frame, Has.Length.EqualTo(samplesPerFrame),
                        "Real-time native capture requires 10 ms frames even without managed echo cancellation.");
                Assert.That(frames[0], Is.All.EqualTo(0.25f));
                Assert.That(frames[1], Is.All.EqualTo(0.25f));
                int tailSamples = (1024 - 2 * (sampleRate / 100)) * channels;
                for (int sample = 0; sample < samplesPerFrame; sample++)
                    Assert.That(frames[2][sample], Is.EqualTo(sample < tailSamples ? 0.25f : 0f),
                        $"Padded tail sample {sample} must preserve capture PCM before zero padding.");
            }
        }

        [UnityTest]
        public IEnumerator StopStartDropsPartialMicrophoneFrameForBothProcessingModes()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                var frames = new List<float[]>();
                source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
                source.Start();
                source.Emit(240, 0.25f);
                Action retiredCallback = source.CapturePendingEmission(480, 0.75f);
                Assert.That(frames, Is.Empty);

                source.Stop();
                source.Start();
                retiredCallback();
                source.Emit(240, -0.25f);
                Assert.That(frames, Is.Empty,
                    "A retired callback or a partial frame from the old capture must not complete a new frame.");
                source.Emit(240, -0.25f);
                Assert.That(frames, Has.Count.EqualTo(1));
                Assert.That(frames[0], Has.Length.EqualTo(480));
                if (!processAudio)
                    Assert.That(frames[0], Is.All.EqualTo(-0.25f), "Published PCM must contain only the new capture.");

                var drain = source.StopAndDrainCaptureAsync();
                float deadline = Time.realtimeSinceStartup + 5;
                while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(drain.IsCompleted, Is.True, "Native capture callbacks did not finish after restart.");
                Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
                Assert.That(frames, Has.Count.EqualTo(1), "No old capture tail may remain to drain.");
            }
        }

        [UnityTest]
        public IEnumerator HardwareSuspendResumeDropsPartialFrameAndRetiredCallbacksForBothProcessingModes()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                var frames = new List<float[]>();
                source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
                source.Start();
                source.Emit(240, 0.25f);
                Action retiredCallback = source.CapturePendingEmission(480, 0.75f);

                source.SuspendForHardwareRestart();
                source.Emit(480, 0.5f);
                source.ResumeAfterHardwareRestart();
                retiredCallback();
                source.Emit(240, -0.25f);
                Assert.That(frames, Is.Empty,
                    "Suspended input, retired callbacks, and old partial PCM must not cross the hardware restart boundary.");
                source.Emit(240, -0.25f);
                Assert.That(frames, Has.Count.EqualTo(1));
                Assert.That(frames[0], Has.Length.EqualTo(480));
                if (!processAudio)
                    Assert.That(frames[0], Is.All.EqualTo(-0.25f), "Resumed PCM must contain only the new capture.");

                var drain = source.StopAndDrainCaptureAsync();
                float deadline = Time.realtimeSinceStartup + 5;
                while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(drain.IsCompleted, Is.True, "Native capture callbacks did not finish after hardware restart.");
                Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
                Assert.That(frames, Has.Count.EqualTo(1), "No suspended capture tail may remain to drain.");
            }
        }

        [UnityTest]
        public IEnumerator DrainFlushesFinalPartialProcessingFrame()
        {
            using var source = new Source(true);
            int observed = 0;
            source.ProcessedAudioRead += (samples, channels, rate) => observed += samples.Length;
            source.Start();
            source.Emit(240);
            Assert.That(observed, Is.Zero, "The APM should still hold this half frame.");
            var drain = source.StopAndDrainCaptureAsync();
            float deadline = Time.realtimeSinceStartup + 5;
            while (!drain.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(drain.IsCompleted, Is.True);
            Assert.That(drain.IsFaulted, Is.False, drain.Exception?.ToString());
            Assert.That(observed, Is.EqualTo(480), "The half frame must be padded and submitted, not discarded.");
        }
        [UnityTest]
        public IEnumerator NativeProcessingMatrixPublishesExactFramesAndDrainsEveryOptionCombination()
        {
            foreach (int sampleRate in new[] { 16000, 24000, 44100, 48000 })
            foreach (int channels in new[] { 1, 2 })
            for (int mask = 0; mask < 8; mask++)
            {
                var options = new AudioProcessingOptions
                {
                    EchoCancellation = (mask & 1) != 0,
                    NoiseSuppression = (mask & 2) != 0,
                    AutoGainControl = (mask & 4) != 0,
                    PreferHardware = true
                };
                string context = $"{sampleRate} Hz, {channels} channels, AEC/NS/AGC mask {mask}";
                using var source = new Source(options, sampleRate, channels);
                var frames = new List<float[]>();
                var observedChannels = new List<int>();
                var observedRates = new List<int>();
                source.ProcessedAudioRead += (samples, actualChannels, actualRate) =>
                {
                    frames.Add((float[])samples.Clone());
                    observedChannels.Add(actualChannels);
                    observedRates.Add(actualRate);
                };
                Assert.That(source.SupportsCaptureDrain, Is.True, context);
                Assert.That(source.AudioProcessingEnabled, Is.EqualTo(mask != 0), context);
                source.Start();
                source.Emit(1024);
                Assert.That(source.IsAudioProcessingAvailable, Is.EqualTo(mask != 0), context);
                var drain = source.StopAndDrainCaptureAsync();
                Assert.That(source.StopAndDrainCaptureAsync(), Is.SameAs(drain));
                source.Emit(480, -0.75f);
                yield return WaitForCompletion(drain, context);
                int framesPerChunk = sampleRate / 100;
                Assert.That(frames, Has.Count.EqualTo((1024 + framesPerChunk - 1) / framesPerChunk), context);
                Assert.That(observedChannels, Is.All.EqualTo(channels), context);
                Assert.That(observedRates, Is.All.EqualTo(sampleRate), context);
                foreach (float[] frame in frames)
                {
                    Assert.That(frame, Has.Length.EqualTo(framesPerChunk * channels), context);
                    Assert.That(frame.All(sample => !float.IsNaN(sample) && !float.IsInfinity(sample)), Is.True, context);
                }
                Assert.That(source.IsAudioProcessingAvailable, Is.False, "Stopped capture cannot report processing ready.");
            }
        }

        [UnityTest]
        public IEnumerator FractionalChunkRatesUseQueuedUnprocessedFallbackWithoutClaimingCaptureDrain()
        {
            foreach (int sampleRate in new[] { 11025, 22050 })
            foreach (int channels in new[] { 1, 2 })
            {
                using var source = new Source(AudioProcessingOptions.Default, sampleRate, channels);
                float[] observed = null;
                source.ProcessedAudioRead += (samples, _, _) => observed = (float[])samples.Clone();
                source.Start();
                source.Emit(1024, 0.25f);
                Assert.That(source.SupportsCaptureDrain, Is.False, "Fractional 10 ms rates use the timed native queue.");
                Assert.Throws<NotSupportedException>(() => source.StopAndDrainCaptureAsync());
                Assert.That(source.IsAudioProcessingAvailable, Is.False);
                Assert.That(source.IsAcousticEchoCancellationActive, Is.False);
                Assert.That(observed, Has.Length.EqualTo(1024 * channels));
                Assert.That(observed, Is.All.EqualTo(0.25f), "Unsupported rates must keep their unprocessed PCM.");
                float deadline = Time.realtimeSinceStartup + 5;
                while (GetSourceField<int>(source, "_pendingCaptures") != 0 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(GetSourceField<int>(source, "_pendingCaptures"), Is.Zero, "The queued native capture request must finish.");
                Assert.That(GetSourceField<Exception>(source, "_captureFailure"), Is.Null);
                source.Stop();
            }
        }

        [UnityTest]
        public IEnumerator ProcessingModuleFailurePublishesUnprocessedFramesAndPreservesDrainTail()
        {
            using var source = new Source(new AudioProcessingOptions { NoiseSuppression = true });
            var frames = new List<float[]>();
            source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
            source.Start();
            source.Emit(480);
            Assert.That(source.IsAudioProcessingAvailable, Is.True);
            var processor = GetSourceField<AudioProcessor>(source, "_processor");
            var module = (AudioProcessingModule)typeof(AudioProcessor)
                .GetField("_apm", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(processor);
            module.Dispose();
            source.Emit(480, 0.25f);
            Assert.That(source.IsAudioProcessingAvailable, Is.False, "Failed native processing must clear readiness.");
            Assert.That(frames[1], Is.All.EqualTo(0.25f), "A rejected processing chunk must still publish its raw PCM.");
            source.Emit(240, -0.25f);
            var drain = source.StopAndDrainCaptureAsync();
            yield return WaitForCompletion(drain, "processing failure fallback");
            Assert.That(frames, Has.Count.EqualTo(3));
            for (int i = 0; i < 480; i++)
                Assert.That(frames[2][i], Is.EqualTo(i < 240 ? -0.25f : 0f), "Raw fallback retains and pads the final partial frame.");
        }

        [Test]
        public void ProcessedObserverCanSuspendCaptureFromAnotherThreadWithoutDeadlockingOrPublishingRetiredPcm()
        {
            using var source = new Source(false);
            bool suspensionCompleted = false;
            Thread worker = null;
            source.ProcessedAudioRead += (_, _, _) =>
            {
                worker = new Thread(source.SuspendForHardwareRestart) { IsBackground = true };
                worker.Start();
                suspensionCompleted = worker.Join(TimeSpan.FromSeconds(2));
            };
            source.Start();
            source.Emit(480);
            Assert.That(worker.Join(TimeSpan.FromSeconds(2)), Is.True);
            Assert.That(suspensionCompleted, Is.True, "Local PCM observers cannot retain the lifecycle lock.");
            Assert.That(GetSourceField<int>(source, "_pendingCaptures"), Is.Zero,
                "The observer retired this frame before publication; no native request may be admitted.");
        }

        [Test]
        public void CaptureDrainCompletesOnlyAfterAllNativeCompletions()
        {
            Source source = CreateCompletionSource(2);
            var drain = source.StopAndDrainCaptureAsync();
            source.Stop();
            Assert.Throws<InvalidOperationException>(source.Start,
                "Stop followed by Start cannot replace an unfinished drain task.");
            Assert.That(source.StopAndDrainCaptureAsync(), Is.SameAs(drain));
            CompleteCapture(source);
            Assert.That(drain.IsCompleted, Is.False, "One completion cannot acknowledge a second outstanding frame.");
            CompleteCapture(source);
            Assert.That(drain.IsCompleted, Is.True);
            Assert.That(drain.IsFaulted, Is.False);
            Assert.That(drain.IsCanceled, Is.False);
        }

        [UnityTest]
        public IEnumerator ConcurrentDrainJoinsPausedObserverBeforeFlushingBorrowedFrames()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var frames = new List<float[]>();
                int observerCount = 0;
                int activeObservers = 0;
                int overlappingObservers = 0;
                int corruptedBorrow = 0;
                int observerTimeout = 0;
                float[] borrowed = null;
                float[] borrowedSnapshot = null;
                source.ProcessedAudioRead += (samples, _, _) =>
                {
                    if (Interlocked.Increment(ref activeObservers) != 1) Interlocked.Exchange(ref overlappingObservers, 1);
                    try
                    {
                        if (Interlocked.Increment(ref observerCount) == 1)
                        {
                            borrowed = samples;
                            borrowedSnapshot = (float[])samples.Clone();
                            entered.Set();
                            if (!release.Wait(TimeSpan.FromSeconds(5))) Interlocked.Exchange(ref observerTimeout, 1);
                            if (!samples.SequenceEqual(borrowedSnapshot)) Interlocked.Exchange(ref corruptedBorrow, 1);
                        }
                        lock (frames) frames.Add((float[])samples.Clone());
                    }
                    finally { Interlocked.Decrement(ref activeObservers); }
                };
                var input = new float[1024];
                for (int i = 0; i < input.Length; i++) input[i] = i < 480 ? 0.25f : i < 960 ? -0.25f : 0.5f;
                float[] expected = (float[])input.Clone();
                Exception emissionError = null;
                var worker = new Thread(() =>
                {
                    try { source.Emit(input); }
                    catch (Exception error) { emissionError = error; }
                }) { IsBackground = true };
                source.Start();
                worker.Start();
                try
                {
                    float deadline = Time.realtimeSinceStartup + 5;
                    while (!entered.IsSet && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(entered.IsSet, Is.True, "The first observer must borrow its frame before drain.");
                    var drain = source.StopAndDrainCaptureAsync();
                    Assert.That(drain.IsCompleted, Is.False, "Drain must join the whole admitted callback asynchronously.");
                    Assert.That(source.StopAndDrainCaptureAsync(), Is.SameAs(drain));
                    Assert.That(Volatile.Read(ref activeObservers), Is.EqualTo(1));
                    Assert.That(borrowed, Is.EqualTo(borrowedSnapshot), "Drain cannot overwrite a borrowed observer frame.");
                    source.Emit(480, -0.75f);
                    Assert.That(Volatile.Read(ref observerCount), Is.EqualTo(1), "Neither flush nor post-cutoff input may overlap this observer.");
                    release.Set();
                    deadline = Time.realtimeSinceStartup + 5;
                    while (worker.IsAlive && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(worker.Join(TimeSpan.FromSeconds(2)), Is.True);
                    Assert.That(emissionError, Is.Null);
                    yield return WaitForCompletion(drain, "concurrent managed capture drain");
                    Assert.That(observerTimeout, Is.Zero);
                    Assert.That(overlappingObservers, Is.Zero);
                    Assert.That(corruptedBorrow, Is.Zero);
                    Assert.That(frames, Has.Count.EqualTo(3), "Two complete frames and the final padded tail belong to the admitted block.");
                    Assert.That(frames.All(frame => frame.Length == 480), Is.True);
                    if (!processAudio)
                    {
                        float[] observed = frames.SelectMany(frame => frame).ToArray();
                        Assert.That(observed.Take(expected.Length), Is.EqualTo(expected));
                        Assert.That(observed.Skip(expected.Length), Is.All.EqualTo(0f));
                    }
                }
                finally
                {
                    release.Set();
                    worker.Join(TimeSpan.FromSeconds(2));
                }
            }
        }

        [UnityTest]
        public IEnumerator HardwareResumeCannotReopenDrainWhileAnObserverStillOwnsTheCaptureBlock()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                int observed = 0;
                int observerTimeout = 0;
                Exception emissionError = null;
                source.ProcessedAudioRead += (_, _, _) =>
                {
                    if (Interlocked.Increment(ref observed) != 1) return;
                    entered.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(5))) Interlocked.Exchange(ref observerTimeout, 1);
                };
                var worker = new Thread(() =>
                {
                    try { source.Emit(1024); }
                    catch (Exception error) { emissionError = error; }
                }) { IsBackground = true };
                source.Start();
                worker.Start();
                try
                {
                    float deadline = Time.realtimeSinceStartup + 5;
                    while (!entered.IsSet && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(entered.IsSet, Is.True, "The observer must hold the admitted block before drain.");
                    var drain = source.StopAndDrainCaptureAsync();
                    Assert.That(drain.IsCompleted, Is.False);
                    source.SuspendForHardwareRestart();
                    source.ResumeAfterHardwareRestart();
                    release.Set();
                    Assert.That(worker.Join(TimeSpan.FromSeconds(2)), Is.True);
                    Assert.That(emissionError, Is.Null);
                    Assert.That(observerTimeout, Is.Zero);

                    // Keep the Unity context blocked until after this emission: FinishCaptureDrain is still posted.
                    source.Emit(480, -0.75f);
                    Assert.That(Volatile.Read(ref observed), Is.EqualTo(1),
                        "Hardware recovery must not admit new PCM before the pending drain closes.");
                    yield return WaitForCompletion(drain, "hardware resume during observer drain");
                    Assert.That(observed, Is.EqualTo(1), "The hardware boundary also retires the old block's tail.");

                    source.Start();
                    source.Emit(480, -0.25f);
                    Assert.That(observed, Is.EqualTo(2), "A fresh Start may reopen capture after drain completes.");
                    yield return WaitForCompletion(source.StopAndDrainCaptureAsync(), "capture restarted after drain");
                }
                finally
                {
                    release.Set();
                    worker.Join(TimeSpan.FromSeconds(2));
                }
            }
        }

        [UnityTest]
        public IEnumerator ObserverRequestedDrainIsPendingUntilItsEntireBlockReturnsAndRejectsRestart()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                var frames = new List<float[]>();
                System.Threading.Tasks.Task drain = null;
                bool pendingInsideObserver = false;
                Exception restartError = null;
                source.ProcessedAudioRead += (samples, _, _) =>
                {
                    frames.Add((float[])samples.Clone());
                    if (frames.Count != 1) return;
                    drain = source.StopAndDrainCaptureAsync();
                    pendingInsideObserver = !drain.IsCompleted;
                    try { source.Start(); }
                    catch (Exception error) { restartError = error; }
                };
                source.Start();
                source.Emit(1024);
                Assert.That(pendingInsideObserver, Is.True, "Reentrant drain cannot finish while its observer borrows PCM.");
                Assert.That(restartError, Is.InstanceOf<InvalidOperationException>(), "An unfinished drain owns the capture generation.");
                Assert.That(drain, Is.Not.Null);
                yield return WaitForCompletion(drain, "observer requested drain");
                Assert.That(frames, Has.Count.EqualTo(3), "Reentrant drain retains the rest of the admitted block and its tail.");
                Assert.That(frames.All(frame => frame.Length == 480), Is.True);
                if (!processAudio)
                {
                    Assert.That(frames[0], Is.All.EqualTo(0.25f));
                    Assert.That(frames[1], Is.All.EqualTo(0.25f));
                    Assert.That(frames[2].Take(64), Is.All.EqualTo(0.25f));
                    Assert.That(frames[2].Skip(64), Is.All.EqualTo(0f));
                }
            }
        }

        [UnityTest]
        public IEnumerator ObserverSuspendResumeRetiresEveryLaterFrameOfTheOldBlock()
        {
            foreach (bool processAudio in new[] { false, true })
            {
                using var source = new Source(processAudio);
                var frames = new List<float[]>();
                source.ProcessedAudioRead += (samples, _, _) =>
                {
                    frames.Add((float[])samples.Clone());
                    if (frames.Count != 1) return;
                    source.SuspendForHardwareRestart();
                    source.ResumeAfterHardwareRestart();
                };
                source.Start();
                source.Emit(1024, 0.25f);
                Assert.That(frames, Has.Count.EqualTo(1), "Later frames from a retired callback cannot acquire the replacement generation.");
                source.Emit(480, -0.25f);
                Assert.That(frames, Has.Count.EqualTo(2));
                if (!processAudio) Assert.That(frames[1], Is.All.EqualTo(-0.25f));
                yield return WaitForCompletion(source.StopAndDrainCaptureAsync(), "retired multi-frame capture");
                Assert.That(frames, Has.Count.EqualTo(2), "The old callback's partial tail must also be retired.");
            }
        }

        [UnityTest]
        public IEnumerator RawMutedCaptureConsumesPartialFramesBeforeUnmutedCaptureResumes()
        {
            using var source = new Source(false);
            var frames = new List<float[]>();
            source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
            source.Start();
            source.Emit(240, 0.25f);
            source.SetMute(true);
            source.Emit(720, 0.5f);
            Assert.That(frames, Is.Empty, "Muted frames must not reach local speech observers.");
            source.SetMute(false);
            source.Emit(480, -0.25f);
            Assert.That(frames, Has.Count.EqualTo(1));
            Assert.That(frames[0], Is.All.EqualTo(-0.25f), "Pre-mute partial PCM must be consumed while muted.");
            yield return WaitForCompletion(source.StopAndDrainCaptureAsync(), "raw mute framing");
            Assert.That(frames, Has.Count.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator UnmuteDiscardsPartiallyBufferedMutedPcm()
        {
            using var source = new Source(false);
            var frames = new List<float[]>();
            source.ProcessedAudioRead += (samples, _, _) => frames.Add((float[])samples.Clone());
            source.Start();
            source.SetMute(true);
            source.Emit(120, 0.75f);
            source.SetMute(false);
            source.Emit(480, -0.25f);
            Assert.That(frames, Has.Count.EqualTo(1));
            Assert.That(frames[0], Is.All.EqualTo(-0.25f));
            yield return WaitForCompletion(source.StopAndDrainCaptureAsync(), "muted partial discard");
            Assert.That(frames, Has.Count.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CaptureDrainRetainsFailureOrCancellationWhenTheLastNativeFrameSucceeds(bool cancel)
        {
            Source source = CreateCompletionSource(2);
            var drain = source.StopAndDrainCaptureAsync();
            if (cancel) typeof(RtcAudioSource).GetMethod("OnCaptureCanceled", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(source, null);
            else CompleteCapture(source, "synthetic native capture failure");
            Assert.That(drain.IsCompleted, Is.False, "An error still waits for outstanding native frame ownership.");
            CompleteCapture(source);
            Assert.That(drain.IsFaulted, Is.True, "A final success cannot erase an earlier capture failure.");
            Assert.That(drain.Exception.InnerException, cancel ? Is.InstanceOf<OperationCanceledException>() : Is.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public void CaptureDrainDisposalFaultRemainsAfterLateNativeCompletions()
        {
            Source source = CreateCompletionSource(2);
            var drain = source.StopAndDrainCaptureAsync();
            source.Dispose();
            Assert.That(drain.IsFaulted, Is.True);
            CompleteCapture(source);
            CompleteCapture(source);
            Assert.That(drain.Exception.InnerException, Is.InstanceOf<ObjectDisposedException>());
            Assert.That(GetSourceField<int>(source, "_pendingCaptures"), Is.Zero);
        }

        // Inject completions at the same managed boundary as FFI callbacks; no PCM or native handles are borrowed here.
        private static Source CreateCompletionSource(int pending)
        {
            var source = (Source)FormatterServices.GetUninitializedObject(typeof(Source));
            GC.SuppressFinalize(source);
            SetSourceField(source, "_captureLock", new object());
            SetSourceField(source, "_completionLock", new object());
            SetSourceField(source, "_directCapture", true);
            SetSourceField(source, "_formatValid", true);
            SetSourceField(source, "_pendingCaptures", pending);
            return source;
        }
        private static void CompleteCapture(Source source, string error = null)
        {
            var callback = new LiveKit.Proto.CaptureAudioFrameCallback();
            if (error != null) callback.Error = error;
            typeof(RtcAudioSource).GetMethod("OnCaptureCallback", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(source, new object[] { callback });
        }
        private static T GetSourceField<T>(Source source, string fieldName) =>
            (T)typeof(RtcAudioSource).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(source);
        private static void SetSourceField(Source source, string fieldName, object value) =>
            typeof(RtcAudioSource).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(source, value);
        private static IEnumerator WaitForCompletion(System.Threading.Tasks.Task task, string context)
        {
            float deadline = Time.realtimeSinceStartup + 5;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, context + ": native capture callbacks did not complete.");
            Assert.That(task.IsFaulted, Is.False, task.Exception?.ToString());
            Assert.That(task.IsCanceled, Is.False, context);
        }
    }
}
