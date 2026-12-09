using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Runtime.Settings;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A platform that explains why the microphone could not be published must reach the app as that
    ///     reason, not as a generic publish failure, and must never escape as an unhandled exception.
    /// </summary>
    public class MicrophonePublishFailureTests
    {
        [TearDown]
        public void TearDown() => UnityScheduler.Shutdown();

        [TestCase(SessionErrorCodes.AudioMicPermissionDenied)]
        [TestCase(SessionErrorCodes.AudioMicUnavailable)]
        public async Task ExplainedFailure_IsPublishedWithItsOwnCode(string failureCode)
        {
            const string reason = "Microphone access was denied by the browser.";
            List<SessionError> errors = await StartListeningAgainstFailure(
                new ConvaiOperationException(failureCode, reason));

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].ErrorCode, Is.EqualTo(failureCode));
            Assert.That(errors[0].Message, Is.EqualTo(reason));
        }

        [Test]
        public async Task UnexplainedFailure_IsStillPublishedAsPublishFailed()
        {
            List<SessionError> errors =
                await StartListeningAgainstFailure(new InvalidOperationException("Transport closed"));

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].ErrorCode, Is.EqualTo(SessionErrorCodes.AudioMicPublishFailed));
        }

        [Test]
        public async Task FailedPublish_DisposesTheSourceAndLeavesNothingPublished()
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room")
            {
                LocalParticipant = new FailingParticipant(
                    new ConvaiOperationException(SessionErrorCodes.AudioMicPermissionDenied, "denied"))
            };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = MicrophoneFactory();
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, factory, new FakeEventHub());

            await adapter.StartListeningAsync(default);

            Assert.That(factory.Sources, Has.Count.EqualTo(1));
            Assert.That(factory.Sources[0].DisposeCount, Is.EqualTo(1));
            Assert.That(manager.IsPublishing, Is.False);
        }

        [Test]
        public async Task ListeningAgainAfterADenial_TriesThePlatformAgain()
        {
            _ = UnityScheduler.Instance;
            var participant = new FailingParticipant(
                new ConvaiOperationException(SessionErrorCodes.AudioMicPermissionDenied, "denied"));
            var room = new TestRoomFacade("room") { LocalParticipant = participant };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var eventHub = new FakeEventHub();
            var errors = new List<SessionError>();
            eventHub.Subscribe<SessionError>(errors.Add);
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, MicrophoneFactory(), eventHub);

            await adapter.StartListeningAsync(default);
            await adapter.StartListeningAsync(default);

            Assert.That(participant.PublishAttempts, Is.EqualTo(2),
                "A denial must release the publish locks, or the player can never retry after allowing access.");
            Assert.That(errors, Has.Count.EqualTo(2));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task PermissionPrompt_BlocksCaptureUntilAnswered(bool granted)
        {
            _ = UnityScheduler.Instance;
            var participant = new FailingParticipant(new InvalidOperationException("Test publish failure"));
            var room = new TestRoomFacade("room") { LocalParticipant = participant };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = MicrophoneFactory();
            var permissions = new MockPermissionService { Granted = false };
            var eventHub = new FakeEventHub();
            var errors = new List<SessionError>();
            eventHub.Subscribe<SessionError>(errors.Add);
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, factory, eventHub, permissions);

            Task listening = adapter.StartListeningAsync(default);
            Assert.That(listening.IsCompleted, Is.False);
            Assert.That(permissions.RequestCount, Is.EqualTo(1));
            Assert.That(factory.Sources, Is.Empty);
            Assert.That(participant.PublishAttempts, Is.Zero);

            permissions.Respond(granted);
            await listening;

            Assert.That(participant.PublishAttempts, Is.EqualTo(granted ? 1 : 0));
            Assert.That(factory.Sources.Count, Is.EqualTo(granted ? 1 : 0));
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].ErrorCode, Is.EqualTo(granted
                ? SessionErrorCodes.AudioMicPublishFailed : SessionErrorCodes.AudioMicPermissionDenied));

            // Retrying after the user enables access in Settings must not reuse a cached denial.
            permissions.Granted = true;
            await adapter.StartListeningAsync(default);
            Assert.That(participant.PublishAttempts, Is.EqualTo(granted ? 2 : 1));
            Assert.That(permissions.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public async Task CancelledPermissionWait_ReleasesGateAndIgnoresLateApproval()
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room")
            {
                LocalParticipant = new FailingParticipant(new InvalidOperationException("Test publish failure"))
            };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = MicrophoneFactory();
            var permissions = new MockPermissionService { Granted = false };
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, factory, new FakeEventHub(), permissions);
            using var cancellation = new CancellationTokenSource();

            Task listening = adapter.StartListeningAsync(cancellation.Token);
            cancellation.Cancel();
            try
            {
                await listening;
                Assert.Fail("Cancelled capture must not continue waiting for the permission dialog.");
            }
            catch (OperationCanceledException) { }

            permissions.Respond(true);
            Assert.That(factory.Sources, Is.Empty);
            await adapter.StartListeningAsync(default);
            Assert.That(factory.Sources, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task DisconnectedDuringPermissionPrompt_DoesNotCreateCapture()
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room");
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = MicrophoneFactory();
            var permissions = new MockPermissionService { Granted = false };
            var controller = new ConnectedController();
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, factory, new FakeEventHub(), permissions, controller);

            Task listening = adapter.StartListeningAsync(default);
            controller.IsConnectedToRoom = false;
            permissions.Respond(true);
            await listening;

            Assert.That(factory.Sources, Is.Empty);
        }

        [Test]
        public async Task TextOnlyDuringPermissionPrompt_DoesNotCreateCaptureAfterApproval()
        {
            _ = UnityScheduler.Instance;
            var participant = new FailingParticipant(new InvalidOperationException("Test publish failure"));
            var room = new TestRoomFacade("room") { LocalParticipant = participant };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = MicrophoneFactory();
            var permissions = new MockPermissionService { Granted = false };
            ResolvedTurnTakingOptions options = ResolvedTurnTakingOptions.DefaultHandsFree;
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, factory, new FakeEventHub(), permissions,
                optionsProvider: () => options);

            Task listening = adapter.StartListeningAsync(default);
            Assert.That(permissions.RequestCount, Is.EqualTo(1));
            options = options.WithMicrophoneAllowed(false);
            permissions.Respond(true);
            await listening;

            Assert.That(factory.Sources, Is.Empty);
            Assert.That(participant.PublishAttempts, Is.Zero);
        }

        private static async Task<List<SessionError>> StartListeningAgainstFailure(Exception failure)
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room") { LocalParticipant = new FailingParticipant(failure) };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var eventHub = new FakeEventHub();
            var errors = new List<SessionError>();
            eventHub.Subscribe<SessionError>(errors.Add);
            RoomAudioRuntimeAdapter adapter = CreateAdapter(manager, MicrophoneFactory(), eventHub);

            await adapter.StartListeningAsync(default);

            return errors;
        }

        [Test]
        public async Task StartListening_OpensThePreferredDevice()
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room")
            {
                LocalParticipant = new FailingParticipant(new InvalidOperationException("Test publish failure"))
            };
            using var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var factory = new TestMicrophoneSourceFactory<Microphone>(_ => new Microphone()) { Devices = new[] { "Built-in microphone", "USB headset" } };
            var adapter = new RoomAudioRuntimeAdapter(() => manager, () => new ConnectedController(), () => factory,
                _ => { }, () => null, () => ResolvedTurnTakingOptions.DefaultHandsFree, () => "USB headset",
                () => new MicrophoneDeviceService(factory), () => new FakeEventHub(), () => null, () => false,
                permissionService: new MockPermissionService());

            await adapter.StartListeningAsync(default);

            Assert.That(factory.RequestedDevices, Is.EqualTo(new[] { "USB headset" }));
        }

        private static RoomAudioRuntimeAdapter CreateAdapter(AudioTrackManager manager, IMicrophoneSourceFactory factory,
            FakeEventHub eventHub, MockPermissionService permissions = null, ConnectedController controller = null,
            Func<ResolvedTurnTakingOptions> optionsProvider = null) =>
            new(() => manager, () => controller ?? new ConnectedController(), () => factory, _ => { },
                () => null, optionsProvider ?? (() => ResolvedTurnTakingOptions.DefaultHandsFree), () => null, () => null,
                () => eventHub, () => null, () => false, permissionService: permissions ?? new MockPermissionService());

        private static TestMicrophoneSourceFactory<Microphone> MicrophoneFactory() => new(_ => new Microphone());

        private sealed class Microphone : IMicrophoneSource
        {
            public int DisposeCount { get; private set; }
            public string Name => "Test microphone";
            public string DeviceName => Name;
            public int DeviceIndex => 0;
            public bool IsCapturing => false;
            public bool IsMuted { get; set; }
            public bool EnableAcousticEchoCancellation { get; set; }
            public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated { add { } remove { } }
            public void StartCapture() { }
            public void StopCapture() { }
            public void Dispose() => DisposeCount++;
        }

        private sealed class FailingParticipant : ILocalParticipant
        {
            private readonly Exception _failure;
            public FailingParticipant(Exception failure) => _failure = failure;
            public int PublishAttempts { get; private set; }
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
                PublishAttempts++;
                return Task.FromException<ILocalAudioTrack>(_failure);
            }
            public Task<ILocalVideoTrack> PublishVideoTrackAsync(IVideoSource source,
                VideoPublishOptions options = default, CancellationToken ct = default) => throw new NotSupportedException();
            public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default) => Task.CompletedTask;
            public void SetAudioMuted(bool muted) { }
            public void SetVideoMuted(bool muted) { }
        }

        private sealed class ConnectedController : IConvaiRoomController
        {
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom { get; set; } = true;
            public string SessionID => "session";
            public string CharacterSessionID => null;
            public string RoomName => "room";
            public string RoomURL => null;
            public string Token => null;
            public string ResolvedSpeakerId => null;
            public string RequestTraceId => null;
            public string ResolvedEndUserId => null;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom => null;
            public event Action<DisconnectReason> OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }
            public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }
    }
}
