using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Transport;
using Convai.Tests.EditMode.Fixtures;
using Convai.Transport.Native;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Pins the completion contract of a client-initiated disconnect. The backend is exercised with a
    ///     room that never connected: <c>Room.Disconnect()</c> returns at once on such a room and raises no
    ///     event, which is exactly what a released room does after a local disconnect.
    /// </summary>
    [TestFixture]
    public sealed class LiveKitRoomBackendDisconnectTests
    {
        private LiveKitRoomBackend _backend;
        private int _roomDisconnectedCount;

        [SetUp]
        public void SetUp()
        {
            _backend = new LiveKitRoomBackend(TestLogger.Silent);
            _roomDisconnectedCount = 0;
            _backend.RoomDisconnected += (_, _) => _roomDisconnectedCount++;
        }

        [TearDown]
        public void TearDown() => _backend.Dispose();

        [Test]
        public void DisconnectAsync_WhenConnected_CompletesWhenTheRoomIsReleased()
        {
            _backend.State = TransportState.Connected;

            Task disconnect = _backend.DisconnectAsync();

            Assert.That(disconnect.IsCompleted, Is.True,
                "A local disconnect has no room event to wait for; it must complete when Room.Disconnect() returns.");
            Assert.That(disconnect.IsFaulted, Is.False);
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
        }

        [Test]
        public void DisconnectAsync_WhenConnected_DoesNotRaiseRoomDisconnected()
        {
            _backend.State = TransportState.Connected;

            Task disconnect = _backend.DisconnectAsync();

            Assert.That(disconnect.IsCompleted, Is.True);
            Assert.That(_roomDisconnectedCount, Is.Zero,
                "RoomDisconnected is reserved for disconnects the room itself reports; the caller of DisconnectAsync already knows.");
        }

        [Test]
        public void DisconnectAsync_WhenReconnecting_EndsDisconnected()
        {
            _backend.State = TransportState.Reconnecting;

            Task disconnect = _backend.DisconnectAsync();

            Assert.That(disconnect.IsCompleted, Is.True);
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
        }

        [Test]
        public void DisconnectAsync_WhenAlreadyDisconnected_IsANoOp()
        {
            Task disconnect = _backend.DisconnectAsync();

            Assert.That(disconnect.IsCompleted, Is.True);
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
            Assert.That(_roomDisconnectedCount, Is.Zero);
        }

        [Test]
        public void DisconnectAsync_WithCancelledToken_StillDisconnects()
        {
            _backend.State = TransportState.Connected;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            Task disconnect = _backend.DisconnectAsync(cancellationToken: cancellation.Token);

            Assert.That(disconnect.IsCompleted, Is.True);
            Assert.That(disconnect.IsCanceled, Is.False,
                "Once the disconnect request is issued the room is gone; cancellation cannot leave the backend half-connected.");
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
        }

        [Test]
        public void DisconnectAsync_AfterDispose_Throws()
        {
            _backend.Dispose();

            Assert.ThrowsAsync<ObjectDisposedException>(() => _backend.DisconnectAsync());
        }

        [Test]
        public void CompleteConnect_WhileConnecting_Succeeds()
        {
            _backend.State = TransportState.Connecting;

            LiveKitConnectResult result = _backend.CompleteConnect();

            Assert.That(result.Success, Is.True);
            Assert.That(_backend.State, Is.EqualTo(TransportState.Connected));
        }

        [Test]
        public async Task CompleteConnect_AfterDisconnectDuringConnect_Fails()
        {
            _backend.State = TransportState.Connecting;
            await _backend.DisconnectAsync();

            LiveKitConnectResult result = _backend.CompleteConnect();

            Assert.That(result.Success, Is.False,
                "A connect that finishes after a disconnect must not report a room the caller already left.");
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
            Assert.That(_roomDisconnectedCount, Is.Zero);
        }

        [Test]
        public void CompleteConnect_AfterDisposeDuringConnect_Fails()
        {
            _backend.State = TransportState.Connecting;
            _backend.Dispose();

            LiveKitConnectResult result = _backend.CompleteConnect();

            Assert.That(result.Success, Is.False,
                "A connect that finishes after dispose must not report success for a torn-down backend.");
            Assert.That(_backend.State, Is.EqualTo(TransportState.Disconnected));
        }
    }
}
