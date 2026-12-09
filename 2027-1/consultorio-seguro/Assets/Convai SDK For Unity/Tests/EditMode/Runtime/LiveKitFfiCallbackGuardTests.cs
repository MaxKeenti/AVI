using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Convai.Tests.Fixtures;
using LiveKit.Internal.FFI;
using LiveKit.Proto;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Guards the native-to-managed FFI boundary: a managed exception that escapes the callback thread
    ///     aborts the process, so a throwing subscriber or a malformed event must be logged and contained.
    /// </summary>
    [TestFixture]
    public sealed class LiveKitFfiCallbackGuardTests
    {
        public enum FfiThreadEvent
        {
            AudioStream,
            ByteStreamReader,
            TextStreamReader
        }

        private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;

        private readonly List<(FfiThreadEvent Kind, Delegate Subscriber)> _subscribed = new();
        private FieldInfo _disposed;
        private object _wasDisposed;
        private int _calls;

        [SetUp]
        public void SetUp()
        {
            // RouteFfiEvent and FFICallback return early on a disposed client, which would let every
            // test here pass without running. Only the flag is set; no native call is made.
            _disposed = typeof(FfiClient).GetField("_isDisposed", StaticPrivate);
            Assert.That(_disposed, Is.Not.Null);
            _wasDisposed = _disposed.GetValue(null);
            _disposed.SetValue(null, false);
            ResetFaultReports();
            _calls = 0;
        }

        [TearDown]
        public void TearDown()
        {
            foreach ((FfiThreadEvent kind, Delegate subscriber) in _subscribed) Remove(kind, subscriber);
            _subscribed.Clear();
            ResetFaultReports();
            _disposed.SetValue(null, _wasDisposed);
        }

        [Test]
        public void ThrowingSubscriber_IsLoggedAndTheOthersStillReceiveTheEvent(
            [Values] FfiThreadEvent kind)
        {
            var order = new List<string>();
            Add(kind, Wrap(kind, () => order.Add("before")));
            Add(kind, Thrower(kind));
            Add(kind, Wrap(kind, () => order.Add("after")));

            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                Assert.DoesNotThrow(() => Route(kind));
                Assert.That(ErrorsMatching(quiet,
                    $"{kind}Event subscriber .*{nameof(LiveKitFfiCallbackGuardTests)}[.]ThrowFrom{kind}Subscriber " +
                    "threw on the FFI callback thread[\\s\\S]*InvalidOperationException: subscriber-fault"), Is.EqualTo(1));
            }

            Assert.That(order, Is.EqualTo(new[] { "before", "after" }));
        }

        [Test]
        public void AddAndRemove_KeepMulticastSemanticsAroundAThrowingSubscriber(
            [Values] FfiThreadEvent kind)
        {
            var order = new List<string>();
            var a = new NamedSubscriber("a", order);
            Delegate b = Wrap(kind, () => order.Add("b"));
            // Every For and Thrower call builds a new delegate, as "+= Method" and "-= Method" do in
            // the plugin's own subscribers, so removal has to match by target and method.
            Assert.That(a.For(kind), Is.Not.SameAs(a.For(kind)));
            Add(kind, a.For(kind));
            Add(kind, Thrower(kind));
            Add(kind, b);
            Add(kind, a.For(kind));

            using QuietConsole quiet = QuietConsole.HideAll();
            Route(kind);
            Assert.That(order, Is.EqualTo(new[] { "a", "b", "a" }), "A handler added twice runs twice, in add order.");
            Assert.That(ErrorsMatching(quiet, "subscriber-fault"), Is.EqualTo(1));

            order.Clear();
            Remove(kind, a.For(kind));
            ResetFaultReports();
            Route(kind);
            Assert.That(order, Is.EqualTo(new[] { "a", "b" }), "Remove drops the last matching entry.");
            Assert.That(ErrorsMatching(quiet, "subscriber-fault"), Is.EqualTo(2));

            order.Clear();
            Remove(kind, a.For(kind));
            Remove(kind, a.For(kind));
            Remove(kind, Thrower(kind));
            Route(kind);
            Assert.That(order, Is.EqualTo(new[] { "b" }), "Removing a handler that is not subscribed is a no-op.");
            Assert.That(ErrorsMatching(quiet, ""), Is.EqualTo(2), "Nothing else was logged.");
        }

        [Test]
        public void Routing_WithSubscribers_DoesNotAllocate([Values] FfiThreadEvent kind)
        {
            const int Iterations = 256;
            Add(kind, Wrap(kind, CountCall));
            Add(kind, Wrap(kind, CountCall));
            FfiEvent ffiEvent = CreateEvent(kind);

            // First use creates the cached invoker delegates; that is start-up cost, not per event.
            FfiClient.RouteFfiEvent(ffiEvent);
            _calls = 0;

            long allocations = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < Iterations; i++) FfiClient.RouteFfiEvent(ffiEvent);
            });

            Assert.That(_calls, Is.EqualTo(Iterations * 2 * 2), "Both measured batches must reach both subscribers.");
            Assert.That(allocations, Is.Zero, "Routing an FFI-thread event must not allocate per event.");
        }

        [Test]
        public void Callback_MalformedPayload_IsLoggedAndTheNextEventStillArrives()
        {
            MethodInfo callback = typeof(FfiClient).GetMethod("FFICallback", StaticPrivate);
            Assert.That(callback, Is.Not.Null);
            Add(FfiThreadEvent.AudioStream, Wrap(FfiThreadEvent.AudioStream, CountCall));

            // A length-delimited field that announces five bytes and carries one.
            byte[] truncated = { 0x0A, 0x05, 0x01 };
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                Assert.DoesNotThrow(() => InvokeCallback(callback, truncated));
                Assert.That(quiet.Entries, Has.Some.Matches<(LogType Type, string Message)>(entry =>
                    entry.Type == LogType.Error && Regex.IsMatch(entry.Message,
                        "Unhandled exception on the FFI callback thread[\\s\\S]*InvalidProtocolBufferException")));
            }
            Assert.That(_calls, Is.Zero);

            // FfiEvent { audio_stream_event { stream_handle: 7 } }
            var valid = new List<byte>();
            WriteVarint(valid, ((uint)FfiEvent.AudioStreamEventFieldNumber << 3) | 2);
            valid.AddRange(new byte[] { 0x02, 0x08, 0x07 });
            Assert.DoesNotThrow(() => InvokeCallback(callback, valid.ToArray()));
            Assert.That(_calls, Is.EqualTo(1), "The callback must keep delivering after a dropped event.");
        }

        [Test]
        public void SubscriberUnsubscribingDuringDelivery_StillLetsTheRestReceiveTheEvent(
            [Values] FfiThreadEvent kind)
        {
            var order = new List<string>();
            Delegate once = null;
            once = Wrap(kind, () =>
            {
                order.Add("once");
                Remove(kind, once);
            });
            Add(kind, Thrower(kind));
            Add(kind, once);
            Add(kind, Wrap(kind, () => order.Add("after")));

            using QuietConsole quiet = QuietConsole.HideAll();
            Route(kind);
            Assert.That(order, Is.EqualTo(new[] { "once", "after" }));

            order.Clear();
            ResetFaultReports();
            Route(kind);
            Assert.That(order, Is.EqualTo(new[] { "after" }), "The removal takes effect from the next event.");
            Assert.That(ErrorsMatching(quiet, "subscriber-fault"), Is.EqualTo(2));
        }

        [Test]
        public void RoutingFault_ThrowsFromRouteFfiEventAndIsContainedByTheCallback()
        {
            MethodInfo callback = typeof(FfiClient).GetMethod("FFICallback", StaticPrivate);
            Assert.That(callback, Is.Not.Null);
            FfiClient client = FfiClient.Instance;
            SynchronizationContext previous = client._context;
            client._context = new ThrowingContext();
            try
            {
                // Only subscriber faults are isolated inside routing; anything else must stay visible
                // to a direct caller and be stopped at the native boundary alone.
                Assert.Throws<InvalidOperationException>(
                    () => FfiClient.RouteFfiEvent(new FfiEvent { RoomEvent = new RoomEvent() }));

                // FfiEvent { room_event {} }
                var payload = new List<byte>();
                WriteVarint(payload, ((uint)FfiEvent.RoomEventFieldNumber << 3) | 2);
                payload.Add(0x00);
                using QuietConsole quiet = QuietConsole.HideAll();
                Assert.DoesNotThrow(() => InvokeCallback(callback, payload.ToArray()));
                Assert.That(ErrorsMatching(quiet,
                    "Unhandled exception on the FFI callback thread[\\s\\S]*InvalidOperationException: routing-fault"), Is.EqualTo(1));
            }
            finally
            {
                client._context = previous;
            }
        }

        [Test]
        public void ThrowingLogHandler_DoesNotEscapeTheCallbackOrCostTheOtherSubscribersTheEvent(
            [Values] FfiThreadEvent kind)
        {
            MethodInfo callback = typeof(FfiClient).GetMethod("FFICallback", StaticPrivate);
            Assert.That(callback, Is.Not.Null);
            var order = new List<string>();
            Add(kind, Wrap(kind, () => order.Add("before")));
            Add(kind, Thrower(kind));
            Add(kind, Wrap(kind, () => order.Add("after")));
            var handler = new ThrowingLogHandler();
            Exception routed = null;
            Exception called = null;

            // Nothing may be asserted or logged while the throwing handler is installed.
            ILogHandler previous = Debug.unityLogger.logHandler;
            Debug.unityLogger.logHandler = handler;
            try
            {
                try { Route(kind); }
                catch (Exception e) { routed = e; }

                ResetFaultReports();

                try { InvokeCallback(callback, new byte[] { 0x0A, 0x05, 0x01 }); }
                catch (Exception e) { called = e; }
            }
            finally
            {
                Debug.unityLogger.logHandler = previous;
            }

            Assert.That(handler.Calls, Is.EqualTo(2), "Both faults must have reached the log handler.");
            Assert.That(routed, Is.Null);
            Assert.That(called, Is.Null);
            Assert.That(order, Is.EqualTo(new[] { "before", "after" }));
        }

        [Test]
        public void RepeatedFaults_AreReportedOncePerIntervalWithTheNumberHeldBack(
            [Values] FfiThreadEvent kind)
        {
            const int Faults = 5;
            Add(kind, Thrower(kind));
            Add(kind, Wrap(kind, CountCall));

            using QuietConsole quiet = QuietConsole.HideAll();
            for (int i = 0; i < Faults; i++) Route(kind);
            Assert.That(_calls, Is.EqualTo(Faults), "Held-back reports must not cost the other subscribers the event.");
            Assert.That(ErrorsMatching(quiet, ""), Is.EqualTo(1), "One report for the first fault; the rest are held back.");
            Assert.That(ErrorsMatching(quiet, "subscriber-fault"), Is.EqualTo(1));

            ExpireFaultReportInterval();
            Route(kind);
            Assert.That(ErrorsMatching(quiet, ""), Is.EqualTo(2));
            Assert.That(ErrorsMatching(quiet,
                $"{Faults - 1} more FFI callback thread faults were not reported[\\s\\S]*subscriber-fault"), Is.EqualTo(1));
        }

        private static int ErrorsMatching(QuietConsole quiet, string pattern)
        {
            int count = 0;
            foreach ((LogType type, string message) in quiet.Entries)
                if ((type == LogType.Error || type == LogType.Exception) && Regex.IsMatch(message, pattern))
                    count++;
            return count;
        }

        [Test]
        public void FaultReportThrottle_LetsTheFirstFaultThroughThenCountsUntilTheIntervalPasses()
        {
            Type throttleType = typeof(FfiClient).GetNestedType("FaultReportThrottle", BindingFlags.NonPublic);
            Assert.That(throttleType, Is.Not.Null);
            object throttle = Activator.CreateInstance(throttleType, 10L);
            MethodInfo tryBeginReport = throttleType.GetMethod("TryBeginReport");

            (bool Reported, int Suppressed) At(long now)
            {
                object[] arguments = { now, 0 };
                bool reported = (bool)tryBeginReport.Invoke(throttle, arguments);
                return (reported, (int)arguments[1]);
            }

            Assert.That(At(100), Is.EqualTo((true, 0)));
            Assert.That(At(105), Is.EqualTo((false, 0)));
            Assert.That(At(109), Is.EqualTo((false, 0)));
            Assert.That(At(110), Is.EqualTo((true, 2)), "The interval is inclusive and the report carries the count.");
            Assert.That(At(119), Is.EqualTo((false, 0)));
            Assert.That(At(500), Is.EqualTo((true, 1)));
        }

        // The throttle is process-wide state on the FFI client. Without a reset the first test's
        // fault would silence the reports the following tests assert on.
        private static void ResetFaultReports()
        {
            ExpireFaultReportInterval();
            SetFaultThrottleField("_suppressed", 0);
        }

        private static void ExpireFaultReportInterval() => SetFaultThrottleField("_nextReport", 0L);

        private static void SetFaultThrottleField(string name, object value)
        {
            // Absent before the guard existed; the tests then fail on their own assertions.
            object throttle = typeof(FfiClient).GetField("_faultReportThrottle", StaticPrivate)?.GetValue(null);
            if (throttle == null) return;
            FieldInfo field = throttle.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(throttle, value);
        }

        private sealed class ThrowingContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object state) =>
                throw new InvalidOperationException("routing-fault");
        }

        private sealed class ThrowingLogHandler : ILogHandler
        {
            public int Calls { get; private set; }

            public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
            {
                Calls++;
                throw new InvalidOperationException("log-handler-fault");
            }

            public void LogException(Exception exception, UnityEngine.Object context)
            {
                Calls++;
                throw new InvalidOperationException("log-handler-fault");
            }
        }

        private void CountCall() => _calls++;

        private static void ThrowFromAudioStreamSubscriber(AudioStreamEvent _) =>
            throw new InvalidOperationException("subscriber-fault");

        private static void ThrowFromByteStreamReaderSubscriber(ByteStreamReaderEvent _) =>
            throw new InvalidOperationException("subscriber-fault");

        private static void ThrowFromTextStreamReaderSubscriber(TextStreamReaderEvent _) =>
            throw new InvalidOperationException("subscriber-fault");

        private static void InvokeCallback(MethodInfo callback, byte[] payload)
        {
            GCHandle pinned = GCHandle.Alloc(payload, GCHandleType.Pinned);
            try
            {
                callback.Invoke(null, new object[]
                {
                    (UIntPtr)(ulong)pinned.AddrOfPinnedObject().ToInt64(),
                    (UIntPtr)(ulong)payload.Length
                });
            }
            finally
            {
                pinned.Free();
            }
        }

        private static void WriteVarint(List<byte> buffer, uint value)
        {
            while (value >= 0x80)
            {
                buffer.Add((byte)(value | 0x80));
                value >>= 7;
            }

            buffer.Add((byte)value);
        }

        private static FfiEvent CreateEvent(FfiThreadEvent kind)
        {
            switch (kind)
            {
                case FfiThreadEvent.AudioStream:
                    return new FfiEvent { AudioStreamEvent = new AudioStreamEvent { StreamHandle = 7 } };
                case FfiThreadEvent.ByteStreamReader:
                    return new FfiEvent { ByteStreamReaderEvent = new ByteStreamReaderEvent { ReaderHandle = 7 } };
                case FfiThreadEvent.TextStreamReader:
                    return new FfiEvent { TextStreamReaderEvent = new TextStreamReaderEvent { ReaderHandle = 7 } };
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static void Route(FfiThreadEvent kind) => FfiClient.RouteFfiEvent(CreateEvent(kind));

        private static Delegate Thrower(FfiThreadEvent kind)
        {
            switch (kind)
            {
                case FfiThreadEvent.AudioStream:
                    return (AudioStreamEventReceivedDelegate)ThrowFromAudioStreamSubscriber;
                case FfiThreadEvent.ByteStreamReader:
                    return (ByteStreamReaderEventReceivedDelegate)ThrowFromByteStreamReaderSubscriber;
                case FfiThreadEvent.TextStreamReader:
                    return (TextStreamReaderEventReceivedDelegate)ThrowFromTextStreamReaderSubscriber;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static Delegate Wrap(FfiThreadEvent kind, Action handler)
        {
            switch (kind)
            {
                case FfiThreadEvent.AudioStream:
                    return (AudioStreamEventReceivedDelegate)(_ => handler());
                case FfiThreadEvent.ByteStreamReader:
                    return (ByteStreamReaderEventReceivedDelegate)(_ => handler());
                case FfiThreadEvent.TextStreamReader:
                    return (TextStreamReaderEventReceivedDelegate)(_ => handler());
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        /// <summary>Subscribes through the public event; TearDown removes whatever a test leaves behind.</summary>
        private void Add(FfiThreadEvent kind, Delegate subscriber)
        {
            FfiClient client = FfiClient.Instance;
            switch (kind)
            {
                case FfiThreadEvent.AudioStream:
                    client.AudioStreamEventReceived += (AudioStreamEventReceivedDelegate)subscriber;
                    break;
                case FfiThreadEvent.ByteStreamReader:
                    client.ByteStreamReaderEventReceived += (ByteStreamReaderEventReceivedDelegate)subscriber;
                    break;
                case FfiThreadEvent.TextStreamReader:
                    client.TextStreamReaderEventReceived += (TextStreamReaderEventReceivedDelegate)subscriber;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }

            _subscribed.Add((kind, subscriber));
        }

        private sealed class NamedSubscriber
        {
            private readonly string _name;
            private readonly List<string> _order;

            public NamedSubscriber(string name, List<string> order)
            {
                _name = name;
                _order = order;
            }

            public Delegate For(FfiThreadEvent kind)
            {
                switch (kind)
                {
                    case FfiThreadEvent.AudioStream:
                        return (AudioStreamEventReceivedDelegate)OnAudioStream;
                    case FfiThreadEvent.ByteStreamReader:
                        return (ByteStreamReaderEventReceivedDelegate)OnByteStreamReader;
                    case FfiThreadEvent.TextStreamReader:
                        return (TextStreamReaderEventReceivedDelegate)OnTextStreamReader;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(kind));
                }
            }

            private void OnAudioStream(AudioStreamEvent _) => _order.Add(_name);

            private void OnByteStreamReader(ByteStreamReaderEvent _) => _order.Add(_name);

            private void OnTextStreamReader(TextStreamReaderEvent _) => _order.Add(_name);
        }

        private static void Remove(FfiThreadEvent kind, Delegate subscriber)
        {
            FfiClient client = FfiClient.Instance;
            switch (kind)
            {
                case FfiThreadEvent.AudioStream:
                    client.AudioStreamEventReceived -= (AudioStreamEventReceivedDelegate)subscriber;
                    break;
                case FfiThreadEvent.ByteStreamReader:
                    client.ByteStreamReaderEventReceived -= (ByteStreamReaderEventReceivedDelegate)subscriber;
                    break;
                case FfiThreadEvent.TextStreamReader:
                    client.TextStreamReaderEventReceived -= (TextStreamReaderEventReceivedDelegate)subscriber;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
    }
}
