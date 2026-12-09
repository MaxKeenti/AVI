using System;
using System.Diagnostics;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Media;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The arithmetic of the native voice level, fed blocks the way the audio thread feeds
    ///     <see cref="AudioOutputLevelTap" />. What it reads from a playing source is PlayMode's:
    ///     <c>AudioSourceOutputLevelPlayModeTests</c> and <c>LiveKitAudioStreamCarrierPlaybackTests</c>.
    /// </summary>
    internal sealed class AudioSourceOutputLevelTests
    {
        private GameObject _sourceObject;
        private AudioOutputLevelTap _tap;

        [SetUp]
        public void SetUp()
        {
            _sourceObject = new GameObject("Voice");
            _tap = AudioOutputLevelTap.Attach(_sourceObject.AddComponent<AudioSource>());
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_sourceObject);
        }

        /// <summary>Interleaved frames of a square wave, each channel at its own amplitude.</summary>
        private static float[] Square(int frames, params float[] amplitudes)
        {
            int channels = amplitudes.Length;
            var block = new float[frames * channels];
            for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < channels; channel++)
                block[frame * channels + channel] = frame % 2 == 0 ? amplitudes[channel] : -amplitudes[channel];
            return block;
        }

        private static int Window => AudioOutputLevelTap.WindowFrames(AudioSettings.outputSampleRate);

        [Test]
        public void TheLevelOfASquareWave_IsItsAmplitude()
        {
            _tap.Measure(Square(Window, 0.25f, 0.25f), 2);

            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f);
        }

        [Test]
        public void TheLevel_IsOfTheNewestTwentyMilliseconds_AcrossBlocks()
        {
            // Loud older audio, then 20 ms at a quarter delivered in small blocks: only the 20 ms may count.
            _tap.Measure(Square(AudioOutputLevelTap.KeptFrames, 0.9f, 0.9f), 2);
            int delivered = 0;
            while (delivered < Window)
            {
                int frames = Math.Min(256, Window - delivered);
                _tap.Measure(Square(frames, 0.25f, 0.25f), 2);
                delivered += frames;
            }

            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f);
        }

        [Test]
        public void TheLevel_FollowsTheVoiceAfterTheKeptFramesWrapAround()
        {
            for (int i = 0; i < 20; i++) _tap.Measure(Square(1000, 0.9f, 0.9f), 2);
            _tap.Measure(Square(Window, 0f, 0f), 2);

            Assert.AreEqual(0f, _tap.LastLevel, "silence after speech must read as silence");
        }

        [Test]
        public void ABlockShorterThanTheWindow_IsCountedWithWhatCameBefore()
        {
            // Half the window loud, half silent: the level of the whole window, not of the last block.
            _tap.Measure(Square(Window / 2, 0.5f, 0.5f), 2);
            _tap.Measure(Square(Window - Window / 2, 0f, 0f), 2);

            Assert.AreEqual(0.5f * Mathf.Sqrt((Window / 2) / (float)Window), _tap.LastLevel, 1e-4f);
        }

        [Test]
        public void TheLouderFrontChannel_IsTheLevel()
        {
            _tap.Measure(Square(Window, 0f, 0.25f), 2);
            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f, "a voice panned hard right");

            _tap.Measure(Square(Window, 0.25f, 0f), 2);
            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f, "and hard left");
        }

        [Test]
        public void AMonoOutput_IsMeasuredOnItsOneChannel()
        {
            _tap.Measure(Square(Window, 0.25f), 1);

            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f);
        }

        [Test]
        public void ASurroundOutput_IsMeasuredOnItsLoudestChannel_FrontOrRear()
        {
            // 5.1 (L, R, C, LFE, Ls, Rs): a voice behind the listener is panned to the rear pair.
            _tap.Measure(Square(Window, 0f, 0f, 0f, 0f, 0.1f, 0.3f), 6);
            Assert.AreEqual(0.3f, _tap.LastLevel, 1e-6f, "behind and to the right, 5.1");

            // 7.1: the last channel, and only it.
            _tap.Measure(Square(Window, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.2f), 8);
            Assert.AreEqual(0.2f, _tap.LastLevel, 1e-6f, "the eighth channel of 7.1");

            _tap.Measure(Square(Window, 0f, 0f, 0.4f, 0f), 4);
            Assert.AreEqual(0.4f, _tap.LastLevel, 1e-6f, "a rear channel of quad");
        }

        [Test]
        public void AFrameWithMoreChannelsThanUnityCanOutput_IsMeasuredOnItsFirstEight()
        {
            _tap.Measure(Square(Window, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.1f, 0.9f), 9);

            Assert.AreEqual(0.1f, _tap.LastLevel, 1e-6f);
        }

        [Test]
        public void AChannelTheOutputNoLongerHas_IsNotMeasured()
        {
            // 5.1 then stereo: the old rear channel must not stay in the window.
            _tap.Measure(Square(Window, 0f, 0f, 0f, 0f, 0f, 0.9f), 6);
            _tap.Measure(Square(Window / 2, 0.1f, 0.1f), 2);

            Assert.AreEqual(0.1f * Mathf.Sqrt((Window / 2) / (float)Window), _tap.LastLevel, 1e-4f);
        }

        [Test]
        public void AChannelTheOutputGainsBack_StartsFromSilence()
        {
            // Every kept frame holds a loud rear channel, then stereo, then 5.1 again with a silent rear:
            // the stereo frames still in the window had no rear channel, so it was silent in them.
            _tap.Measure(Square(AudioOutputLevelTap.KeptFrames, 0f, 0f, 0f, 0f, 0f, 0.9f), 6);
            _tap.Measure(Square(Window, 0.1f, 0.1f), 2);
            _tap.Measure(Square(Window / 2, 0.1f, 0.1f, 0f, 0f, 0f, 0f), 6);

            Assert.AreEqual(0.1f, _tap.LastLevel, 1e-4f);
        }

        [Test]
        public void ACorruptBlock_ReadsAsSilence_AndAnOverRangeOne_AsFullScale()
        {
            float[] corrupt = Square(Window, 0.5f, 0.5f);
            corrupt[2] = float.NaN;
            _tap.Measure(corrupt, 2);
            Assert.AreEqual(0f, _tap.LastLevel, "NaN");

            _tap.Measure(Square(Window, 2f, 2f), 2);
            Assert.AreEqual(1f, _tap.LastLevel, "over range");
        }

        [Test]
        public void NoBlock_IsIgnored()
        {
            _tap.Measure(Square(Window, 0.25f, 0.25f), 2);
            _tap.Measure(null, 2);
            _tap.Measure(new float[8], 0);

            Assert.AreEqual(0.25f, _tap.LastLevel, 1e-6f);
        }

        [Test]
        public void ALevelTheAudioThreadKeepsRenewing_IsRead_WhatTheSourceReportsAboutPlaying()
        {
            // After AudioSettings.Reset a source the stream plays again reports isPlaying false.
            _tap.Measure(Square(Window, 0.25f, 0.25f), 2);

            Assert.IsFalse(_sourceObject.GetComponent<AudioSource>().isPlaying);
            Assert.AreEqual(0.25f, _tap.Read(), 1e-6f);
        }

        [Test]
        public void ALevelNotRenewedForAQuarterOfASecond_ReadsZero()
        {
            _tap.Measure(Square(Window, 0.25f, 0.25f), 2);
            long measuredAt = Stopwatch.GetTimestamp();

            Assert.AreEqual(0.25f, _tap.Read(measuredAt + Stopwatch.Frequency / 5), 1e-6f, "after 0.2 s");
            Assert.AreEqual(0f, _tap.Read(measuredAt + Stopwatch.Frequency * 3 / 10), "after 0.3 s");
        }

        [Test]
        public void ATapThatHasMeasuredNothing_ReadsZero()
        {
            Assert.AreEqual(0f, _tap.Read());
        }

        [Test]
        public void TheFramesKept_HoldTheWindow_UpToNinetySixKilohertz()
        {
            Assert.GreaterOrEqual(AudioOutputLevelTap.KeptFrames, AudioOutputLevelTap.WindowFrames(96000));
        }

        [TestCase(48000, 960)]
        [TestCase(44100, 882)]
        [TestCase(24000, 480)]
        [TestCase(0, 960)]
        [TestCase(-1, 960)]
        public void WindowFrames_IsTwentyMillisecondsAtTheOutputRate(int sampleRate, int expected)
        {
            Assert.AreEqual(expected, AudioOutputLevelTap.WindowFrames(sampleRate));
        }

        [Test]
        public void ReadingARegisteredVoice_AllocatesNothingPerRead()
        {
            var sourceObject = new GameObject("Registered voice");
            try
            {
                var source = sourceObject.AddComponent<AudioSource>();
                source.enabled = false;
                using var registration = new RemoteAudioPlaybackRegistration(
                    "participant-1", "character-1", null, null, source, new StreamWithNoLevel(), null, null);
                var tap = sourceObject.GetComponent<AudioOutputLevelTap>();
                float[] block = Square(Window, 0.25f, 0.25f);
                float sum = 0f;
                Action batch = () =>
                {
                    // Collection setup can pause live audio beyond the meter's freshness limit.
                    tap.Measure(block, 2);
                    for (int i = 0; i < 200; i++) sum += registration.ReadOutputLevel();
                };
                batch();
                sum = 0f;

                long allocations = AllocationCounter.Measure(batch);

                Assert.AreEqual(0L, allocations, "polling the level every frame must not feed the garbage collector");
                Assert.AreEqual(100f, sum, 1e-4f, "both batches must read the known PCM level");
            }
            finally
            {
                Object.DestroyImmediate(sourceObject);
            }
        }

        [Test]
        public void APlaybackOnASource_AddsATap_AndTakesItAwayWhenDisposed()
        {
            var sourceObject = new GameObject("Registered voice");
            try
            {
                var registration = new RemoteAudioPlaybackRegistration(
                    "participant-1", "character-1", null, null, sourceObject.AddComponent<AudioSource>(),
                    new StreamWithNoLevel(), null, null);
                Assert.IsNotNull(sourceObject.GetComponent<AudioOutputLevelTap>());
                Assert.IsTrue(registration.IsOutputLevelAvailable);

                registration.Dispose();

                Assert.IsNull(sourceObject.GetComponent<AudioOutputLevelTap>());
                Assert.IsFalse(registration.IsOutputLevelAvailable);
            }
            finally
            {
                Object.DestroyImmediate(sourceObject);
            }
        }

        [Test]
        public void AStreamThatRebuildsItsFilter_GetsTheTapMovedBehindTheNewFilter()
        {
            var sourceObject = new GameObject("Registered voice");
            try
            {
                var stream = new StreamThatRebuilds();
                var registration = new RemoteAudioPlaybackRegistration(
                    "participant-1", "character-1", null, null, sourceObject.AddComponent<AudioSource>(),
                    stream, null, null);
                // The stream's replacement filter is added last, behind the tap.
                var newFilter = sourceObject.AddComponent<AudioLowPassFilter>();
                Component[] before = sourceObject.GetComponents<Component>();
                Assert.Less(Array.IndexOf(before, sourceObject.GetComponent<AudioOutputLevelTap>()),
                    Array.IndexOf(before, newFilter), "the tap starts in front of the new filter");

                stream.Rebuild();

                Component[] after = sourceObject.GetComponents<Component>();
                AudioOutputLevelTap[] taps = sourceObject.GetComponents<AudioOutputLevelTap>();
                Assert.AreEqual(1, taps.Length, "one tap, not one per rebuild");
                Assert.Greater(Array.IndexOf(after, taps[0]), Array.IndexOf(after, newFilter),
                    "the tap must run behind the filter that writes the voice");
                Assert.IsTrue(registration.IsOutputLevelAvailable);

                registration.Dispose();
                Assert.AreEqual(0, stream.Subscribers, "a disposed registration must stop listening");
                stream.Rebuild();
                Assert.IsNull(sourceObject.GetComponent<AudioOutputLevelTap>(), "and must not add a tap again");
            }
            finally
            {
                Object.DestroyImmediate(sourceObject);
            }
        }

        [Test]
        public void TheNativePlaybackAdapter_ForwardsItsStreamsRebuilds()
        {
            // Without this the registration falls back to Unity's configuration event, which the rebuild of
            // a single stream never raises, and no other test would notice.
            var stream = (LiveKit.AudioStream)System.Runtime.Serialization.FormatterServices
                .GetUninitializedObject(typeof(LiveKit.AudioStream));
            GC.SuppressFinalize(stream); // Never constructed, so there is nothing to release.
            var adapter = new Convai.Transport.Native.NativeAudioStreamPlaybackAdapter(stream);
            var rebuilds = (IAudioFilterRebuildSource)adapter;
            int heard = 0;
            Action handler = () => heard++;

            rebuilds.FilterRebuilt += handler;
            RaiseFilterRebuilt(stream);
            Assert.AreEqual(1, heard, "a handler added through the adapter must hear the stream's rebuild");

            rebuilds.FilterRebuilt -= handler;
            RaiseFilterRebuilt(stream);
            Assert.AreEqual(1, heard, "and must stop hearing it once removed");
        }

        private static void RaiseFilterRebuilt(LiveKit.AudioStream stream)
        {
            var subscribers = (Action)typeof(LiveKit.AudioStream)
                .GetField("FilterRebuilt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(stream);
            subscribers?.Invoke();
        }

        [Test]
        public void APlaybackWithNoSource_IsNotMeasured()
        {
            var registration = new RemoteAudioPlaybackRegistration(
                "participant-1", "character-1", null, null, null, new StreamWithNoLevel(), null, null);

            Assert.IsFalse(registration.IsOutputLevelAvailable);
            Assert.AreEqual(0f, registration.ReadOutputLevel());
        }

        /// <summary>A stream that measures nothing itself, as the native one.</summary>
        private sealed class StreamWithNoLevel : IDisposable
        {
            public void Dispose() { }
        }

        /// <summary>A stream that replaces its filter and says so, as the native one.</summary>
        private sealed class StreamThatRebuilds : IDisposable, IAudioFilterRebuildSource
        {
            private Action _rebuilt;

            public int Subscribers => _rebuilt?.GetInvocationList().Length ?? 0;

            public event Action FilterRebuilt
            {
                add => _rebuilt += value;
                remove => _rebuilt -= value;
            }

            public void Rebuild() => _rebuilt?.Invoke();

            public void Dispose() { }
        }
    }
}
