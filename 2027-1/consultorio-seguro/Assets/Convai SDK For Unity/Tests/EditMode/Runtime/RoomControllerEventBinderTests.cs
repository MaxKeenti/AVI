using System;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class RoomControllerEventBinderTests
    {
        [Test]
        public void Attach_ForwardsOnlyNonConnectionEvents()
        {
            int unexpectedDisconnects = 0;
            DisconnectReason? unexpectedReason = null;
            int subscribedCount = 0;
            int unsubscribedCount = 0;

            var binder = new RoomControllerEventBinder(
                reason =>
                {
                    unexpectedDisconnects++;
                    unexpectedReason = reason;
                },
                (_, participantId, characterId) =>
                {
                    subscribedCount++;
                    Assert.AreEqual("participant-1", participantId);
                    Assert.AreEqual("char-1", characterId);
                },
                (participantId, characterId) =>
                {
                    unsubscribedCount++;
                    Assert.AreEqual("participant-1", participantId);
                    Assert.AreEqual("char-1", characterId);
                });

            var events = new TestRoomControllerEvents();
            binder.Attach(events);

            events.RaiseUnexpectedRoomDisconnected(DisconnectReason.RoomDeleted);
            events.RaiseRemoteAudioTrackSubscribed(null, "participant-1", "char-1");
            events.RaiseRemoteAudioTrackUnsubscribed("participant-1", "char-1");

            Assert.AreEqual(1, unexpectedDisconnects);
            Assert.AreEqual(DisconnectReason.RoomDeleted, unexpectedReason);
            Assert.AreEqual(1, subscribedCount);
            Assert.AreEqual(1, unsubscribedCount);
        }

        [Test]
        public void Detach_StopsForwardingCallbacks()
        {
            int callbackCount = 0;
            var binder = new RoomControllerEventBinder(
                _ => callbackCount++,
                (_, _, _) => callbackCount++,
                (_, _) => callbackCount++);

            var events = new TestRoomControllerEvents();
            binder.Attach(events);
            binder.Detach();

            events.RaiseUnexpectedRoomDisconnected(DisconnectReason.TransportError);
            events.RaiseRemoteAudioTrackSubscribed(null, "participant-1", "char-1");
            events.RaiseRemoteAudioTrackUnsubscribed("participant-1", "char-1");

            Assert.AreEqual(0, callbackCount);
        }

        private sealed class TestRoomControllerEvents : IRoomControllerEvents
        {
            public event Action<DisconnectReason> OnUnexpectedRoomDisconnected;
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed;
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed;

            public void RaiseUnexpectedRoomDisconnected(DisconnectReason reason) =>
                OnUnexpectedRoomDisconnected?.Invoke(reason);
            public void RaiseRemoteAudioTrackSubscribed(IRemoteAudioTrack track, string participantId, string characterId) =>
                OnRemoteAudioTrackSubscribed?.Invoke(track, participantId, characterId);
            public void RaiseRemoteAudioTrackUnsubscribed(string participantId, string characterId) =>
                OnRemoteAudioTrackUnsubscribed?.Invoke(participantId, characterId);
        }
    }
}
