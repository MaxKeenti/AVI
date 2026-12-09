using System;
using System.Runtime.InteropServices;
using LiveKit;
using LiveKit.Internal;
using LiveKit.Proto;
using NUnit.Framework;

using LiveKit.Internal.FFI;
namespace Convai.Tests.EditMode.Runtime
{
    // Drives Room.OnEventReceived with synthetic FFI events to verify that the
    // DisconnectReason carried by the native layer is surfaced through the public
    // API. A zero FfiHandle is treated as invalid by the SafeHandle, so disposal
    // is a no-op and no native FFI drop is attempted; matching the event's
    // RoomHandle to it (also 0) lets OnEventReceived process the event.
    public class LiveKit21RoomDisconnectTests
    {
        [Test]
        public void DisconnectReason_DefaultsToUnknown()
        {
            var room = new Room();
            Assert.AreEqual(DisconnectReason.UnknownReason, room.DisconnectReason);
        }

        [Test]
        public void Disconnected_SurfacesReasonOnPropertyAndEvent()
        {
            var room = new Room();
            room.RoomHandle = new FfiHandle(IntPtr.Zero);

            DisconnectReason? eventReason = null;
            Room eventRoom = null;
            room.DisconnectedWithReason += (r, reason) =>
            {
                eventRoom = r;
                eventReason = reason;
            };

            room.OnEventReceived(new RoomEvent
            {
                RoomHandle = 0,
                Disconnected = new Disconnected { Reason = DisconnectReason.ServerShutdown }
            });

            Assert.AreEqual(DisconnectReason.ServerShutdown, room.DisconnectReason,
                "Room.DisconnectReason should reflect the reason from the FFI event.");
            Assert.AreEqual(DisconnectReason.ServerShutdown, eventReason,
                "DisconnectedWithReason should fire carrying the reason.");
            Assert.AreSame(room, eventRoom);
        }

        [Test]
        public void ParticipantDisconnected_SurfacesReasonOnEvent()
        {
            var room = new Room();
            room.RoomHandle = new FfiHandle(IntPtr.Zero);

            const string identity = "remote-participant";
            // Id 0 -> invalid FfiHandle, so the participant carries no live native handle.
            room.CreateRemoteParticipant(new OwnedParticipant
            {
                Handle = new FfiOwnedHandle { Id = 0 },
                Info = new ParticipantInfo { Identity = identity }
            });

            DisconnectReason? eventReason = null;
            Participant eventParticipant = null;
            room.ParticipantDisconnectedWithReason += (participant, reason) =>
            {
                eventParticipant = participant;
                eventReason = reason;
            };

            room.OnEventReceived(new RoomEvent
            {
                RoomHandle = 0,
                ParticipantDisconnected = new ParticipantDisconnected
                {
                    ParticipantIdentity = identity,
                    DisconnectReason = DisconnectReason.ParticipantRemoved
                }
            });

            Assert.AreEqual(DisconnectReason.ParticipantRemoved, eventReason,
                "ParticipantDisconnectedWithReason should fire carrying the reason.");
            Assert.IsNotNull(eventParticipant);
            Assert.AreEqual(identity, eventParticipant.Identity);
        }

        [Test]
        public void Disconnected_ReentrantDisconnectFromHandlers_KeepsServerReason()
        {
            var room = new Room();
            room.RoomHandle = new FfiHandle(IntPtr.Zero);
            // A fresh Room already reads ConnDisconnected (the enum default), so record a
            // connected state first, as the core's own event would after a connect.
            room.OnEventReceived(new RoomEvent
            {
                RoomHandle = 0,
                ConnectionStateChanged = new ConnectionStateChanged { State = ConnectionState.ConnConnected }
            });
            Assert.AreEqual(ConnectionState.ConnConnected, room.ConnectionState);

            var reports = 0;
            DisconnectReason? reasonSeenByStateHandler = null;
            room.ConnectionStateChanged += state =>
            {
                if (state != ConnectionState.ConnDisconnected) return;
                reasonSeenByStateHandler = room.DisconnectReason;
                // An app that disconnects "to be sure" from its state handler.
                room.Disconnect();
            };
            room.DisconnectedWithReason += (_, __) =>
            {
                reports++;
                room.Disconnect();
            };

            // The core reports a server-side disconnect as two queued events.
            room.OnEventReceived(new RoomEvent
            {
                RoomHandle = 0,
                ConnectionStateChanged = new ConnectionStateChanged { State = ConnectionState.ConnDisconnected }
            });
            room.OnEventReceived(new RoomEvent
            {
                RoomHandle = 0,
                Disconnected = new Disconnected { Reason = DisconnectReason.ServerShutdown }
            });

            Assert.AreEqual(1, reports, "the disconnect is reported once");
            Assert.AreEqual(DisconnectReason.ServerShutdown, room.DisconnectReason,
                "a re-entrant Disconnect() must not replace the server's reason with ClientInitiated");
            Assert.AreEqual(DisconnectReason.ServerShutdown, reasonSeenByStateHandler,
                "the ConnectionStateChanged handler sees the reason already recorded");
            Assert.AreEqual(ConnectionState.ConnDisconnected, room.ConnectionState);
        }

        [TestCase(new byte[] { 1, 2, 3, 250 }, "lipsync")]
        [TestCase(new byte[0], "empty")]
        public void UserDataPacket_DeliversExactBytesAndTopic(byte[] payload, string topic)
        {
            var room = NewRoomWithRemote("server", out var remote);

            byte[] received = null;
            Participant from = null;
            string receivedTopic = null;
            DataPacketKind? receivedKind = null;
            room.DataReceived += (data, participant, kind, t) =>
            {
                received = data;
                from = participant;
                receivedKind = kind;
                receivedTopic = t;
            };

            // Pin at least one byte so the pointer is never null: the native layer also hands
            // over a valid pointer with length 0 for an empty payload. Handle id 0 is invalid,
            // so the Room's release of the buffer is a no-op here.
            var pinned = GCHandle.Alloc(payload.Length == 0 ? new byte[1] : payload, GCHandleType.Pinned);
            try
            {
                room.OnEventReceived(DataEvent(0, pinned.AddrOfPinnedObject(), payload.Length, "server", topic));
            }
            finally
            {
                pinned.Free();
            }

            Assert.IsNotNull(received, "DataReceived should fire for a user data packet.");
            CollectionAssert.AreEqual(payload, received);
            Assert.AreEqual(topic, receivedTopic);
            Assert.AreEqual(DataPacketKind.KindReliable, receivedKind);
            Assert.AreSame(remote, from);
        }

        [Test]
        public void UserDataPacket_ReleasesNativeBufferEvenWhenSubscriberThrows()
        {
            FfiClient.Instance.Initialize();
            Assert.That(FfiClient.IsOperational, Is.True, "A real native FFI is required for this test.");

            // A livekit_ffi_request response is a native buffer kept alive under an owned handle
            // id until it is dropped, the same kind of entry a received data packet gets, so it
            // stands in for one. livekit_ffi_drop_handle reports true only while the id is live.
            var control = RequestNativeBuffer(out _, out _, out var controlResampler);
            var buffer = RequestNativeBuffer(out var dataPtr, out var bytes, out var bufferResampler);
            try
            {
                Assert.That(NativeMethods.FfiDropHandle(control), Is.True, "a live buffer id drops once");

                var room = NewRoomWithRemote("server", out _);
                byte[] received = null;
                room.DataReceived += (data, _, __, ___) =>
                {
                    received = data;
                    throw new InvalidOperationException("subscriber failure");
                };

                Assert.Throws<InvalidOperationException>(() =>
                    room.OnEventReceived(DataEvent((ulong)buffer.ToInt64(), dataPtr, bytes.Length, "server", "t")));

                CollectionAssert.AreEqual(bytes, received);
                Assert.That(NativeMethods.FfiDropHandle(buffer), Is.False,
                    "the Room must release the packet's native buffer before subscribers run");
            }
            finally
            {
                NativeMethods.FfiDropHandle(new IntPtr((long)controlResampler));
                NativeMethods.FfiDropHandle(new IntPtr((long)bufferResampler));
            }
        }

        // GetParticipant reads LocalParticipant.Identity first, so the room needs one; only
        // OnConnect assigns it, through a private setter. Handle id 0 is invalid, nothing to drop.
        private static Room NewRoomWithRemote(string identity, out RemoteParticipant remote)
        {
            var room = new Room();
            room.RoomHandle = new FfiHandle(IntPtr.Zero);
            typeof(Room).GetProperty(nameof(Room.LocalParticipant)).SetValue(room, new LocalParticipant(new OwnedParticipant
            {
                Handle = new FfiOwnedHandle { Id = 0 },
                Info = new ParticipantInfo { Identity = "local" }
            }, room));
            remote = room.CreateRemoteParticipant(new OwnedParticipant
            {
                Handle = new FfiOwnedHandle { Id = 0 },
                Info = new ParticipantInfo { Identity = identity }
            });
            return room;
        }

        private static RoomEvent DataEvent(ulong handleId, IntPtr dataPtr, int length, string identity, string topic) => new RoomEvent
        {
            RoomHandle = 0,
            DataPacketReceived = new DataPacketReceived
            {
                ParticipantIdentity = identity,
                Kind = DataPacketKind.KindReliable,
                User = new UserPacket
                {
                    Topic = topic,
                    Data = new OwnedBuffer
                    {
                        Handle = new FfiOwnedHandle { Id = handleId },
                        Data = new BufferInfo { DataPtr = (ulong)dataPtr.ToInt64(), DataLen = (ulong)length }
                    }
                }
            }
        };

        // FfiRequest { new_audio_resampler: {} } encoded by hand (field 29, length-delimited:
        // tag 0xEA 0x01, length 0), because this assembly does not reference Google.Protobuf.
        private static readonly byte[] NewResamplerRequest = { 0xEA, 0x01, 0x00 };

        // The plugin's import takes byte pointers, which this assembly cannot use without unsafe
        // code; the same export declared with an array and IntPtr can be called directly.
        [DllImport("livekit_ffi", CallingConvention = CallingConvention.Cdecl, EntryPoint = "livekit_ffi_request")]
        private static extern IntPtr NativeRequest(byte[] data, int len, out IntPtr dataPtr, out UIntPtr dataLen);

        private static IntPtr RequestNativeBuffer(out IntPtr dataPtr, out byte[] bytes, out ulong resamplerId)
        {
            var id = NativeRequest(NewResamplerRequest, NewResamplerRequest.Length, out dataPtr, out var length);
            bytes = new byte[(int)length.ToUInt64()];
            Marshal.Copy(dataPtr, bytes, 0, bytes.Length);
            var parser = typeof(FfiResponse).GetProperty("Parser").GetValue(null);
            var response = (FfiResponse)parser.GetType().GetMethod("ParseFrom", new[] { typeof(byte[]) })
                .Invoke(parser, new object[] { bytes });
            Assert.IsNotNull(response.NewAudioResampler, "unexpected FFI response to NewAudioResamplerRequest");
            resamplerId = response.NewAudioResampler.Resampler.Handle.Id;
            return id;
        }
    }
}
