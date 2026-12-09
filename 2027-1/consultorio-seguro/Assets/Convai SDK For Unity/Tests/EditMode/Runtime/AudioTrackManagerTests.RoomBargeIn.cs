using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>Barge-in driven through the room manager's event bridges and its audio adapter.</summary>
    public partial class AudioTrackManagerTests
    {
        [Test]
        public void ConvaiRoomManager_OnDeviceSpeechInANativePause_SendsInterruptBot()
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

            eventHub.Publish(ReplySpeech("test-char-1", true, "turn-1"));
            eventHub.Publish(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);
            Assert.IsTrue(coordinator.IsReplyPaused, "on-device detection keeps listening through the pause");
            eventHub.Publish(new ClientVoiceActivityStateChanged(
                ClientVoiceActivityStage.Confirmed,
                0.9f,
                isAcousticEchoCancellationActive: true));

            CollectionAssert.AreEqual(new[] { "interrupt-bot" }, sent);
            Assert.AreEqual(1, playbackStream.CommitCount);
        }

        [Test]
        public void ConvaiRoomManager_ForwardsTurnCompletedToBargeIn()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream _);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            EventHub eventHub = CreateRoomWithBargeIn(coordinator, out _);

            eventHub.Publish(ReplySpeech("test-char-1", true, "turn-1"));
            eventHub.Publish(ReplySpeech("test-char-1", false, "turn-1"));
            Assert.IsTrue(coordinator.HasActivePlayback);

            eventHub.Publish(ReplyCompleted("test-char-1", "turn-1"));

            Assert.IsFalse(coordinator.HasActivePlayback);
        }

        [Test]
        public void ConvaiRoomManager_DetachedBridges_NoLongerForwardTurnCompleted()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream _);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            EventHub eventHub = CreateRoomWithBargeIn(coordinator, out ConvaiRoomManager room);
            eventHub.Publish(ReplySpeech("test-char-1", true, "turn-1"));

            typeof(ConvaiRoomManager)
                .GetMethod("DetachRuntimeEventBridges", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(room, null);
            eventHub.Publish(ReplyCompleted("test-char-1", "turn-1"));

            Assert.IsTrue(coordinator.HasActivePlayback);
        }

        [Test]
        public async Task RoomAudioRuntimeAdapter_Detector_ListensThroughAPausedReplyAndHoldsOffOverAudio()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            TurnTakingOptions options = TurnTakingOptions.CreateHandsFreeDefault();
            options.BargeIn.ClientDetection = ClientBargeInMode.Silero;
            var detectorFactory = new CapturingDetectorFactory();
            IClientVoiceActivityDetectorFactory registeredFactory = ClientVoiceActivityDetectorFactoryRegistry.Factory;
            ClientVoiceActivityDetectorFactoryRegistry.Factory = detectorFactory;
            _ = UnityScheduler.Instance;
            try
            {
                RoomAudioRuntimeAdapter adapter = await StartAdapterWithPcmMicrophoneAsync(
                    manager,
                    coordinator,
                    TurnTakingOptionsResolver.ResolveFromSource(options),
                    new EventHub(new ImmediateUnityScheduler()),
                    new PcmMicrophone());
                Func<bool> shouldProcess = detectorFactory.ShouldProcess;
                Assert.IsNotNull(shouldProcess, "the detector started");

                Assert.IsFalse(shouldProcess(), "the character's audio starts the holdoff");

                coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
                coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
                PauseLikeNativePlayback(playbackStream);
                Assert.IsTrue(shouldProcess(), "a paused reply is listened through");

                Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
                Assert.IsFalse(shouldProcess(), "an interrupted reply has nothing left to interrupt");

                await adapter.StopListeningAsync(default);
            }
            finally
            {
                ClientVoiceActivityDetectorFactoryRegistry.Factory = registeredFactory;
                UnityScheduler.Shutdown();
            }
        }

        [Test]
        public async Task RoomAudioRuntimeAdapter_SilentDuckInAPause_LeavesTheLevelGateListening()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var microphone = new PcmMicrophone();
            _ = UnityScheduler.Instance;
            try
            {
                RoomAudioRuntimeAdapter adapter = await StartAdapterWithPcmMicrophoneAsync(
                    manager,
                    coordinator,
                    ResolvedTurnTakingOptions.DefaultHandsFree,
                    eventHub,
                    microphone);
                var playerActivity = new List<bool>();
                eventHub.Subscribe<LocalPlayerActivityChanged>(activity => playerActivity.Add(activity.IsActive));

                adapter.RefreshMicrophoneEchoSuppression();
                microphone.Speak();
                CollectionAssert.IsEmpty(playerActivity, "the character's audio is coming out of the speakers");

                coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
                coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
                PauseLikeNativePlayback(playbackStream);
                Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
                adapter.RefreshMicrophoneEchoSuppression();
                microphone.Speak();

                CollectionAssert.AreEqual(new[] { true }, playerActivity, "a silent duck plays nothing to suppress");

                await adapter.StopListeningAsync(default);
            }
            finally
            {
                UnityScheduler.Shutdown();
            }
        }

        private static TestMicrophoneSourceFactory<IMicrophoneSource> SingleMicrophoneFactory(
            IMicrophoneSource microphone) =>
            new(_ => microphone) { Devices = new[] { microphone.DeviceName } };

        private async Task<RoomAudioRuntimeAdapter> StartAdapterWithPcmMicrophoneAsync(
            AudioTrackManager manager,
            BargeInCoordinator coordinator,
            ResolvedTurnTakingOptions options,
            IEventHub eventHub,
            PcmMicrophone microphone,
            IMicrophoneSourceFactory microphoneFactory = null)
        {
            _nullRoom = new TestRoomFacade("room") { LocalParticipant = new PublishingParticipant() };
            var adapter = new RoomAudioRuntimeAdapter(
                () => manager,
                () => new TestRoomController(null),
                () => microphoneFactory ?? SingleMicrophoneFactory(microphone),
                _ => { },
                () => null,
                () => options,
                () => null,
                () => null,
                () => eventHub,
                () => null,
                () => coordinator.IsReplyPaused,
                permissionService: new MockPermissionService());
            await adapter.StartListeningAsync(default);
            return adapter;
        }

        private EventHub CreateRoomWithBargeIn(BargeInCoordinator coordinator, out ConvaiRoomManager room)
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            room = go.AddComponent<ConvaiRoomManager>();
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            room.InjectDependencies(TestRoomManagerDependencies.Create(eventHub, _logger));
            SetRoomField(room, "_bargeInCoordinator", coordinator);
            return eventHub;
        }

        private static void SetRoomField(ConvaiRoomManager room, string fieldName, object value) =>
            typeof(ConvaiRoomManager)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(room, value);

        private sealed class CapturingDetectorFactory : IClientVoiceActivityDetectorFactory
        {
            public Func<bool> ShouldProcess { get; private set; }

            public IClientVoiceActivityDetector Create(IMicrophonePcmSource source, GameObject host,
                Func<bool> shouldProcess, Action<ClientVoiceActivityStateChanged> stateChanged, ILogger logger)
            {
                ShouldProcess = shouldProcess;
                return new Detector();
            }

            private sealed class Detector : IClientVoiceActivityDetector
            {
                public void Dispose() { }
            }
        }

        // A microphone without echo cancellation that hands its PCM to the level gate.
        private class PcmMicrophone : IMicrophoneSource, IMicrophonePcmSource
        {
            public event Action<float[], int, int> PcmFrame;
            public virtual bool IsAcousticEchoCancellationActive => false;
            public string Name => "Test microphone";
            public string DeviceName => Name;
            public int DeviceIndex => 0;
            public bool IsCapturing { get; private set; }
            public bool IsMuted { get; set; }
            public bool EnableAcousticEchoCancellation { get; set; }
            public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated { add { } remove { } }
            public int StartCount { get; private set; }
            public virtual void StartCapture()
            {
                IsCapturing = true;
                StartCount++;
            }
            public void StopCapture() => IsCapturing = false;
            public void Dispose() { }

            // A quiet window for the noise floor, then the player speaking up.
            public void Speak()
            {
                Window(0.01f);
                for (int i = 0; i < MicrophoneLevelGate.AttackWindows; i++)
                    Window(0.08f);
            }

            private void Window(float level)
            {
                var samples = new float[MicrophoneLevelGate.WindowSamples];
                Array.Fill(samples, level);
                PcmFrame?.Invoke(samples, 1, MicrophoneLevelGate.DefaultSampleRate);
            }
        }

        private sealed class PublishingParticipant : ILocalParticipant
        {
            public string Sid => "local";
            public string Identity => Sid;
            public string Name => Sid;
            public ParticipantMetadata Metadata => default;
            public IReadOnlyList<ILocalTrack> LocalTracks => Array.Empty<ILocalTrack>();
            public event Action<ILocalTrack> TrackPublished { add { } remove { } }
            public event Action<ILocalTrack> TrackUnpublished { add { } remove { } }
            public Task<ILocalAudioTrack> PublishAudioTrackAsync(IAudioSource source,
                AudioPublishOptions options = default, CancellationToken ct = default)
            {
                source.StartCapture();
                return Task.FromResult<ILocalAudioTrack>(new PublishedAudioTrack(source));
            }
            public Task<ILocalVideoTrack> PublishVideoTrackAsync(IVideoSource source,
                VideoPublishOptions options = default, CancellationToken ct = default) => throw new NotSupportedException();
            public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default) => Task.CompletedTask;
            public void SetAudioMuted(bool muted) { }
            public void SetVideoMuted(bool muted) { }
        }

        private sealed class PublishedAudioTrack : ILocalAudioTrack
        {
            public PublishedAudioTrack(IAudioSource source) => Source = source;
            public string Sid => "audio";
            public string Name => Sid;
            public TrackKind Kind => TrackKind.Audio;
            public bool IsMuted { get; private set; }
            public bool IsPublished => true;
            public IAudioSource Source { get; }
            public event Action<bool> MuteChanged { add { } remove { } }
            public void SetMuted(bool muted) => IsMuted = muted;
        }

        private sealed class SilentPlayerSession : IPlayerSession
        {
            public string PlayerId => "player-1";
            public string PlayerName => "Player";
        }
    }
}
