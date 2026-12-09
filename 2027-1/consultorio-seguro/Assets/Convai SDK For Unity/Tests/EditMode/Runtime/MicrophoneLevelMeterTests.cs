using System;
using Convai.Runtime.Networking.Media;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The microphone level meter reports how loud the microphone is, for a level meter. It must
    ///     be right about loudness, never freeze on a microphone that stopped, and cost the audio
    ///     thread nothing.
    /// </summary>
    internal sealed class MicrophoneLevelMeterTests
    {
        private const int SampleRate = 48000;
        private const int WindowFrames = 960; // 20 ms at 48 kHz.
        private const long TicksPerSecond = 1000;

        private long _now;
        private MicrophoneLevelMeter _meter;

        [SetUp]
        public void SetUp()
        {
            _now = 1;
            _meter = new MicrophoneLevelMeter(() => _now, TicksPerSecond);
        }

        private static float[] Constant(float value, int frames, int channels = 1)
        {
            var samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? value : -value;
            return samples;
        }

        [Test]
        public void NothingMeasured_ReadsZero()
        {
            Assert.That(_meter.Level, Is.EqualTo(0f));
        }

        [Test]
        public void AConstantAmplitude_ReadsThatAmplitude()
        {
            _meter.Observe(Constant(0.1f, WindowFrames), 1, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo(0.1f).Within(1e-5f));
        }

        [Test]
        public void AFullScaleSine_ReadsItsRootMeanSquare()
        {
            var samples = new float[WindowFrames];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)Math.Sin(2 * Math.PI * 1000 * i / SampleRate);

            _meter.Observe(samples, 1, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo((float)(1 / Math.Sqrt(2))).Within(1e-3f));
        }

        [Test]
        public void APartWindow_DoesNotChangeTheReading()
        {
            _meter.Observe(Constant(0.1f, WindowFrames), 1, SampleRate);
            _meter.Observe(Constant(0.5f, WindowFrames / 2), 1, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo(0.1f).Within(1e-5f),
                "Half a window is not a measurement yet.");

            _meter.Observe(Constant(0.5f, WindowFrames / 2), 1, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo(0.5f).Within(1e-5f), "Windows carry across buffers.");
        }

        [Test]
        public void TheWindowFollowsTheSampleRate()
        {
            const int phoneRate = 16000;
            const int phoneWindow = 320; // 20 ms at 16 kHz.

            _meter.Observe(Constant(0.2f, phoneWindow), 1, phoneRate);

            Assert.That(_meter.Level, Is.EqualTo(0.2f).Within(1e-5f),
                "A 16 kHz device completes its window in 320 samples, not 960.");
        }

        [Test]
        public void ARateChange_DropsThePartWindowMeasuredAtTheOldRate()
        {
            _meter.Observe(Constant(0.9f, WindowFrames - 1), 1, SampleRate);
            _meter.Observe(Constant(0.1f, 320), 1, 16000);

            Assert.That(_meter.Level, Is.EqualTo(0.1f).Within(1e-5f));
        }

        [Test]
        public void EveryChannelCounts()
        {
            var stereo = new float[WindowFrames * 2];
            for (int frame = 0; frame < WindowFrames; frame++)
            {
                stereo[frame * 2] = 0f;
                stereo[frame * 2 + 1] = 0.2f;
            }

            _meter.Observe(stereo, 2, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo((float)Math.Sqrt(0.02)).Within(1e-5f),
                "A device silent on its left channel is still heard on its right.");
        }

        [Test]
        public void OverRangeAndNotANumber_StayInsideZeroToOne()
        {
            _meter.Observe(Constant(4f, WindowFrames), 1, SampleRate);
            Assert.That(_meter.Level, Is.EqualTo(1f));

            float[] corrupt = Constant(0.1f, WindowFrames);
            corrupt[3] = float.NaN;
            _meter.Observe(corrupt, 1, SampleRate);
            Assert.That(_meter.Level, Is.EqualTo(0f));
        }

        [Test]
        public void AMicrophoneThatStopsDelivering_ReadsSilentOnceTheReadingIsStale()
        {
            _meter.Observe(Constant(0.3f, WindowFrames), 1, SampleRate);

            _now += (long)(TicksPerSecond * MicrophoneLevelMeter.StaleAfterSeconds);
            Assert.That(_meter.Level, Is.EqualTo(0.3f).Within(1e-5f), "A frame that is only late keeps the reading.");

            _now += 1;
            Assert.That(_meter.Level, Is.EqualTo(0f),
                "A muted microphone sends no frames, so the last syllable must not stay lit.");
        }

        [Test]
        public void Reset_ReadsSilentAtOnce()
        {
            _meter.Observe(Constant(0.3f, WindowFrames), 1, SampleRate);

            _meter.Reset();

            Assert.That(_meter.Level, Is.EqualTo(0f));
        }

        [Test]
        public void Reset_DropsThePartWindow_SoTheNextMicrophoneStartsClean()
        {
            _meter.Observe(Constant(0.9f, WindowFrames / 2), 1, SampleRate);

            _meter.Reset();
            _meter.Observe(Constant(0.1f, WindowFrames), 1, SampleRate);

            Assert.That(_meter.Level, Is.EqualTo(0.1f).Within(1e-5f),
                "The next microphone's first window must hold none of the previous one's samples.");
        }

        [Test]
        public void WarmedObservation_AllocatesNothing()
        {
            float[] buffer = Constant(0.1f, 480);
            for (int i = 0; i < 100; i++) _meter.Observe(buffer, 1, SampleRate);

            long allocations = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    _meter.Observe(buffer, 1, SampleRate);
                    _ = _meter.Level;
                }
            });

            Assert.That(allocations, Is.EqualTo(0L), "Observe runs on the audio thread for every buffer.");
        }
    }
}
