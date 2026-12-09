using System;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Protocol.LipSync;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.LipSync
{
    /// <summary>
    ///     A server cancel with no valid_through for a response the server had already finished: sent when the
    ///     same character's next group line begins. The voice tail is still playing, so the mouth must follow
    ///     it to the last frame; every cancel that can still cut the voice, and every cancel outside a group
    ///     conversation, keeps hard-resetting.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ConvaiLipSyncBridgeCompletedCancelTests
    {
        // The captured line: 145 frames at 60 fps, 2.417 s.
        private const int FrameCount = 145;

        private LipSyncPlaybackEngine _engine;
        private EventHub _eventHub;
        private MockRoomAudioService _roomAudio;
        private TestLogger _logger;
        private ActiveRoomScope _room;
        private GroupConversationSession _groupSession;

        [SetUp]
        public void SetUp()
        {
            _engine = new LipSyncPlaybackEngine(new LipSyncEngineConfig(timeOffsetSeconds: 0f));
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _roomAudio = new MockRoomAudioService
            {
                AudioTimeline = CreateAudioTimeline(1000, AudioTimelinePlaybackState.Playing)
            };
            _logger = new TestLogger { Level = Convai.Domain.Logging.LogLevel.Info };
        }

        [TearDown]
        public void TearDown()
        {
            if (_room == null) return;

            _room.Dispose();
            _groupSession.Dispose();
            _room = null;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FinishedGroupLine_CancelWithoutValidThrough_PlaysToTheAudioBoundary(bool synthesized)
        {
            // The captured order: matched stats, the grace window, then the speech stop and the clean
            // completion once the server's playout drained, then the next line's cancel.
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            _eventHub.Publish(CharacterTurnCompleted.Create("char-1", "participant-1", false, "response-1",
                turnId: "turn-1", isSynthesized: synthesized));

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.Playing, _engine.State, "the cancel must not fade a finished response");
            Assert.AreEqual(FrameCount / 60f, _engine.TotalIngressDuration, 0.001f, "every received frame is kept");
            Assert.IsTrue(bridge.GetSpeechPlaybackReading(1d).HasResponse);

            // The voice tail is still playing: the mouth follows it to the last frame...
            _roomAudio.AudioTimeline = CreateAudioTimeline(1000 + 2390, AudioTimelinePlaybackState.Playing);
            bridge.Tick(1f / 60f);
            Assert.IsTrue(_engine.Tick(2.39d, 1f / 60f));
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
            Assert.Greater(_engine.OutputValues[0], 0.95f, "the last frames must actually be shown");

            // ...and fades only once it is past it.
            _engine.Tick(2.5d, 1f / 60f);
            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            RunFadeToIdle(bridge);
            Assert.IsFalse(bridge.GetSpeechPlaybackReading(2.5d).HasResponse, "the response retires after the boundary");

            Assert.IsTrue(_logger.InfoMessages.Exists(message =>
                    message.Contains("reason='interruption_after_completion'") &&
                    message.Contains("keptThrough=144") &&
                    message.Contains("action=TruncateAfter")),
                "a cancel hitting the active response logs its reason at Info");
            Assert.IsTrue(_logger.InfoMessages.Exists(message => message.Contains("reason=CancelledTruncate")));
            Assert.IsFalse(_logger.InfoMessages.Exists(message => message.Contains("reason=CancelledReset")));
        }

        // A character spawned, or its lip sync enabled, while a group conversation runs is in it from the start.
        [Test]
        public void FinishedGroupLine_BoundWhileAGroupConversationRuns_PlaysToTheAudioBoundary()
        {
            StartGroupConversation();
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            PublishTurnCompleted();

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.Playing, _engine.State, "the cancel must not fade a finished response");
            Assert.IsTrue(_logger.InfoMessages.Exists(message => message.Contains("reason=CancelledTruncate")));
        }

        [Test]
        public void CancelBeforeTurnStats_StillHardResets()
        {
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            Assert.IsFalse(bridge.GetSpeechPlaybackReading(1d).HasResponse);
            Assert.IsTrue(_logger.InfoMessages.Exists(message =>
                message.Contains("reason='interruption_after_completion'") && message.Contains("action=HardReset")));
            Assert.IsTrue(_logger.InfoMessages.Exists(message => message.Contains("reason=CancelledReset")));
        }

        [Test]
        public void CancelAfterMatchedStats_BeforeTheTurnCompletes_StillHardResets()
        {
            // Turn stats lead the end of playout by 1.3-2.0 s. A server interruption in that window cuts the voice
            // and sends its speech stop before the cancel; the mouth must stop with the voice.
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            Assert.IsFalse(bridge.GetSpeechPlaybackReading(1d).HasResponse);
        }

        [TestCase(true, false, false, "response-1")]
        [TestCase(false, true, false, "response-1")]
        [TestCase(false, false, false, "response-0")]
        public void CancelAfterACompletionThatIsNotThisLinesCleanEnd_StillHardResets(
            bool interrupted, bool aborted, bool synthesized, string responseId)
        {
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            _eventHub.Publish(CharacterTurnCompleted.Create("char-1", "participant-1", interrupted, responseId,
                aborted, aborted ? "audio_delivery_failed" : null, "turn-1", synthesized));

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [TestCase(FrameCount, FrameCount, true)]
        [TestCase(FrameCount, FrameCount - 5, false)]
        public void CancelAfterInterruptedOrShortStats_StillHardResets(int total, int received, bool interrupted)
        {
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(total, received, interrupted);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            PublishTurnCompleted();

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FinishedResponse_OutsideAGroupConversation_StillHardResets(bool groupConversationEnded)
        {
            // In 1:1 the player's barge-in reaches lip sync only as this cancel, so it keeps hard-resetting.
            using ConvaiLipSyncBridge bridge = CreateBridge();
            if (groupConversationEnded)
            {
                StartGroupConversation();
                _room.SetGroupConversationSession(null);
            }

            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            PublishTurnCompleted();

            PublishCancel(null);

            Assert.AreEqual(PlaybackState.FadingOut, _engine.State);
            Assert.IsTrue(_logger.InfoMessages.Exists(message => message.Contains("reason=CancelledReset")));
        }

        [Test]
        public void CancelWithValidThrough_AfterFinishedResponse_KeepsOnlyTheReleasedFrames()
        {
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            PublishTurnCompleted();

            PublishCancel(59);

            Assert.AreEqual(1f, _engine.TotalIngressDuration, 0.001f, "the server's valid_through still wins");
            Assert.IsTrue(_logger.InfoMessages.Exists(message =>
                message.Contains("validThrough=59") && message.Contains("keptThrough=59")));
        }

        [Test]
        public void FinishedMarks_DoNotCarryOverToTheNextOwner()
        {
            var assembler = new LipSyncTimelineAssembler();
            assembler.AddChunk(CreateIndexedChunk(12, 0, "response-1", 1, 0, 1));
            assembler.MarkActiveOwnerStatsMatched();
            assembler.MarkActiveOwnerTurnCompleted();
            Assert.AreEqual(LipSyncTimelineAssemblerAction.OwnerChanged,
                assembler.AddChunk(CreateIndexedChunk(12, 0, "response-2", 2, 0, 1)).Action);

            LipSyncTimelineAssemblerResult result = assembler.CancelOwner(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-2", 2, 0, 2), null, "interruption_after_completion"));

            Assert.AreEqual(LipSyncTimelineAssemblerAction.HardReset, result.Action);
        }

        [Test]
        public void NextResponse_WhileTheKeptTailDrains_StartsAFreshStream()
        {
            using ConvaiLipSyncBridge bridge = CreateBridge();
            StartGroupConversation();
            StartResponse();
            PublishTurnStats(FrameCount, FrameCount);
            bridge.Tick(0.41f);
            PublishSpeechStopped();
            PublishTurnCompleted();
            PublishCancel(null);
            Assert.AreEqual(PlaybackState.Playing, _engine.State, "the kept tail is still draining");

            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(30, 0, "response-2", 2, 0, 1)));

            Assert.AreEqual(30 / 60f, _engine.TotalIngressDuration, 0.001f,
                "the next response's frames start their own timeline instead of overwriting the tail's");
        }

        private ConvaiLipSyncBridge CreateBridge()
        {
            var bridge = new ConvaiLipSyncBridge(_engine, LipSyncProfileId.ARKit, _roomAudio, _logger);
            bridge.Bind(_eventHub, () => "char-1");
            return bridge;
        }

        private void StartGroupConversation()
        {
            _groupSession = new GroupConversationSession("room-1", new[] { new GroupMember("m-1", "char-1", null) },
                new RecordingGroupSender(), new RecordingGroupAudio(), null);
            _room = new ActiveRoomScope();
            _room.SetGroupConversationSession(_groupSession);
        }

        /// <summary>The response is on screen and audible, one second into its audio.</summary>
        private void StartResponse()
        {
            _eventHub.Publish(LipSyncPackedDataReceived.Create("char-1", "participant-1",
                CreateIndexedChunk(FrameCount, 0, "response-1", 1, 0, 1)));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("char-1"));
            _roomAudio.AudioTimeline = CreateAudioTimeline(2000, AudioTimelinePlaybackState.Playing);
            _engine.Tick(1d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Playing, _engine.State);
        }

        private void PublishTurnStats(int total, int received, bool interrupted = false) =>
            _eventHub.Publish(BlendshapeTurnStatsReceived.Create(
                "char-1", "participant-1", total, received, 0, 1560d, 2420d, 60d, new LipSyncResponseOwner("response-1", 1, 0, 2), interrupted));

        private void PublishSpeechStopped()
        {
            var owner = new LipSyncResponseOwner("response-1", 1, 0, 3);
            _eventHub.Publish(new LipSyncResponseLifecycleChanged(
                "char-1", "participant-1", false, in owner, DateTime.UtcNow));
        }

        private void PublishTurnCompleted() =>
            _eventHub.Publish(CharacterTurnCompleted.Create("char-1", "participant-1", false, "response-1",
                turnId: "turn-1"));

        private void PublishCancel(int? validThrough) =>
            _eventHub.Publish(LipSyncTimelineResetRequested.Create(
                "char-1", "participant-1", new LipSyncResponseOwner("response-1", 1, 0, 4), validThrough, "interruption_after_completion"));

        private void RunFadeToIdle(ConvaiLipSyncBridge bridge)
        {
            for (int i = 0; i < 60 && _engine.State != PlaybackState.Idle; i++)
                _engine.Tick(10d, 1f / 60f);
            Assert.AreEqual(PlaybackState.Idle, _engine.State, "the fade must complete");
            bridge.Tick(1f / 60f);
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

        private static AudioTimelineSnapshot CreateAudioTimeline(long absoluteSourceFrame,
            AudioTimelinePlaybackState state) =>
            new(absoluteSourceFrame, 1000, 1, 1, 0, state, absoluteSourceFrame, absoluteSourceFrame, 0, 0, 0);
    }
}
