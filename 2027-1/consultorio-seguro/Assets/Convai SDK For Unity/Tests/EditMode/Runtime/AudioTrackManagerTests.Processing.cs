using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Convai.Transport.Native;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    public partial class AudioTrackManagerTests
    {
        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        [TestCase(false, true, false)]
        [TestCase(false, true, true)]
        [TestCase(true, false, false)]
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        [TestCase(true, true, true)]
        public void NativeProcessing_ResolvedControls_MapEachStageIndependently(bool aec, bool ns, bool agc)
        {
            var options = TurnTakingOptions.CreateHandsFreeDefault();
            options.LocalAudioPolicy.EnableAcousticEchoCancellation = aec;
            options.LocalAudioPolicy.EnableNoiseSuppression = ns;
            options.LocalAudioPolicy.EnableAutomaticGainControl = agc;
            var microphone = new ProcessingPcmMicrophone();
            RoomAudioRuntimeAdapter.ConfigureMicrophoneProcessing(microphone,
                TurnTakingOptionsResolver.ResolveFromSource(options));
            var native = NativeMicrophoneSource.CreateProcessingOptions(microphone.EnableAcousticEchoCancellation,
                microphone.EnableNoiseSuppression, microphone.EnableAutomaticGainControl);
            Assert.That(native.EchoCancellation, Is.EqualTo(aec));
            Assert.That(native.NoiseSuppression, Is.EqualTo(ns));
            Assert.That(native.AutoGainControl, Is.EqualTo(agc));
            Assert.That(microphone.AudioProcessingEnabled, Is.EqualTo(aec || ns || agc));
        }

        [TestCase(0, false)]
        [TestCase(99, false)]
        [TestCase(11025, false)]
        [TestCase(22050, false)]
        [TestCase(16000, true)]
        [TestCase(24000, true)]
        [TestCase(44100, true)]
        [TestCase(48000, true)]
        public void NativeDrainCapability_RejectsFormatsWithoutWholeTenMillisecondFrames(int rate, bool supported)
        {
            Assert.That(NativeMicrophoneSourceFactory.IsDirectCaptureFormat(rate), Is.EqualTo(supported));
        }

        [Test]
        public void ProcessingConfiguration_CustomMicrophoneWithoutOptionalInterface_RemainsCompatible()
        {
            var microphone = new PcmMicrophone();
            var options = TurnTakingOptions.CreateHandsFreeDefault();
            options.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
            options.LocalAudioPolicy.EnableAutomaticGainControl = true;
            RoomAudioRuntimeAdapter.ConfigureMicrophoneProcessing(microphone,
                TurnTakingOptionsResolver.ResolveFromSource(options));
            Assert.That(microphone.EnableAcousticEchoCancellation, Is.True);
            Assert.That(microphone, Is.Not.InstanceOf<IMicrophoneAudioProcessing>());
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task PttDrainStrategy_FollowsThePublishedSourceRatherThanTheFactory(bool direct)
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out _);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            var microphone = new ProcessingPcmMicrophone { SupportsCaptureDrain = direct };
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            _ = UnityScheduler.Instance;
            try
            {
                RoomAudioRuntimeAdapter adapter = await StartAdapterWithPcmMicrophoneAsync(manager, coordinator,
                    ResolvedTurnTakingOptions.DefaultHandsFree, eventHub, microphone);
                // The room drains a source that can, and waits the release tail for one that cannot.
                Assert.That(adapter.CaptureDrain, Is.EqualTo(direct ? CaptureDrainMode.SenderDrain : CaptureDrainMode.ReleaseTail));
                await adapter.StopListeningAsync(default);
                Assert.That(adapter.CaptureDrain, Is.EqualTo(CaptureDrainMode.Untracked), "with nothing published the next press opens one");
            }
            finally { UnityScheduler.Shutdown(); }
        }

        [UnityTest]
        public IEnumerator MicrophoneInvalidation_QueuesBehindCurrentPublicationOwner_ThenRecovers()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out _);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            var microphone = new PcmMicrophone();
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            UnityScheduler scheduler = UnityScheduler.Instance;
            var factory = new MainThreadMicrophoneFactory(microphone, Thread.CurrentThread.ManagedThreadId);
            try
            {
                Task<RoomAudioRuntimeAdapter> start = StartAdapterWithPcmMicrophoneAsync(manager, coordinator,
                    ResolvedTurnTakingOptions.DefaultHandsFree, eventHub, microphone, factory);
                yield return PumpMicrophoneLifecycleTask(start, scheduler);
                RoomAudioRuntimeAdapter adapter = start.GetAwaiter().GetResult();
                // Hold the actual lifecycle gate to reproduce an invalidation arriving during publication.
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                                                            System.Reflection.BindingFlags.NonPublic;
                var gate = (SemaphoreSlim)typeof(RoomAudioRuntimeAdapter).GetField("_microphoneRefreshGate", flags)!
                    .GetValue(adapter);
                Assert.That(gate.Wait(0), Is.True);
                Task recovery;
                try
                {
                    recovery = (Task)typeof(RoomAudioRuntimeAdapter)
                        .GetMethod("HandleTrackedMicrophoneInvalidatedAsync", flags)!
                        .Invoke(adapter, new object[] { microphone, MicrophoneSessionInvalidationReason.RouteChanged });
                    Assert.That(recovery.IsCompleted, Is.False, "the one invalidation must wait rather than be lost");
                    Assert.That(microphone.StartCount, Is.EqualTo(1));
                }
                finally { gate.Release(); }
                yield return PumpMicrophoneLifecycleTask(recovery, scheduler);
                Assert.That(microphone.StartCount, Is.EqualTo(2));
                Assert.That(factory.CreationCount, Is.EqualTo(2), "one replacement source is constructed on main");
                yield return PumpMicrophoneLifecycleTask(adapter.StopListeningAsync(default), scheduler);
            }
            finally { UnityScheduler.Shutdown(); }
        }

        private static IEnumerator PumpMicrophoneLifecycleTask(Task task, UnityScheduler scheduler)
        {
            // Native recovery resumes off-thread after a contended gate. Its microphone operations
            // marshal through this MonoBehaviour queue, which EditMode does not update automatically.
            var update = typeof(UnityScheduler).GetMethod("Update",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Assert.That(scheduler.IsMainThread(), Is.True);
                update!.Invoke(scheduler, null);
                Assert.That(elapsed.Elapsed.TotalSeconds, Is.LessThan(5),
                    $"Microphone lifecycle did not complete with its main-thread queue pumped (pending={scheduler.QueueSize}).");
                yield return null;
            }
            task.GetAwaiter().GetResult();
        }

        // Kept local: it fails the test when the adapter enumerates or opens the microphone off the main thread.
        private sealed class MainThreadMicrophoneFactory : IMicrophoneSourceFactory
        {
            private readonly IMicrophoneSource _source;
            private readonly int _mainThreadId;
            internal int CreationCount { get; private set; }

            internal MainThreadMicrophoneFactory(IMicrophoneSource source, int mainThreadId)
            {
                _source = source;
                _mainThreadId = mainThreadId;
            }

            public string[] GetAvailableDevices()
            {
                Assert.That(Thread.CurrentThread.ManagedThreadId, Is.EqualTo(_mainThreadId),
                    "Native microphone enumeration must run on Unity's main thread.");
                return new[] { _source.DeviceName };
            }

            public IMicrophoneSource Create(string deviceName, int deviceIndex = 0, GameObject hostObject = null)
            {
                Assert.That(Thread.CurrentThread.ManagedThreadId, Is.EqualTo(_mainThreadId),
                    "Native microphone construction must run on Unity's main thread.");
                CreationCount++;
                return _source;
            }
        }

        [Test]
        public async Task SpeakerProtection_IsCachedBeforePublishAndUpdatedWithoutPcmActivity()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out _);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            var microphone = new ProcessingPcmMicrophone();
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            _ = UnityScheduler.Instance;
            try
            {
                _nullRoom = new TestRoomFacade("room") { LocalParticipant = new PublishingParticipant() };
                var adapter = new RoomAudioRuntimeAdapter(() => manager, () => new TestRoomController(null),
                    () => SingleMicrophoneFactory(microphone), _ => { }, () => null,
                    () => ResolvedTurnTakingOptions.DefaultHandsFree, () => null, () => null,
                    () => eventHub, () => null, () => coordinator.IsReplyPaused,
                    permissionService: new MockPermissionService());
                adapter.RefreshMicrophoneEchoSuppression();
                await adapter.StartListeningAsync(default);
                Assert.That(microphone.SpeakerStateAtCaptureStart, Is.True);
                Assert.That(microphone.NoiseSuppressionAtCaptureStart, Is.True);
                Assert.That(microphone.GainControlAtCaptureStart, Is.False);
                manager.CommitCharacterAudioInterruption("test-char-1", 0f, false);
                adapter.RefreshMicrophoneEchoSuppression();
                CollectionAssert.AreEqual(new[] { true, false }, microphone.SpeakerStates);
                await adapter.StopListeningAsync(default);
            }
            finally { UnityScheduler.Shutdown(); }
        }

        [Test]
        public void RequestedAecUnavailable_AutomaticCandidateAndConfirmation_DoNotChangePlayback()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            var options = TurnTakingOptions.CreateHandsFreeDefault();
            options.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.ResolveFromSource(options);
            using var coordinator = new BargeInCoordinator(() => manager, () => resolved);
            EventHub eventHub = CreateRoomWithBargeIn(coordinator, out ConvaiRoomManager room);
            room.SetCurrentResolvedTurnTakingOptions(resolved);
            eventHub.Publish(ReplySpeech("test-char-1", true, "turn-1"));
            eventHub.Publish(new ClientVoiceActivityStateChanged(ClientVoiceActivityStage.Candidate, 0.9f, false));
            eventHub.Publish(new ClientVoiceActivityStateChanged(ClientVoiceActivityStage.Confirmed, 0.9f, false));
            Assert.That(stream.DuckCount, Is.Zero);
            Assert.That(stream.CommitCount, Is.Zero);
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.True);

            eventHub.Publish(new ClientVoiceActivityStateChanged(ClientVoiceActivityStage.Candidate, 0.9f, true));
            Assert.That(stream.DuckCount, Is.EqualTo(1), "a fresh warmed AEC path enables the ordinary candidate duck");
        }

        [Test]
        public void ExplicitPttProtection_QuietsWithoutSmoothInterruption_AndRestoresCurrentReplyOnly()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            var source = TurnTakingOptions.CreatePushToTalkDefault();
            source.BargeIn.SmoothInterruption = false;
            using var coordinator = new BargeInCoordinator(() => manager,
                () => TurnTakingOptionsResolver.ResolveFromSource(source));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.BeginExplicitCaptureProtection();
            Assert.That(stream.LastTargetGain, Is.Zero);
            Assert.That(stream.LastDurationSeconds, Is.Zero);
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.False);
            Assert.That(coordinator.CancelDuck(), Is.False, "a VAD cancellation cannot remove explicit protection");
            coordinator.EndExplicitCaptureProtection();
            Assert.That(stream.RestoreCount, Is.EqualTo(1));
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.True);
        }

        [Test]
        public void ExplicitPttProtection_CompletedOrInterruptedReply_IsNeverRestoredOnCaptureClose()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.BeginExplicitCaptureProtection();
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", "turn-1"));
            coordinator.EndExplicitCaptureProtection();
            Assert.That(stream.RestoreCount, Is.Zero);
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.False);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2"));
            Assert.That(stream.RestoreCount, Is.EqualTo(1), "only the fresh response is restored");
            coordinator.BeginExplicitCaptureProtection();
            Assert.That(coordinator.Commit(BargeInTrigger.Manual), Is.True);
            coordinator.EndExplicitCaptureProtection();
            Assert.That(stream.RestoreCount, Is.EqualTo(1), "the interrupted response stays suppressed");
        }

        [Test]
        public void ExplicitPttProtection_SmoothInterruptionOff_DoesNotRestoreARequestedCancellation()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            var source = TurnTakingOptions.CreatePushToTalkDefault();
            source.BargeIn.SmoothInterruption = false;
            using var coordinator = new BargeInCoordinator(() => manager,
                () => TurnTakingOptionsResolver.ResolveFromSource(source));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveInterruptRequested();
            Assert.That(coordinator.Commit(BargeInTrigger.Manual), Is.False);
            coordinator.BeginExplicitCaptureProtection();
            coordinator.EndExplicitCaptureProtection();
            Assert.That(stream.RestoreCount, Is.Zero, "capture close cannot undo a pending or accepted cancellation");
            Assert.That(coordinator.ObserveInterruptResult(ServerCommandResultReceived.Create("interrupt-bot", "error",
                string.Empty, null, "test-char-1", "participant-1")), Is.True);
            Assert.That(stream.RestoreCount, Is.EqualTo(1), "the server rejected it and the same reply is still current");
        }

        [Test]
        public void ExplicitPttProtection_AudioBeforeSpeechMetadata_IsQuietAndWaitsForFreshResponseToRestore()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.BeginExplicitCaptureProtection();
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.False);
            Assert.That(stream.LastTargetGain, Is.Zero);
            coordinator.EndExplicitCaptureProtection();
            Assert.That(stream.RestoreCount, Is.Zero, "without an owner, capture close cannot revive an old response");
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            Assert.That(stream.RestoreCount, Is.EqualTo(1));
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.True);
        }

        [Test]
        public void ExplicitPttProtection_ReplacedReply_ReceivesItsOwnProtectionUntilCaptureCloses()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            using var coordinator = new BargeInCoordinator(() => manager, () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.BeginExplicitCaptureProtection();
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2"));
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.False);
            Assert.That(stream.LastTargetGain, Is.Zero);
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", "turn-1"));
            coordinator.EndExplicitCaptureProtection();
            Assert.That(manager.IsAnyCharacterAudioPlaying, Is.True, "the old completion cannot suppress the replacement");
            Assert.That(stream.RestoreCount, Is.EqualTo(2));
        }

        private sealed class ProcessingPcmMicrophone : PcmMicrophone, IMicrophoneAudioProcessing, IMicrophoneCaptureDrain
        {
            public bool EnableNoiseSuppression { get; set; }
            public bool EnableAutomaticGainControl { get; set; }
            public bool AudioProcessingEnabled => EnableAcousticEchoCancellation || EnableNoiseSuppression || EnableAutomaticGainControl;
            public bool IsAudioProcessingAvailable { get; set; }
            public bool SupportsCaptureDrain { get; set; } = true;
            public List<bool> SpeakerStates { get; } = new();
            public bool SpeakerStateAtCaptureStart { get; private set; }
            public bool NoiseSuppressionAtCaptureStart { get; private set; }
            public bool GainControlAtCaptureStart { get; private set; }
            public void SetSpeakerPlaybackActive(bool active) => SpeakerStates.Add(active);
            public override void StartCapture()
            {
                SpeakerStateAtCaptureStart = SpeakerStates.Count > 0 && SpeakerStates[^1];
                NoiseSuppressionAtCaptureStart = EnableNoiseSuppression;
                GainControlAtCaptureStart = EnableAutomaticGainControl;
                base.StartCapture();
            }
            public Task StopAndDrainCaptureAsync(CancellationToken cancellationToken = default)
            {
                StopCapture();
                return Task.CompletedTask;
            }
        }
    }
}
