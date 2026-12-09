using System;
using System.Linq;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.Networking.Audio;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Behavioral tests for how the runtime controller plays from the audio timeline: a fresh
    ///     position per stream, offset starts, the held position while pre-bind audio pauses,
    ///     sample-locked and browser-media drift, and the drift-monitor offset override restore.
    /// </summary>
    [TestFixture]
    public class LipSyncRuntimeControllerTests
    {
        private const float Dt = 1f / 60f;

        private GameObject _host;
        private LipSyncRuntimeController _controller;
        private EventHub _eventHub;
        private MockRoomAudioService _roomAudio;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("lipsync-controller-test");
            _controller = new LipSyncRuntimeController();
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _roomAudio = new MockRoomAudioService();

            _controller.EnsureInitialized(_host.transform, CreateConfig(), null);
            _controller.SetRoomAudioService(_roomAudio);
            _controller.Bind(_eventHub, () => "char-1", null);
        }

        [TearDown]
        public void TearDown()
        {
            LipSyncDriftMonitor.Enabled = false;
            LipSyncDriftMonitor.TimeOffsetOverrideSeconds = null;
            LipSyncDriftMonitor.Clear();
            _controller.Dispose();
            UnityEngine.Object.DestroyImmediate(_host);
        }

        private static LipSyncRuntimeConfig CreateConfig() => new(
            LipSyncProfileId.ARKit,
            null,
            Array.Empty<SkinnedMeshRenderer>(),
            fadeOutDuration: 0.2f,
            smoothingFactor: 0f,
            timeOffsetSeconds: 0f,
            maxBufferedSeconds: 3f,
            minResumeHeadroomSeconds: 0.12f,
            fadeInDuration: 0f);

        /// <summary>
        ///     Runs the engine until its fade-out has finished and it has settled at
        ///     <see cref="PlaybackState.Idle" />.
        /// </summary>
        /// <remarks>
        ///     The configured fade is 0.2 s, so roughly twelve ticks; the cap is generous and the
        ///     assertion names the state it gave up waiting for rather than letting the test fail
        ///     later on a symptom.
        /// </remarks>
        private void TickUntilIdle()
        {
            for (int i = 0; i < 120 && _controller.EngineState != PlaybackState.Idle; i++)
                _controller.Tick(Dt);

            Assert.AreEqual(PlaybackState.Idle, _controller.EngineState,
                "arrange: the interrupted stream's fade should have finished by now");
        }

        private void PublishIndexedChunk(string responseId, int frameCount, int startFrameIndex, int sequence,
            int turnId = 1)
        {
            float[][] frames = new float[frameCount][];
            for (int i = 0; i < frameCount; i++) frames[i] = new[] { i / (float)Math.Max(1, frameCount) };

            var chunk = new LipSyncPackedChunk(
                LipSyncProfileId.ARKit,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, turnId, 1, sequence),
                startFrameIndex);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1", chunk));
        }

        private void PublishIndexedRampChunk(
            string responseId,
            int timelineFrameCount,
            int startFrameIndex,
            int frameCount,
            int sequence)
        {
            var frames = new float[frameCount][];
            float denominator = Math.Max(1, timelineFrameCount - 1);
            for (int i = 0; i < frameCount; i++)
                frames[i] = new[] { (startFrameIndex + i) / denominator };

            var chunk = new LipSyncPackedChunk(
                LipSyncProfileId.ARKit,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, 1, 1, sequence),
                startFrameIndex);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1", chunk));
        }

        /// <summary>Buffers 2 s of frames, starts audio, and ticks once so the engine is Playing.</summary>
        private void EnterPlaying(string responseId = "r1")
        {
            PublishIndexedChunk(responseId, 120, 0, 1);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _controller.Tick(Dt);
            Assert.AreEqual(PlaybackState.Playing, _controller.EngineState, "arrange: engine should be playing");
        }

        private static AudioTimelineSnapshot SampleTimeline(long frame) => new(
            frame, 48000, 1, 1, 0, AudioTimelinePlaybackState.Playing,
            frame, frame, 0, 0, 0);

        [Test]
        public void Tick_AudioStopsBeforeSampleClockBinds_HoldsTimelinePosition()
        {
            // No sample or media snapshot: the wall clock since audio start drives playback.
            EnterPlaying();
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            _controller.Tick(Dt);
            float held = _controller.GetTalkingTimeElapsed();

            for (int i = 0; i < 5; i++) _controller.Tick(Dt);

            Assert.AreEqual(PlaybackState.Playing, _controller.EngineState);
            Assert.AreEqual(held, _controller.GetTalkingTimeElapsed(),
                "paused pre-bind audio must hold the mouth at its last timeline position");
        }

        [Test]
        public void NewStreamAfterHardReset_StartsFromZero_InsteadOfTheOldResponsePosition()
        {
            _roomAudio.AudioTimeline = SampleTimeline(48000);
            EnterPlaying("r1");
            _roomAudio.AudioTimeline = SampleTimeline(48000 + 72000);
            _controller.Tick(Dt);
            Assert.AreEqual(1.5f, _controller.GetTalkingTimeElapsed(), 0.01f,
                "arrange: the first response should be 1.5 s in");

            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("r1", 1, 1, 2), null, "interruption"));

            // An interruption fades the mouth closed rather than snapping it shut: the bridge's
            // hard-reset path calls StopSmooth, so the engine winds the old stream down over the
            // configured fade rather than dropping straight to Idle. The fade itself is owned by
            // ConvaiLipSyncBridgeTests; this test starts where it ends.
            Assert.AreEqual(PlaybackState.FadingOut, _controller.EngineState);
            TickUntilIdle();

            // Residual audio-start with no stream.
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _controller.Tick(Dt);

            // The next response carries a new turn id, matching real backend turn numbering.
            PublishIndexedChunk("r2", 120, 0, 1, turnId: 2);
            _controller.Tick(Dt);

            Assert.AreEqual(PlaybackState.Playing, _controller.EngineState);
            Assert.Less(_controller.GetTalkingTimeElapsed(), 0.5f,
                "a fresh stream must not inherit the old response's 1.5 s position");
        }

        [Test]
        public void GateOpen_AfterAudioAlreadyPlaying_PlaysFromAudioOffset()
        {
            // Chunk first (owner adopted with no audio), then audio that has already played 0.25s
            // by the time the gate opens: playback must start at that offset, not zero.
            PublishIndexedChunk("r1", 120, 0, 1);
            _roomAudio.AudioTimeline = new AudioTimelineSnapshot(
                12000, 48000, 1, 1, 0, AudioTimelinePlaybackState.Playing,
                12000, 12000, 0, 0, 0,
                signalStartAbsoluteSourceFrame: 0,
                signalGeneration: 1);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _controller.Tick(Dt);

            Assert.AreEqual(PlaybackState.Playing, _controller.EngineState);
            Assert.AreEqual(0.25f, _controller.GetTalkingTimeElapsed(), 0.01f);
        }

        [Test]
        public void Tick_CharacterIdChangedAfterBind_ReadsSampleClockAndDriftKeyForNewId()
        {
            // ConvaiCharacter.Configure assigns a new ID after the orchestrator bound the
            // controller; the controller and its bridge must follow it without a rebind.
            string characterId = "char-A";
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var roomAudio = new MockRoomAudioService
            {
                TimelineCharacterId = "char-B",
                AudioTimeline = new AudioTimelineSnapshot(
                    12000, 48000, 1, 1, 0, AudioTimelinePlaybackState.Playing,
                    12000, 12000, 0, 0, 0,
                    signalStartAbsoluteSourceFrame: 0,
                    signalGeneration: 1)
            };
            using var controller = new LipSyncRuntimeController();
            controller.EnsureInitialized(_host.transform, CreateConfig(), null);
            controller.SetRoomAudioService(roomAudio);
            controller.Bind(eventHub, () => characterId, null, id => id == characterId);

            characterId = "char-B";
            float[][] frames = new float[120][];
            for (int i = 0; i < frames.Length; i++) frames[i] = new[] { i / 120f };
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-B", "participant-1", new LipSyncPackedChunk(
                LipSyncProfileId.ARKit, 60f, new[] { "jawOpen" }, frames,
                new LipSyncResponseOwner("r1", 1, 1, 1), 0)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-B"));
            LipSyncDriftMonitor.Enabled = true;
            controller.Tick(Dt);

            Assert.AreEqual(PlaybackState.Playing, controller.EngineState);
            Assert.AreEqual(0.25f, controller.GetTalkingTimeElapsed(), 0.01f,
                "playback should start from the sample clock read with the new ID");

            var samples = new System.Collections.Generic.List<LipSyncDriftSample>();
            LipSyncDriftMonitor.CopySamples("char-A", samples);
            Assert.IsEmpty(samples, "no drift samples may be keyed by the stale ID");
            LipSyncDriftMonitor.CopySamples("char-B", samples);
            Assert.IsNotEmpty(samples, "drift samples should be keyed by the new ID");
            Assert.AreEqual(AudioTimelineClockMode.SampleLocked, samples[samples.Count - 1].ClockMode);
        }

        [Test]
        public void TimeOffsetOverride_IsRestored_EvenWhenMonitorDisabledFirst()
        {
            EnterPlaying();
            float baseRemaining = _controller.GetTalkingTimeRemaining();

            LipSyncDriftMonitor.Enabled = true;
            LipSyncDriftMonitor.TimeOffsetOverrideSeconds = 0.5f;
            _controller.Tick(Dt);
            Assert.AreEqual(baseRemaining - 0.5f, _controller.GetTalkingTimeRemaining(), 0.02f,
                "override should shift the engine time offset");

            // Regression: the window disables the monitor AND clears the override; the restore
            // must still be applied even though monitoring is off.
            LipSyncDriftMonitor.Enabled = false;
            LipSyncDriftMonitor.TimeOffsetOverrideSeconds = null;
            _controller.Tick(Dt);
            Assert.AreEqual(baseRemaining, _controller.GetTalkingTimeRemaining(), 0.02f,
                "base config must be restored after the override is cleared");
        }

        [TestCase(8)]
        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        [TestCase(300)]
        public void Tick_SampleLockedTimeline_HasZeroCumulativeDrift(int durationSeconds)
        {
            const int sampleRate = 48000;
            const long baseline = 5000;
            int tickCount = durationSeconds * 60;
            int timelineFrameCount = tickCount + 2;
            var random = new System.Random(0x51ED + durationSeconds);
            int startFrame = 0;
            int sequence = 1;
            while (startFrame < timelineFrameCount)
            {
                int frameCount = Math.Min(random.Next(1, 97), timelineFrameCount - startFrame);
                PublishIndexedRampChunk(
                    "sample-locked",
                    timelineFrameCount,
                    startFrame,
                    frameCount,
                    sequence++);
                startFrame += frameCount;
            }

            _roomAudio.AudioTimeline = new AudioTimelineSnapshot(
                baseline, sampleRate, 1, 1, 0, AudioTimelinePlaybackState.Playing,
                baseline, baseline, 0, 0, 0);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            var signedErrors = new double[tickCount];
            for (int tick = 0; tick < tickCount; tick++)
            {
                double expectedSeconds = (tick + 1) / 60d;
                long sourceFrame = baseline + ((tick + 1L) * (sampleRate / 60));
                _roomAudio.AudioTimeline = new AudioTimelineSnapshot(
                    sourceFrame, sampleRate, 1, 1, 0, AudioTimelinePlaybackState.Playing,
                    sourceFrame, sourceFrame, 0, 0, 0);

                _controller.Tick(Dt);
                double renderedSeconds = _controller.GetBlendshapeSnapshot().GetValue(0) *
                                         ((timelineFrameCount - 1) / 60d);
                signedErrors[tick] = renderedSeconds - expectedSeconds;
            }

            const int settlingTicks = 60;
            double[] settledErrors = signedErrors.Skip(Math.Min(settlingTicks, signedErrors.Length - 1)).ToArray();
            double slope = ComputeLinearRegressionSlope(settledErrors, Dt);
            double[] absoluteErrors = settledErrors.Select(Math.Abs).OrderBy(error => error).ToArray();
            double p95 = absoluteErrors[(int)Math.Floor((absoluteErrors.Length - 1) * 0.95d)];
            double max = absoluteErrors[absoluteErrors.Length - 1];

            Assert.That(Math.Abs(slope), Is.LessThan(0.0001d),
                $"{durationSeconds}s response accumulated drift at {slope * 1000d:F4} ms/s");
            Assert.That(p95, Is.LessThanOrEqualTo(0.04d));
            Assert.That(max, Is.LessThanOrEqualTo(0.08d));
        }

        [TestCase(120)]
        [TestCase(300)]
        public void Tick_BrowserMediaTimeline_HasZeroCumulativeDrift(int durationSeconds)
        {
            const double baseline = 100d;
            int tickCount = durationSeconds * 60;
            int timelineFrameCount = tickCount + 2;
            var random = new System.Random(0xB05E + durationSeconds);
            int startFrame = 0;
            int sequence = 1;
            while (startFrame < timelineFrameCount)
            {
                int frameCount = Math.Min(random.Next(1, 97), timelineFrameCount - startFrame);
                PublishIndexedRampChunk(
                    "browser-media-locked",
                    timelineFrameCount,
                    startFrame,
                    frameCount,
                    sequence++);
                startFrame += frameCount;
            }

            _roomAudio.AudioMediaTimeline = new AudioMediaTimelineSnapshot(
                baseline,
                AudioTimelinePlaybackState.Playing,
                baseline,
                signalGeneration: 1,
                analyserAvailable: true);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            var signedErrors = new double[tickCount];
            for (int tick = 0; tick < tickCount; tick++)
            {
                double expectedSeconds = (tick + 1) / 60d;
                _roomAudio.AudioMediaTimeline = new AudioMediaTimelineSnapshot(
                    baseline + expectedSeconds,
                    AudioTimelinePlaybackState.Playing,
                    baseline,
                    signalGeneration: 1,
                    analyserAvailable: true);

                _controller.Tick(Dt);
                double renderedSeconds = _controller.GetBlendshapeSnapshot().GetValue(0) *
                                         ((timelineFrameCount - 1) / 60d);
                signedErrors[tick] = renderedSeconds - expectedSeconds;
            }

            const int settlingTicks = 60;
            double[] settledErrors = signedErrors.Skip(Math.Min(settlingTicks, signedErrors.Length - 1)).ToArray();
            double slope = ComputeLinearRegressionSlope(settledErrors, Dt);
            double[] absoluteErrors = settledErrors.Select(Math.Abs).OrderBy(error => error).ToArray();
            double p95 = absoluteErrors[(int)Math.Floor((absoluteErrors.Length - 1) * 0.95d)];
            double max = absoluteErrors[absoluteErrors.Length - 1];

            Assert.That(Math.Abs(slope), Is.LessThan(0.0001d),
                $"{durationSeconds}s WebGL response accumulated drift at {slope * 1000d:F4} ms/s");
            Assert.That(p95, Is.LessThanOrEqualTo(0.04d));
            Assert.That(max, Is.LessThanOrEqualTo(0.08d));
        }

        private static double ComputeLinearRegressionSlope(double[] errors, double sampleIntervalSeconds)
        {
            double meanX = (errors.Length - 1) * sampleIntervalSeconds * 0.5d;
            double meanY = errors.Average();
            double covariance = 0d;
            double variance = 0d;

            for (int i = 0; i < errors.Length; i++)
            {
                double centeredX = (i * sampleIntervalSeconds) - meanX;
                covariance += centeredX * (errors[i] - meanY);
                variance += centeredX * centeredX;
            }

            return variance > 0d ? covariance / variance : 0d;
        }
    }
}
