using System;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.Protocol.LipSync;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.LipSync
{
    /// <summary>
    ///     The owner-less local stop a group conversation press raises: it cuts whatever response is on stage and
    ///     must neither revive it from late chunks nor start the response parked behind it.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ConvaiLipSyncBridgeStopTests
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
        public void StopMidResponse_FadesAndDropsLateChunksOfThatResponse()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);

            _eventHub.Publish(CharacterLipSyncStopRequested.Create("char-2"));
            Assert.AreEqual(PlaybackState.Playing, _engine.State, "another character's stop is not this one's");

            _eventHub.Publish(CharacterLipSyncStopRequested.Create("CHAR-1"));
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);

            // The engine ignores frames while it fades, so only the checks after the fade show the owner was retired.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 12, "response-1", 1, 0, 2)));
            RunFadeToIdle();
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 24, "response-1", 1, 0, 3)));
            bridge.Tick(1f / 60f);
            Assert.AreEqual(PlaybackState.Idle, _engine.State, "the cut response must not be adopted again");
            Assert.AreEqual(0f, _engine.TotalIngressDuration, 0.0001f);
        }

        [Test]
        public void StopMidResponse_DropsTheParkedResponseAndItsLateChunks()
        {
            using ConvaiLipSyncBridge bridge = new(_engine, LipSyncProfileId.ARKit);
            bridge.Bind(_eventHub, () => "char-1");
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(12, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _engine.Tick(0.02d, 1f / 60f);
            // Send-ahead parks response-2 while response-1 is audible.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));

            _eventHub.Publish(CharacterLipSyncStopRequested.Create("char-1"));
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State, "a stop fades rather than starting the next response");

            RunFadeToIdle();
            // With nothing on stage, a late chunk of the dropped response would otherwise be adopted.
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 30, "response-2", 2, 0, 2)));
            bridge.Tick(1f / 60f);
            PublishSpeechState(true, "response-2");

            Assert.AreEqual(PlaybackState.Idle, _engine.State,
                "the response parked behind the cut line belongs to it and must not play");
            Assert.AreEqual(0f, _engine.TotalIngressDuration, 0.0001f);
        }

        private void PublishSpeechState(bool isSpeaking, string responseId = null) =>
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", isSpeaking, new LipSyncResponseOwner(responseId, null, null),
                DateTime.UtcNow));

        private void RunFadeToIdle()
        {
            for (int i = 0; i < 60 && _engine.State != PlaybackState.Idle; i++)
                _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Idle, _engine.State, "the fade must complete");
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
    }
}
