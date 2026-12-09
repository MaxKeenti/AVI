using System;
using Convai.Domain.EventSystem;
using Convai.Tests.Fixtures.Profiling;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Tests for EventHub functionality, including event versioning.
    /// </summary>
    public class EventHubTests
    {
        #region Helper Types

        private readonly struct SimpleNonVersionedEvent
        {
            public string Value { get; }

            public SimpleNonVersionedEvent(string value)
            {
                Value = value;
            }
        }

        #endregion

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator Delivery_WarmedSubscriber_StaysWithinAllocationBudget()
        {
            var cases = new[] { (EventDeliveryPolicy.Immediate, true), (EventDeliveryPolicy.MainThread, true),
                (EventDeliveryPolicy.MainThread, false) };
            var value = new SimpleNonVersionedEvent("fixture");
            var schedulers = new AllocationScheduler[cases.Length];
            var observers = new Action<SimpleNonVersionedEvent>[cases.Length];
            var operations = new Action<int>[cases.Length];
            var delivered = new int[cases.Length];
            var allValuesMatch = new bool[cases.Length];
            for (int c = 0; c < cases.Length; c++)
            {
                int index = c;
                var (policy, onMainThread) = cases[c];
                var scheduler = schedulers[c] = new AllocationScheduler { OnMainThread = onMainThread };
                var hub = new EventHub(scheduler);
                allValuesMatch[c] = true;
                observers[c] = received =>
                {
                    delivered[index]++;
                    allValuesMatch[index] &= received.Value == value.Value;
                };
                hub.Subscribe(observers[c], policy);
                operations[c] = _ =>
                {
                    hub.Publish(value);
                    scheduler.Drain();
                };
            }

            var bytes = new long[cases.Length];
            using (var measurement = new AllocationByteMeasurement())
            {
                for (int c = 0; c < cases.Length; c++)
                {
                    yield return measurement.MeasureWarmedCalls(operations[c]);
                    bytes[c] = measurement.Bytes;
                }
            }

            GC.KeepAlive(observers);
            for (int c = 0; c < cases.Length; c++)
            {
                var (policy, onMainThread) = cases[c];
                Assert.That(delivered[c], Is.EqualTo(AllocationByteMeasurement.WarmupCalls + 2 * AllocationByteMeasurement.MeasuredCalls));
                Assert.That(allValuesMatch[c], Is.True);
                Assert.That(schedulers[c].PendingCount, Is.Zero);
                long ceiling = policy == EventDeliveryPolicy.Immediate ? 80L : 208L;
                Assert.That(bytes[c], Is.LessThanOrEqualTo(ceiling * AllocationByteMeasurement.MeasuredCalls),
                    $"Warmed {policy}/{onMainThread} delivery must stay within its measured allocation baseline.");
            }
        }

        private sealed class AllocationScheduler : IUnityScheduler
        {
            private readonly System.Collections.Generic.Queue<Action> _pending = new(1);
            internal bool OnMainThread;
            internal int PendingCount => _pending.Count;
            public bool IsMainThread() => OnMainThread;
            public void ScheduleOnMainThread(Action action)
            {
                if (OnMainThread) action();
                else _pending.Enqueue(action);
            }
            internal void Drain()
            {
                while (_pending.Count > 0) _pending.Dequeue()();
            }
        }
    }
}
