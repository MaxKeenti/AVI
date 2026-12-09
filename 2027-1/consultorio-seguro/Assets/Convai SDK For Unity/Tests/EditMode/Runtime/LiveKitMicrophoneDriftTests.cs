using System;
using LiveKit;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public class LiveKitMicrophoneDriftTests
    {
        private const int SampleRate = 48000;
        private const int ClipSamples = 48000;
        private const int DspSamples = 512;

        [TestCase(16000, 256, 800)]
        [TestCase(24000, 512, 1536)]
        [TestCase(44100, 256, 2205)]
        [TestCase(44100, 1024, 3072)]
        [TestCase(48000, 256, 2400)]
        [TestCase(48000, 1024, 3072)]
        public void CorrectionKeepsReaderBehindWriterByFiftyMillisecondsOrThreeDspBlocks(
            int rate, int dsp, int expectedLag)
        {
            var position = new MicrophoneReadPosition(rate, rate, dsp);
            foreach (int writer in new[] { 0, expectedLag, rate - 1 })
            {
                int reader = position.CorrectedReadPosition(writer);
                Assert.That(reader, Is.InRange(0, rate - 1));
                Assert.That((writer - reader + rate) % rate, Is.EqualTo(expectedLag),
                    "The controlled capture lag must survive either head crossing the clip boundary.");
            }
        }

        [Test]
        public void CorrectionOnShortClipStillProducesAnInBoundsReaderBehindWriter()
        {
            var position = new MicrophoneReadPosition(100, 16000, 512);
            int reader = position.CorrectedReadPosition(5);
            Assert.That(reader, Is.EqualTo(6));
            Assert.That((5 - reader + 100) % 100, Is.EqualTo(99),
                "An impossible target must be bounded to the clip rather than produce a negative seek.");
        }

        [Test]
        public void OrdinaryWriterAndReaderWrapsOnAMonotonicClockDoNotTriggerRecovery()
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            int writer = 47000;
            int reader = 44600;
            Assert.That(position.Observe(writer, reader, 10), Is.False);

            // Fifty seconds crosses the clip boundary fifty times; game time is not consulted.
            for (int tick = 1; tick <= 1000; tick++)
            {
                writer = (writer + 2400) % ClipSamples;
                reader = (reader + 2400) % ClipSamples;
                Assert.That(position.Observe(writer, reader, 10 + tick * 0.05), Is.False,
                    $"An ordinary wrap at observation {tick} must not restart capture.");
            }
        }

        // 48 kHz, 512-sample block: Target 2400, band 512..4800 samples.
        [TestCase(512, nameof(MicrophoneReadFault.None))]
        [TestCase(1300, nameof(MicrophoneReadFault.None))]
        [TestCase(3500, nameof(MicrophoneReadFault.None))]
        [TestCase(4800, nameof(MicrophoneReadFault.None))]
        [TestCase(511, nameof(MicrophoneReadFault.TooCloseToWriter))]
        [TestCase(4801, nameof(MicrophoneReadFault.TooFarBehind))]
        public void LagRecoversOnlyWhenTheReaderNearsTheWriterOrFallsFarBehind(
            int lag, string expected)
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            Assert.That(ObserveSteadyLag(position, SampleRate, ClipSamples, lag),
                Is.EqualTo(expected != nameof(MicrophoneReadFault.None)));
            Assert.That(position.LastFault.ToString(), Is.EqualTo(expected));
        }

        // 44.1 kHz, 1024-sample block: Target 3072, band 1024..5277 samples (23.2..119.7 ms).
        // 2047 and 4097 are the 46.4 ms and 92.9 ms values logged on healthy capture.
        [TestCase(1024, nameof(MicrophoneReadFault.None))]
        [TestCase(1972, nameof(MicrophoneReadFault.None))]
        [TestCase(2047, nameof(MicrophoneReadFault.None))]
        [TestCase(4097, nameof(MicrophoneReadFault.None))]
        [TestCase(4172, nameof(MicrophoneReadFault.None))]
        [TestCase(5277, nameof(MicrophoneReadFault.None))]
        [TestCase(1023, nameof(MicrophoneReadFault.TooCloseToWriter))]
        [TestCase(5278, nameof(MicrophoneReadFault.TooFarBehind))]
        public void LoggedEdgeLagsAtFortyFourKilohertzStayInsideTheSafetyBand(
            int lag, string expected)
        {
            var position = new MicrophoneReadPosition(44100, 44100, 1024);
            Assert.That(position.Target, Is.EqualTo(3072));
            Assert.That(ObserveSteadyLag(position, 44100, 44100, lag),
                Is.EqualTo(expected != nameof(MicrophoneReadFault.None)));
            Assert.That(position.LastFault.ToString(), Is.EqualTo(expected));
        }

        [TestCase(441, 1100)]
        [TestCase(441, -1100)]
        [TestCase(512, 1100)]
        [TestCase(512, -1100)]
        public void QuantizedHeadsWithinTheSafetyBandNeverRecover(int writerStep, int startOffset)
        {
            const int rate = 44100;
            const int readerStep = 1024;
            var position = new MicrophoneReadPosition(rate, rate, readerStep);
            int startLag = position.Target + startOffset;
            const int writerOrigin = 30000;
            const double start = 10;

            position.Reset(writerOrigin, writerOrigin - startLag, start);
            double time = start;
            int observations = 0;
            for (int i = 1; time - start < 60; i++)
            {
                // 50 ms coroutine wait plus 0-40 ms of deterministic frame jitter.
                time += 0.05 + (i * 37 % 41) / 1000.0;
                long produced = (long)Math.Floor((time - start) * rate);
                int writer = (int)((writerOrigin + produced / writerStep * writerStep) % rate);
                int reader = (int)((writerOrigin - startLag + produced / readerStep * readerStep + rate) % rate);
                Assert.That(position.Observe(writer, reader, time), Is.False,
                    $"Observation {i} at lag {(writer - reader + rate) % rate} restarted healthy capture " +
                    $"({MicrophoneReadPosition.Describe(position.LastFault)}).");
                observations++;
            }
            Assert.That(observations, Is.GreaterThan(600));
        }

        [Test]
        public void ReaderOvertakingWriterRequiresCorrectionAndReseeding()
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            position.Reset(6000, 3600, 10);
            Assert.That(position.Observe(8400, 8401, 10.05), Is.True,
                "Reading beyond the fresh writer risks publishing samples from the previous clip lap.");

            int corrected = position.CorrectedReadPosition(8400);
            Assert.That(corrected, Is.EqualTo(6000));
            position.Reset(8400, corrected, 10.05);
            Assert.That(position.Observe(10800, 8400, 10.1), Is.False,
                "Recovery must seed the corrected heads so normal progress resumes without another seek.");
        }

        [TestCase(6000, 3600)]
        [TestCase(36000, 33600)]
        public void StalledOrImplausibleCrossLapProgressRequiresRecoveryDespiteAnUnchangedLag(
            int writer, int reader)
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            position.Reset(6000, 3600, 10);
            Assert.That(position.Observe(writer, reader, 10.05), Is.True,
                "A nominal lag cannot establish continuity when the heads stall or jump much farther than elapsed time allows.");
        }

        [TestCase(0.49, false)]
        [TestCase(0.5, true)]
        [TestCase(0.75, true)]
        [TestCase(1.0, true)]
        [TestCase(2.0, true)]
        public void ObservationGapAtHalfALapOrLongerRequiresRecoveryEvenWithPlausibleModuloPositions(
            double seconds, bool recover)
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            position.Reset(6000, 3600, 10);
            int progress = (int)Math.Round(seconds * SampleRate);
            Assert.That(position.Observe((6000 + progress) % ClipSamples,
                (3600 + progress) % ClipSamples, 10 + seconds), Is.EqualTo(recover));
        }

        [TestCase(10.0)]
        [TestCase(9.95)]
        public void NonAdvancingClockRequiresRecovery(double time)
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            position.Reset(6000, 3600, 10);
            Assert.That(position.Observe(8400, 6000, time), Is.True);
        }

        [Test]
        public void FirstObservationSeedsTheClockAndDoesNotHideTheNextCaptureDiscontinuity()
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            Assert.That(position.Observe(6000, 3600, 1234), Is.False);
            Assert.That(position.Observe(8400, 3600, 1234.05), Is.True,
                "The seeded observation must detect the reader stalling on the following interval.");

            int corrected = position.CorrectedReadPosition(12000);
            position.Reset(12000, corrected, 2000);
            Assert.That(position.Observe(14400, 12000, 2000.05), Is.False,
                "A restart's explicit seed must replace the previous head and time history.");
        }

        [TestCase(-1, 3600)]
        [TestCase(48000, 3600)]
        [TestCase(6000, -1)]
        [TestCase(6000, 48000)]
        public void InvalidHeadPositionsRequestRecoveryWithoutPoisoningTheLastValidObservation(
            int writer, int reader)
        {
            var position = new MicrophoneReadPosition(ClipSamples, SampleRate, DspSamples);
            position.Reset(6000, 3600, 10);
            Assert.That(position.Observe(writer, reader, 10.01), Is.True);
            Assert.That(position.Observe(8400, 6000, 10.05), Is.False);
        }

        [TestCase(48000, 512, 50, 101)]
        [TestCase(48000, 1024, 64, 137)]
        [TestCase(24000, 1024, 128, 243)]
        public void DelayHintUsesTheControlledReadBehindInsteadOfAFixedFiftyMilliseconds(
            int rate, int dsp, int expectedReadBehindMs, int expectedDelayMs)
        {
            var position = new MicrophoneReadPosition(rate, rate, dsp);
            int reader = position.CorrectedReadPosition(100);
            int lag = (100 - reader + rate) % rate;
            int readBehindMs = (int)Math.Round(lag * 1000.0 / rate);

            Assert.That(readBehindMs, Is.EqualTo(expectedReadBehindMs));
            Assert.That(AudioProcessingDelayHint.EstimateMs(dsp, rate, 30, readBehindMs),
                Is.EqualTo(expectedDelayMs));
        }

        // Both heads advance exactly 50 ms from a seed at the given lag, so only the lag band can fire.
        private static bool ObserveSteadyLag(MicrophoneReadPosition position, int rate, int clip, int lag)
        {
            int step = rate / 20;
            int writer = 20000;
            position.Reset(writer, writer - lag, 10);
            return position.Observe((writer + step) % clip, (writer - lag + step) % clip, 10.05);
        }
    }
}
