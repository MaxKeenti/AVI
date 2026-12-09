using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Identity;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Tests.EditMode.Fixtures;
using Convai.Transport.WebGL;
using NUnit.Framework;
using Newtonsoft.Json;
using UnityEngine;
using TrackKind = Convai.Runtime.Networking.Transport.TrackKind;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public sealed class TransportRoomControllerTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task InitializeAsync_CancelledDuringConnect_ClearsStateWithoutReportingFailure(bool duringTransport)
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            using var cancellation = new CancellationTokenSource();
            var transportStarted = new TaskCompletionSource<bool>();
            var pendingTransport = new TaskCompletionSource<bool>();
            var transport = new TestRealtimeTransport
            {
                ConnectHandler = async ct =>
                {
                    transportStarted.TrySetResult(true);
                    using (ct.Register(() => pendingTransport.TrySetCanceled()))
                        return await pendingTransport.Task;
                }
            };
            TransportRoomController controller = CreateController(transport);
            Task<HttpListenerContext> request = listener.GetContextAsync();
            Task<RoomConnectionAttemptResult> connect = controller.InitializeAsync(CreateRequest(endpoint), cancellation.Token);
            try
            {
                await AsyncTestDeadline.WithinAsync(request, "The room request must reach the local server.");
                if (duringTransport)
                {
                    var details = new RoomDetails("test-token", "test-room", "test-session",
                        "wss://example.invalid", "test-character-session", "test-speaker");
                    byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(details));
                    HttpListenerResponse response = request.Result.Response;
                    response.ContentType = "application/json";
                    response.ContentLength64 = body.Length;
                    await response.OutputStream.WriteAsync(body, 0, body.Length);
                    response.Close();
                    await AsyncTestDeadline.WithinAsync(transportStarted.Task,
                        "The accepted room details must reach the transport connection.");
                }
                cancellation.Cancel();
                await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(connect,
                    "Cancelling an in-flight connection must cancel the room connection.");
                Assert.That(controller.IsConnectedToRoom, Is.False);
                Assert.That(controller.HasRoomDetails, Is.False);
                Assert.That(controller.Token, Is.Null);
            }
            finally
            {
                listener.Close();
                pendingTransport.TrySetCanceled();
                try { await AsyncTestDeadline.WithinAsync(connect, "The cancelled request must finish."); }
                catch (OperationCanceledException) { }
            }
        }

        [Test]
        public async Task InitializeAsync_EachConnection_LeavesOnlyItsOwnHandlerFollowingTheTransport()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            bool transportConnects = false;
            var transport = new TestRealtimeTransport
            {
                ConnectHandler = _ => Task.FromResult(transportConnects)
            };
            TransportRoomController controller = CreateController(transport);
            int controllerOwn = transport.StateChangedSubscriberCount;

            try
            {
                // A transport that refuses the connection still leaves that attempt's handler behind.
                RoomConnectionAttemptResult refused = await ConnectOnceAsync(controller, listener, endpoint);
                Assert.That(refused.Succeeded, Is.False);
                Assert.That(controller.HasRoomDetails, Is.False, "A failed attempt must not report room details.");
                Assert.That(controller.Token, Is.Null);
                Assert.That(controller.CurrentRoom, Is.Null);
                Assert.That(transport.StateChangedSubscriberCount, Is.EqualTo(controllerOwn + 1));

                transportConnects = true;
                for (int connection = 1; connection <= 2; connection++)
                {
                    RoomConnectionAttemptResult connected = await ConnectOnceAsync(controller, listener, endpoint);
                    Assert.That(connected.Succeeded, Is.True);
                    Assert.That(transport.StateChangedSubscriberCount, Is.EqualTo(controllerOwn + 1),
                        $"Connection {connection} must replace the previous handler, not add to it.");
                    await controller.DisconnectFromRoomAsync();
                }

                controller.Dispose();
                Assert.That(transport.StateChangedSubscriberCount, Is.Zero,
                    "A disposed controller must leave nothing following the transport.");
            }
            finally
            {
                controller.Dispose();
                listener.Close();
            }
        }

        private static HttpListener StartRoomServer(out string endpoint)
        {
            var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            reservation.Stop();
            endpoint = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(endpoint);
            listener.Start();
            return listener;
        }

        private static async Task<RoomConnectionAttemptResult> ConnectOnceAsync(
            TransportRoomController controller,
            HttpListener listener,
            string endpoint,
            string characterId = "character-id")
        {
            Task<HttpListenerContext> request = listener.GetContextAsync();
            Task<RoomConnectionAttemptResult> connect = controller.InitializeAsync(
                CreateRequest(endpoint, characterId), CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(request, "The room request must reach the local server.");
            var details = new RoomDetails("test-token", "test-room", "test-session",
                "wss://example.invalid", "test-character-session", "test-speaker");
            byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(details));
            HttpListenerResponse response = request.Result.Response;
            response.ContentType = "application/json";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body, 0, body.Length);
            response.Close();
            await AsyncTestDeadline.WithinAsync(connect, "The connection attempt must finish.");
            return connect.Result;
        }

        [Test]
        public void TransportReconnect_PreservesCharacterSessionId()
        {
            var transport = new TestRealtimeTransport();
            TransportRoomController controller = CreateController(transport);
            ((IRoomDetailsStateTarget)controller).CharacterSessionID = "character-session-1";

            transport.RaiseStateChanged(TransportState.Reconnecting);
            Assert.That(controller.CharacterSessionID, Is.EqualTo("character-session-1"));

            transport.RaiseStateChanged(TransportState.Connected);
            Assert.That(controller.CharacterSessionID, Is.EqualTo("character-session-1"));
        }

        [Test]
        public void DisconnectFromRoomAsync_WhenTransportFails_ClearsControllerStateAndPreservesFailure()
        {
            var failure = new InvalidOperationException("Synthetic disconnect failure.");
            var transport = new TestRealtimeTransport { DisconnectFailure = failure };
            var registry = new TestAgentRegistry();
            var playerSession = new TestPlayerSession();
            TransportRoomController controller = CreateController(transport, registry, playerSession);
            var state = (IRoomDetailsStateTarget)controller;
            state.Token = "token";
            state.RoomName = "room";
            state.RoomURL = "wss://example.invalid";
            state.SessionID = "session-1";
            state.CharacterSessionID = "character-session-1";
            state.HasRoomDetails = true;
            transport.RaiseStateChanged(TransportState.Connected);

            InvalidOperationException thrown = Assert.ThrowsAsync<InvalidOperationException>(
                async () => await controller.DisconnectFromRoomAsync());

            Assert.That(thrown, Is.SameAs(failure));
            Assert.That(controller.Token, Is.Null);
            Assert.That(controller.RoomName, Is.Null);
            Assert.That(controller.RoomURL, Is.Null);
            Assert.That(controller.SessionID, Is.Null);
            Assert.That(controller.CharacterSessionID, Is.Null);
            Assert.That(controller.HasRoomDetails, Is.False);
            Assert.That(controller.IsConnectedToRoom, Is.False);
            Assert.That(registry.ClearTransportBindingsCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Connect_WhenTheRoomAlreadyHoldsASubscribedTrack_NotifiesItOnceAcrossAReconnect()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            const string membershipIdentity = "character:membership-1";
            var participant = new TestRemoteParticipant("participant-1", membershipIdentity);
            var audioTrack = new TestRemoteAudioTrack("track-1", "agent-audio", participant);
            participant.SetAudioTracks(audioTrack);
            var transport = new TestRealtimeTransport { Room = new TestRoomFacade("room-1", participant) };
            TransportRoomController controller = CreateController(transport);
            int notifications = 0;
            IRemoteAudioTrack notifiedTrack = null;
            string notifiedParticipantSid = null;
            string notifiedParticipantIdentity = null;
            controller.OnRemoteAudioTrackSubscribed += (track, participantSid, participantIdentity) =>
            {
                notifications++;
                notifiedTrack = track;
                notifiedParticipantSid = participantSid;
                notifiedParticipantIdentity = participantIdentity;
            };

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint)).Succeeded, Is.True);
                transport.RaiseStateChanged(TransportState.Reconnecting);
                transport.RaiseStateChanged(TransportState.Connected);

                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(notifiedTrack, Is.SameAs(audioTrack));
                Assert.That(notifiedParticipantSid, Is.EqualTo("participant-1"));
                Assert.That(notifiedParticipantIdentity, Is.EqualTo(membershipIdentity));
                Assert.That(controller.CurrentRoom, Is.SameAs(transport.Room));
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public async Task FacadeAudioSubscription_AfterConnect_NotifiesOnceAcrossAReconnect()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            var participant = new TestRemoteParticipant("participant-1", "character-1");
            var room = new TestRoomFacade("room-1", participant);
            var transport = new TestRealtimeTransport { Room = room };
            TransportRoomController controller = CreateController(transport);
            int notifications = 0;
            controller.OnRemoteAudioTrackSubscribed += (_, _, _) => notifications++;

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint)).Succeeded, Is.True);
                Assert.That(notifications, Is.Zero);

                var audioTrack = new TestRemoteAudioTrack("track-1", "agent-audio", participant);
                participant.SetAudioTracks(audioTrack);
                room.RaiseAudioTrackSubscribed(audioTrack, participant);
                transport.RaiseStateChanged(TransportState.Reconnecting);
                transport.RaiseStateChanged(TransportState.Connected);

                Assert.That(notifications, Is.EqualTo(1));
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public async Task AudioSubscriptionPolicy_WhenItRefusesACharacter_DisablesItsTrackAndDoesNotRouteIt()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            var transport = new TestRealtimeTransport();
            TestRemoteAudioTrack audioTrack = AddCharacterAudio(transport);
            TransportRoomController controller = CreateController(transport);
            string policyIdentity = null;
            int routed = 0;
            controller.OnRemoteAudioTrackSubscribed += (_, _, _) => routed++;
            controller.SetAudioSubscriptionPolicy(identity =>
            {
                policyIdentity = identity;
                return identity != "character-1";
            });

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint)).Succeeded, Is.True);

                Assert.That(policyIdentity, Is.EqualTo("character-1"));
                Assert.That(audioTrack.RemoteAudioEnabled, Is.False,
                    "A character whose remote audio is off must not be heard when its track arrives.");
                Assert.That(routed, Is.Zero);
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public async Task ApplyRemoteAudioPreference_DisablesThenRestoresTheCharactersAudio()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            var transport = new TestRealtimeTransport();
            TestRemoteAudioTrack audioTrack = AddCharacterAudio(transport);
            var registry = new TestAgentRegistry();
            registry.ParticipantIds["character-1"] = "participant-1";
            TransportRoomController controller = CreateController(transport, registry);

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint)).Succeeded, Is.True);
                var unsubscribed = new List<(string participantSid, string characterId)>();
                IRemoteAudioTrack resubscribed = null;
                controller.OnRemoteAudioTrackUnsubscribed += (sid, characterId) => unsubscribed.Add((sid, characterId));
                controller.OnRemoteAudioTrackSubscribed += (track, _, _) => resubscribed = track;

                controller.ApplyRemoteAudioPreference("character-1", false);
                Assert.That(audioTrack.RemoteAudioEnabled, Is.False);
                Assert.That(unsubscribed, Is.EqualTo(new[] { ("participant-1", "character-1") }),
                    "Disabling releases the character's playback.");

                controller.ApplyRemoteAudioPreference("character-1", true);
                Assert.That(audioTrack.RemoteAudioEnabled, Is.True);
                Assert.That(resubscribed, Is.SameAs(audioTrack), "Enabling routes the character's audio again.");
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public async Task RosterlessRoom_InAMultiCharacterScene_BindsAParticipantOnlyByIdentity()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            var registry = new MockAgentRegistry();
            registry.RegisterCharacter(new TestCharacterAgent("character-a", "Sofia"));
            registry.RegisterCharacter(new TestCharacterAgent("character-b", "James"));
            // A rosterless room can hold a bot without a character identity, another player and a second bot.
            var transport = new TestRealtimeTransport
            {
                Room = new TestRoomFacade("room-1",
                    new TestRemoteParticipant("bot-sid", "convai-bot"),
                    new TestRemoteParticipant("user-sid", "User-session-2"),
                    new TestRemoteParticipant("character-b-sid", "character-b"))
            };
            TransportRoomController controller = CreateController(transport, registry);

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint, "character-a")).Succeeded,
                    Is.True);

                Assert.That(registry.TryGetParticipantId("character-a", out _), Is.False,
                    "The connected character's bot is bound when it reports ready, not by guessing a participant.");
                Assert.That(registry.TryGetParticipantId("character-b", out string boundSid), Is.True);
                Assert.That(boundSid, Is.EqualTo("character-b-sid"));
                Assert.That(registry.TryGetCharacterByParticipantId("user-sid", out _), Is.False);
                Assert.That(registry.TryGetCharacterByParticipantId("bot-sid", out _), Is.False);
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public async Task UnsolicitedDisconnect_ClearsSessionStateAndStopsFollowingTheRoom()
        {
            using HttpListener listener = StartRoomServer(out string endpoint);
            var participant = new TestRemoteParticipant("participant-1", "character-1");
            var room = new TestRoomFacade("room-1", participant);
            var transport = new TestRealtimeTransport { Room = room };
            var registry = new TestAgentRegistry();
            TransportRoomController controller = CreateController(transport, registry);
            var reasons = new List<DisconnectReason>();
            int notifications = 0;
            controller.OnUnexpectedRoomDisconnected += reasons.Add;
            controller.OnRemoteAudioTrackSubscribed += (_, _, _) => notifications++;

            try
            {
                Assert.That((await ConnectOnceAsync(controller, listener, endpoint)).Succeeded, Is.True);
                Assert.That(controller.HasRoomDetails, Is.True);

                transport.RaiseDisconnected(DisconnectReason.RoomDeleted);

                Assert.That(reasons, Is.EqualTo(new[] { DisconnectReason.RoomDeleted }));
                Assert.That(controller.CurrentRoom, Is.Null);
                Assert.That(controller.Token, Is.Null);
                Assert.That(controller.RoomName, Is.Null);
                Assert.That(controller.SessionID, Is.Null);
                Assert.That(controller.CharacterSessionID, Is.Null);
                Assert.That(controller.HasRoomDetails, Is.False);
                Assert.That(controller.IsConnectedToRoom, Is.False);
                Assert.That(registry.ClearTransportBindingsCallCount, Is.EqualTo(1));

                room.RaiseAudioTrackSubscribed(new TestRemoteAudioTrack("track-1", "agent-audio", participant),
                    participant);
                Assert.That(notifications, Is.Zero, "The controller must stop following the room it left.");
            }
            finally
            {
                controller.Dispose();
            }
        }

        [Test]
        public void WebGLController_WhenThePolicyRefusesACharacter_DisablesItsTrackAndDoesNotRouteIt()
        {
            var transport = new TestRealtimeTransport();
            TestRemoteAudioTrack audioTrack = AddCharacterAudio(transport);
            var runnerHost = new GameObject("WebGLControllerTestRunner");
            WebGLRoomController controller = CreateWebGLController(transport, new TestAgentRegistry(), runnerHost);
            try
            {
                int routed = 0;
                controller.OnRemoteAudioTrackSubscribed += (_, _, _) => routed++;
                controller.SetAudioSubscriptionPolicy(identity => identity != "character-1");
                transport.RaiseConnected();

                transport.RaiseTrackSubscribed(new TrackInfo("track-1", "participant-1", "character-1",
                    TrackKind.Audio, "agent-audio"));

                Assert.That(audioTrack.RemoteAudioEnabled, Is.False,
                    "A character whose remote audio is off must not be heard when its track arrives.");
                Assert.That(routed, Is.Zero);
            }
            finally
            {
                controller.Dispose();
                UnityEngine.Object.DestroyImmediate(runnerHost);
            }
        }

        [Test]
        public void WebGLController_ApplyRemoteAudioPreference_DisablesThenRestoresTheCharactersAudio()
        {
            var transport = new TestRealtimeTransport();
            TestRemoteAudioTrack audioTrack = AddCharacterAudio(transport);
            var registry = new TestAgentRegistry();
            registry.ParticipantIds["character-1"] = "participant-1";
            var runnerHost = new GameObject("WebGLControllerTestRunner");
            WebGLRoomController controller = CreateWebGLController(transport, registry, runnerHost);
            try
            {
                var unsubscribed = new List<(string participantSid, string characterId)>();
                IRemoteAudioTrack resubscribed = null;
                controller.OnRemoteAudioTrackUnsubscribed += (sid, characterId) => unsubscribed.Add((sid, characterId));
                controller.OnRemoteAudioTrackSubscribed += (track, _, _) => resubscribed = track;
                transport.RaiseConnected();

                controller.ApplyRemoteAudioPreference("character-1", false);
                Assert.That(audioTrack.RemoteAudioEnabled, Is.False);
                Assert.That(unsubscribed, Is.EqualTo(new[] { ("participant-1", "character-1") }),
                    "Disabling releases the character's playback, as on native.");

                controller.ApplyRemoteAudioPreference("character-1", true);
                Assert.That(audioTrack.RemoteAudioEnabled, Is.True);
                Assert.That(resubscribed, Is.SameAs(audioTrack), "Enabling routes the character's audio again.");
            }
            finally
            {
                controller.Dispose();
                UnityEngine.Object.DestroyImmediate(runnerHost);
            }
        }

        private static TestRemoteAudioTrack AddCharacterAudio(TestRealtimeTransport transport)
        {
            var participant = new TestRemoteParticipant("participant-1", "character-1");
            var audioTrack = new TestRemoteAudioTrack("track-1", "agent-audio", participant);
            participant.SetAudioTracks(audioTrack);
            transport.Room = new TestRoomFacade("room-1", participant);
            return audioTrack;
        }

        private static WebGLRoomController CreateWebGLController(
            TestRealtimeTransport transport,
            TestAgentRegistry registry,
            GameObject runnerHost) =>
            new(
                registry,
                new TestPlayerSession(),
                new TestTransportConfiguration(),
                new RecordingUnityScheduler(),
                new TestLogger(),
                null,
                transport,
                runnerHost.AddComponent<CoroutineRunner>());

        private sealed class CoroutineRunner : MonoBehaviour
        {
        }

        private static RoomConnectRequest CreateRequest(string endpoint, string characterId = "character-id") =>
            new("audio", endpoint, characterId,
                identity: ConnectionIdentity.Create(null, playerName: "Player"));

        private static TransportRoomController CreateController(
            TestRealtimeTransport transport,
            IAgentRegistry registry = null,
            TestPlayerSession playerSession = null,
            TestLogger logger = null) =>
            new(
                registry ?? new TestAgentRegistry(),
                playerSession ?? new TestPlayerSession(),
                new TestTransportConfiguration(),
                new RecordingUnityScheduler(),
                logger ?? new TestLogger(),
                null,
                transport);

        private sealed class TestRealtimeTransport : IRealtimeTransport
        {
            public Func<CancellationToken, Task<bool>> ConnectHandler { get; set; }
            public Exception DisconnectFailure { get; set; }
            public TransportState State { get; private set; } = TransportState.Connected;
            public TransportSessionInfo? CurrentSession => null;
            public bool IsAudioPlaybackActive => false;
            public bool IsConnected => State == TransportState.Connected;
            public IRoomFacade Room { get; set; }

            public event Action<DataPacket> DataReceived;
            public event Action<TransportSessionInfo> Connected;
            public event Action<DisconnectReason> Disconnected;
            public event Action<TransportError> ConnectionFailed;
            public event Action<TransportState> StateChanged;
            public event Action<TransportParticipantInfo> ParticipantConnected;
            public event Action<TransportParticipantInfo> ParticipantDisconnected;
            public event Action<TrackInfo> TrackSubscribed;
            public event Action<TrackInfo> TrackUnsubscribed;

            public Task SendDataAsync(ReadOnlyMemory<byte> payload, bool reliable = true, string topic = null,
                string[] destinationIdentities = null, CancellationToken ct = default) => Task.CompletedTask;

            public Task<bool> ConnectAsync(string url, string token, TransportConnectOptions options = null,
                CancellationToken ct = default) => ConnectHandler?.Invoke(ct) ?? Task.FromResult(true);

            public Task DisconnectAsync(DisconnectReason reason = DisconnectReason.ClientInitiated,
                CancellationToken ct = default) => DisconnectFailure == null
                ? Task.CompletedTask
                : Task.FromException(DisconnectFailure);

            public void EnableAudio() { }
            public bool CanEnableAudio() => true;
            public void Dispose() { }

            public int StateChangedSubscriberCount => StateChanged?.GetInvocationList().Length ?? 0;

            public void RaiseTrackSubscribed(TrackInfo track) => TrackSubscribed?.Invoke(track);
            public void RaiseConnected() => Connected?.Invoke(new TransportSessionInfo("room-1"));
            public void RaiseStateChanged(TransportState state)
            {
                State = state;
                StateChanged?.Invoke(state);
            }
            public void RaiseDisconnected(DisconnectReason reason)
            {
                State = TransportState.Disconnected;
                Disconnected?.Invoke(reason);
            }
        }

        private sealed class TestRemoteAudioTrack : IRemoteAudioTrack, IRemoteAudioControlTrack
        {
            public TestRemoteAudioTrack(string sid, string name, IRemoteParticipant participant)
            {
                Sid = sid;
                Name = name;
                Participant = participant;
            }

            public string Sid { get; }
            public string Name { get; }
            public TrackKind Kind => TrackKind.Audio;
            public bool IsMuted => false;
            public IRemoteParticipant Participant { get; }
            public bool IsSubscribed => true;
            public bool RemoteAudioEnabled { get; private set; } = true;

            public event Action<bool> MuteChanged;

            public void SetRemoteAudioEnabled(bool enabled) => RemoteAudioEnabled = enabled;
        }

        private sealed class TestAgentRegistry : IAgentRegistry
        {
            public int ClearTransportBindingsCallCount { get; private set; }
            public IReadOnlyList<IConvaiCharacterAgent> Characters => Array.Empty<IConvaiCharacterAgent>();

            public event Action<IConvaiCharacterAgent> CharacterRegistered;
            public event Action<IConvaiCharacterAgent> CharacterUnregistered;

            public void RegisterCharacter(IConvaiCharacterAgent character) { }
            public void Unregister(IConvaiCharacterAgent character) { }
            public bool TryGetCharacter(string characterId, out IConvaiCharacterAgent agent)
            {
                agent = null;
                return false;
            }
            public bool TryGetAudioSource(IConvaiCharacterAgent character, out AudioSource audioSource)
            {
                audioSource = null;
                return false;
            }
            public void SetAudioSource(IConvaiCharacterAgent character, AudioSource audioSource) { }
            public Dictionary<string, string> ParticipantIds { get; } = new();
            public void SetParticipantId(string characterId, string participantId) { }
            public bool TryGetParticipantId(string characterId, out string participantId) =>
                ParticipantIds.TryGetValue(characterId, out participantId);
            public bool TryGetCharacterByParticipantId(string participantId, out IConvaiCharacterAgent agent)
            {
                agent = null;
                return false;
            }
            public void ClearTransportBindings() => ClearTransportBindingsCallCount++;
            public void SetCharacterMuted(string characterId, bool muted) { }
            public bool IsCharacterMuted(string characterId) => false;
        }

        private sealed class TestPlayerSession : IPlayerSession
        {
            public string PlayerId => "player-1";
            public string PlayerName => "Player";
        }

        private sealed class TestTransportConfiguration : ITransportConfiguration
        {
            public string ApiKey => "test-key";
            public string CoreServerUrl => "https://example.invalid";
            public ConvaiConnectionType ConnectionType => ConvaiConnectionType.Audio;
            public string VideoTrackName => "video";
            public ConvaiServerEndpoint ServerEndpoint => ConvaiServerEndpoint.Connect;
            public LipSyncTransportOptions LipSyncTransportOptions => LipSyncTransportOptions.Disabled;
            public bool Debug => false;
        }
    }
}
