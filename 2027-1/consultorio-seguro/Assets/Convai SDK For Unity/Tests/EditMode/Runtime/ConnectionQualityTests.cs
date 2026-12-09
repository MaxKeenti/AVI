using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Runtime.Facades;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Convai.Transport.Native;
using Convai.Transport.WebGL;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The room manager reports the player's own connection quality: what the current room last
    ///     said, never a replaced room's word, and Unknown whenever there is no room to ask.
    /// </summary>
    internal sealed class ConnectionQualityTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private List<ConnectionQuality> _reports;
        private LocalConnectionQualityTracker _tracker;

        [SetUp]
        public void SetUp()
        {
            _reports = new List<ConnectionQuality>();
            _tracker = new LocalConnectionQualityTracker(_reports.Add);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null) Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        [Test]
        public void Unbound_ReadsUnknown()
        {
            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Unknown));
        }

        [Test]
        public void Binding_TakesTheRoomsLastReport()
        {
            var room = new TestRoomFacade("room") { LocalConnectionQuality = ConnectionQuality.Good };

            _tracker.Bind(room);

            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Good),
                "A judgement that arrived while the session was connecting must not be lost.");
            Assert.That(_reports, Is.EqualTo(new[] { ConnectionQuality.Good }));
        }

        [Test]
        public void Reports_AreForwardedOnlyWhenTheyChange()
        {
            var room = new TestRoomFacade("room");
            _tracker.Bind(room);

            room.RaiseLocalConnectionQuality(ConnectionQuality.Excellent);
            room.RaiseLocalConnectionQuality(ConnectionQuality.Excellent);
            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);

            Assert.That(_reports, Is.EqualTo(new[] { ConnectionQuality.Excellent, ConnectionQuality.Poor }));
            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Poor));
        }

        [Test]
        public void Unbinding_ReadsUnknownAndSaysSo()
        {
            var room = new TestRoomFacade("room");
            _tracker.Bind(room);
            room.RaiseLocalConnectionQuality(ConnectionQuality.Good);

            _tracker.Bind(null);

            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Unknown),
                "A closed room has no quality; its last one must not outlive it.");
            Assert.That(_reports, Is.EqualTo(new[] { ConnectionQuality.Good, ConnectionQuality.Unknown }));

            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);
            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Unknown));
        }

        [Test]
        public void AReplacedRoom_CanNoLongerChangeTheAnswer()
        {
            var previous = new TestRoomFacade("previous");
            var current = new TestRoomFacade("current");
            _tracker.Bind(previous);
            _tracker.Bind(current);

            previous.RaiseLocalConnectionQuality(ConnectionQuality.Lost);
            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Unknown),
                "A report still queued for the replaced room must land on nothing.");

            current.RaiseLocalConnectionQuality(ConnectionQuality.Excellent);
            Assert.That(_tracker.Quality, Is.EqualTo(ConnectionQuality.Excellent));
        }

        [Test]
        public void BindingTheSameRoomAgain_DoesNotReportTwice()
        {
            var room = new TestRoomFacade("room");
            _tracker.Bind(room);
            _tracker.Bind(room);

            room.RaiseLocalConnectionQuality(ConnectionQuality.Good);
            _tracker.Bind(null);
            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);

            Assert.That(_reports, Is.EqualTo(new[] { ConnectionQuality.Good, ConnectionQuality.Unknown }),
                "A second subscription would outlive the unbind and keep reporting a closed room.");
        }

        [TestCase(LiveKit.Proto.ConnectionQuality.QualityExcellent, ConnectionQuality.Excellent)]
        [TestCase(LiveKit.Proto.ConnectionQuality.QualityGood, ConnectionQuality.Good)]
        [TestCase(LiveKit.Proto.ConnectionQuality.QualityPoor, ConnectionQuality.Poor)]
        [TestCase(LiveKit.Proto.ConnectionQuality.QualityLost, ConnectionQuality.Lost)]
        [TestCase((LiveKit.Proto.ConnectionQuality)99, ConnectionQuality.Unknown)]
        public void Native_MapsLiveKitQuality(LiveKit.Proto.ConnectionQuality quality, ConnectionQuality expected)
        {
            Assert.That(NativeRoomFacade.MapConnectionQuality(quality), Is.EqualTo(expected));
        }

        [TestCase(LiveKit.ConnectionQuality.Excellent, ConnectionQuality.Excellent)]
        [TestCase(LiveKit.ConnectionQuality.Good, ConnectionQuality.Good)]
        [TestCase(LiveKit.ConnectionQuality.Poor, ConnectionQuality.Poor)]
        [TestCase(LiveKit.ConnectionQuality.Lost, ConnectionQuality.Lost)]
        [TestCase(LiveKit.ConnectionQuality.Unknown, ConnectionQuality.Unknown)]
        public void WebGL_MapsBrowserQuality(LiveKit.ConnectionQuality quality, ConnectionQuality expected)
        {
            Assert.That(WebGLRoomFacade.MapConnectionQuality(quality), Is.EqualTo(expected));
        }

        [Test]
        public void RoomManager_FollowsTheConnectedRoom_AndReadsUnknownOnceTheSessionEnds()
        {
            var room = new TestRoomFacade("room") { LocalConnectionQuality = ConnectionQuality.Excellent };
            ConvaiRoomManager roomManager = CreateRoomManager(room);
            var reports = new List<ConnectionQuality>();
            roomManager.ConnectionQualityChanged += reports.Add;
            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Unknown),
                "Nothing is connected yet.");

            Transition(roomManager, SessionState.Connecting, SessionState.Connected);
            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Excellent));

            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);
            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Poor));

            Transition(roomManager, SessionState.Connected, SessionState.Disconnected);
            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Unknown));
            Assert.That(reports, Is.EqualTo(new[]
            {
                ConnectionQuality.Excellent, ConnectionQuality.Poor, ConnectionQuality.Unknown
            }));
        }

        [Test]
        public void Events_ForwardTheRoomsChangesUntilDisposed()
        {
            var room = new TestRoomFacade("room") { LocalConnectionQuality = ConnectionQuality.Good };
            ConvaiRoomManager roomManager = CreateRoomManager(room);
            var events = new ConvaiEvents(new EventHub(new ImmediateUnityScheduler()));
            events.BindRoom(roomManager);
            var reports = new List<ConnectionQuality>();
            events.OnConnectionQualityChanged += reports.Add;

            Transition(roomManager, SessionState.Connecting, SessionState.Connected);
            events.Dispose();
            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);

            Assert.That(reports, Is.EqualTo(new[] { ConnectionQuality.Good }));
        }

        [Test]
        public void RoomManager_ReadsUnknownAfterAnError()
        {
            var room = new TestRoomFacade("room") { LocalConnectionQuality = ConnectionQuality.Good };
            ConvaiRoomManager roomManager = CreateRoomManager(room);
            Transition(roomManager, SessionState.Connecting, SessionState.Connected);

            Transition(roomManager, SessionState.Connected, SessionState.Error);

            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Unknown));
        }

        [Test]
        public void RoomManager_ReadsUnknownOnceItsCompositionIsDisposed()
        {
            var room = new TestRoomFacade("room") { LocalConnectionQuality = ConnectionQuality.Good };
            ConvaiRoomManager roomManager = CreateRoomManager(room);
            Transition(roomManager, SessionState.Connecting, SessionState.Connected);

            roomManager.DisposeCurrentComposition();

            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Unknown),
                "The room belonged to the composition; its quality goes with it.");
            room.RaiseLocalConnectionQuality(ConnectionQuality.Poor);
            Assert.That(roomManager.ConnectionQuality, Is.EqualTo(ConnectionQuality.Unknown));
        }

        [Test]
        public void TheBrowserPluginParsesLost()
        {
            // livekit-client reports "lost"; an enum without it made the bridge throw and drop the event.
            FieldInfo field = typeof(LiveKit.ConnectionQuality).GetField("Lost");
            Assert.IsNotNull(field, "The browser plugin's ConnectionQuality has no Lost member.");
            var member = (System.Runtime.Serialization.EnumMemberAttribute)Attribute.GetCustomAttribute(
                field, typeof(System.Runtime.Serialization.EnumMemberAttribute));
            Assert.That(member?.Value, Is.EqualTo("lost"));
        }

        private ConvaiRoomManager CreateRoomManager(IRoomFacade room)
        {
            var go = new GameObject("RoomManager-connection-quality");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            roomManager.BindConnection(new RoomController(room));
            // Connected would otherwise schedule the microphone auto-start coroutine.
            SetPrivateField(roomManager, "_autoStartMicrophoneCompleted", true);
            return roomManager;
        }

        private static void Transition(ConvaiRoomManager roomManager, SessionState from, SessionState to)
        {
            MethodInfo method = typeof(ConvaiRoomManager).GetMethod("HandleCoordinatorStateChanged",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "Missing private method HandleCoordinatorStateChanged.");
            method.Invoke(roomManager, new object[] { SessionStateChanged.Create(from, to, "session-1") });
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {name}.");
            field.SetValue(target, value);
        }

        private sealed class RoomController : IConvaiRoomController
        {
            public RoomController(IRoomFacade room) => CurrentRoom = room;

            public IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom { get; }
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom => true;
            public string SessionID => "session-1";
            public string CharacterSessionID => null;
            public string RoomName => "room";
            public string RoomURL => null;
            public string Token => null;
            public string ResolvedSpeakerId => null;
            public string RequestTraceId => null;
            public string ResolvedEndUserId => null;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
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
