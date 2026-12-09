using System;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.Protocol.LipSync;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.LipSync
{
    [TestFixture]
    [Category("Integration")]
    public class ConvaiLipSyncBridgeTests
    {
        [Test]
        public void Bind_WithMatchingCharacterAndProfile_BeginsBufferingWhenDataArrives()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));

            // Assert
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
            Assert.Greater(engine.BufferedDuration, 0f);
        }

        [Test]
        public void Bind_WithMismatchedProfile_DropsDataAndKeepsEngineIdle()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.MetaHuman, 3)));

            // Assert
            Assert.AreEqual(PlaybackState.Idle, engine.State);
            Assert.AreEqual(0f, engine.BufferedDuration, 0.0001f);
        }

        [Test]
        public void Bind_WhenEventCharacterIdIsEmpty_DropsEventAndKeepsEngineIdle()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create(string.Empty, "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));

            // Assert
            Assert.AreEqual(PlaybackState.Idle, engine.State);
            Assert.AreEqual(0f, engine.BufferedDuration, 0.0001f);
        }

        [Test]
        public void Bind_WhenEventCharacterIdTargetsDifferentCharacter_DropsEventAndKeepsEngineIdle()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-2", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));

            // Assert
            Assert.AreEqual(PlaybackState.Idle, engine.State);
            Assert.AreEqual(0f, engine.BufferedDuration, 0.0001f);
        }

        [Test]
        public void Bind_WithCharacterMatcher_RoutesByMatcherInsteadOfBoundCharacterId()
        {
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1", id => id == "participant-1");

            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));
            Assert.AreEqual(PlaybackState.Idle, engine.State);

            eventHub.Publish(LipSyncPackedDataReceived.Create("participant-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
        }

        [Test]
        public void OnAudioPlaybackStateChanged_WhenPlaybackStarts_AllowsEngineToEnterPlaying()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsTrue(updated);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnPackedDataReceived_WhenPlaybackStartedBeforeFirstChunk_ReappliesGateAndEntersPlaying()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsTrue(updated);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnPackedDataReceived_WhenPlaybackHadStoppedBeforeFirstChunk_RemainsBuffering()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsFalse(updated);
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
        }

        [Test]
        public void OnAudioPlaybackStateChanged_WhenWebGLPlaybackStartsBeforeSpeech_AllowsEngineToEnterPlaying()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            MockRoomAudioService roomAudioService = new()
            {
                RequiresUserGestureForAudio = true, IsAudioPlaybackActive = true
            };
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));

            // Act
            bool updated = engine.Tick(0.02d, 1f / 60f);
            PublishSpeechState(eventHub, true);

            // Assert
            Assert.IsTrue(updated);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnPackedDataReceived_WhenWebGLSpeechAndPlaybackArriveBeforeFirstChunk_ReappliesGateAndEntersPlaying()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            MockRoomAudioService roomAudioService = new()
            {
                RequiresUserGestureForAudio = true, IsAudioPlaybackActive = true
            };
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            PublishSpeechState(eventHub, true);
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsTrue(updated);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnAudioPlaybackStateChanged_WhenIndexedPlaybackStops_DoesNotFadeBufferedAheadData()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 12, 0, "response-1", 1, 0, 1)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, engine.State);

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));

            // Assert
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnAudioPlaybackStateChanged_WhenIndexedCompletionIsPending_PreservesFramesUntilStallTimeout()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 12, 0, "response-1", 1, 0, 1)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.1d, 1f / 60f);
            engine.Tick(0.12d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
            Assert.Greater(engine.OutputValues[0], 0f);
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1",
                "participant-1",
                12,
                12,
                200,
                200d,
                200d,
                60d));

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-1"));

            // A stop signal can be a pause even after stats. Preserve the pose and buffered tail.
            Assert.AreEqual(PlaybackState.Playing, engine.State);
            Assert.Greater(engine.BufferedDuration, 0f);
            bridge.Tick(0.41f);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
            bridge.Tick(0.6f);
            Assert.AreEqual(PlaybackState.FadingOut, engine.State,
                "the pre-bind wall clock with no resumed audio still needs bounded completion");
            for (int i = 0; i < 30; i++)
                engine.Tick(0.1d, 1f / 60f);
            bridge.Tick(1f / 60f);
            Assert.AreEqual(PlaybackState.Idle, engine.State);
            Assert.AreEqual(0f, engine.OutputValues[0], 0.0001f);
        }

        [Test]
        public void OnResponseLifecycleChanged_WhenIndexedStreamStops_DoesNotMarkStreamEnd()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 8, 0, "response-1", 1, 0, 1)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);

            // Act
            PublishSpeechState(eventHub, false);
            engine.Tick(10d, 1f / 60f);

            // Assert
            Assert.AreEqual(PlaybackState.Starving, engine.State);
        }

        [Test]
        public void OnResponseLifecycleChanged_WhenIndexedStreamStartsWithoutAudioPlaybackEvent_KeepsPlaybackBuffered()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 12, 0, "response-1", 1, 0, 1)));
            Assert.AreEqual(PlaybackState.Buffering, engine.State);

            // Act
            PublishSpeechState(eventHub, true);
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsFalse(updated);
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
        }

        [Test]
        public void OnAudioPlaybackStateChanged_WhenIndexedStreamBuffered_StartsPlaybackGate()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 12, 0, "response-1", 1, 0, 1)));
            PublishSpeechState(eventHub, true);
            Assert.AreEqual(PlaybackState.Buffering, engine.State);

            // Act
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsTrue(updated);
            Assert.AreEqual(PlaybackState.Playing, engine.State);
        }

        [Test]
        public void OnBlendshapeTurnStatsReceived_WhenIndexedFrameCountsMatch_MarksStreamEnd()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 8, 0, "response-1", 1, 0, 1)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);

            // Act
            eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1",
                "participant-1",
                8,
                8,
                1600,
                200d,
                200d,
                60d));
            bridge.Tick(0.5f);
            engine.Tick(10d, 1f / 60f);

            // Assert
            Assert.AreEqual(PlaybackState.FadingOut, engine.State);
        }

        [Test]
        public void OnTimelineResetRequested_WhenActiveIndexedOwnerMatchesWithoutValidThrough_FadesSmoothly()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(LipSyncProfileId.ARKit, 8, 0, "response-1", 1, 0, 1)));
            eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            engine.Tick(0.02d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, engine.State);

            // Act
            eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1",
                "participant-1",
                new LipSyncResponseOwner("response-1", 1, 0, 2),
                null,
                "interrupt"));

            // Assert
            Assert.AreEqual(PlaybackState.FadingOut, engine.State);
        }

        [Test]
        public void OnPackedDataReceived_WhenWebGLAudioIsAlreadyActive_RemainsBufferingWithoutCharacterAudioEvent()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            MockRoomAudioService roomAudioService = new()
            {
                RequiresUserGestureForAudio = true, IsAudioPlaybackActive = true
            };
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsFalse(updated);
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
        }

        [Test]
        public void OnPackedDataReceived_WhenWebGLAudioIsInactive_RemainsBuffering()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            MockRoomAudioService roomAudioService = new()
            {
                RequiresUserGestureForAudio = true, IsAudioPlaybackActive = false
            };
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit, roomAudioService);
            bridge.Bind(eventHub, () => "char-1");

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 12)));
            bool updated = engine.Tick(0.02d, 1f / 60f);

            // Assert
            Assert.IsFalse(updated);
            Assert.AreEqual(PlaybackState.Buffering, engine.State);
        }

        [Test]
        public void Unbind_AfterBinding_IgnoresSubsequentEvents()
        {
            // Arrange
            LipSyncPlaybackEngine engine = new(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            EventHub eventHub = new(new ImmediateUnityScheduler());
            using ConvaiLipSyncBridge bridge = new(engine, LipSyncProfileId.ARKit);
            bridge.Bind(eventHub, () => "char-1");
            bridge.Unbind();

            // Act
            eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateChunk(LipSyncProfileId.ARKit, 3)));

            // Assert
            Assert.AreEqual(PlaybackState.Idle, engine.State);
        }

        private static void PublishSpeechState(EventHub eventHub, bool isSpeaking) =>
            eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", isSpeaking, default(LipSyncResponseOwner), DateTime.UtcNow));

        private static LipSyncPackedChunk CreateChunk(LipSyncProfileId profileId, int frameCount) =>
            CreateIndexedChunk(profileId, frameCount, 0, "response-1", 1, 0, 1);

        private static LipSyncPackedChunk CreateIndexedChunk(
            LipSyncProfileId profileId,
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
                profileId,
                60f,
                new[] { "jawOpen" },
                frames,
                new LipSyncResponseOwner(responseId, neuroSyncTurnId, epoch, sequence),
                startFrameIndex);
        }
    }
}
