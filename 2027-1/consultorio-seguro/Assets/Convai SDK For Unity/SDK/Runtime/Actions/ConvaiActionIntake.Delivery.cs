using System;
using System.Collections.Generic;
using Convai.Domain.Types;

namespace Convai.Runtime.Actions
{
    internal sealed partial class ConvaiActionIntake
    {
        /// <summary>
        ///     Adapts the public local entry point and the confirmed character event to one
        ///     dispatcher ingress. It stays in the dispatcher's original event subscription slot.
        /// </summary>
        internal sealed class DispatcherDelivery
        {
            private readonly ConvaiActionDispatcher _dispatcher;
            private readonly Func<bool> _isOnDispatcherThread;
            private readonly Action<ConvaiActionIntake, IReadOnlyList<ConvaiActionCommand>> _enqueueLocal;
            private readonly Action<ConvaiActionIntake, IReadOnlyList<ConvaiActionCommand>> _enqueueConfirmed;

            internal DispatcherDelivery(ConvaiActionDispatcher dispatcher, Func<bool> isOnDispatcherThread)
            {
                _dispatcher = dispatcher;
                _isOnDispatcherThread = isOnDispatcherThread;
                _enqueueLocal = ReadAndEnqueue;
                _enqueueConfirmed = (_, batch) => _dispatcher.EnqueueConfirmedBatch(batch);
            }

            internal void EnqueueLocal(IReadOnlyList<ConvaiActionCommand> actions) =>
                ReceiveBatch(actions, _enqueueLocal);

            internal void EnqueueConfirmed(IReadOnlyList<ConvaiActionCommand> actions) =>
                ReceiveBatch(actions, _enqueueConfirmed);

            private void ReceiveBatch(
                IReadOnlyList<ConvaiActionCommand> actions,
                Action<ConvaiActionIntake, IReadOnlyList<ConvaiActionCommand>> enqueue)
            {
                if (actions == null || actions.Count == 0)
                    return;

                // Clone before posting: callers and earlier event subscribers may retain their list.
                IReadOnlyList<ConvaiActionCommand> batch = ConvaiActionCommand.CloneBatch(actions);
                // This predicate is managed-only. Even Application.isPlaying needs the Unity thread.
                if (!_isOnDispatcherThread())
                {
                    UnityScheduler.Post(() => DeliverOnDispatcherThread(batch, enqueue));
                    return;
                }

                DeliverOnDispatcherThread(batch, enqueue);
            }

            private void DeliverOnDispatcherThread(
                IReadOnlyList<ConvaiActionCommand> batch,
                Action<ConvaiActionIntake, IReadOnlyList<ConvaiActionCommand>> enqueue)
            {
                // Readiness is checked after the marshal and before local reading, just as on the
                // original path. A posted callback can outlive the dispatcher or its enabled scope.
                if (_dispatcher.TryPrepareActionIntake(out ConvaiActionIntake intake))
                    enqueue(intake, batch);
            }

            private void ReadAndEnqueue(ConvaiActionIntake intake, IReadOnlyList<ConvaiActionCommand> batch)
            {
                var drops = new ConvaiActionDropCollector();
                IReadOnlyList<ConvaiActionCommand> read = intake.ReadLocal(batch, drops);

                IReadOnlyList<ConvaiActionDropReport> reports = drops.Reports;
                for (int i = 0; i < reports.Count; i++)
                    _dispatcher.Explain(reports[i]);

                _dispatcher.EnqueueConfirmedBatch(read);
            }
        }
    }
}
