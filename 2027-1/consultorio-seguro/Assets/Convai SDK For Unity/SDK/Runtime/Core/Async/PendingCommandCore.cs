using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Convai.Runtime.Core.Async
{
    /// <summary>
    ///     The timing and lifetime of commands that wait for the server's answer. Each waits until its timeout, can
    ///     send itself again on a schedule, and ends when the core is disposed. Matching an answer to its command
    ///     stays with the caller, which ends it with <see cref="Complete" />.
    /// </summary>
    /// <remarks>
    ///     A command's result is chosen once: whichever of its answer, its timeout, a failed send, cancellation or
    ///     disposal comes first. The others then change nothing.
    /// </remarks>
    internal sealed class PendingCommandCore<T> : IDisposable where T : class
    {
        internal sealed class Pending
        {
            internal readonly TaskCompletionSource<T> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal Func<T> TimedOut;
            internal Func<T> Closed;
            internal Action<T> Ended;
            internal CancellationTokenSource Lifetime;
            internal CancellationTokenSource Wait;
            internal int Generation;

            public Task<T> Task => Completion.Task;
        }

        /// <summary>
        ///     When a command is sent: at each offset from the start of its wait, while it waits, when
        ///     <see cref="ShouldSend" /> allows that attempt and no earlier send is still in flight.
        /// </summary>
        internal sealed class SendSchedule
        {
            internal SendSchedule(Func<CancellationToken, Task<bool>> send, int[] offsetsMs,
                Func<int, bool> shouldSend = null, int sendTimeoutMs = Timeout.Infinite,
                Func<Exception, T> sendFailed = null)
            {
                Send = send ?? throw new ArgumentNullException(nameof(send));
                OffsetsMs = offsetsMs ?? throw new ArgumentNullException(nameof(offsetsMs));
                ShouldSend = shouldSend;
                SendTimeoutMs = sendTimeoutMs;
                SendFailed = sendFailed;
            }

            /// <summary>Sends the command; false when it could not go out, which ends it as timed out.</summary>
            internal Func<CancellationToken, Task<bool>> Send { get; }

            internal int[] OffsetsMs { get; }

            /// <summary>Whether the attempt at this index goes out; every attempt does when null.</summary>
            internal Func<int, bool> ShouldSend { get; }

            internal int SendTimeoutMs { get; }

            /// <summary>The result of a send that threw or timed out; the timeout's result when null.</summary>
            internal Func<Exception, T> SendFailed { get; }
        }

        private readonly HashSet<Pending> _open = new();
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Func<int, CancellationToken, Task> _delay;
        private bool _disposed;

        internal PendingCommandCore(Func<int, CancellationToken, Task> delay = null)
        {
            _delay = delay ?? ConvaiTimers.Delay;
        }

        /// <summary>
        ///     Registers a command that waits for nothing until <see cref="Schedule" /> starts its wait.
        ///     <paramref name="ended" /> runs once with its result (null when cancelled), before the result is set. On a
        ///     disposed core the command ends at once with <paramref name="closed" />.
        /// </summary>
        internal Pending Add(Func<T> timedOut, Func<T> closed, Action<T> ended = null)
        {
            var pending = new Pending { TimedOut = timedOut, Closed = closed, Ended = ended };
            lock (_open)
            {
                if (!_disposed)
                {
                    pending.Lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _open.Add(pending);
                    return pending;
                }
            }

            SetResult(pending, closed());
            return pending;
        }

        /// <summary>
        ///     Starts, or starts over, the command's wait: it times out <paramref name="timeoutMs" /> from now, at once
        ///     when zero, never when <see cref="Timeout.Infinite" />, and is sent on <paramref name="sends" />. Sends
        ///     left from an earlier schedule are dropped.
        /// </summary>
        internal void Schedule(Pending pending, int timeoutMs, SendSchedule sends = null)
        {
            CancellationToken token;
            int generation;
            lock (_open)
            {
                if (!_open.Contains(pending)) return;
                CancelWait(pending);
                pending.Wait = CancellationTokenSource.CreateLinkedTokenSource(pending.Lifetime.Token);
                token = pending.Wait.Token;
                generation = ++pending.Generation;
            }

            _ = WaitAsync(pending, generation, token, timeoutMs, sends);
        }

        /// <summary>Ends the command with <paramref name="result" />; false when it had already ended.</summary>
        internal bool Complete(Pending pending, T result)
        {
            if (!Close(pending)) return false;
            SetResult(pending, result);
            return true;
        }

        /// <summary>Ends the command as cancelled; false when it had already ended.</summary>
        internal bool Cancel(Pending pending)
        {
            if (!Close(pending)) return false;
            pending.Ended?.Invoke(null);
            pending.Completion.TrySetCanceled();
            return true;
        }

        /// <summary>Ends every waiting command with its closed result.</summary>
        public void Dispose()
        {
            Pending[] left;
            lock (_open)
            {
                if (_disposed) return;
                _disposed = true;
                left = new Pending[_open.Count];
                _open.CopyTo(left);
                _open.Clear();
            }

            _lifetime.Cancel();
            foreach (Pending pending in left)
            {
                Release(pending);
                SetResult(pending, pending.Closed());
            }
        }

        private async Task WaitAsync(Pending pending, int generation, CancellationToken token, int timeoutMs,
            SendSchedule sends)
        {
            try
            {
                int elapsed = 0;
                Task sending = Task.CompletedTask;
                for (int attempt = 0; sends != null && attempt < sends.OffsetsMs.Length; attempt++)
                {
                    int offset = sends.OffsetsMs[attempt];
                    if (timeoutMs != Timeout.Infinite && offset >= timeoutMs) break;
                    if (offset > elapsed) await _delay(offset - elapsed, token);
                    elapsed = Math.Max(elapsed, offset);
                    if (!IsCurrent(pending, generation)) return;
                    if (sending.IsCompleted && (sends.ShouldSend == null || sends.ShouldSend(attempt)))
                        sending = SendAsync(pending, sends);
                }

                if (!IsCurrent(pending, generation) || timeoutMs == Timeout.Infinite) return;
                if (timeoutMs > elapsed) await _delay(timeoutMs - elapsed, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (IsCurrent(pending, generation)) TimeOut(pending);
        }

        private async Task SendAsync(Pending pending, SendSchedule sends)
        {
            try
            {
                CancellationToken token = pending.Lifetime.Token;
                Task<bool> send = sends.Send(token);
                if (sends.SendTimeoutMs != Timeout.Infinite)
                    await ConvaiTimers.WithTimeout(send, sends.SendTimeoutMs, token, _delay);
                if (!await send) TimeOut(pending);
            }
            catch (Exception error)
            {
                if (Close(pending)) SetResult(pending, sends.SendFailed?.Invoke(error) ?? pending.TimedOut());
            }
        }

        private void TimeOut(Pending pending)
        {
            if (Close(pending)) SetResult(pending, pending.TimedOut());
        }

        private bool IsCurrent(Pending pending, int generation)
        {
            lock (_open) return pending.Generation == generation && _open.Contains(pending);
        }

        // The one gate every ending passes: only the caller that takes the command off the open set ends it.
        private bool Close(Pending pending)
        {
            lock (_open)
                if (!_open.Remove(pending)) return false;
            Release(pending);
            return true;
        }

        private void Release(Pending pending)
        {
            lock (_open) CancelWait(pending);
            pending.Lifetime?.Cancel();
            pending.Lifetime?.Dispose();
        }

        private static void CancelWait(Pending pending)
        {
            if (pending.Wait == null) return;
            pending.Wait.Cancel();
            pending.Wait.Dispose();
            pending.Wait = null;
        }

        private static void SetResult(Pending pending, T result)
        {
            pending.Ended?.Invoke(result);
            pending.Completion.TrySetResult(result);
        }
    }
}
