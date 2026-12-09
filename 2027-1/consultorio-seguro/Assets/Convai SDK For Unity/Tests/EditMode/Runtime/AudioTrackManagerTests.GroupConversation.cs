using System.Collections.Generic;
using System.Reflection;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Character audio in a group conversation, through the room manager: barge-in stays out of the way of the
    ///     press mute gate, and a press fades only the audio that is audible.
    /// </summary>
    public partial class AudioTrackManagerTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void GroupConversation_VoiceActivity_NeitherDucksRestoresNorInterrupts(bool sessionStarted)
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            EventHub eventHub = CreateRoomWithBargeIn(coordinator, out ConvaiRoomManager room);
            var sent = new List<string>();
            eventHub.Subscribe<OutboundRtviMessageSent>(message => sent.Add(message.MessageType));
            room.BindConnection(new TestRoomController(new RTVIHandler(
                new ProtocolGateway(),
                new MockRealtimeTransport(),
                _agentRegistry,
                new SilentPlayerSession(),
                new RecordingUnityScheduler(),
                _logger,
                eventHub)));
            SetGroupConversationRequest(room, new GroupConversationConnectRequest());
            if (sessionStarted)
                SetGroupConversation(room, new GroupConversationSession("room-1",
                    new[] { new GroupMember("membership-1", "test-char-1", null) }, room, room, null));
            eventHub.Publish(ReplySpeech("test-char-1", true, "turn-1"));

            eventHub.Publish(VoiceActivity(ClientVoiceActivityStage.Candidate));
            eventHub.Publish(VoiceActivity(ClientVoiceActivityStage.Confirmed));
            eventHub.Publish(VoiceActivity(ClientVoiceActivityStage.Cancelled));
            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));

            Assert.AreEqual(0, playbackStream.DuckCount);
            Assert.AreEqual(0, playbackStream.CommitCount);
            Assert.AreEqual(0, playbackStream.RestoreCount);
            Assert.That(sent, Is.Empty, "no interrupt-bot");

            // The same voice outside a group conversation ducks: the gate, not the setup, kept the audio alone.
            room.GroupConversationSession?.Dispose();
            SetGroupConversation(room, null);
            SetGroupConversationRequest(room, null);
            eventHub.Publish(VoiceActivity(ClientVoiceActivityStage.Candidate));
            Assert.AreEqual(1, playbackStream.DuckCount);
        }

        [Test]
        public void GroupConversation_Silence_FadesAnAudibleMember_AndCutsAnIdleOneAtOnce()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "test-char-1", "test-char-2" },
                out Dictionary<string, TestPlaybackAudioStream> streams);
            streams["test-char-2"].RaisePlaybackStopped();
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            EventHub eventHub = CreateRoomWithBargeIn(coordinator, out ConvaiRoomManager room);
            SetRoomField(room, "_audioTrackManager", manager);
            var lipSyncStops = new List<string>();
            eventHub.Subscribe<CharacterLipSyncStopRequested>(stop => lipSyncStops.Add(stop.CharacterId));
            var audio = (IGroupConversationAudio)room;

            audio.Silence("test-char-1");
            audio.Silence("test-char-2");

            Assert.AreEqual(1, streams["test-char-1"].CommitCount);
            Assert.AreEqual(0.1f, streams["test-char-1"].LastDurationSeconds, 1e-6f);
            Assert.AreEqual(1, streams["test-char-2"].CommitCount,
                "an idle member is cut too, so audio already on its way never plays");
            Assert.AreEqual(0f, streams["test-char-2"].LastDurationSeconds,
                "a fade on an idle stream would let stale audio prime and play");
            Assert.That(lipSyncStops, Is.EqualTo(new[] { "test-char-1", "test-char-2" }));
        }

        private static ClientVoiceActivityStateChanged VoiceActivity(ClientVoiceActivityStage stage) =>
            new(stage, 0.9f, isAcousticEchoCancellationActive: true);

        private static void SetGroupConversation(ConvaiRoomManager room, GroupConversationSession session) =>
            typeof(ConvaiRoomManager)
                .GetProperty(nameof(ConvaiRoomManager.GroupConversationSession),
                    BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetSetMethod(nonPublic: true)!
                .Invoke(room, new object[] { session });

        private static void SetGroupConversationRequest(ConvaiRoomManager room, GroupConversationConnectRequest request) =>
            room.ConnectionRuntime.ActiveGroupConversationRequest = request;
    }
}
