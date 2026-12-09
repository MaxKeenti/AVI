using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Protocol.LipSync;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.LipSync
{
    /// <summary>
    ///     Covers the response-owned audio-timeline behavior of the bridge: owner-matched turn
    ///     stats with a grace window, valid_through_frame_index truncation,
    ///     and the audio-timeline target lip sync plays from.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ConvaiLipSyncBridgeTimelineTests
    {
        private LipSyncPlaybackEngine _engine;
        private EventHub _eventHub;

        [SetUp]
        public void SetUp()
        {
            _engine = new LipSyncPlaybackEngine(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            _eventHub = new EventHub(new ImmediateUnityScheduler());
        }

        [Test]
        public void OnTimelineResetRequested_WithValidThroughIndex_KeepsReleasedTailAndFadesAtBoundary()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, _engine.State);

            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 2), 5, "interruption_during_drain"));

            // The kept tail (frames 0..5) still plays instead of hard-stopping...
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
            bool updated = _engine.Tick(0.05d, 1f / 60f);
            Assert.IsTrue(updated);

            // ...and past the boundary the stream fades out instead of starving forever.
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void OnTimelineResetRequested_AfterTruncate_LateChunksFromCancelledOwnerAreDropped()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            float bufferedBefore = _engine.BufferedDuration;

            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 2), 5, "interruption_during_drain"));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 12, "response-1", 1, 0, 3)));

            Assert.LessOrEqual(_engine.BufferedDuration, bufferedBefore);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_FromDifferentOwner_DoesNotEndActiveStream()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 0, "response-2", 2, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 8, 8, 1600, 200d, 200d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            bridge.Tick(0.5f);
            _engine.Tick(10d, 1f / 60f);

            // Stream not ended: the engine starves waiting for more frames instead of fading.
            Assert.AreEqual(PlaybackState.Starving, _engine.State);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_OwnerMatchedByResponseId_EndsStream()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 8, 8, 1600, 200d, 200d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            bridge.Tick(0.5f);
            _engine.Tick(10d, 1f / 60f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_CountMismatch_EndsStreamAfterGraceWindow()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 20, 8, 1600, 400d, 400d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));

            // Within the grace window the stream stays open (missing frames may still arrive)...
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Starving, _engine.State);

            // ...but once it expires the stream ends with a fade instead of staying open forever.
            bridge.Tick(0.5f);
            _engine.Tick(10.1d, 1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_WasInterrupted_EndsStreamWithoutGraceWindow()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            // The server cut the reply short: fewer frames than planned, and none still to come.
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 20, 8, 1600, 400d, 400d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9), wasInterrupted: true));

            // No bridge tick: without a grace window the stream has already ended.
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void AheadChunksForNextResponse_AreBufferedUntilMatchingSpeechOwnerStarts()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            Assert.AreEqual(0.2f, _engine.TotalIngressDuration, 0.001f);

            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            Assert.AreEqual(0.2f, _engine.TotalIngressDuration, 0.001f,
                "future response must not replace audible response on chunk arrival");

            PublishSpeechState(true, "response-2");
            Assert.AreEqual(0.5f, _engine.TotalIngressDuration, 0.001f);
        }

        [Test]
        public void SpeechStopWithoutStats_EndsVisualOnlyAfterSampleClockStopsProgressing()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            PublishSpeechState(false, "response-1");

            roomAudioService.AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Underrun);
            bridge.Tick(0.6f);
            _engine.Tick(10d, 1f / 60f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void SpeechStopBeforeBufferedAnimationEnd_FadesWhenSampleClockStopsProgressing()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(1d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, _engine.State);

            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Underrun);
            PublishSpeechState(false, "response-1");
            bridge.Tick(0.6f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State,
                "terminal audio stall must fade the current pose even when animation extends past audio");
        }

        [Test]
        public void MatchingStats_BeforeBufferedAnimationEnd_FadesAfterTerminalSampleStall()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(1d, 1f / 60f);
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 180, 180, 0, 3000d, 1000d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 2)));

            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Underrun);
            bridge.Tick(0.5f);
            bridge.Tick(0.6f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State,
                "closed animation input must not outlive a terminal audio clock");
        }

        [Test]
        public void IndexedChunksArrivingAfterAudibleAudioStopped_DoNotStartFromSilentSampleProgress()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");

            // Reproduce captured ordering: the audio callback renders the complete response before
            // the main-thread data/lifecycle packets for that response are delivered.
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(3750, AudioTimelinePlaybackState.Playing);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));

            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(165, 0, "response-1", 1, 0, 1)));
            var owner = new LipSyncResponseOwner("response-1", 1, 0, 2);
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", true, in owner, DateTime.UtcNow));

            bool sampled = _engine.Tick(1d, 1f / 60f);
            Assert.IsFalse(sampled, "silent sample-clock progress must not bootstrap a new visual response");
            Assert.AreEqual(PlaybackState.Buffering, _engine.State);

            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 165, 165, 0, 2750d, 2750d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 3)));
            bridge.Tick(0.5f);
            bridge.Tick(0.6f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State,
                "closed response without a new audible start must retire without visible playback");
        }

        [Test]
        public void MatchingStats_WithSampleClock_WaitsForFinalFrameTailBeforeCompletion()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing, 48000)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 12, 12, 0, 200d, 200d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 1)));

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                1000 + 12000, AudioTimelinePlaybackState.Playing, 48000);
            bridge.Tick(0.5f);
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Starving, _engine.State);

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                1000 + 61000, AudioTimelinePlaybackState.Playing, 48000);
            bridge.Tick(1f / 60f);
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [Test]
        public void ResponseLifecycle_StartBeforeFirstChunk_PreservesOriginalSampleBaseline()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            var owner = new LipSyncResponseOwner("response-1", 1, 0, 1);

            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", true, in owner, DateTime.UtcNow));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(4000, AudioTimelinePlaybackState.Playing);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(3d, target, 0.001d);
        }

        [Test]
        public void AudioStartDeliveredLate_BindsToExactSignalFrameInsteadOfCurrentCallbackEnd()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(
                    4800,
                    AudioTimelinePlaybackState.Playing,
                    signalStartAbsoluteSourceFrame: 1000,
                    signalGeneration: 1)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));

            // The main-thread event arrives after several 1 kHz source frames were already rendered.
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(3.8d, target, 0.001d);
        }

        [Test]
        public void SampleDiscontinuity_IsReportedOnceAfterAudioSkipsForward()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                1250, AudioTimelinePlaybackState.Playing, discontinuityGeneration: 1);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out _));

            Assert.IsTrue(bridge.ConsumeAuthoritativeClockDiscontinuity());
            Assert.IsFalse(bridge.ConsumeAuthoritativeClockDiscontinuity());
        }

        [Test]
        public void SampleFormatChange_PreservesElapsedTimelineAcrossNewSourceClock()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(
                    1000, AudioTimelinePlaybackState.Playing, sampleRate: 1000, formatGeneration: 1)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                2000, AudioTimelinePlaybackState.Playing, sampleRate: 1000, formatGeneration: 1);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double beforeChange));

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                200, AudioTimelinePlaybackState.Playing, sampleRate: 2000, formatGeneration: 2);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double atChange));
            roomAudioService.AudioTimeline = CreateAudioTimeline(
                2200, AudioTimelinePlaybackState.Playing, sampleRate: 2000, formatGeneration: 2);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double afterChange));

            Assert.AreEqual(1d, beforeChange, 0.001d);
            Assert.AreEqual(beforeChange, atChange, 0.001d);
            Assert.AreEqual(2d, afterChange, 0.001d);
        }

        [Test]
        public void WallClock_AfterMidTurnAudioGap_ResumesFromFrozenPosition()
        {
            DateTime now = DateTime.UtcNow;
            ResponseAudioTimelineState state = new(null, null, () => now);

            state.RecordAudioStart(now);
            now = now.AddSeconds(2.5d);
            Assert.IsTrue(state.TryGetTarget(out double beforeGap));
            Assert.AreEqual(2.5d, beforeGap, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.WallClock, state.ClockMode);

            // Audio halts at 2.5 s; the turn position freezes there through the silence.
            state.RecordAudioStop();
            now = now.AddSeconds(4d);
            Assert.IsFalse(state.TryGetTarget(out _));

            // Playback resumes: the turn position continues from where audio halted.
            state.RecordAudioStart(now);
            Assert.IsTrue(state.TryGetTarget(out double resumed));
            Assert.AreEqual(2.5d, resumed, 0.001d);

            now = now.AddSeconds(1d);
            Assert.IsTrue(state.TryGetTarget(out double advanced));
            Assert.AreEqual(3.5d, advanced, 0.001d);
        }

        [Test]
        public void TryGetTimelineTarget_WithSampleClock_DoesNotResetOnAmplitudeSilence()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(3500, AudioTimelinePlaybackState.Playing);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double beforeSilence));
            Assert.AreEqual(2.5d, beforeSilence, 0.001d);

            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(4000, AudioTimelinePlaybackState.Playing);

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double duringSilence));
            Assert.AreEqual(3d, duringSilence, 0.001d);
        }

        [Test]
        public void TryGetTimelineTarget_WithSampleClock_FreezesOnTrueUnderrun()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(2500, AudioTimelinePlaybackState.Underrun);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double stalled));
            Assert.AreEqual(1.5d, stalled, 0.001d);

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double stillStalled));
            Assert.AreEqual(stalled, stillStalled, 0.0001d);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_SkewedTimingTotals_DoNotAlterAudioTimelineTarget()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(0, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(10000, AudioTimelinePlaybackState.Playing);

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double before));
            Assert.AreEqual(10d, before, 0.001d);

            // Regression: stats totals can be stale by one trailing chunk (the server emits
            // turn-stats before the final chunk arrives), so an apparent frames/audio skew in
            // stats must never rescale the playback timeline.
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 300, 12, 480000, 5000d, 4901d, 61.2d, new LipSyncResponseOwner("response-1", 1, 0, 9)));

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double after));
            Assert.AreEqual(10d, after, 0.001d);
        }

        [Test]
        public void BrowserMedia_AudioBeforeOwnerPacket_PreservesExactSignalBaseline()
        {
            DateTime timestamp = DateTime.UtcNow;
            MockRoomAudioService roomAudioService = new()
            {
                AudioMediaTimeline = CreateMediaTimeline(20d, analyserAvailable: true)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            var owner = new LipSyncResponseOwner("response-1", 1, 0, 1);

            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", true, in owner, timestamp));
            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                20.10d, signalStartSeconds: 20.02d, signalGeneration: 1, analyserAvailable: true);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                20.42d, signalStartSeconds: 20.02d, signalGeneration: 1, analyserAvailable: true);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));

            Assert.AreNotEqual(AudioTimelineClockMode.WallClock, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(0.40d, target, 0.001d);
        }

        [Test]
        public void BrowserMedia_BridgeBindsAfterTrackStart_OpensFirstTurnOnMeasuredSignal()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioMediaTimeline = CreateMediaTimeline(20d, analyserAvailable: true)
            };

            // WebGL can publish its one immediate PlaybackStarted event while registering the
            // already-playing HTML element, before this character bridge has subscribed.
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            Assert.AreEqual(PlaybackState.Buffering, _engine.State);

            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                20.10d,
                signalStartSeconds: 20.02d,
                signalGeneration: 1,
                analyserAvailable: true);
            bridge.Tick(1f / 60f);
            bool updated = _engine.Tick(0.08d, 1f / 60f);

            Assert.IsTrue(updated,
                "the per-character browser timeline must recover a PlaybackStarted event missed before Bind");
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
            Assert.AreNotEqual(AudioTimelineClockMode.WallClock, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(0.08d, target, 0.001d);
        }

        [Test]
        public void BrowserMedia_BridgeBindsDuringUnderrun_WaitsForNextPlayingEvent()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioMediaTimeline = CreateMediaTimeline(
                    20d,
                    AudioTimelinePlaybackState.Underrun,
                    signalStartSeconds: 20d,
                    signalGeneration: 1,
                    analyserAvailable: true)
            };

            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            bridge.Tick(1f / 60f);
            bool updatedBeforePlaying = _engine.Tick(0.05d, 1f / 60f);

            Assert.IsFalse(updatedBeforePlaying);
            Assert.AreEqual(
                PlaybackState.Buffering,
                _engine.State,
                "an element that is stalled during Bind must not be treated as audible playback");

            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                20.08d,
                signalStartSeconds: 20d,
                signalGeneration: 1,
                analyserAvailable: true);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            bridge.Tick(1f / 60f);

            Assert.IsTrue(_engine.Tick(0.08d, 1f / 60f));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
        }

        [Test]
        public void BrowserMedia_LaterSpeechSignal_DoesNotResetActiveResponseClock()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioMediaTimeline = CreateMediaTimeline(
                    10.2d, signalStartSeconds: 10d, signalGeneration: 1, analyserAvailable: true)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                11.2d, signalStartSeconds: 11d, signalGeneration: 2, analyserAvailable: true);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            Assert.AreNotEqual(AudioTimelineClockMode.WallClock, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(1.2d, target, 0.001d, "a natural speech pause must not choose a new response zero");
        }

        [Test]
        public void BrowserMedia_ConsecutiveResponse_BindsFreshSignalWithoutLifecycleFallback()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                10.2d, signalStartSeconds: 10d, signalGeneration: 1, analyserAvailable: true);
            ResponseAudioTimelineState state = new(
                null,
                () => snapshot,
                () => now);
            var firstOwner = new LipSyncResponseOwner("response-1", 1, 0);
            var secondOwner = new LipSyncResponseOwner("response-2", 2, 0);

            state.RecordLifecycleStart(firstOwner, now);
            state.OnOwnerAdopted(firstOwner, audioActive: true);
            Assert.IsTrue(state.TryGetTarget(out double firstTarget));
            Assert.AreEqual(0.2d, firstTarget, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);

            // Between responses the browser monitor observes enough silence to retire generation 1.
            // The next audible onset therefore increments the generation even though Unity did not
            // poll a lip-sync timeline during the gap.
            now = now.AddSeconds(2);
            snapshot = CreateMediaTimeline(12d, signalGeneration: 1, analyserAvailable: true);
            state.RecordLifecycleStart(secondOwner, now);
            state.OnOwnerAdopted(secondOwner, audioActive: true);
            Assert.IsFalse(state.TryGetTarget(out _), "response 2 must wait for its own audible onset");

            now = now.AddMilliseconds(100);
            snapshot = CreateMediaTimeline(
                12.1d, signalStartSeconds: 12.02d, signalGeneration: 2, analyserAvailable: true);

            Assert.IsTrue(state.TryGetTarget(out double secondTarget));
            Assert.AreEqual(0.08d, secondTarget, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);
            Assert.IsFalse(state.BrowserSignalTimedOut);
            Assert.AreEqual(0, state.BrowserFallbackCount);
        }

        [Test]
        public void BrowserMedia_DiscontinuityIsReportedOnce_WhileFrozenPositionDoesNotAdvance()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioMediaTimeline = CreateMediaTimeline(
                    5d, signalStartSeconds: 5d, signalGeneration: 1, analyserAvailable: true)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioMediaTimeline = CreateMediaTimeline(
                5.25d,
                AudioTimelinePlaybackState.Underrun,
                5d,
                1,
                analyserAvailable: true,
                discontinuityGeneration: 1);
            Assert.AreNotEqual(AudioTimelineClockMode.WallClock, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double frozenTarget));
            Assert.AreEqual(0.25d, frozenTarget, 0.001d);
            Assert.IsTrue(bridge.ConsumeAuthoritativeClockDiscontinuity());
            Assert.IsFalse(bridge.ConsumeAuthoritativeClockDiscontinuity());

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double stillFrozenTarget));
            Assert.AreEqual(frozenTarget, stillFrozenTarget, 0.0001d);
        }

        [Test]
        public void BrowserMedia_AnalyserUnavailable_FallsBackOnceAfterBoundedWait()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(50d, analyserAvailable: false);
            ResponseAudioTimelineState state = new(
                null,
                () => snapshot,
                () => now);
            var owner = new LipSyncResponseOwner("response-1", 1, 0);

            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);
            Assert.IsFalse(state.TryGetTarget(out _));

            now = now.AddMilliseconds(501);
            snapshot = CreateMediaTimeline(50.5d, analyserAvailable: false);
            Assert.IsTrue(state.TryGetTarget(out double target));
            Assert.AreEqual(0.5d, target, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaFallback, state.ClockMode);
            Assert.IsTrue(state.BrowserSignalTimedOut);
            Assert.AreEqual(1, state.BrowserFallbackCount);

            Assert.IsTrue(state.TryGetTarget(out _));
            Assert.AreEqual(1, state.BrowserFallbackCount, "the degraded transition must be recorded once");
        }

        // ----------------------------------------------------------------------------------
        // Voice reaching the browser after the 500 ms wait. Measured in a WebGL build
        // (2026-09-25): the lifecycle packet armed the clock, the analyser heard the voice
        // 633 ms later, and the fallback had already bound the lifecycle position, a point in the
        // silence before the voice, so the mouth ran 0.7-1.0 s ahead of it for the whole response.
        // ----------------------------------------------------------------------------------

        [Test]
        public void BrowserMedia_SilentPastFallbackWait_BindsTheOnsetThatArrivesLater()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                43.809d, signalStartSeconds: 27.146d, signalGeneration: 2, analyserAvailable: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var owner = new LipSyncResponseOwner("response-3", 3, 0);

            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);

            now = now.AddMilliseconds(600);
            snapshot = CreateMediaTimeline(
                44.229d, signalStartSeconds: 27.146d, signalGeneration: 2, analyserAvailable: true);
            Assert.IsFalse(state.TryGetTarget(out _),
                "a running analyser that hears silence must keep waiting for this response's voice");

            now = now.AddMilliseconds(100);
            snapshot = CreateMediaTimeline(
                44.819d, signalStartSeconds: 44.767d, signalGeneration: 3, analyserAvailable: true,
                signalActive: true);

            Assert.IsTrue(state.TryGetTarget(out double target));
            Assert.AreEqual(0.052d, target, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);
            Assert.AreEqual(0, state.BrowserFallbackCount);
        }

        [Test]
        public void BrowserMedia_SilentPastLongestWait_FallsBackThenRebindsOnceToTheOnset()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                10d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var owner = new LipSyncResponseOwner("response-2", 2, 0);

            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);

            now = now.AddMilliseconds(2001);
            snapshot = CreateMediaTimeline(
                12d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true);
            Assert.IsTrue(state.TryGetTarget(out double provisional));
            Assert.AreEqual(2d, provisional, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaFallback, state.ClockMode);
            Assert.IsFalse(state.ConsumeAuthoritativeDiscontinuity());

            snapshot = CreateMediaTimeline(
                12.3d, signalStartSeconds: 12.2d, signalGeneration: 2, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double measured));
            Assert.AreEqual(0.1d, measured, 0.001d, "the measured onset replaces the provisional zero");
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);
            Assert.IsTrue(state.ConsumeAuthoritativeDiscontinuity(), "the jump must be blended, not snapped");
            Assert.IsFalse(state.ConsumeAuthoritativeDiscontinuity());

            snapshot = CreateMediaTimeline(
                14d, signalStartSeconds: 13.8d, signalGeneration: 3, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double afterPause));
            Assert.AreEqual(1.8d, afterPause, 0.001d, "a pause inside the response must not rebind again");
        }

        [Test]
        public void BrowserMedia_VoiceAheadOfLifecyclePacket_BindsItsOnsetLikeTheNativeClock()
        {
            // Measured in a WebGL build: the first response's voice reached the browser 0.62 s
            // before its lifecycle packet, and the lifecycle position made the mouth 608 ms late.
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                7.169d, signalStartSeconds: 6.547d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var owner = new LipSyncResponseOwner("response-1", 1, 0);

            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);

            now = now.AddMilliseconds(100);
            snapshot = CreateMediaTimeline(
                7.269d, signalStartSeconds: 6.547d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double target));
            Assert.AreEqual(0.722d, target, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);
        }

        [Test]
        public void BrowserMedia_SignalSoundingThroughReset_IsNotTheNextResponsesOnset()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                10d, signalStartSeconds: 9d, signalGeneration: 4, analyserAvailable: true,
                signalActive: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var owner = new LipSyncResponseOwner("response-5", 5, 0);

            // The bridge binds (or rebinds) while earlier audio is still sounding.
            state.Reset();
            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);

            Assert.IsFalse(state.TryGetTarget(out _), "the signal began before the reset");
        }

        [Test]
        public void BrowserMedia_PauseInsideReplyThenBackToBackReply_DoesNotStartInsideThePreviousReply()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                2.1d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var first = new LipSyncResponseOwner("response-1", 1, 0);
            var second = new LipSyncResponseOwner("response-2", 2, 0);

            state.RecordLifecycleStart(first, now);
            state.OnOwnerAdopted(first, audioActive: true);
            Assert.IsTrue(state.TryGetTarget(out _));

            // A pause of 500 ms or more inside response 1: its next sentence is a new generation.
            now = now.AddSeconds(4);
            snapshot = CreateMediaTimeline(
                6.1d, signalStartSeconds: 6d, signalGeneration: 2, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double firstTarget));
            Assert.AreEqual(4.1d, firstTarget, 0.001d);

            // Response 2 (a tool-call round) starts while that sentence is still sounding.
            now = now.AddSeconds(2);
            snapshot = CreateMediaTimeline(
                8d, signalStartSeconds: 6d, signalGeneration: 2, analyserAvailable: true,
                signalActive: true);
            state.RecordLifecycleStart(second, now);
            state.OnOwnerAdopted(second, audioActive: true);

            Assert.IsFalse(state.TryGetTarget(out _),
                "response 1's sentence is not response 2's onset; it must not start 2 s into it");

            now = now.AddMilliseconds(501);
            snapshot = CreateMediaTimeline(
                8.5d, signalStartSeconds: 6d, signalGeneration: 2, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double secondTarget));
            Assert.AreEqual(0.5d, secondTarget, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaFallback, state.ClockMode);
        }

        [Test]
        public void BrowserMedia_StreamReplacedWithRestartedGenerations_StillBindsTheNewVoice()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                20.1d, signalStartSeconds: 20d, signalGeneration: 5, analyserAvailable: true,
                signalActive: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var first = new LipSyncResponseOwner("response-1", 1, 0);
            var second = new LipSyncResponseOwner("response-2", 2, 0);

            state.RecordLifecycleStart(first, now);
            state.OnOwnerAdopted(first, audioActive: true);
            Assert.IsTrue(state.TryGetTarget(out _));

            // After a reconnect the new stream's timing probe counts generations from 1 again, and
            // its first voice reaches the browser before response 2's start message.
            now = now.AddSeconds(10);
            snapshot = CreateMediaTimeline(
                0.9d, signalStartSeconds: 0.3d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            state.RecordLifecycleStart(second, now);
            state.OnOwnerAdopted(second, audioActive: true);

            Assert.IsTrue(state.TryGetTarget(out double target));
            Assert.AreEqual(0.6d, target, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaLocked, state.ClockMode);
        }

        [Test]
        public void BrowserMedia_VoiceContinuingFromPreviousResponse_FallsBackAndKeepsItsClock()
        {
            DateTime now = DateTime.UtcNow;
            AudioMediaTimelineSnapshot snapshot = CreateMediaTimeline(
                2.1d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            ResponseAudioTimelineState state = new(null, () => snapshot, () => now);
            var first = new LipSyncResponseOwner("response-1", 1, 0);
            var owner = new LipSyncResponseOwner("response-2", 2, 0);

            state.RecordLifecycleStart(first, now);
            state.OnOwnerAdopted(first, audioActive: true);
            Assert.IsTrue(state.TryGetTarget(out _));

            // Back-to-back: response 2 starts while response 1's voice is still sounding, so the
            // sounding signal already belongs to response 1 and response 2 has no onset of its own.
            now = now.AddSeconds(8);
            snapshot = CreateMediaTimeline(
                10d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            state.RecordLifecycleStart(owner, now);
            state.OnOwnerAdopted(owner, audioActive: true);

            now = now.AddMilliseconds(501);
            snapshot = CreateMediaTimeline(
                10.5d, signalStartSeconds: 2d, signalGeneration: 1, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double target),
                "back-to-back speech has no onset of its own to wait for");
            Assert.AreEqual(0.5d, target, 0.001d);
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaFallback, state.ClockMode);

            snapshot = CreateMediaTimeline(
                12d, signalStartSeconds: 11.8d, signalGeneration: 2, analyserAvailable: true,
                signalActive: true);
            Assert.IsTrue(state.TryGetTarget(out double afterPause));
            Assert.AreEqual(2d, afterPause, 0.001d, "a pause in continuing speech is not a new response zero");
            Assert.AreEqual(AudioTimelineClockMode.BrowserMediaFallback, state.ClockMode);
        }

        [Test]
        public void NativeSampleClock_RemainsHigherPrecedenceThanBrowserMediaClock()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing),
                AudioMediaTimeline = CreateMediaTimeline(
                    25d, signalStartSeconds: 20d, signalGeneration: 1, analyserAvailable: true)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(1500, AudioTimelinePlaybackState.Playing);
            Assert.AreEqual(AudioTimelineClockMode.SampleLocked, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(0.5d, target, 0.001d);
        }

        // Live run 2026-11-13: ConvaiCharacter.Configure gave characters new IDs after lip sync
        // had bound, and every reply ran on the wall clock because the sample clock was looked up
        // under the old ID.
        [Test]
        public void SampleClock_UsesCharacterIdChangedAfterBind()
        {
            string characterId = "char-A";
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing),
                TimelineCharacterId = "char-B"
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => characterId, id => id == characterId);

            // Configure assigns the new ID and notifies nothing.
            characterId = "char-B";
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-B", "participant-1",
                CreateIndexedChunk(300, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-B"));

            roomAudioService.AudioTimeline = CreateAudioTimeline(1500, AudioTimelinePlaybackState.Playing);
            Assert.AreEqual(AudioTimelineClockMode.SampleLocked, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(0.5d, target, 0.001d);
        }

        // ----------------------------------------------------------------------------------
        // Audible end. Captured on a live room (2026-09-02): the service never sent
        // blendshape-turn-stats, its speech-stop arrived 1.2-1.7 s after the voice stopped, and the
        // rendered sample clock kept advancing through the silence — so the finished response was
        // never retired, and every later response was parked behind it until its frames were
        // dropped. Lip sync worked for the first answer only.
        // ----------------------------------------------------------------------------------

        [Test]
        public void NextResponseChunks_AfterActiveResponseAudiblyFinished_TakeOverWithoutServiceConfirmation()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Starving, _engine.State, "response-1 has shown every frame it had");

            // The voice stops. No stats, no speech-stop from the service; the rendered clock keeps
            // counting silent samples.
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(4000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State, "the mouth closes on its fade at once");

            // The next response lands while the mouth is still closing: it waits for the fade, so
            // the close is never cut into a snap...
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State, "a finished response is not replaced mid-fade");

            // ...and takes over the moment the fade completes, with nothing from the service.
            RunFadeToIdle(bridge);

            Assert.AreEqual(0.5f, _engine.TotalIngressDuration, 0.001f,
                "the next response must take over a finished one, not be parked behind it");
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            Assert.IsTrue(_engine.Tick(0.02d, 1f / 60f));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
        }

        [Test]
        public void ParkedNextResponse_IsPromotedOnceActiveResponseAudiblyFinished()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            // Send-ahead: response-2 arrives while response-1 is still audible, and waits.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            Assert.AreEqual(0.2f, _engine.TotalIngressDuration, 0.001f,
                "a response that is still audible keeps the stage");

            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            RunFadeToIdle(bridge);

            Assert.AreEqual(0.5f, _engine.TotalIngressDuration, 0.001f,
                "the parked response must start when the one in front of it has audibly finished");
        }

        [Test]
        public void SpeechStartWithoutOwner_AfterActiveResponseAudiblyFinished_PromotesParkedResponse()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));

            RunFadeToIdle(bridge, promote: false);

            // The service says "started speaking" without naming the response, as it did on the
            // captured room. That is still the parked response starting.
            PublishSpeechState(true);

            Assert.AreEqual(0.5f, _engine.TotalIngressDuration, 0.001f);
        }

        [Test]
        public void AheadChunks_WhileActiveResponseStillAudible_StayParked()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Starving, _engine.State);

            // Frames ran out but the voice has not stopped: a stall, not an ending.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            bridge.Tick(1f / 60f);

            Assert.AreEqual(0.2f, _engine.TotalIngressDuration, 0.001f,
                "a response whose voice is still going must not be replaced");
        }

        [Test]
        public void SpeechStopWithoutStats_SilentSampleProgress_StillRetiresResponse()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            PublishSpeechState(false, "response-1");
            Assert.IsTrue(bridge.TryGetTimelineTarget(out _), "the response is still open");

            // The native track keeps rendering silence: the sample clock advances, the voice does
            // not. That is not progress, and the no-progress watchdog must still expire.
            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.3f);
            roomAudioService.AudioTimeline = CreateAudioTimeline(3000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.3f);
            for (int i = 0; i < 60; i++) _engine.Tick(10d, 1f / 60f);
            roomAudioService.AudioTimeline = CreateAudioTimeline(4000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(1f / 60f);

            Assert.AreEqual(PlaybackState.Idle, _engine.State);
            Assert.IsFalse(bridge.TryGetTimelineTarget(out _),
                "a response whose voice ended must retire even though the rendered clock never stalls");
        }

        [Test]
        public void SpeechStopWithoutStats_AudioPastTheAnimationEnd_ClosesAsAudibleEndWithoutWarning()
        {
            var logger = new TestLogger();
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService, logger);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            PublishSpeechState(false, "response-1");

            // No turn stats ever arrive; the sample clock keeps running well past the last frame.
            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.3f);
            roomAudioService.AudioTimeline = CreateAudioTimeline(3000, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.3f);
            for (int i = 0; i < 60; i++) _engine.Tick(10d, 1f / 60f);
            bridge.Tick(1f / 60f);

            Assert.IsEmpty(logger.WarningMessages, "a normal end without turn stats is not a stall");
            Assert.IsTrue(logger.DebugMessages.Exists(message => message.Contains("response ended without turn stats")));
            Assert.IsTrue(logger.InfoMessages.Exists(message =>
                message.Contains("Response complete:") && message.Contains("reason=AudibleEnd")));
        }

        [Test]
        public void SpeechStop_AudioClockStopsBeforeTheAnimationEnd_WarnsAndClosesAsSampleClockStall()
        {
            var logger = new TestLogger { Level = LogLevel.Info };
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService, logger);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(1d, 1f / 60f);

            // The clock freezes at 1 s of a 3 s animation.
            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Underrun);
            PublishSpeechState(false, "response-1");
            bridge.Tick(0.6f);
            for (int i = 0; i < 60 && _engine.State != PlaybackState.Idle; i++) _engine.Tick(10d, 1f / 60f);
            bridge.Tick(0f);

            Assert.AreEqual(1, logger.WarningMessages.Count);
            StringAssert.Contains(
                "Completion recovery: the audio clock stopped advancing before the end of the animation",
                logger.WarningMessages[0]);
            Assert.IsTrue(logger.InfoMessages.Exists(message =>
                message.Contains("Response complete:") && message.Contains("reason=SampleClockStall")));
        }

        [Test]
        public void RecoveredGap_LogsTheHoleAtDebugAndOneWarningSummary()
        {
            var logger = new TestLogger();
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService, logger);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            // Indexes 8-11 never arrive. Recovery runs once the audio is within 20 ms of index 8.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(8, 12, "response-1", 1, 0, 2)));
            roomAudioService.AudioTimeline = CreateAudioTimeline(1120, AudioTimelinePlaybackState.Playing);
            bridge.Tick(1f / 60f);
            Assert.IsTrue(logger.DebugMessages.Exists(message =>
                message.Contains("Recovered indexed gap: firstIndex=8, missing=4,") &&
                message.Contains("recoveredGaps=1")));

            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 20, 16, 0, 333d, 333d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 3)));
            roomAudioService.AudioTimeline = CreateAudioTimeline(1700, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.5f);
            for (int i = 0; i < 60 && _engine.State != PlaybackState.Idle; i++) _engine.Tick(10d, 1f / 60f);
            bridge.Tick(0f);

            Assert.AreEqual(1, logger.WarningMessages.Count, "the summary is the only Warning");
            StringAssert.Contains("Response complete with missing lip sync frames: 4 of 20", logger.WarningMessages[0]);
            StringAssert.Contains("missingFrames=4,", logger.WarningMessages[0]);
            StringAssert.Contains("recoveredGaps=1,", logger.WarningMessages[0]);
            StringAssert.Contains("longestGap=0.07s", logger.WarningMessages[0]);
        }

        [Test]
        public void ChunkParkedBehindAGap_StillResetsTheInputSettleTimer()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            bridge.Tick(0.5f);

            // The response is still streaming; this chunk only waits behind indexes 12-19.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 20, "response-1", 1, 0, 2)));
            bridge.Tick(0.2f);

            Assert.IsFalse(bridge.GetSpeechPlaybackReading(0d).InputSettled,
                "a chunk parked behind a gap is still input");
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        public void AudioPauseAroundSpeechStop_PreservesRemainingFramesUntilAudioBoundary(
            int stopOrder, bool statsReceived)
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(180, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Playing);
            _engine.Tick(1d, 1f / 60f);
            if (statsReceived)
            {
                _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                    "char-1", "participant-1", 180, 180, 0, 3000d, 3000d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 2)));
                bridge.Tick(0.41f);
            }

            // Reproduce all orders: pause/resume/stop, pause/stop/resume, stop/pause/resume.
            if (stopOrder == 2)
                PublishSpeechState(false, "response-1");
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            if (stopOrder == 1)
                PublishSpeechState(false, "response-1");
            Assert.AreEqual(PlaybackState.Playing, _engine.State,
                "silence detection and server speech-stop must not discard buffered frames");

            // Zero PCM inside an answer advances the native timeline even while amplitude is low.
            // Keep it silent beyond the stall timeout: sample progress, not amplitude, decides.
            for (int i = 1; i <= 3; i++)
            {
                roomAudioService.AudioTimeline = CreateAudioTimeline(2000 + i * 250,
                    AudioTimelinePlaybackState.Playing);
                bridge.Tick(0.25f);
                _engine.Tick(1d + i * 0.25d, 0.25f);
                Assert.AreEqual(PlaybackState.Playing, _engine.State);
            }

            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            if (stopOrder == 0)
                PublishSpeechState(false, "response-1");
            Assert.AreNotEqual(AudioTimelineClockMode.WallClock, bridge.TimelineClockMode);
            Assert.IsTrue(bridge.TryGetTimelineTarget(out double resumedTarget));
            Assert.AreEqual(1.75d, resumedTarget, 0.001d, "resume must preserve the response baseline");
            Assert.AreEqual(PlaybackState.Playing, _engine.State);

            roomAudioService.AudioTimeline = CreateAudioTimeline(3500, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.25f);
            Assert.IsTrue(_engine.Tick(2.5d, 0.25f));
            Assert.Greater(_engine.OutputValues[0], 0.5f, "the buffered tail must actually be sampled");
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
            Assert.IsTrue(bridge.GetSpeechPlaybackReading(2.5d).HasResponse);

            roomAudioService.AudioTimeline = CreateAudioTimeline(4500, AudioTimelinePlaybackState.Playing);
            bridge.Tick(0.25f);
            _engine.Tick(3.5d, 0.25f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            if (!statsReceived) bridge.Tick(0.6f);
            RunFadeToIdle(bridge);
            Assert.IsFalse(bridge.GetSpeechPlaybackReading(3.5d).HasResponse,
                "completion must still retire the response after its audio boundary");
        }

        [Test]
        public void SpeechPlaybackReading_ReportsSettledInputRemainingTimeAndTheAudibleEnd()
        {
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            Assert.IsFalse(bridge.GetSpeechPlaybackReading(0d).HasResponse);

            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(60, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            SpeechPlaybackReading reading = bridge.GetSpeechPlaybackReading(0.2d);
            Assert.IsTrue(reading.HasResponse);
            Assert.IsFalse(reading.InputSettled, "a chunk just arrived: more may follow");
            Assert.AreEqual(0.8f, reading.RemainingSeconds, 0.02f);
            Assert.IsFalse(reading.Finished);

            // Nothing more arrives for the settle window: the end is now known.
            bridge.Tick(ConvaiLipSyncBridge.InputSettleSeconds + 0.01f);
            reading = bridge.GetSpeechPlaybackReading(0.6d);
            Assert.IsTrue(reading.InputSettled);
            Assert.AreEqual(0.4f, reading.RemainingSeconds, 0.02f);
            Assert.IsTrue(reading.EndsWithin(0.5f));
            Assert.IsFalse(reading.EndsWithin(0.3f));

            // Frames shown, voice gone: finished, on local evidence alone.
            _engine.Tick(10d, 1f / 60f);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            reading = bridge.GetSpeechPlaybackReading(1.5d);
            Assert.IsTrue(reading.Finished);
            Assert.AreEqual(0f, reading.RemainingSeconds);
        }

        // ----------------------------------------------------------------------------------
        // Connection boundary. Each new server pipeline numbers its replies <session>:r1, :r2, ...
        // again, and a resumed session keeps the same session id, so ids retired in the previous
        // connection come back. SessionState.Connecting starts every new pipeline.
        // ----------------------------------------------------------------------------------

        [TestCase(SessionState.Disconnecting)]
        [TestCase(SessionState.Disconnected)]
        [TestCase(SessionState.Error)]
        public void SessionEnded_StopsOldReplyAndDropsParkedFrames(SessionState state)
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(120, 0, "cs-1:r1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "cs-1:r2", 2, 0, 1)));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);

            // Remote audio teardown need not deliver a playback-stopped event.
            _eventHub.Publish(SessionStateChanged.Create(SessionState.Connected, state, null));

            Assert.AreEqual(PlaybackState.Idle, _engine.State,
                "disconnect must stop the old reply immediately, even when buffered frames remain");
            Assert.AreEqual(0f, _engine.TotalIngressDuration, 0.001f);
            PublishSpeechState(true, "cs-1:r2");
            Assert.AreEqual(PlaybackState.Idle, _engine.State,
                "a late speech event must not promote frames parked by the disconnected session");
        }

        [Test]
        public void SessionConnecting_ClearsRetiredOwners_ResumedResponseIdAnimates()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "cs-1:r1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            // The reply is cut off, so the SDK retires cs-1:r1.
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("cs-1:r1", 1, 0, 2), null, "interruption"));

            // The session drops and resumes: the new pipeline numbers its replies from r1 again. The
            // old connection never published a playback-stopped for cs-1:r1 (a network drop can
            // dispose remote audio without one), so the reset must not let that stale "was audible"
            // flag carry into the new connection and open its gate before its own audio arrives.
            _eventHub.Publish(SessionStateChanged.Create(SessionState.Disconnected, SessionState.Connecting, null));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "cs-1:r1", 1, 0, 1)));
            _engine.Tick(0.02d, 1f / 60f);

            Assert.AreEqual(PlaybackState.Buffering, _engine.State,
                "a new connection must not inherit the retired connection's audible-audio flag; it must wait for its own playback-started signal");

            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            Assert.AreEqual(PlaybackState.Playing, _engine.State,
                "the new connection's first reply must animate once its own playback-started signal arrives");
            Assert.AreEqual(0.2f, _engine.TotalIngressDuration, 0.001f);
        }

        [Test]
        public void TransportReconnecting_KeepsRetiredOwners()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "cs-1:r1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("cs-1:r1", 1, 0, 2), null, "interruption"));
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);

            // The transport recovers inside the same server pipeline, whose ids do not restart, so
            // a late chunk of the cancelled reply is still stale.
            _eventHub.Publish(SessionStateChanged.Create(SessionState.Connected, SessionState.Reconnecting, "session-1"));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 12, "cs-1:r1", 1, 0, 3)));

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State,
                "a transport reconnect must neither stop the fade nor re-adopt a retired reply");
        }

        [Test]
        public void SessionConnecting_DropsParkedResponses()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "cs-1:r1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            // Ahead delivery parks the next reply while cs-1:r1 is audible.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "cs-1:r2", 2, 0, 1)));

            _eventHub.Publish(SessionStateChanged.Create(SessionState.Disconnected, SessionState.Connecting, null));
            // The new pipeline's own cs-1:r2 starts; the old connection's parked frames must not play for it.
            PublishSpeechState(true, "cs-1:r2");

            Assert.AreEqual(PlaybackState.Idle, _engine.State);
            Assert.AreEqual(0f, _engine.TotalIngressDuration, 0.001f);
        }

        [Test]
        public void HardResetAfterStaleCancel_PromotesNextLiveParkedResponse()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            // Ahead delivery: two later replies arrive while response-1 is audible and are parked.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(45, 0, "response-3", 3, 0, 1)));

            // The server cancels parked response-2, then hard-cancels the active response-1.
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-2", 2, 0, 2), null, "new_turn"));
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 2), null, "interruption"));

            Assert.AreEqual(0.75f, _engine.TotalIngressDuration, 0.001f,
                "the hard reset must promote response-3, not the cancelled response-2");
        }

        [Test]
        public void CancelledParkedResponse_FreesQueueSlot_NoOverflowWarning()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            // Ahead delivery parks two later replies (queue: response-2, response-3) while
            // response-1 is audible.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-2", 2, 0, 1)));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-3", 3, 0, 1)));

            // The server cancels the still-parked response-2 (the DropStaleOwner branch), which
            // must free its slot rather than leave a phantom entry occupying the 3-response cap.
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-2", 2, 0, 2), null, "new_turn"));

            // Two more replies park behind response-1 (queue: response-3, response-4, response-5) —
            // exactly at capacity, not over it, so nothing should be evicted.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-4", 4, 0, 1)));
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-5", 5, 0, 1)));

            Assert.IsFalse(
                logger.WarningMessages.Exists(message => message.Contains("Future response queue full")),
                "cancelling a parked response must free its queue slot instead of leaking capacity");
        }

        /// <summary>
        ///     Runs the engine fade-out to completion and gives the bridge one tick to act on the
        ///     idle engine (retire, promote a parked response).
        /// </summary>
        private void PublishSpeechState(bool isSpeaking, string responseId = null) =>
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", isSpeaking, new LipSyncResponseOwner(responseId, null, null),
                DateTime.UtcNow));

        private void RunFadeToIdle(ConvaiLipSyncBridge bridge, bool promote = true)
        {
            // The bridge starts the fade on its own tick (voice gone, frames shown)...
            bridge.Tick(1f / 60f);
            // ...and the engine runs it to completion.
            for (int i = 0; i < 60 && _engine.State != PlaybackState.Idle; i++)
                _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Idle, _engine.State, "the fade must complete");
            if (promote) bridge.Tick(1f / 60f);
        }

        [Test]
        public void FramesRunOut_OnSettledInput_CloseWithoutWaitingForTheSilenceDetector()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            // The input has been quiet for longer than a response ever pauses between chunks...
            bridge.Tick(ConvaiLipSyncBridge.InputSettleSeconds + 0.01f);
            // ...and the frames run out while the silence detector, with its half-second hold, still
            // says the voice is on. That is the end of the response: close now, hold nothing.
            _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Starving, _engine.State);
            bridge.Tick(1f / 60f);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State,
                "the last shape must not be held while the detector confirms what the frames already said");
        }

        [Test]
        public void FramesRunOut_WhileChunksStillArrive_HoldTheShape()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            // A chunk landed a moment ago and the voice is audible: running out of frames here is a
            // stall, and a stall keeps its shape rather than snapping the mouth shut mid-word.
            bridge.Tick(0.1f);
            _engine.Tick(10d, 1f / 60f);
            bridge.Tick(1f / 60f);

            Assert.AreEqual(PlaybackState.Starving, _engine.State);
        }

        [Test]
        public void ChunkArrivingDuringSettle_ResumesTheSameResponse()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            // The server pauses longer than the settle window, so the frames run out on settled input.
            bridge.Tick(ConvaiLipSyncBridge.InputSettleSeconds + 0.01f);
            _engine.Tick(10d, 1f / 60f);
            bridge.Tick(1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            Assert.IsTrue(_engine.IsSettling);

            // The same response's next chunk lands mid-settle: its frames continue the response.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 12, "response-1", 1, 0, 2)));

            Assert.AreEqual(PlaybackState.Buffering, _engine.State,
                "seq 2 must resume the response instead of being dropped by the settle fade");
            Assert.AreEqual(24f / 60f, _engine.TotalIngressDuration, 0.0001f);
            Assert.IsTrue(_engine.Tick(0.3d, 1f / 60f));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
        }

        [TestCase(true, false, TestName = "NextResponseInsideTheCutResponsesFade_StartsAFreshStream(settle, hard reset)")]
        [TestCase(true, true, TestName = "NextResponseInsideTheCutResponsesFade_StartsAFreshStream(settle, local stop)")]
        [TestCase(false, false, TestName = "NextResponseInsideTheCutResponsesFade_StartsAFreshStream(timed fade, hard reset)")]
        [TestCase(false, true, TestName = "NextResponseInsideTheCutResponsesFade_StartsAFreshStream(timed fade, local stop)")]
        public void NextResponseInsideTheCutResponsesFade_StartsAFreshStream(bool settling, bool localStop)
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            if (settling)
            {
                bridge.Tick(ConvaiLipSyncBridge.InputSettleSeconds + 0.01f);
                _engine.Tick(10d, 1f / 60f);
                bridge.Tick(1f / 60f);
                Assert.IsTrue(_engine.IsSettling);
            }

            // Both cuts leave a running settle alone and start a timed fade otherwise.
            if (localStop)
                _eventHub.Publish(CharacterLipSyncStopRequested.Create("char-1"));
            else
                _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                    "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 2), null, "interruption"));
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            Assert.AreEqual(settling, _engine.IsSettling);

            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(6, 0, "response-2", 2, 0, 1)));

            Assert.AreEqual(PlaybackState.Buffering, _engine.State,
                "the next response must neither be refused by the fade nor resume the cut response");
            Assert.IsFalse(_engine.IsSettling);
            Assert.AreEqual(6f / 60f, _engine.TotalIngressDuration, 0.0001f,
                "a fresh timeline holds only response-2's frames");
            Assert.IsTrue(_engine.Tick(0.05d, 1f / 60f));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
        }

        /// <summary>
        ///     Pins the current origin rule: frame 0 binds where the native detector first hears the
        ///     voice, not at the response's first PCM sample. core-service numbers frames from the
        ///     first sample of the response's synced audio, so leading silence in that audio delays
        ///     the mouth by its length. See the audio-origin backend recommendations.
        /// </summary>
        [Test]
        public void LeadingSilence_BindsFrameZeroAtTheAmplitudeOnset()
        {
            // 1 kHz source clock: the response's PCM starts at source frame 1000 with 300 ms of
            // silence, so the voice is first heard at 1300.
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(120, 0, "response-1", 1, 0, 1)));

            roomAudioService.AudioTimeline = CreateAudioTimeline(
                1350, AudioTimelinePlaybackState.Playing, signalStartAbsoluteSourceFrame: 1300, signalGeneration: 1);
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            roomAudioService.AudioTimeline = CreateAudioTimeline(
                1800, AudioTimelinePlaybackState.Playing, signalStartAbsoluteSourceFrame: 1300, signalGeneration: 1);

            Assert.IsTrue(bridge.TryGetTimelineTarget(out double target));
            Assert.AreEqual(0.5d, target, 0.001d,
                "frame 0 is the amplitude onset; binding the first PCM sample would read 0.8 s");
        }

        private static LipSyncPackedChunk CreateIndexedChunk(
            int frameCount,
            int startFrameIndex,
            string responseId,
            int neuroSyncTurnId,
            int epoch,
            int sequence)
        {
            float[][] frames = new float[frameCount][];
            for (int i = 0; i < frameCount; i++) frames[i] = new[] { i / (float)Math.Max(1, frameCount) };

            return new LipSyncPackedChunk(
                LipSyncProfileId.ARKit,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, neuroSyncTurnId, epoch, sequence),
                startFrameIndex);
        }

        private static AudioTimelineSnapshot CreateAudioTimeline(
            long absoluteSourceFrame,
            AudioTimelinePlaybackState state,
            int sampleRate = 1000,
            long signalStartAbsoluteSourceFrame = -1,
            int signalGeneration = 0,
            int discontinuityGeneration = 0,
            int formatGeneration = 1) =>
            new(absoluteSourceFrame, sampleRate, 1, formatGeneration, 0, state,
                absoluteSourceFrame, absoluteSourceFrame, 0, 0, 0,
                signalStartAbsoluteSourceFrame: signalStartAbsoluteSourceFrame,
                signalGeneration: signalGeneration,
                discontinuityGeneration: discontinuityGeneration);

        private static AudioMediaTimelineSnapshot CreateMediaTimeline(
            double logicalPositionSeconds,
            AudioTimelinePlaybackState state = AudioTimelinePlaybackState.Playing,
            double signalStartSeconds = -1d,
            int signalGeneration = 0,
            bool analyserAvailable = false,
            int discontinuityGeneration = 0,
            bool signalActive = false) =>
            new(
                logicalPositionSeconds,
                state,
                signalStartSeconds,
                signalGeneration,
                discontinuityGeneration,
                analyserAvailable,
                signalActive: signalActive);
    }

    [TestFixture]
    public class IndexedLipSyncSessionTests
    {
        [Test]
        public void BeginActiveResponse_ClearsResponseScopedState()
        {
            IndexedLipSyncSession session = CreateSession();
            session.BeginActiveResponse();
            session.OpenGate();
            session.StatsGraceRemaining = 1f;
            session.CompletionWatchdogRemaining = 2f;
            session.CompletionLastTarget = 3d;
            session.ClosedInputBoundarySeconds = 4d;
            session.BeginClosing(IndexedLipSyncCompletionReason.SampleClockStall);
            session.MarkTerminalSummaryLogged();

            session.BeginActiveResponse();

            Assert.IsTrue(session.HasIndexedStream);
            Assert.IsFalse(session.IsClosing);
            Assert.IsFalse(session.GateOpen);
            Assert.AreEqual(-1f, session.StatsGraceRemaining);
            Assert.AreEqual(-1f, session.CompletionWatchdogRemaining);
            Assert.AreEqual(-1d, session.CompletionLastTarget);
            Assert.IsNull(session.ClosedInputBoundarySeconds);
            Assert.AreEqual(IndexedLipSyncCompletionReason.None, session.CompletionReason);
            Assert.IsFalse(session.TerminalSummaryLogged);
        }

        [Test]
        public void RetireActiveResponse_ClearsGateClosingAndTimers()
        {
            IndexedLipSyncSession session = CreateSession();
            session.BeginActiveResponse();
            session.OpenGate();
            session.StatsGraceRemaining = 1f;
            session.CompletionWatchdogRemaining = 2f;
            session.ClosedInputBoundarySeconds = 3d;
            session.BeginClosing(IndexedLipSyncCompletionReason.StatsGrace);

            session.RetireActiveResponse();

            Assert.IsFalse(session.HasIndexedStream);
            Assert.IsFalse(session.IsClosing);
            Assert.IsFalse(session.GateOpen);
            Assert.AreEqual(-1f, session.StatsGraceRemaining);
            Assert.AreEqual(-1f, session.CompletionWatchdogRemaining);
            Assert.IsNull(session.ClosedInputBoundarySeconds);
        }

        [Test]
        public void ResetWithoutFutureClear_PreservesBufferedResponse()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();
            FutureChunkBufferResult buffered = session.TryBufferFutureChunk(
                CreateSessionChunk("response-future", 12), out _, out _);

            session.Reset(clearFutureResponses: false);

            bool promoted = session.TryTakeFutureResponse(
                default(LipSyncResponseOwner), out string ownerKey, out var chunks, out int frameCount);
            Assert.AreEqual(FutureChunkBufferResult.Buffered, buffered);
            Assert.IsFalse(session.HasIndexedStream);
            Assert.IsTrue(promoted);
            Assert.AreEqual("response:response-future", ownerKey);
            Assert.AreEqual(1, chunks.Count);
            Assert.AreEqual(12, frameCount);
        }

        [Test]
        public void ResetWithFutureClear_ClearsAssemblerAndBufferedResponses()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();
            session.TryBufferFutureChunk(CreateSessionChunk("response-future", 12), out _, out _);

            session.Reset(clearFutureResponses: true);

            bool promoted = session.TryTakeFutureResponse(
                default(LipSyncResponseOwner), out _, out _, out _);
            Assert.IsFalse(session.HasIndexedStream);
            Assert.IsFalse(session.Assembler.HasActiveOwner);
            Assert.IsFalse(promoted);
        }

        [Test]
        public void FutureResponseCapacity_EvictsOldestOwner()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();
            session.TryBufferFutureChunk(CreateSessionChunk("response-1", 12), out _, out _);
            session.TryBufferFutureChunk(CreateSessionChunk("response-2", 12), out _, out _);
            session.TryBufferFutureChunk(CreateSessionChunk("response-3", 12), out _, out _);

            FutureChunkBufferResult result = session.TryBufferFutureChunk(
                CreateSessionChunk("response-4", 12), out string ownerKey, out string droppedOwnerKey);

            Assert.AreEqual(FutureChunkBufferResult.DroppedCapacity, result);
            Assert.AreEqual("response:response-4", ownerKey);
            Assert.AreEqual("response:response-1", droppedOwnerKey);
            Assert.IsFalse(session.TryTakeFutureResponse(
                new LipSyncResponseOwner("response-1", null, null), out _, out _, out _));
            Assert.IsTrue(session.TryTakeFutureResponse(
                new LipSyncResponseOwner("response-4", null, null), out _, out _, out int frames));
            Assert.AreEqual(12, frames);
        }

        [Test]
        public void FutureResponseDuration_DropsChunkBeyondThreeSeconds()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();

            FutureChunkBufferResult result = session.TryBufferFutureChunk(
                CreateSessionChunk("response-future", 181), out _, out _);

            Assert.AreEqual(FutureChunkBufferResult.DroppedDuration, result);
        }

        [Test]
        public void DropFutureResponse_RemovesOnlyThatOwner()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();
            session.TryBufferFutureChunk(CreateSessionChunk("response-1", 12), out _, out _);
            session.TryBufferFutureChunk(CreateSessionChunk("response-2", 12), out _, out _);

            Assert.IsTrue(session.DropFutureResponse(new LipSyncResponseOwner("response-1", null, null)));
            Assert.IsFalse(session.DropFutureResponse(new LipSyncResponseOwner("response-1", null, null)));

            Assert.IsTrue(session.TryTakeFutureResponse(
                default(LipSyncResponseOwner), out string ownerKey, out _, out _));
            Assert.AreEqual("response:response-2", ownerKey);
            Assert.IsFalse(session.HasFutureResponses);
        }

        [Test]
        public void TryTakeFutureResponse_Default_SkipsRetiredOwner()
        {
            IndexedLipSyncSession session = CreateSession();
            AddActiveOwner(session, "response-active");
            session.BeginActiveResponse();
            session.TryBufferFutureChunk(CreateSessionChunk("response-1", 12), out _, out _);
            session.TryBufferFutureChunk(CreateSessionChunk("response-2", 12), out _, out _);
            // The server cancels parked response-1 before it starts; the assembler retires it.
            session.Assembler.CancelOwner(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 2), null, "new_turn"));

            Assert.IsTrue(session.TryTakeFutureResponse(
                default(LipSyncResponseOwner), out string ownerKey, out _, out _));
            Assert.AreEqual("response:response-2", ownerKey);
        }

        private static IndexedLipSyncSession CreateSession() => new(() => null, () => null);

        private static void AddActiveOwner(IndexedLipSyncSession session, string responseId)
        {
            LipSyncTimelineAssemblerResult result = session.Assembler.AddChunk(CreateSessionChunk(responseId, 12));
            Assert.AreEqual(LipSyncTimelineAssemblerAction.EmitFrames, result.Action);
        }

        private static LipSyncPackedChunk CreateSessionChunk(string responseId, int frameCount)
        {
            float[][] frames = new float[frameCount][];
            for (int i = 0; i < frameCount; i++) frames[i] = new[] { i / (float)Math.Max(1, frameCount) };

            return new LipSyncPackedChunk(
                LipSyncProfileId.ARKit,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, 1, 0, 1),
                0);
        }
    }

    [TestFixture]
    public class ConvaiLipSyncDiagnosticsTests
    {
        [Test]
        public void CompletedIndexedResponse_EmitsOneInfoSummary()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            CompleteResponse(bridge, engine, eventHub);

            Assert.AreEqual(1, logger.InfoMessages.Count);
            StringAssert.Contains("Response complete:", logger.InfoMessages[0]);
            StringAssert.Contains("response:response-1", logger.InfoMessages[0]);
            StringAssert.Contains("reason=StatsGrace", logger.InfoMessages[0]);
            StringAssert.Contains("missingFrames=0, missingTail=0,", logger.InfoMessages[0]);
        }

        [Test]
        public void DebugDisabled_SuppressesDetailedDiagnostics()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            Assert.IsEmpty(logger.DebugMessages);
        }

        [Test]
        public void DebugEnabled_RetainsOwnerAndSampleTiming()
        {
            TestLogger logger = new();
            MockRoomAudioService roomAudioService = new()
            {
                AudioTimeline = new AudioTimelineSnapshot(
                    1200, 1000, 1, 1, 32, AudioTimelinePlaybackState.Playing,
                    1232, 1200, 0, 0, 0)
            };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(
                engine, LipSyncProfileId.ARKit, roomAudioService, logger);
            bridge.Bind(eventHub, () => "char-1");

            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));

            Assert.IsTrue(logger.DebugMessages.Exists(message => message.Contains("response:response-1")));
            Assert.IsTrue(logger.DebugMessages.Exists(message => message.Contains("sample=state:Playing")));
            Assert.IsTrue(logger.DebugMessages.Exists(message => message.Contains("frame:1200")));
        }

        private static void CompleteResponse(
            ConvaiLipSyncBridge bridge,
            LipSyncPlaybackEngine engine,
            EventHub eventHub,
            string responseId = "response-1",
            int turnId = 1,
            int serverFrames = 8,
            bool interrupted = false)
        {
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk(responseId, turnId)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", serverFrames, 8, 1600, 200d, 200d, 60d, new LipSyncResponseOwner(responseId, turnId, 0, 9), interrupted));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            bridge.Tick(0f);
        }

        [Test]
        public void ResponseSummary_ReportsRefusedFramesAndLongestChunkGap()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");
            CompleteResponse(bridge, engine, eventHub);

            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk("response-2", 2, 0, 1)));
            engine.Tick(0.02d, 1f / 60f);
            // A timed cut refuses frames by design; the response's next chunk lands inside it.
            engine.StopSmooth();
            bridge.Tick(0.25f);
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk("response-2", 2, 8, 2)));
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            Assert.AreEqual(PlaybackState.Idle, engine.State);

            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 16, 16, 1600, 270d, 270d, 60d, new LipSyncResponseOwner("response-2", 2, 0, 9)));
            bridge.Tick(0.5f);
            bridge.Tick(0f);

            string first = logger.InfoMessages.Find(message =>
                message.Contains("Response complete:") && message.Contains("response:response-1"));
            string cut = logger.InfoMessages.Find(message =>
                message.Contains("Response complete:") && message.Contains("response:response-2"));
            Assert.IsNotNull(first);
            StringAssert.Contains("refusedFrames=0", first);
            StringAssert.Contains("maxChunkGap=0.000s", first);
            StringAssert.Contains("missingFrames=0", first);
            StringAssert.Contains("longestGap=0.00s", first);
            Assert.IsNotNull(cut, "the counters are per response");
            StringAssert.Contains("timelineFrames=16", cut);
            StringAssert.Contains("refusedFrames=8", cut);
            StringAssert.Contains("maxChunkGap=0.250s", cut);
            StringAssert.Contains("reason=StatsGrace", cut);
            Assert.IsEmpty(logger.WarningMessages, "a response with every frame logs its summary at Info");
        }

        [Test]
        public void ResponseWithMissingFrames_WarnsOnceAndTheNextResponseStartsAtZero()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            // Indexes 8-199 never arrive. The pending span passes three seconds, so the hole is
            // recovered as soon as the later chunk lands.
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk(startFrameIndex: 200, sequence: 2)));
            engine.Tick(0.02d, 1f / 60f);
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 208, 16, 1600, 3467d, 3467d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            bridge.Tick(0f);

            CompleteResponse(bridge, engine, eventHub, "response-2", 2);

            Assert.AreEqual(1, logger.WarningMessages.Count, "one Warning for the lossy response, none per gap");
            string lossy = logger.WarningMessages[0];
            StringAssert.Contains(
                "Response complete with missing lip sync frames: 192 of 208 timeline frames never arrived", lossy);
            StringAssert.Contains("response:response-1", lossy);
            StringAssert.Contains("timelineFrames=208", lossy);
            StringAssert.Contains("missingFrames=192", lossy);
            StringAssert.Contains("longestGap=3.20s", lossy);
            StringAssert.Contains("recoveredGaps=1,", lossy);
            Assert.IsFalse(lossy.Contains("\n"), "one line");
            Assert.IsFalse(logger.InfoMessages.Exists(message => message.Contains("response:response-1")));

            string clean = logger.InfoMessages.Find(message =>
                message.Contains("Response complete:") && message.Contains("response:response-2"));
            Assert.IsNotNull(clean);
            StringAssert.Contains("recoveredGaps=0,", clean);
            StringAssert.Contains("missingFrames=0,", clean);
        }

        [Test]
        public void StatsReportMoreFramesThanArrived_WarnsOnceWithTheMissingTail()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            // Indexes 8-25 never arrive. No later chunk shows the hole, so only the stats reveal it.
            CompleteResponse(bridge, engine, eventHub, serverFrames: 26);

            Assert.AreEqual(1, logger.WarningMessages.Count);
            string warning = logger.WarningMessages[0];
            StringAssert.Contains(
                "Response complete with missing lip sync frames: 18 of 26 timeline frames never arrived, so the mouth stopped 18 frames before the end of the reply.",
                warning);
            StringAssert.Contains("timelineFrames=8,", warning);
            StringAssert.Contains("missingFrames=18, missingTail=18,", warning);
            StringAssert.Contains("recoveredGaps=0,", warning);
            StringAssert.Contains("reason=StatsGrace", warning);
            Assert.IsFalse(warning.Contains("\n"), "one line");
            Assert.IsFalse(logger.InfoMessages.Exists(message => message.Contains("Response complete:")));
        }

        [Test]
        public void RecoveredGapAndShortTail_ReportsTheSum()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            // Indexes 8-199 are recovered as a gap; 208-225 are lost after the last chunk.
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk(startFrameIndex: 200, sequence: 2)));
            engine.Tick(0.02d, 1f / 60f);
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 226, 16, 1600, 3767d, 3767d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            bridge.Tick(0f);

            Assert.AreEqual(1, logger.WarningMessages.Count);
            string warning = logger.WarningMessages[0];
            StringAssert.Contains(
                "Response complete with missing lip sync frames: 210 of 226 timeline frames never arrived, so the mouth rested through 1 gap (longest 3.20s) and stopped 18 frames before the end of the reply.",
                warning);
            StringAssert.Contains("missingFrames=210, missingTail=18,", warning);
            StringAssert.Contains("recoveredGaps=1,", warning);
        }

        [Test]
        public void InterruptedReplyWithShortTimeline_ReportsNoTail()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            CompleteResponse(bridge, engine, eventHub, serverFrames: 26, interrupted: true);

            Assert.IsEmpty(logger.WarningMessages, "an interrupted reply is short on purpose");
            string summary = logger.InfoMessages.Find(message => message.Contains("Response complete:"));
            Assert.IsNotNull(summary);
            StringAssert.Contains("missingFrames=0, missingTail=0,", summary);
            StringAssert.Contains("reason=Interrupted", summary);
        }

        [Test]
        public void CancelledReplyWithShortTimeline_ReportsNoTail()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);
            // The stats record a 26-frame timeline, then the server cuts the reply after index 7.
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 26, 8, 1600, 433d, 433d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 10), 7, "test"));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            bridge.Tick(0f);

            Assert.IsEmpty(logger.WarningMessages, "a cancelled reply is short on purpose");
            List<string> summaries = logger.InfoMessages.FindAll(message => message.Contains("Response complete:"));
            Assert.AreEqual(1, summaries.Count);
            StringAssert.Contains("missingFrames=0, missingTail=0,", summaries[0]);
            StringAssert.Contains("reason=CancelledTruncate", summaries[0]);
        }

        [Test]
        public void StatsForAnotherOwner_DoNotCreateATail()
        {
            TestLogger logger = new() { Level = LogLevel.Info };
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, logger: logger);
            bridge.Bind(eventHub, () => "char-1");

            eventHub.Publish(LipSyncPackedDataReceived.Create(
                "char-1", "participant-1", CreateDiagnosticsChunk()));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 8, 8, 1600, 133d, 133d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 9)));
            // A longer reply's stats arrive inside the grace window; they must not replace the active reply's.
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", 26, 26, 1600, 433d, 433d, 60d, new LipSyncResponseOwner("response-2", 2, 0, 9)));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);
            for (int i = 0; i < 5 && engine.State == PlaybackState.FadingOut; i++)
                engine.Tick(10d, LipSyncConstants.MaxDeltaTimeForFade);
            bridge.Tick(0f);

            Assert.IsEmpty(logger.WarningMessages);
            string summary = logger.InfoMessages.Find(message => message.Contains("Response complete:"));
            Assert.IsNotNull(summary);
            StringAssert.Contains("missingFrames=0, missingTail=0,", summary);
            StringAssert.Contains("reason=StatsGrace", summary);
        }

        private static LipSyncPackedChunk CreateDiagnosticsChunk(
            string responseId = "response-1",
            int turnId = 1,
            int startFrameIndex = 0,
            int sequence = 1)
        {
            float[][] frames = new float[8][];
            for (int i = 0; i < frames.Length; i++) frames[i] = new[] { i / 8f };

            return new LipSyncPackedChunk(
                LipSyncProfileId.ARKit,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, turnId, 0, sequence),
                startFrameIndex);
        }
    }
}
