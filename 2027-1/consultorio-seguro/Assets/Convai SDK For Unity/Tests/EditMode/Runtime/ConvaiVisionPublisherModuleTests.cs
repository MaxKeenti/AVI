using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Modules.Vision;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public partial class ConvaiVisionPublisherModuleTests
    {
        private TestLogger _logger;
        private TestLogSink _globalSink;

        [SetUp]
        public void SetUp()
        {
            _logger = new TestLogger();
            _globalSink = new TestLogSink();
            ConvaiLogger.RegisterSink(_globalSink);
        }

        [TearDown]
        public void TearDown() => ConvaiLogger.UnregisterSink(_globalSink);

        private class FakeVisionFrameSource : MonoBehaviour, IVisionFrameSource
        {
            public bool AutoReadyOnStart { get; set; } = true;
            public int StopCaptureCount { get; private set; }
            public bool IsCapturing { get; protected set; }
            public bool IsFrameReady { get; set; }
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "fake";
            public RenderTexture CurrentRenderTexture { get; set; }
            public event Action FrameReady;

            public virtual void StartCapture()
            {
                IsCapturing = true;
                if (!AutoReadyOnStart || CurrentRenderTexture == null)
                    return;

                MarkFrameReady();
            }

            public virtual void StopCapture()
            {
                StopCaptureCount++;
                IsCapturing = false;
                IsFrameReady = false;
            }

            public void MarkFrameReady()
            {
                if (CurrentRenderTexture == null)
                    return;

                IsFrameReady = true;
                FrameReady?.Invoke();
            }
        }

        private sealed class DelayedVisionFrameSource : FakeVisionFrameSource
        {
            public bool StartupPending { get; private set; }
            public override void StartCapture() => StartupPending = true;

            public void CompleteStartup()
            {
                if (!StartupPending) return;
                StartupPending = false;
                base.StartCapture();
            }

            public override void StopCapture()
            {
                StartupPending = false;
                base.StopCapture();
            }
        }

        private sealed class FakeStatusVisionFrameSource : FakeVisionFrameSource, IVisionFrameSourceStatusProvider
        {
            public VisionSourceState StartState { get; set; } = VisionSourceState.Starting;
            public VisionSourceState State { get; private set; } = VisionSourceState.Idle;
            public VisionSourceErrorKind ErrorKind { get; private set; } = VisionSourceErrorKind.None;
            public string StatusMessage { get; private set; }
            public bool HasUsableFrame => IsFrameReady && CurrentRenderTexture != null;
            public event Action StatusChanged;

            public override void StartCapture()
            {
                base.StartCapture();
                SetStatus(StartState);
                if (AutoReadyOnStart && HasUsableFrame)
                    SetStatus(VisionSourceState.Ready);
            }

            public override void StopCapture()
            {
                base.StopCapture();
                SetStatus(VisionSourceState.Stopped);
            }

            public void SetFailed(
                VisionSourceErrorKind errorKind = VisionSourceErrorKind.Unknown,
                string message = "Source failed") =>
                SetStatus(VisionSourceState.Failed, errorKind, message);

            public void SetReady()
            {
                MarkFrameReady();
                SetStatus(VisionSourceState.Ready);
            }

            private void SetStatus(
                VisionSourceState state,
                VisionSourceErrorKind errorKind = VisionSourceErrorKind.None,
                string message = null)
            {
                State = state;
                ErrorKind = errorKind;
                StatusMessage = message;
                StatusChanged?.Invoke();
            }
        }

        // Like a webcam: Starting and not capturing until startup completes. Unlike the fakes above,
        // a stopped source never raises FrameReady, because stopping cancels its startup.
        private sealed class SlowStartingVisionFrameSource : FakeVisionFrameSource, IVisionFrameSourceStatusProvider
        {
            private bool _startupPending;
            public VisionSourceState State { get; private set; } = VisionSourceState.Idle;
            public VisionSourceErrorKind ErrorKind => VisionSourceErrorKind.None;
            public string StatusMessage => null;
            public bool HasUsableFrame => IsFrameReady;
            public event Action StatusChanged;

            public override void StartCapture()
            {
                _startupPending = true;
                SetState(VisionSourceState.Starting);
            }

            public override void StopCapture()
            {
                _startupPending = false;
                base.StopCapture();
                SetState(VisionSourceState.Stopped);
            }

            public void DeliverFirstFrame()
            {
                if (!_startupPending) return;
                _startupPending = false;
                IsCapturing = true;
                State = VisionSourceState.Ready;
                MarkFrameReady();
                StatusChanged?.Invoke();
            }

            private void SetState(VisionSourceState state)
            {
                State = state;
                StatusChanged?.Invoke();
            }
        }

        private sealed class FakeRoomConnectionService : IRoomSessionEvents
        {
            private event Action ConnectedHandlers;
            private event Action<SessionStateChanged> SessionStateChangedHandlers;

            public int ConnectedSubscriberCount { get; private set; }

            /// <summary>Returns Video connection type to enable vision publishing in tests.</summary>
            public ConvaiConnectionType ConnectionType { get; set; } = ConvaiConnectionType.Video;

            public SessionState CurrentState { get; private set; } = SessionState.Disconnected;
            public bool IsConnected { get; set; }
            public bool HasRoomDetails => false;
            public bool HasPendingOwnershipReconnect => false;
            public ConversationInputMode ActiveConversationInputMode => ConversationInputMode.HandsFree;
            public IRoomFacade CurrentRoom { get; set; }
            public MultiCharacterRoomSession CurrentMultiCharacterSession => null;

            public event Action Connected
            {
                add
                {
                    ConnectedSubscriberCount++;
                    ConnectedHandlers += value;
                }
                remove
                {
                    ConnectedSubscriberCount--;
                    ConnectedHandlers -= value;
                }
            }

#pragma warning disable CS0067
            public event Action<ConversationInputMode> ConversationInputModeChanged;
#pragma warning restore CS0067
            public event Action<SessionStateChanged> OnSessionStateChanged
            {
                add => SessionStateChangedHandlers += value;
                remove => SessionStateChangedHandlers -= value;
            }

            public void RaiseConnected()
            {
                SessionState previousState = CurrentState;
                CurrentState = SessionState.Connected;
                IsConnected = true;
                ConnectedHandlers?.Invoke();
                SessionStateChangedHandlers?.Invoke(
                    SessionStateChanged.Create(previousState, SessionState.Connected, "video-test-session"));
            }

            public void RaiseState(SessionState state)
            {
                SessionState previousState = CurrentState;
                CurrentState = state;
                IsConnected = state == SessionState.Connected;
                SessionStateChangedHandlers?.Invoke(
                    SessionStateChanged.Create(previousState, state, "video-test-session"));
            }

            public IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default) =>
                ConvaiOperation<RoomSession>.Succeeded(new RoomSession(
                    "video-test-session",
                    DateTime.UtcNow));

            public IConvaiOperation<RoomSession> ConnectAsync(
                RoomSessionConnectOptions options,
                CancellationToken cancellationToken = default) =>
                ConnectAsync(cancellationToken);

            public IConvaiOperation<CharacterRosterUpdateResult> AddCharacterAsync(
                IConvaiCharacterAgent character,
                string characterSessionId = null,
                CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

            public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
                string membershipId,
                string replacementTargetMembershipId = null,
                CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

            public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
                IConvaiCharacterAgent character,
                string replacementTargetMembershipId = null,
                CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

            public IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default) =>
                ConvaiOperation<Unit>.Succeeded(
                    Unit.Value);

            public IConvaiOperation<Unit> SetConversationInputModeAsync(
                ConversationInputMode mode,
                CancellationToken cancellationToken = default) =>
                ConvaiOperation<Unit>.Succeeded(Unit.Value);

            public IConvaiOperation<ServerCommandResult> SendNarrativeTrigger(IConvaiCharacterAgent character,
                ConvaiNarrativeTriggerRequest request) => null;
            public IConvaiOperation<ServerCommandResult> UpdateSceneMetadata(IConvaiCharacterAgent character,
                IReadOnlyList<RtviSceneMetadata> sceneMetadata) => null;
            public IConvaiOperation<ServerCommandResult> UpdateTemplateKeys(IConvaiCharacterAgent character,
                Dictionary<string, string> templateKeys) => null;
            public IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled) => null;
            public IConvaiOperation<ServerCommandResult> InterruptBot() => null;
            public IConvaiOperation<ServerCommandResult> ResetIdleTimer() => null;
            public IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null) =>
                ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult("vision-status", ServerCommandStatus.NotConnected));

            public IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request) =>
                ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult("vision-trigger", ServerCommandStatus.NotConnected));

            public IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
                ConvaiRespondMode mode, string updateId = null) =>
                ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult("respond-mode-update", ServerCommandStatus.NotConnected));
        }

        private sealed class FakeVideoSourceFactory : IVideoSourceFactory, IBrowserCanvasVideoSourceFactory
        {
            public List<FakeVideoSource> CreatedSources { get; } = new();
            public List<RenderTexture> CreatedTextures { get; } = new();
            public Exception CreationException { get; set; }

            public IVideoSource CreateFromRenderTexture(RenderTexture texture, string name = null)
            {
                if (CreationException != null) throw CreationException;
                CreatedTextures.Add(texture);
                var source = new FakeVideoSource(name ?? "fake-video-source");
                CreatedSources.Add(source);
                return source;
            }

            public IVideoSource CreateFromCanvasCapture(string name = null, int targetFrameRate = 15)
            {
                var source = new FakeVideoSource(name ?? "fake-canvas-source");
                CreatedSources.Add(source);
                UnityCanvasCaptureCount++;
                return source;
            }

            public int UnityCanvasCaptureCount { get; private set; }
            public List<string> CapturedCanvasElements { get; } = new();

            // Elements the page has not got: their capture fails as the browser's does.
            public HashSet<string> UncapturableCanvasElements { get; } = new();
            public int UncapturableCaptureAttempts { get; private set; }

            public IVideoSource CreateFromCanvasElement(string canvasElementId, string name = null, int targetFrameRate = 15)
            {
                var source = new FakeVideoSource(name ?? "fake-page-canvas-source");
                CreatedSources.Add(source);
                if (UncapturableCanvasElements.Contains(canvasElementId))
                {
                    UncapturableCaptureAttempts++;
                    source.StartCaptureException = new InvalidOperationException(
                        $"No element with the id '{canvasElementId}' is in the document.");
                }
                else
                    CapturedCanvasElements.Add(canvasElementId);

                return source;
            }
        }

        // A transport that does not run in a browser: it publishes textures and cannot capture a canvas.
        private sealed class FakeTextureOnlyFactory : IVideoSourceFactory
        {
            public IVideoSource CreateFromRenderTexture(RenderTexture texture, string name = null) => null;
        }

        // A browser's source: its frames are drawn into a canvas element of the page, and it may have no texture.
        private sealed class FakePageCanvasFrameSource : IVisionPageCanvasSource
        {
            public string PageCanvasElementId { get; set; } = "vision-canvas";

            // A source that only has its canvas once it runs names it here.
            public string IdNamedOnStart { get; set; }
            public int StartCaptureCount { get; private set; }
            public bool IsCapturing { get; private set; }
            public bool IsFrameReady { get; private set; }
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "page-canvas";
            public RenderTexture CurrentRenderTexture { get; set; }
            public event Action FrameReady;

            public void StartCapture()
            {
                StartCaptureCount++;
                if (IdNamedOnStart != null) PageCanvasElementId = IdNamedOnStart;
                IsCapturing = true;
                IsFrameReady = true;
                FrameReady?.Invoke();
            }

            public void StopCapture()
            {
                IsCapturing = false;
                IsFrameReady = false;
            }

            public void RaiseFrameReady() => FrameReady?.Invoke();
        }

        // A browser camera: starting it asks the user, and it is live only once the user allowed it.
        private sealed class FakeStatusPageCanvasFrameSource : IVisionPageCanvasSource, IVisionFrameSourceStatusProvider
        {
            public string PageCanvasElementId => "vision-canvas";
            public int StopCaptureCount { get; private set; }
            public bool IsCapturing { get; private set; }
            public bool IsFrameReady { get; private set; }
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "browser-camera";
            public RenderTexture CurrentRenderTexture => null;
            public VisionSourceState State { get; private set; } = VisionSourceState.Idle;
            public VisionSourceErrorKind ErrorKind { get; private set; }
            public string StatusMessage => null;
            public bool HasUsableFrame => IsFrameReady;
#pragma warning disable CS0067
            public event Action FrameReady;
#pragma warning restore CS0067
            public event Action StatusChanged;

            public void StartCapture()
            {
                State = VisionSourceState.AwaitingPermission;
                StatusChanged?.Invoke();
            }

            public void StopCapture()
            {
                StopCaptureCount++;
                IsCapturing = false;
                IsFrameReady = false;
                State = VisionSourceState.Stopped;
            }

            public void RaiseStatusChanged() => StatusChanged?.Invoke();

            public void GrantPermission()
            {
                IsCapturing = true;
                IsFrameReady = true;
                State = VisionSourceState.Ready;
                StatusChanged?.Invoke();
            }

            public void Fail()
            {
                IsCapturing = false;
                IsFrameReady = false;
                ErrorKind = VisionSourceErrorKind.DeviceUnavailable;
                State = VisionSourceState.Failed;
                StatusChanged?.Invoke();
            }
        }

        // A source of the kind a browser cannot publish: it has a texture and no canvas of the page.
        private sealed class FakePlainFrameSource : IVisionFrameSource
        {
            public bool IsCapturing => true;
            public bool IsFrameReady => true;
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "plain";
            public RenderTexture CurrentRenderTexture => null;
            public event Action FrameReady;
            public void StartCapture() { }
            public void StopCapture() { }
            public void RaiseFrameReady() => FrameReady?.Invoke();
        }

        private sealed class FakePageCanvasBehaviour : MonoBehaviour, IVisionPageCanvasSource
        {
            public string PageCanvasElementId => "vision-canvas";
            public bool IsCapturing { get; private set; }
            public bool IsFrameReady { get; private set; }
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "page-canvas";
            public RenderTexture CurrentRenderTexture => null;
            public event Action FrameReady;

            public void StartCapture()
            {
                IsCapturing = true;
                IsFrameReady = true;
                FrameReady?.Invoke();
            }

            public void StopCapture()
            {
                IsCapturing = false;
                IsFrameReady = false;
            }
        }

        private sealed class FakeVideoSource : IVideoSource
        {
            public FakeVideoSource(string name) => Name = name;

            public int StartCaptureCount { get; private set; }
            public int StopCaptureCount { get; private set; }
            public int DisposeCount { get; private set; }
            public Exception StartCaptureException { get; set; }
            public string Name { get; }
            public bool IsCapturing { get; private set; }
            public int Width => 1280;
            public int Height => 720;

            public void StartCapture()
            {
                StartCaptureCount++;
                if (StartCaptureException != null) throw StartCaptureException;
                IsCapturing = true;
            }

            public void StopCapture()
            {
                StopCaptureCount++;
                IsCapturing = false;
            }

            public void Dispose()
            {
                DisposeCount++;
                IsCapturing = false;
            }
        }

        private sealed class FakeLocalVideoTrack : ILocalVideoTrack
        {
            public FakeLocalVideoTrack(IVideoSource source, string sid)
            {
                Source = source;
                Sid = sid;
                Name = source?.Name ?? "fake-video";
            }

            public IVideoSource Source { get; }
            public string Sid { get; }
            public string Name { get; }
            public TrackKind Kind => TrackKind.Video;
            public bool IsMuted { get; private set; }
            public bool IsPublished { get; private set; } = true;
            public event Action<bool> MuteChanged;

            public void SetMuted(bool muted)
            {
                IsMuted = muted;
                MuteChanged?.Invoke(muted);
            }

            public void MarkUnpublished() => IsPublished = false;
        }

        private sealed class FakeLocalParticipant : ILocalParticipant
        {
            private readonly List<ILocalTrack> _localTracks = new();

            public int PublishVideoCallCount { get; private set; }
            public int UnpublishCallCount { get; private set; }
            public Exception UnpublishException { get; set; }
            public Task PublishCompletion { get; set; }

            // The room refuses this many publications before it takes one.
            public int PublishFailuresRemaining { get; set; }
            public List<VideoPublishOptions> PublishedOptions { get; } = new();
            public IReadOnlyList<ILocalTrack> LocalTracks => _localTracks;
            public string Sid => "local-participant";
            public string Identity => "local";
            public string Name => "Local";
            public ParticipantMetadata Metadata => default;
            public event Action<ILocalTrack> TrackPublished;
            public event Action<ILocalTrack> TrackUnpublished;

            public Task<ILocalAudioTrack> PublishAudioTrackAsync(
                IAudioSource source,
                AudioPublishOptions options = default,
                CancellationToken ct = default) =>
                Task.FromResult<ILocalAudioTrack>(null);

            public async Task<ILocalVideoTrack> PublishVideoTrackAsync(
                IVideoSource source,
                VideoPublishOptions options = default,
                CancellationToken ct = default)
            {
                PublishVideoCallCount++;
                PublishedOptions.Add(options);
                if (PublishCompletion != null) await PublishCompletion;
                if (PublishFailuresRemaining > 0)
                {
                    PublishFailuresRemaining--;
                    return null;
                }

                var track = new FakeLocalVideoTrack(source, $"video-track-{PublishVideoCallCount}");
                _localTracks.Add(track);
                TrackPublished?.Invoke(track);
                return track;
            }

            public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default)
            {
                UnpublishCallCount++;
                if (UnpublishException != null)
                    return Task.FromException(UnpublishException);

                if (track is FakeLocalVideoTrack videoTrack)
                    videoTrack.MarkUnpublished();
                _localTracks.Remove(track);
                TrackUnpublished?.Invoke(track);
                return Task.CompletedTask;
            }

            public void SetAudioMuted(bool muted) { }

            public void SetVideoMuted(bool muted) { }
        }

        private sealed class FakeRoomFacade : IRoomFacade
        {
            public string Sid => "room";
            public string Name => "Test Room";
            public bool IsConnected => true;
            public ILocalParticipant LocalParticipant { get; set; }
            public IReadOnlyList<IRemoteParticipant> RemoteParticipants => Array.Empty<IRemoteParticipant>();
            public IEnumerable<IParticipant> AllParticipants => Array.Empty<IParticipant>();
            public int RemoteParticipantCount => 0;
            public event Action<IRemoteParticipant> ParticipantJoined { add { } remove { } }
            public event Action<IRemoteParticipant> ParticipantLeft { add { } remove { } }
            public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackSubscribed { add { } remove { } }
            public event Action<IRemoteAudioTrack, IRemoteParticipant> AudioTrackUnsubscribed { add { } remove { } }

            public bool TryGetParticipantBySid(string sid, out IRemoteParticipant participant)
            {
                participant = null;
                return false;
            }

            public bool TryGetParticipantByIdentity(string identity, out IRemoteParticipant participant)
            {
                participant = null;
                return false;
            }
        }

        private sealed class FakeTransportProvider : ITransportProvider
        {
            private readonly IVideoSourceFactory _videoSourceFactory;

            public FakeTransportProvider(IVideoSourceFactory videoSourceFactory) =>
                _videoSourceFactory = videoSourceFactory;

            public TransportCapabilities Capabilities => TransportCapabilities.Native();
            public IRealtimeTransport CreateTransport() => null;
            public IMicrophoneSourceFactory CreateMicrophoneFactory() => null;
            public IAudioStreamFactory CreateAudioStreamFactory() => null;
            public IVideoSourceFactory CreateVideoSourceFactory() => _videoSourceFactory;
            public IConvaiRoomControllerFactory CreateRoomControllerFactory() => null;
        }

        private sealed class FakeModuleContext : IModuleContext
        {
            public FakeModuleContext(ConvaiRuntime runtime) => Runtime = runtime;

            private ConvaiRuntime Runtime { get; }
            public IEventHub Events => Runtime.Events;
            public IAgentRegistry Agents => Runtime.Agents;
            public ITransportProvider Transport => Runtime.Transport;
            public ILogger Logger => null;
            public IConvaiRoomConnectionService RoomConnection { get; set; }
            IConvaiRoomConnectionService IModuleContext.RoomConnection => RoomConnection;
            IConvaiRoomAudioService IModuleContext.RoomAudio => null;
            ICredentialProvider IModuleContext.Credentials => null;
        }

        private static ConvaiRuntime CreateRuntime(IVideoSourceFactory videoSourceFactory = null) =>
            new ConvaiRuntime(
                new EventHub(new ImmediateUnityScheduler(), new TestLogger()),
                new AgentRegistry(),
                transport: new FakeTransportProvider(videoSourceFactory ?? new FakeVideoSourceFactory()));

        private static async Task WaitForConditionAsync(Func<bool> predicate, int timeoutMs = 1000)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (predicate())
                    return;

                await Task.Delay(10);
            }

            Assert.Fail($"Condition not met within {timeoutMs}ms.");
        }

        private static ConvaiVisionPublisher CreatePublisher(GameObject go)
        {
            var publisher = go.AddComponent<ConvaiVisionPublisher>();
            typeof(ConvaiVisionPublisher)
                .GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(publisher, null);
            return publisher;
        }

        [Test]
        public async Task RegisterAsync_ResolvesLocalFrameSource()
        {
            var runtime = CreateRuntime();
            var context = new FakeModuleContext(runtime);
            var go = new GameObject("publisher");
            var publisher = CreatePublisher(go);

            try
            {
                var frameSource = go.AddComponent<FakeVisionFrameSource>();

                await publisher.RegisterAsync(context);

                Assert.That(publisher.FrameSource, Is.SameAs(frameSource));
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task StartAsync_UsesModuleContextConnectionService_And_StopAsync_UnregistersCallbacks()
        {
            var runtime = CreateRuntime();
            var context = new FakeModuleContext(runtime);
            var roomConnection = new FakeRoomConnectionService();
            context.RoomConnection = roomConnection;

            var go = new GameObject("publisher");
            var publisher = CreatePublisher(go);

            try
            {
                go.AddComponent<FakeVisionFrameSource>();

                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);

                Assert.That(roomConnection.ConnectedSubscriberCount, Is.EqualTo(1));

                await publisher.StopAsync();

                Assert.That(roomConnection.ConnectedSubscriberCount, Is.EqualTo(0));
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task StartAsync_ManualPolicy_DoesNotAutoStartCapture_WhenAlreadyConnected()
        {
            var runtime = CreateRuntime();
            var context = new FakeModuleContext(runtime);
            var roomConnection = new FakeRoomConnectionService
            {
                IsConnected = true
            };
            context.RoomConnection = roomConnection;

            var go = new GameObject("publisher");
            var publisher = CreatePublisher(go);

            try
            {
                var frameSource = go.AddComponent<FakeVisionFrameSource>();

                publisher.SetPublishPolicy(VisionPublishPolicy.Manual);

                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await Task.Yield();

                Assert.That(frameSource.IsCapturing, Is.False);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task EnablePublishing_ManualPolicy_StartsCapture_WhenConnected()
        {
            var runtime = CreateRuntime();
            var context = new FakeModuleContext(runtime);
            var roomConnection = new FakeRoomConnectionService
            {
                IsConnected = true
            };
            context.RoomConnection = roomConnection;

            var go = new GameObject("publisher");
            var publisher = CreatePublisher(go);

            try
            {
                var frameSource = go.AddComponent<FakeVisionFrameSource>();

                publisher.SetPublishPolicy(VisionPublishPolicy.Manual);

                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);

                publisher.EnablePublishing(true);
                await Task.Yield();

                Assert.That(frameSource.IsCapturing, Is.True);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task SetPublishingEnabled_ReenabledBeforeConnect_KeepsConnectedSubscriptionAndPublishesLater()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                coordinator.SetPublishingEnabled(false);
                coordinator.SetPublishingEnabled(true);

                Assert.That(roomConnection.ConnectedSubscriberCount, Is.EqualTo(1));

                roomConnection.RaiseConnected();
                await Task.Yield();
                await Task.Yield();

                Assert.That(frameSource.IsCapturing, Is.True);
                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(1));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task ApplyConfiguration_PreservesExplicitDisableAcrossRefresh()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant },
                IsConnected = true
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                await Task.Yield();
                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(1));

                coordinator.SetPublishingEnabled(false);
                await Task.Yield();

                coordinator.ApplyConfiguration(
                    VisionPublishPolicy.AutoCompatible,
                    0,
                    0,
                    "unity-scene");
                roomConnection.RaiseConnected();
                await Task.Yield();

                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(frameSource.IsCapturing, Is.False);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task SetPublishingEnabled_WhenBackgroundUnpublishFails_ReportsSanitizedFailure()
        {
            const string sensitiveDetail = "SENSITIVE_UNPUBLISH_DETAIL";
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant },
                IsConnected = true
            };
            string capturedError = null;
            var coordinator = new VisionPublishCoordinator(
                false,
                backgroundFailureReporter: message => capturedError = message, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                await Task.Yield();
                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(1));

                localParticipant.UnpublishException = new InvalidOperationException(sensitiveDetail);

                coordinator.SetPublishingEnabled(false);
                await WaitForConditionAsync(() => capturedError != null);

                Assert.That(localParticipant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(frameSource.IsCapturing, Is.False);
                Assert.That(
                    capturedError,
                    Is.EqualTo("Vision background publishing stop failed (InvalidOperationException)."));
                Assert.That(capturedError, Does.Not.Contain(sensitiveDetail));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task ApplyConfiguration_ManualPolicyWithoutExplicitEnable_DoesNotAutoPublish()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant },
                IsConnected = true
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);
                coordinator.ApplyConfiguration(VisionPublishPolicy.Manual, 0, 0, "unity-scene");

                await coordinator.StartAsync();
                await Task.Yield();

                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(0));
                Assert.That(frameSource.IsCapturing, Is.False);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task ApplyConfiguration_WhenPublishingOptionsChange_RepublishesWithNewOptions()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant },
                IsConnected = true
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                await Task.Yield();
                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(1));

                coordinator.ApplyConfiguration(
                    VisionPublishPolicy.HighResponsiveness,
                    12,
                    900_000,
                    "new-track");
                await Task.Yield();
                await Task.Yield();

                Assert.That(localParticipant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(2));
                Assert.That(localParticipant.PublishedOptions[1].TrackName, Is.EqualTo("new-track"));
                Assert.That(localParticipant.PublishedOptions[1].MaxFrameRate, Is.EqualTo(12));
                Assert.That(localParticipant.PublishedOptions[1].MaxBitrate, Is.EqualTo(900_000));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_StatusSourceTimeout_DoesNotHangAndAllowsLaterPublish()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeStatusVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(100), logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.AutoReadyOnStart = false;
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await WaitForConditionAsync(() => _logger.Entries.Any(entry => entry.Level == LogLevel.Error));

                LogEntry error = _logger.Entries.Single(entry => entry.Level == LogLevel.Error);
                Assert.That(error.Source, Is.EqualTo(nameof(VisionPublishCoordinator)));
                Assert.That(error.Category, Is.EqualTo(LogCategory.Vision));
                Assert.That(_globalSink.CountByLevel(LogLevel.Error), Is.Zero, "Injected diagnostics must not also reach global sinks.");
                Assert.That(error.Message, Does.StartWith("Frame source did not become ready within "));

                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(0));

                frameSource.SetReady();
                await WaitForConditionAsync(() => localParticipant.PublishVideoCallCount == 1);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_TimeoutWhileOwnedSourceStarts_KeepsStartupAndPublishesLaterFrame()
        {
            var go = new GameObject("slow-source");
            var source = go.AddComponent<SlowStartingVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            var participant = new FakeLocalParticipant();
            using var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(100), logger: _logger);
            try
            {
                source.CurrentRenderTexture = texture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    new FakeRoomConnectionService
                    {
                        IsConnected = true,
                        CurrentRoom = new FakeRoomFacade { LocalParticipant = participant }
                    });
                coordinator.SetFrameSource(source);
                await coordinator.StartAsync();
                await WaitForConditionAsync(() => _logger.Entries.Any(entry =>
                    entry.Message.StartsWith("Frame source did not become ready within ")));

                Assert.That(source.StopCaptureCount, Is.Zero, "the publish wait cancelled a camera that was still starting");

                source.DeliverFirstFrame();
                await WaitForConditionAsync(() => participant.PublishVideoCallCount == 1);
                Assert.That(coordinator.IsPublishing, Is.True);

                await coordinator.StopPublishingAsync();
                Assert.That(source.StopCaptureCount, Is.EqualTo(1), "publishing must still stop the camera it started");
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task PublishWait_StatusSourceDelayedFrame_PublishesBeforeTimeout()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeStatusVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(300), logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.AutoReadyOnStart = false;
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await Task.Delay(50);
                frameSource.SetReady();

                await WaitForConditionAsync(() => localParticipant.PublishVideoCallCount == 1);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_CancellationBeforeTimeout_PropagatesCancellation()
        {
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromSeconds(5), logger: _logger);
            using var cts = new CancellationTokenSource();

            try
            {
                MethodInfo waitForFrameSourceReady = typeof(VisionPublishCoordinator).GetMethod(
                    "WaitForFrameSourceReadyAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(waitForFrameSourceReady, Is.Not.Null);

                var waitTask = (Task)waitForFrameSourceReady.Invoke(
                    coordinator,
                    new object[] { frameSource, cts.Token });
                cts.Cancel();

                OperationCanceledException exception =
                    await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(waitTask,
                        "Cancelling before the timeout must cancel the readiness wait.");
                Assert.That(exception.CancellationToken, Is.EqualTo(cts.Token));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
            }
        }

        [Test]
        public async Task PublishWait_AlreadyCancelledReadySource_PropagatesCancellation()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromSeconds(5), logger: _logger);
            using var cts = new CancellationTokenSource();

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;
                frameSource.StartCapture();
                cts.Cancel();

                MethodInfo waitForFrameSourceReady = typeof(VisionPublishCoordinator).GetMethod(
                    "WaitForFrameSourceReadyAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(waitForFrameSourceReady, Is.Not.Null);

                var waitTask = (Task)waitForFrameSourceReady.Invoke(
                    coordinator,
                    new object[] { frameSource, cts.Token });

                OperationCanceledException exception =
                    await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(waitTask,
                        "An already-cancelled token must cancel the readiness wait.");
                Assert.That(exception.CancellationToken, Is.EqualTo(cts.Token));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_AwaitingPermission_SuspendsTimeoutUntilSourceReady()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeStatusVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(100), logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.AutoReadyOnStart = false;
                frameSource.StartState = VisionSourceState.AwaitingPermission;
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await Task.Delay(220);

                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(0));

                frameSource.SetReady();
                await WaitForConditionAsync(() => localParticipant.PublishVideoCallCount == 1);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_SourceFailure_AbortsCurrentAttemptAndAllowsRecovery()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeStatusVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(300), logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.AutoReadyOnStart = false;
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();

                frameSource.SetFailed(VisionSourceErrorKind.DeviceUnavailable, "camera offline");
                await WaitForConditionAsync(() => _logger.Entries.Any(entry => entry.Level == LogLevel.Error));

                LogEntry error = _logger.Entries.Single(entry => entry.Level == LogLevel.Error);
                Assert.That(error.Source, Is.EqualTo(nameof(VisionPublishCoordinator)));
                Assert.That(error.Category, Is.EqualTo(LogCategory.Vision));
                Assert.That(_globalSink.CountByLevel(LogLevel.Error), Is.Zero, "Injected diagnostics must not also reach global sinks.");
                Assert.That(error.Message, Does.Contain("State=Failed, Error=DeviceUnavailable"));

                Assert.That(localParticipant.PublishVideoCallCount, Is.EqualTo(0));

                frameSource.SetReady();
                await WaitForConditionAsync(() => localParticipant.PublishVideoCallCount == 1);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task PublishWait_LegacySource_DelayedFrameStillPublishes()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var localParticipant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = localParticipant }
            };
            var coordinator = new VisionPublishCoordinator(
                false,
                TimeSpan.FromMilliseconds(300), logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.AutoReadyOnStart = false;
                frameSource.CurrentRenderTexture = renderTexture;
                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await Task.Delay(50);
                frameSource.MarkFrameReady();

                await WaitForConditionAsync(() => localParticipant.PublishVideoCallCount == 1);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public void OnValidate_ClampsPublishOverridesToNonNegativeValues()
        {
            var go = new GameObject("publisher");

            try
            {
                var publisher = CreatePublisher(go);
                typeof(ConvaiVisionPublisher).GetField("publishFrameRateOverride")?.SetValue(publisher, -3);
                typeof(ConvaiVisionPublisher).GetField("publishBitrateOverride")?.SetValue(publisher, -99);

                typeof(ConvaiVisionPublisher)
                    .GetMethod("OnValidate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(publisher, null);

                Assert.That(publisher.publishFrameRateOverride, Is.EqualTo(0));
                Assert.That(publisher.publishBitrateOverride, Is.EqualTo(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        /// <summary>
        ///     A frame source the application opened for itself must survive a session ending.
        /// </summary>
        /// <remarks>
        ///     Applications routinely show the viewer what the assistant can see, which means the
        ///     camera is already running before publishing ever starts and is still wanted after it
        ///     stops. Stopping that borrowed source also interrupts the application's preview.
        /// </remarks>
        [Test]
        public async Task StopPublishing_LeavesAFrameSourceItDidNotStart_Capturing()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var participant = new FakeLocalParticipant();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = participant }
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;

                // The application opens its own camera first, exactly as a viewfinder would.
                frameSource.StartCapture();

                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await Task.Yield();
                await Task.Yield();

                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));
                // Disconnected is the enum's default value, so this is the ordinary end of a session.
                roomConnection.RaiseState(SessionState.Disconnected);
                await Task.Yield();
                await Task.Yield();

                await coordinator.StopPublishingAsync();
                Assert.That(participant.UnpublishCallCount, Is.EqualTo(1));
                frameSource.MarkFrameReady();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(
                    frameSource.IsCapturing,
                    Is.True,
                    "publishing stopped a camera it borrowed rather than one it opened");
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        /// <summary>
        ///     A frame source publishing started is still publishing's to stop.
        /// </summary>
        [Test]
        public async Task StopPublishing_StopsAFrameSourceItStarted()
        {
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var frameSourceObject = new GameObject("frame-source");
            var frameSource = frameSourceObject.AddComponent<FakeVisionFrameSource>();
            var roomConnection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = new FakeLocalParticipant() }
            };
            var coordinator = new VisionPublishCoordinator(false, logger: _logger);

            try
            {
                renderTexture.Create();
                frameSource.CurrentRenderTexture = renderTexture;

                coordinator.ConfigureDependencies(
                    new FakeVideoSourceFactory(),
                    roomConnection);
                coordinator.SetFrameSource(frameSource);

                await coordinator.StartAsync();
                roomConnection.RaiseConnected();
                await Task.Yield();
                await Task.Yield();

                Assert.That(frameSource.IsCapturing, Is.True, "publishing should have opened the camera");

                await coordinator.StopPublishingAsync();

                Assert.That(
                    frameSource.IsCapturing,
                    Is.False,
                    "publishing left running a camera that only it was using");
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(frameSourceObject);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }
        [TestCase(false)]
        [TestCase(true)]
        public async Task StopPublishing_CancelsOwnedDelayedStartup(bool completeStartup)
        {
            var go = new GameObject("delayed-source");
            var source = go.AddComponent<DelayedVisionFrameSource>();
            var connection = new FakeRoomConnectionService { IsConnected = true };
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                coordinator.ConfigureDependencies(null, connection);
                coordinator.SetFrameSource(source);
                await coordinator.StartAsync();
                Assert.That(source.StartupPending, Is.True);
                if (completeStartup) source.CompleteStartup();

                await coordinator.StopPublishingAsync();
                source.CompleteStartup(); // A late permission result must not reopen the device.

                Assert.That(source.StopCaptureCount, Is.EqualTo(1));
                Assert.That(source.StartupPending, Is.False);
                Assert.That(source.IsCapturing, Is.False);
                Assert.That(coordinator.IsPublishing, Is.False);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task SetFrameSource_StopsPreviousOwnedStartup_LeavesBorrowedReplacementRunning()
        {
            var oldObject = new GameObject("old-source");
            var newObject = new GameObject("borrowed-source");
            var oldSource = oldObject.AddComponent<DelayedVisionFrameSource>();
            var newSource = newObject.AddComponent<FakeVisionFrameSource>();
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                coordinator.ConfigureDependencies(null, new FakeRoomConnectionService { IsConnected = true });
                coordinator.SetFrameSource(oldSource);
                await coordinator.StartAsync();
                newSource.StartCapture();
                coordinator.SetFrameSource(newSource);
                await coordinator.StopPublishingAsync();
                oldSource.CompleteStartup();
                Assert.That(oldSource.StopCaptureCount, Is.EqualTo(1));
                Assert.That(oldSource.IsCapturing, Is.False);
                Assert.That(newSource.IsCapturing, Is.True);
                Assert.That(newSource.StopCaptureCount, Is.Zero);
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(oldObject);
                UnityEngine.Object.DestroyImmediate(newObject);
            }
        }

        [Test]
        public async Task SetFrameSource_WhilePublishing_RepublishesFromReplacement()
        {
            var oldObject = new GameObject("old-source");
            var newObject = new GameObject("new-source");
            var oldSource = oldObject.AddComponent<FakeVisionFrameSource>();
            var newSource = newObject.AddComponent<FakeVisionFrameSource>();
            var oldTexture = new RenderTexture(32, 32, 0);
            var newTexture = new RenderTexture(64, 32, 0);
            var participant = new FakeLocalParticipant();
            var factory = new FakeVideoSourceFactory();
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                oldSource.CurrentRenderTexture = oldTexture;
                newSource.CurrentRenderTexture = newTexture;
                coordinator.ConfigureDependencies(factory,
                    new FakeRoomConnectionService { IsConnected = true,
                        CurrentRoom = new FakeRoomFacade { LocalParticipant = participant } });
                coordinator.SetFrameSource(oldSource);
                await coordinator.StartAsync();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));

                var republished = new TaskCompletionSource<bool>();
                participant.TrackPublished += _ => republished.TrySetResult(true);
                coordinator.SetFrameSource(newSource);
                Assert.That(await Task.WhenAny(republished.Task, Task.Delay(2000)), Is.SameAs(republished.Task));

                Assert.That(participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(factory.CreatedTextures.Last(), Is.SameAs(newTexture));
                Assert.That(oldSource.IsCapturing, Is.False);
                Assert.That(newSource.IsCapturing, Is.True);
                Assert.That(coordinator.IsPublishing, Is.True);
                await coordinator.StopPublishingAsync();
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(oldObject);
                UnityEngine.Object.DestroyImmediate(newObject);
                UnityEngine.Object.DestroyImmediate(oldTexture);
                UnityEngine.Object.DestroyImmediate(newTexture);
            }
        }

        [Test]
        public async Task FrameReady_TextureReplacement_RepublishesWithoutRestartingCapture()
        {
            var go = new GameObject("frame-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var first = new RenderTexture(32, 32, 0);
            var second = new RenderTexture(64, 32, 0);
            var participant = new FakeLocalParticipant();
            var factory = new FakeVideoSourceFactory();
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                source.CurrentRenderTexture = first;
                coordinator.ConfigureDependencies(factory,
                    new FakeRoomConnectionService { IsConnected = true,
                        CurrentRoom = new FakeRoomFacade { LocalParticipant = participant } });
                coordinator.SetFrameSource(source);
                await coordinator.StartAsync();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));

                var republished = new TaskCompletionSource<bool>();
                participant.TrackPublished += _ => republished.TrySetResult(true);
                source.CurrentRenderTexture = second;
                UnityEngine.Object.DestroyImmediate(first);
                source.MarkFrameReady();
                Assert.That(await Task.WhenAny(republished.Task, Task.Delay(2000)), Is.SameAs(republished.Task));
                Assert.That(participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(factory.CreatedTextures.Last(), Is.SameAs(second));
                Assert.That(source.StopCaptureCount, Is.Zero);
                Assert.That(coordinator.IsPublishing, Is.True);
                await coordinator.StopPublishingAsync();
                source.MarkFrameReady();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(2));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                if (first != null) UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public async Task StopPublishing_LatePublishSuccess_UnpublishesThroughOriginalRoom()
        {
            var go = new GameObject("frame-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            var completion = new TaskCompletionSource<bool>();
            var participant = new FakeLocalParticipant { PublishCompletion = completion.Task };
            var replacement = new FakeLocalParticipant();
            var factory = new FakeVideoSourceFactory();
            var connection = new FakeRoomConnectionService { IsConnected = true,
                CurrentRoom = new FakeRoomFacade { LocalParticipant = participant } };
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                source.CurrentRenderTexture = texture;
                coordinator.ConfigureDependencies(factory, connection);
                coordinator.SetFrameSource(source);
                await coordinator.StartAsync();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));
                Task stopped = coordinator.StopPublishingAsync().AsTask();
                Assert.That(stopped.IsCompleted, Is.False, "stop must retire a late successful publication");
                connection.CurrentRoom = new FakeRoomFacade { LocalParticipant = replacement };
                completion.SetResult(true); // Transport deliberately ignores cancellation.
                Assert.That(await Task.WhenAny(stopped, Task.Delay(2000)), Is.SameAs(stopped));
                await stopped;
                Assert.That(participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(replacement.UnpublishCallCount, Is.Zero);
                Assert.That(factory.CreatedSources.Single().DisposeCount, Is.EqualTo(1));
                Assert.That(coordinator.IsPublishing, Is.False);
            }
            finally
            {
                completion.TrySetResult(true);
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task StartAsync_AfterUnpublishFailure_CanPublishAgain()
        {
            var go = new GameObject("frame-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            var participant = new FakeLocalParticipant();
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                source.CurrentRenderTexture = texture;
                coordinator.ConfigureDependencies(new FakeVideoSourceFactory(), new FakeRoomConnectionService { IsConnected = true,
                        CurrentRoom = new FakeRoomFacade { LocalParticipant = participant } });
                coordinator.SetFrameSource(source);
                await coordinator.StartAsync();
                participant.UnpublishException = new InvalidOperationException("transport unavailable");
                Assert.ThrowsAsync<InvalidOperationException>(async () => await coordinator.StopPublishingAsync());
                participant.UnpublishException = null;
                await coordinator.StartAsync();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(2));
                Assert.That(coordinator.IsPublishing, Is.True);
                await coordinator.StopPublishingAsync();
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task Publish_SynchronousFactoryFailure_StopsOnceAndAllowsExplicitRetry()
        {
            var go = new GameObject("status-source");
            var source = go.AddComponent<FakeStatusVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            var participant = new FakeLocalParticipant();
            var factory = new FakeVideoSourceFactory { CreationException = new InvalidOperationException("factory failed") };
            using var coordinator = new VisionPublishCoordinator(logger: _logger);
            try
            {
                source.CurrentRenderTexture = texture;
                coordinator.SetFrameSource(source);
                coordinator.ConfigureDependencies(factory,
                    new FakeRoomConnectionService { IsConnected = true,
                        CurrentRoom = new FakeRoomFacade { LocalParticipant = participant } });
                await coordinator.StartAsync();
                Assert.That(source.StopCaptureCount, Is.EqualTo(1));
                Assert.That(source.IsCapturing, Is.False);
                Assert.That(participant.PublishVideoCallCount, Is.Zero);
                await coordinator.StopPublishingAsync();

                factory.CreationException = null;
                await coordinator.StartAsync();
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(coordinator.IsPublishing, Is.True);
                source.StopCapture();
                await coordinator.StopPublishingAsync();
                Assert.That(coordinator.IsPublishing, Is.False);
                Assert.That(participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(participant.UnpublishCallCount, Is.EqualTo(1));
            }
            finally
            {
                coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private sealed class PageCanvasRig
        {
            public VisionPublishCoordinator Coordinator;
            public FakeVideoSourceFactory Factory;
            public FakeLocalParticipant Participant;
            public FakeRoomConnectionService Connection;
            public long Timestamp;

            public void Advance(TimeSpan elapsed) =>
                Timestamp += (long)(elapsed.TotalSeconds * Stopwatch.Frequency);
        }

        // A connected room and a factory that can capture a canvas element; no coordinator yet.
        private static PageCanvasRig CreateConnectedRoom()
        {
            var rig = new PageCanvasRig
            {
                Participant = new FakeLocalParticipant(),
                Factory = new FakeVideoSourceFactory()
            };
            rig.Connection = new FakeRoomConnectionService
            {
                CurrentRoom = new FakeRoomFacade { LocalParticipant = rig.Participant },
                IsConnected = true
            };
            return rig;
        }

        // A module context whose transport and room are the rig's.
        private static FakeModuleContext CreateRoomContext(PageCanvasRig rig)
        {
            var context = new FakeModuleContext(CreateRuntime(rig.Factory));
            context.RoomConnection = rig.Connection;
            return context;
        }

        private PageCanvasRig CreateConnectedCoordinator(
            bool browserPlayer, TimeSpan? frameReadyTimeout = null, IVideoSourceFactory factory = null,
            TimeSpan? publishRetryInterval = null)
        {
            PageCanvasRig rig = CreateConnectedRoom();
            rig.Coordinator = new VisionPublishCoordinator(
                browserPlayer, frameReadyTimeout, logger: _logger, publishRetryInterval: publishRetryInterval,
                timestampProvider: () => rig.Timestamp);
            rig.Coordinator.ConfigureDependencies(
                factory ?? rig.Factory,
                rig.Connection);
            return rig;
        }

        private int LoggedCount(LogLevel level, string fragment) =>
            _logger.Entries.Count(entry => entry.Level == level && entry.Message.Contains(fragment));

        [Test]
        public async Task WebGL_ASourceWithAPageCanvas_IsPublishedFromThatCanvas_NotFromTheUnityCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero, "the Unity canvas, with its UI, is not captured");
                Assert.That(rig.Factory.CreatedTextures, Is.Empty);
                Assert.That(source.StartCaptureCount, Is.EqualTo(1), "the source is started as on any platform");
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.Camera),
                    "the source's own picture, as on native platforms");
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSourceWithoutAnId_IsStartedAndWaitedFor_AndTheUnityCanvasIsNeverPublished()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource { PageCanvasElementId = " " };

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => source.StartCaptureCount == 1);
                await Task.Delay(100);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero, "nothing is published without a canvas");
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero,
                    "the Unity canvas does not stand in for a page canvas source");
                Assert.That(source.IsCapturing, Is.True, "the source keeps running while it has no canvas");

                // The page code now has its canvas: the source names it and says so.
                source.PageCanvasElementId = "vision-canvas";
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(source.StartCaptureCount, Is.EqualTo(1), "the source is not started a second time");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSourceThatNamesItsCanvasWhenItStarts_IsPublishedFromIt()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource { PageCanvasElementId = null, IdNamedOnStart = "made-on-start" };

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "made-on-start" }),
                    "the id is read once the source runs, not before it was started");
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSourceThatStaysWithoutAnId_IsReportedOnce_AndPublishedWhenItNamesOne()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, TimeSpan.FromMilliseconds(40));
            var source = new FakePageCanvasFrameSource { PageCanvasElementId = null };

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => LoggedCount(LogLevel.Warning, "its PageCanvasElementId is empty") == 1);

                // Frames go on arriving; each starts another wait that ends the same way.
                for (int frame = 0; frame < 3; frame++)
                {
                    source.RaiseFrameReady();
                    await Task.Delay(80);
                }

                Assert.That(LoggedCount(LogLevel.Warning, "its PageCanvasElementId is empty"), Is.EqualTo(1), "said once");
                Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Error), Is.Zero,
                    "a source without a canvas yet is not an error");
                Assert.That(source.IsCapturing, Is.True);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);

                source.PageCanvasElementId = "vision-canvas";
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_ACanvasElementThatIsNotInTheDocumentYet_IsReportedOnce_AndPublishedWhenThePageAddsIt()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromMilliseconds(400));
            var source = new FakePageCanvasFrameSource();
            rig.Factory.UncapturableCanvasElements.Add("vision-canvas");

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Factory.UncapturableCaptureAttempts == 1);

                // Frames go on arriving at the camera's rate: the page is not asked again for each of them.
                for (int frame = 0; frame < 5; frame++)
                {
                    rig.Advance(TimeSpan.FromMilliseconds(10));
                    source.RaiseFrameReady();
                }

                Assert.That(rig.Factory.UncapturableCaptureAttempts, Is.EqualTo(1),
                    "within the retry interval a frame does not try the canvas again");

                for (int attempt = 2; attempt <= 3; attempt++)
                {
                    rig.Advance(TimeSpan.FromMilliseconds(400));
                    source.RaiseFrameReady();
                    int expected = attempt;
                    await WaitForConditionAsync(() => rig.Factory.UncapturableCaptureAttempts == expected);
                }

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(source.IsCapturing, Is.True, "a source the publisher started keeps running for the page");
                Assert.That(source.StartCaptureCount, Is.EqualTo(1));
                Assert.That(LoggedCount(LogLevel.Error, "The page canvas 'vision-canvas' is not published: No element"), Is.EqualTo(1),
                    "one line for the missing element, not one for each frame");
                Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Error), Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedSources.All(created => created.DisposeCount >= 1), Is.True,
                    "every capture that did not become a publication is ended");
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);

                // The page adds its canvas; a frame after the interval publishes it.
                rig.Factory.UncapturableCanvasElements.Clear();
                rig.Advance(TimeSpan.FromMilliseconds(400));
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
                Assert.That(rig.Factory.CreatedSources[^1].DisposeCount, Is.Zero, "the published capture is kept");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSource_WithATransportThatCannotCaptureACanvasElement_IsNotPublished()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, factory: new FakeTextureOnlyFactory());
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => LoggedCount(LogLevel.Error, "(FakeTextureOnlyFactory) cannot capture a canvas element") == 1);
                await Task.Delay(50);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(source.IsCapturing, Is.False, "a source the publisher started is not left running for nothing");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task Native_ASourceWithAPageCanvas_IsPublishedFromItsRenderTexture()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = new FakePageCanvasFrameSource { CurrentRenderTexture = renderTexture };

            try
            {
                renderTexture.Create();
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }));
                Assert.That(rig.Factory.CapturedCanvasElements, Is.Empty, "there is no page outside a browser");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSource_ReplacingItsPreviewTexture_KeepsTheTrack_AndAnotherCanvasRepublishes()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var first = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var second = new RenderTexture(64, 64, 0, RenderTextureFormat.ARGB32);
            var source = new FakePageCanvasFrameSource { CurrentRenderTexture = first };

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                source.CurrentRenderTexture = second;
                source.RaiseFrameReady();
                source.CurrentRenderTexture = null;
                source.RaiseFrameReady();
                await Task.Delay(50);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1),
                    "the published picture is the canvas: a preview texture that changes or goes renegotiates nothing");
                Assert.That(rig.Participant.UnpublishCallCount, Is.Zero);

                source.PageCanvasElementId = "another-canvas";
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas", "another-canvas" }));
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public async Task WebGL_APublishedPageCanvasSourceThatLosesItsId_IsUnpublishedAndWaitedFor_NotReplacedByTheUnityCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, TimeSpan.FromMilliseconds(40));
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                source.PageCanvasElementId = null;
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                await Task.Delay(120);

                Assert.That(rig.Coordinator.IsPublishing, Is.False);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(source.IsCapturing, Is.True, "the source goes on running; only its canvas is gone");

                source.PageCanvasElementId = "vision-canvas";
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas", "vision-canvas" }));
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSource_ThatStops_IsUnpublished()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                source.StopCapture();
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);

                Assert.That(rig.Coordinator.IsPublishing, Is.False);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedSources[0].DisposeCount, Is.GreaterThanOrEqualTo(1),
                    "the capture of the canvas is ended with the publication");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSourceAwaitingTheBrowsersPermission_IsNotTimedOut_AndIsPublishedOnceGranted()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, TimeSpan.FromMilliseconds(40));
            var source = new FakeStatusPageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => source.State == VisionSourceState.AwaitingPermission);
                await Task.Delay(150);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(
                    _logger.Entries.Count(entry => entry.Level == LogLevel.Error || entry.Level == LogLevel.Warning),
                    Is.Zero,
                    "the user is still answering the browser's prompt: nothing to report");
                Assert.That(source.StopCaptureCount, Is.Zero, "the request is not cancelled by the frame timeout");

                source.GrantPermission();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));

                source.Fail();
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                Assert.That(rig.Coordinator.IsPublishing, Is.False, "a source that fails is unpublished");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_ACanvasThatCannotBeCaptured_IsTriedAgainAtOnce_WhenTheSourcesStatusChanges()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            var source = new FakeStatusPageCanvasFrameSource();
            rig.Factory.UncapturableCanvasElements.Add("vision-canvas");

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                source.GrantPermission();
                await WaitForConditionAsync(() => rig.Factory.UncapturableCaptureAttempts == 1);

                // The page code made its canvas and the source says so: no need to wait out the interval.
                rig.Factory.UncapturableCanvasElements.Clear();
                source.RaiseStatusChanged();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSourceThatAsksPermissionAgainAfterAReconnect_IsPublishedOnceGranted()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakeStatusPageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                source.GrantPermission();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                rig.Connection.RaiseState(SessionState.Disconnected);
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);

                // The source is started again and raises StatusChanged before it is capturing: with the ended
                // publication's canvas still on record, that would read as "the published source stopped".
                rig.Connection.RaiseConnected();
                await WaitForConditionAsync(() => source.State == VisionSourceState.AwaitingPermission);
                source.GrantPermission();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasSource_IsPublishedAgainAfterTheSessionEndsAndReconnects()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                rig.Connection.RaiseState(SessionState.Disconnected);
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                Assert.That(source.IsCapturing, Is.False, "a source the publisher started stops with the session");

                rig.Connection.RaiseConnected();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas", "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(source.StartCaptureCount, Is.EqualTo(2));
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_GameView_AfterAPageCanvasSourceIsReplacedByAnotherKind_TheUnityCanvasStaysPublishedThroughThatSourcesFrames()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
            var pageCanvas = new FakePageCanvasFrameSource();
            var other = new FakePlainFrameSource();

            try
            {
                rig.Coordinator.SetFrameSource(pageCanvas);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                rig.Coordinator.SetFrameSource(other);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1), "a source of another kind, and the game view asked for: the Unity canvas");

                other.RaiseFrameReady();
                await Task.Delay(80);

                Assert.That(rig.Coordinator.IsPublishing, Is.True,
                    "the canvas the first source was published from is forgotten with its publication");
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_APageCanvasPublicationThatFails_IsForgotten_SoTheSourcesNextStartPublishes()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource();
            source.StartCapture();
            rig.Participant.PublishFailuresRemaining = 1;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                await Task.Delay(50);
                Assert.That(rig.Coordinator.IsPublishing, Is.False, "the room refused the track");
                Assert.That(rig.Factory.CreatedSources[0].DisposeCount, Is.GreaterThanOrEqualTo(1),
                    "the capture that was started for the refused publication is ended");

                // The application turns its source off and on again.
                source.StopCapture();
                source.RaiseFrameReady();
                await Task.Delay(50);
                source.StartCapture();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True,
                    "a publication that never happened does not count as one that the stopped source ended");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        // A source the application started, so the coordinator neither starts nor stops it: its frames go on.
        private static FakePageCanvasFrameSource CreateRunningSource(RenderTexture texture = null)
        {
            var source = new FakePageCanvasFrameSource { CurrentRenderTexture = texture };
            source.StartCapture();
            return source;
        }

        private static Task RaiseFramesAsync(Action raiseFrameReady, int count = 10)
        {
            for (int frame = 0; frame < count; frame++) raiseFrameReady();
            return Task.CompletedTask;
        }

        private int ErrorCount() => _logger.Entries.Count(entry => entry.Level == LogLevel.Error);

        [TestCase(false)]
        [TestCase(true)]
        public async Task APublicationTheRoomRefuses_IsNotTriedAgainForEachFrame(bool browserPlayer)
        {
            PageCanvasRig rig = CreateConnectedCoordinator(browserPlayer, publishRetryInterval: TimeSpan.FromSeconds(30));
            var texture = new RenderTexture(32, 32, 0);
            FakePageCanvasFrameSource source = CreateRunningSource(texture);
            rig.Participant.PublishFailuresRemaining = int.MaxValue;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                await Task.Delay(50);
                int errorsOfTheFirstAttempt = ErrorCount();
                Assert.That(errorsOfTheFirstAttempt, Is.GreaterThanOrEqualTo(1), "the refusal is reported");

                // The application's camera goes on delivering frames at its own rate.
                await RaiseFramesAsync(source.RaiseFrameReady);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1),
                    "within the retry interval a frame does not ask the room again");
                Assert.That(rig.Factory.CreatedSources, Has.Count.EqualTo(1), "no video source is made for each frame");
                Assert.That(ErrorCount(), Is.EqualTo(errorsOfTheFirstAttempt), "no error line for each frame");
                Assert.That(source.IsCapturing, Is.True, "the application's source is left running");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task Native_APublicationThatThrows_IsNotTriedAgainForEachFrame()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                false, publishRetryInterval: TimeSpan.FromSeconds(30));
            var texture = new RenderTexture(32, 32, 0);
            FakePageCanvasFrameSource source = CreateRunningSource(texture);
            rig.Factory.CreationException = new InvalidOperationException("factory failed");

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => LoggedCount(LogLevel.Error, "Failed to publish video: factory failed") == 1);

                await RaiseFramesAsync(source.RaiseFrameReady);

                Assert.That(LoggedCount(LogLevel.Error, "Failed to publish video: factory failed"), Is.EqualTo(1),
                    "within the retry interval a frame does not try the publication again");
                Assert.That(source.IsCapturing, Is.True, "the application's source is left running");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task WebGL_GameView_AUnityCanvasPublicationTheRoomRefuses_IsNotTriedAgainForEachFrame()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            var source = new FakePlainFrameSource();
            rig.Participant.PublishFailuresRemaining = int.MaxValue;

            try
            {
                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await RaiseFramesAsync(source.RaiseFrameReady);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1), "the Unity canvas is not captured for each frame");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_ATexturePublicationTheRoomRefuses_IsNotTriedAgainForEachFrame_NorReplacedByTheUnityCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;
            // The application's own source: it goes on raising frames after the refusal.
            source.StartCapture();
            rig.Participant.PublishFailuresRemaining = int.MaxValue;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await RaiseFramesAsync(source.MarkFrameReady);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedTextures, Has.Count.EqualTo(1), "no video source is made for each frame");
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero, "and the game view does not stand in");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task ARefusedPublication_IsTriedAgainByAFrameAfterTheRetryInterval()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromMilliseconds(1000));
            FakePageCanvasFrameSource source = CreateRunningSource();
            rig.Participant.PublishFailuresRemaining = 2;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                // The interval starts again with each refusal.
                for (int attempt = 2; attempt <= 3; attempt++)
                {
                    rig.Advance(TimeSpan.FromMilliseconds(999));
                    for (int frame = 0; frame < 3; frame++) source.RaiseFrameReady();
                    Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(attempt - 1));

                    rig.Advance(TimeSpan.FromMilliseconds(1));
                    source.RaiseFrameReady();
                    int expected = attempt;
                    await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == expected);
                }

                Assert.That(rig.Coordinator.IsPublishing, Is.True, "the room took the third publication");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        // A room that refused the first publication of a running page canvas source, with a retry interval that
        // no test waits out: whatever publishes next did not wait for it.
        private async Task<(PageCanvasRig Rig, FakePageCanvasFrameSource Source)> CreateRefusedOnceAsync()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            FakePageCanvasFrameSource source = CreateRunningSource();
            rig.Participant.PublishFailuresRemaining = 1;
            rig.Coordinator.SetFrameSource(source);
            await rig.Coordinator.StartAsync();
            await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
            await Task.Delay(50);
            Assert.That(rig.Coordinator.IsPublishing, Is.False, "the room refused the track");
            return (rig, source);
        }

        [Test]
        public async Task ARefusedPublication_IsTriedAgainAtOnce_WhenTheSourcesStatusChanges()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            var source = new FakeStatusPageCanvasFrameSource();
            source.StartCapture();
            source.GrantPermission();
            rig.Participant.PublishFailuresRemaining = 1;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                await Task.Delay(50);
                Assert.That(rig.Coordinator.IsPublishing, Is.False, "the room refused the track");

                source.RaiseStatusChanged();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True);
                Assert.That(source.StopCaptureCount, Is.Zero, "the application's source is left running");
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task ARefusedPublication_IsTriedAgainAtOnce_WhenTheSessionReconnects()
        {
            var (rig, _) = await CreateRefusedOnceAsync();

            try
            {
                rig.Connection.RaiseState(SessionState.Disconnected);
                rig.Connection.RaiseConnected();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task ARefusedPublication_IsTriedAgainAtOnce_WhenPublishingIsEnabled()
        {
            var (rig, _) = await CreateRefusedOnceAsync();

            try
            {
                rig.Coordinator.SetPublishingEnabled(true);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task ARefusedPublication_DoesNotHoldBackTheFirstFrameOfAnotherSource()
        {
            var (rig, _) = await CreateRefusedOnceAsync();

            try
            {
                // Another source that draws into the same canvas: the refusal was not its own.
                FakePageCanvasFrameSource replacement = CreateRunningSource();
                rig.Coordinator.SetFrameSource(replacement);
                await Task.Delay(50);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1),
                    "replacing the source of a publication that never happened starts none");

                replacement.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task ARefusedPublication_IsTriedAgainAtOnce_ByAFrameFromAnotherCanvas()
        {
            var (rig, source) = await CreateRefusedOnceAsync();

            try
            {
                source.PageCanvasElementId = "other-canvas";
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas", "other-canvas" }));
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task Native_ARefusedPublication_IsTriedAgainAtOnce_ByAFrameWithAnotherTexture()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                false, publishRetryInterval: TimeSpan.FromSeconds(30));
            var texture = new RenderTexture(32, 32, 0);
            var replacement = new RenderTexture(32, 32, 0);
            FakePageCanvasFrameSource source = CreateRunningSource(texture);
            rig.Participant.PublishFailuresRemaining = 1;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                await RaiseFramesAsync(source.RaiseFrameReady, 3);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1), "the same texture waits for the interval");

                // The source allocates another texture, as a camera does when its size changes.
                source.CurrentRenderTexture = replacement;
                source.RaiseFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { texture, replacement }));
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(replacement);
            }
        }

        [Test]
        public async Task WebGL_ASourceWithATexture_IsStartedAndPublishedFromItsTexture_AsACameraTrack_NotFromTheUnityCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero, "the Unity canvas, with its UI, is not captured");
                Assert.That(rig.Factory.CapturedCanvasElements, Is.Empty);
                Assert.That(source.IsCapturing, Is.True, "the source is started as on any platform");
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.Camera),
                    "the source's own picture, as on native platforms");
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_WithoutAFrameSource_TheUnityCanvasIsPublished_AsAScreenShare()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);

            try
            {
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedTextures, Is.Empty);
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.ScreenShare));
                Assert.That(LoggedCount(LogLevel.Error, "Frame source is null"), Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_ATextureSourceWithoutAFrame_PublishesNothing_NotTheUnityCanvas_AndItsFirstFramePublishesIt()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, TimeSpan.FromMilliseconds(40));
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => LoggedCount(LogLevel.Error, "did not become ready") == 1);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero,
                    "a source that has no frame yet is waited for: the game view does not stand in for it");
                Assert.That(source.IsCapturing, Is.True, "the source that was started is left running for its first frame");

                source.CurrentRenderTexture = renderTexture;
                source.MarkFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_ATextureSourceThatReplacesItsTexture_IsRepublishedFromTheNewOne_AndOneThatStopsIsUnpublished()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var go = new GameObject("camera");
            var first = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var second = new RenderTexture(64, 64, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = first;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                source.CurrentRenderTexture = second;
                source.MarkFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { first, second }));

                source.StopCapture();
                source.MarkFrameReady();
                await WaitForConditionAsync(() => !rig.Coordinator.IsPublishing);
                await Task.Delay(50);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(2));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero,
                    "a source that stopped is not replaced by the game view");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public async Task WebGL_GameView_ATextureSourceIsNotStarted_AndTheUnityCanvasIsPublished()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;

            try
            {
                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedTextures, Is.Empty);
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.ScreenShare));
                Assert.That(source.IsCapturing, Is.False, "the game view needs no source, so none is made to render");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_GameView_APageCanvasSource_IsStillPublishedFromItsCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var source = new FakePageCanvasFrameSource();

            try
            {
                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
            }
        }

        [Test]
        public async Task WebGL_ChangingWhatIsPublished_WhilePublishing_ReplacesThePublication_AndStopsOrStartsTheSource()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                Assert.That(rig.Factory.CreatedTextures, Has.Count.EqualTo(1));

                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1), "the texture's track is taken down");
                Assert.That(source.IsCapturing, Is.False, "the source that was started for its texture is stopped");
                Assert.That(rig.Participant.PublishedOptions[1].Source, Is.EqualTo(VideoTrackSource.ScreenShare));

                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.FrameSource);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 3);

                Assert.That(rig.Factory.CreatedTextures, Has.Count.EqualTo(2));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(source.IsCapturing, Is.True);
                Assert.That(rig.Participant.PublishedOptions[2].Source, Is.EqualTo(VideoTrackSource.Camera));
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_AskingForTheGameView_AfterTheTexturesPublicationWasRefused_PublishesTheUnityCanvasAtOnce()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(
                true, publishRetryInterval: TimeSpan.FromSeconds(30));
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;
            // The application's own source: a refused publication does not stop it.
            source.StartCapture();
            rig.Participant.PublishFailuresRemaining = 1;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                await Task.Delay(50);
                Assert.That(rig.Coordinator.IsPublishing, Is.False, "the room refused the texture's track");

                // What the message for a device that cannot publish a texture tells the developer to call.
                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Coordinator.IsPublishing, Is.True, "not only after the retry interval or a reconnect");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task WebGL_AskingForTheGameView_WhileAStartedSourceHasNoFrameYet_StopsIt_AndPublishesTheUnityCanvas()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(true, TimeSpan.FromMilliseconds(40));
            var go = new GameObject("camera");
            var source = go.AddComponent<FakeVisionFrameSource>();

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => LoggedCount(LogLevel.Error, "did not become ready") == 1);
                await Task.Delay(30);
                Assert.That(source.IsCapturing, Is.True, "started here, and left running for its first frame");

                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(source.IsCapturing, Is.False, "the game view needs no source");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task WebGL_AskingForTheGameView_BeforeAnythingWasPublishedOrTried_StartsNothing()
        {
            // A connected room, and a publisher that has not been started or configured yet (a Manual policy
            // may still be on its way).
            PageCanvasRig rig = CreateConnectedCoordinator(true);
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;

            try
            {
                rig.Coordinator.SetFrameSource(source);

                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                await Task.Delay(80);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(source.IsCapturing, Is.False);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task OutsideWebGL_AskingForTheGameView_ChangesNothing()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("camera");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var source = go.AddComponent<FakeVisionFrameSource>();
            source.CurrentRenderTexture = renderTexture;

            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                rig.Coordinator.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                await Task.Delay(80);

                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1), "the track is not republished");
                Assert.That(rig.Participant.UnpublishCallCount, Is.Zero);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(source.IsCapturing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        // A publisher that acts for a WebGL player, and a room for it; the publisher makes its own coordinator.
        private static (ConvaiVisionPublisher Publisher, PageCanvasRig Rig) CreateWebGLPublisher(GameObject go)
        {
            var publisher = go.AddComponent<ConvaiVisionPublisher>();
            publisher.SetBrowserPlayerForTests(true);
            typeof(ConvaiVisionPublisher)
                .GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(publisher, null);
            return (publisher, CreateConnectedRoom());
        }

        private static void AssignFrameSource(ConvaiVisionPublisher publisher, MonoBehaviour frameSource) =>
            typeof(ConvaiVisionPublisher)
                .GetField("_frameSourceComponent", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(publisher, frameSource);

        [Test]
        public async Task RegisterAsync_OnWebGL_PublishesAnAssignedPageCanvasSourceFromItsCanvas()
        {
            var go = new GameObject("publisher");
            var (publisher, rig) = CreateWebGLPublisher(go);

            try
            {
                var pageCanvas = go.AddComponent<FakePageCanvasBehaviour>();
                go.AddComponent<FakeVisionFrameSource>();
                AssignFrameSource(publisher, pageCanvas);

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.SameAs(pageCanvas));
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_FindsAPageCanvasSourceOnAChild_WhenNoneIsAssigned()
        {
            var go = new GameObject("publisher");
            var child = new GameObject("child");
            child.transform.SetParent(go.transform);
            var (publisher, rig) = CreateWebGLPublisher(go);

            try
            {
                // A camera source next to it is what a native build would publish; a browser cannot.
                go.AddComponent<FakeVisionFrameSource>();
                var pageCanvas = child.AddComponent<FakePageCanvasBehaviour>();

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.SameAs(pageCanvas));
                Assert.That(rig.Factory.CapturedCanvasElements, Is.EqualTo(new[] { "vision-canvas" }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_WithAnAssignedTextureSource_AndTheGameViewAskedFor_PublishesTheUnityCanvas()
        {
            var go = new GameObject("publisher");
            var (publisher, rig) = CreateWebGLPublisher(go);
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);

            try
            {
                publisher.SetWebGLPublishSource(VisionWebGLPublishSource.GameView);
                var texture = go.AddComponent<FakeVisionFrameSource>();
                texture.CurrentRenderTexture = renderTexture;
                // An explicit assignment decides: a page canvas source elsewhere on the object is not taken.
                go.AddComponent<FakePageCanvasBehaviour>();
                AssignFrameSource(publisher, texture);

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.SameAs(texture));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CapturedCanvasElements, Is.Empty);
                Assert.That(rig.Factory.CreatedTextures, Is.Empty, "the source's texture is not published");
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.ScreenShare));
                Assert.That(texture.IsCapturing, Is.False, "the Unity canvas needs no source");
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public void ANewPublisher_PublishesTheFrameSourceOnWebGL()
        {
            var go = new GameObject("publisher");

            try
            {
                Assert.That(go.AddComponent<ConvaiVisionPublisher>().WebGLPublishSource,
                    Is.EqualTo(VisionWebGLPublishSource.FrameSource));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task APublisherSavedWithGameView_PublishesTheUnityCanvasOnWebGL_WithoutBeingToldAtRuntime()
        {
            var go = new GameObject("publisher");
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);
            var publisher = go.AddComponent<ConvaiVisionPublisher>();
            publisher.SetBrowserPlayerForTests(true);
            // As the inspector saves it: the serialized field, before the component wakes.
            typeof(ConvaiVisionPublisher)
                .GetField("_webGLPublishSource", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(publisher, VisionWebGLPublishSource.GameView);
            typeof(ConvaiVisionPublisher)
                .GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(publisher, null);
            PageCanvasRig rig = CreateConnectedRoom();

            try
            {
                var texture = go.AddComponent<FakeVisionFrameSource>();
                texture.CurrentRenderTexture = renderTexture;

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.WebGLPublishSource, Is.EqualTo(VisionWebGLPublishSource.GameView));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Factory.CreatedTextures, Is.Empty);
                Assert.That(texture.IsCapturing, Is.False);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_PublishesAnAssignedTextureSourceFromItsTexture()
        {
            var go = new GameObject("publisher");
            var (publisher, rig) = CreateWebGLPublisher(go);
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);

            try
            {
                var texture = go.AddComponent<FakeVisionFrameSource>();
                texture.CurrentRenderTexture = renderTexture;
                AssignFrameSource(publisher, texture);

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.SameAs(texture));
                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.Camera));
                Assert.That(texture.IsCapturing, Is.True);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_FindsATextureSourceOnAChild_WhenNoneIsAssigned()
        {
            var go = new GameObject("publisher");
            var child = new GameObject("child");
            child.transform.SetParent(go.transform);
            var (publisher, rig) = CreateWebGLPublisher(go);
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);

            try
            {
                var texture = child.AddComponent<FakeVisionFrameSource>();
                texture.CurrentRenderTexture = renderTexture;

                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.SameAs(texture));
                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }));
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_WithoutAnyFrameSource_PublishesTheUnityCanvas_AndReportsNoError()
        {
            var go = new GameObject("publisher");
            var (publisher, rig) = CreateWebGLPublisher(go);

            try
            {
                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(publisher.FrameSource, Is.Null);
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.EqualTo(1));
                Assert.That(rig.Participant.PublishedOptions[0].Source, Is.EqualTo(VideoTrackSource.ScreenShare));
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task RegisterAsync_OnWebGL_Again_HandsTheCoordinatorWhatItResolvedThisTime()
        {
            var go = new GameObject("publisher");
            var (publisher, rig) = CreateWebGLPublisher(go);
            var renderTexture = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32);

            try
            {
                var pageCanvas = go.AddComponent<FakePageCanvasBehaviour>();
                var texture = go.AddComponent<FakeVisionFrameSource>();
                texture.CurrentRenderTexture = renderTexture;
                AssignFrameSource(publisher, pageCanvas);
                FakeModuleContext context = CreateRoomContext(rig);

                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                AssignFrameSource(publisher, texture);
                await publisher.RegisterAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);

                Assert.That(publisher.FrameSource, Is.SameAs(texture));
                Assert.That(rig.Factory.CreatedTextures, Is.EqualTo(new[] { renderTexture }),
                    "the page canvas source is no longer the publisher's: the texture of the one that is");
                Assert.That(rig.Factory.UnityCanvasCaptureCount, Is.Zero);
                Assert.That(pageCanvas.IsCapturing, Is.False);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(renderTexture);
            }
        }
    }
}
