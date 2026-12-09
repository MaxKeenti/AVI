using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Permissions;

namespace Convai.Runtime.Core.Async
{
    /// <summary>
    ///     Delays, timeouts and gate waits that also work in a WebGL player. Code that can run in a player
    ///     calls these instead of <c>Task.Delay</c>, <c>CancelAfter</c>, a timeout
    ///     <see cref="CancellationTokenSource" />, <c>System.Threading.Timer</c> or
    ///     <see cref="SemaphoreSlim.WaitAsync()" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Measured in a Unity 6000.6 WebGL player over 20 seconds: <c>Task.Delay(200)</c> never completed, a
    ///         timeout <see cref="CancellationTokenSource" /> and <c>CancelAfter</c> never cancelled, a
    ///         <c>System.Threading.Timer</c> never fired, and a <see cref="SemaphoreSlim.WaitAsync()" /> waiter never
    ///         resumed after <see cref="SemaphoreSlim.Release()" /> on the main thread, because the player has no
    ///         timer or thread-pool threads. A <c>Task.Delay(Timeout.Infinite, token)</c> did complete when the token
    ///         was cancelled, and <c>WaitAsync(0)</c> never queues, so both stay framework calls.
    ///     </para>
    ///     <para>
    ///         In a WebGL player these helpers run on a <see cref="PlayerLoopTimerQueue" /> that
    ///         <c>UnityScheduler.LateUpdate</c> ticks every frame. Everywhere else they pass straight through to the framework
    ///         call, so native behavior is unchanged. While a browser tab is hidden the player loop stops, so a wait
    ///         that elapsed meanwhile completes on the first frame after the tab is shown again.
    ///     </para>
    /// </remarks>
    internal static class ConvaiTimers
    {
        /// <summary>Whether the player-loop queue is used: only in a WebGL player.</summary>
        internal static bool UsePlayerLoop { get; private set; } = ConvaiPlatform.IsBrowserPlayer;

        /// <summary>The queue used while <see cref="UsePlayerLoop" /> is true.</summary>
        internal static PlayerLoopTimerQueue Queue { get; private set; } = CreateDefaultQueue();

#if UNITY_INCLUDE_TESTS
        /// <summary>Runs the WebGL behavior on <paramref name="queue" />, or restores the previous values.</summary>
        internal static void SetPlayerLoopForTests(bool usePlayerLoop, PlayerLoopTimerQueue queue)
        {
            UsePlayerLoop = usePlayerLoop;
            Queue = queue;
        }
#endif

        /// <inheritdoc cref="Task.Delay(int, CancellationToken)" />
        internal static Task Delay(int millisecondsDelay, CancellationToken cancellationToken = default) =>
            UsePlayerLoop && millisecondsDelay != Timeout.Infinite
                ? Queue.Delay(millisecondsDelay, cancellationToken)
                : Task.Delay(millisecondsDelay, cancellationToken);

        /// <inheritdoc cref="Task.Delay(TimeSpan, CancellationToken)" />
        internal static Task Delay(TimeSpan delay, CancellationToken cancellationToken = default) =>
            UsePlayerLoop
                ? Delay(ToMilliseconds(delay), cancellationToken)
                : Task.Delay(delay, cancellationToken);

        /// <inheritdoc cref="CancellationTokenSource.CancelAfter(int)" />
        internal static void CancelAfter(CancellationTokenSource source, int millisecondsDelay)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!UsePlayerLoop)
            {
                source.CancelAfter(millisecondsDelay);
                return;
            }

            if (millisecondsDelay == Timeout.Infinite) return;
            Queue.Schedule(millisecondsDelay, () =>
            {
                try
                {
                    source.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The owner finished before the timeout and disposed the source.
                }
            });
        }

        /// <inheritdoc cref="CancellationTokenSource.CancelAfter(TimeSpan)" />
        internal static void CancelAfter(CancellationTokenSource source, TimeSpan delay) =>
            CancelAfter(source, ToMilliseconds(delay));

        /// <summary>Creates a source that cancels itself after <paramref name="millisecondsDelay" />.</summary>
        internal static CancellationTokenSource CreateTimeoutSource(int millisecondsDelay)
        {
            if (!UsePlayerLoop) return new CancellationTokenSource(millisecondsDelay);

            var source = new CancellationTokenSource();
            CancelAfter(source, millisecondsDelay);
            return source;
        }

        /// <inheritdoc cref="CreateTimeoutSource(int)" />
        internal static CancellationTokenSource CreateTimeoutSource(TimeSpan delay) =>
            CreateTimeoutSource(ToMilliseconds(delay));

        /// <summary>
        ///     Creates a source that cancels when <paramref name="cancellationToken" /> does or after
        ///     <paramref name="delay" />, whichever comes first. The timeout fired when the source is cancelled
        ///     and the token is not.
        /// </summary>
        internal static CancellationTokenSource CreateLinkedTimeoutSource(TimeSpan delay,
            CancellationToken cancellationToken)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancelAfter(source, delay);
            return source;
        }

        /// <summary>
        ///     Awaits <paramref name="task" />, or throws <see cref="OperationCanceledException" /> once
        ///     <paramref name="cancellationToken" /> is cancelled first. Cancelling abandons the wait; the task runs on.
        /// </summary>
        internal static async Task WithCancellation(Task task, CancellationToken cancellationToken)
        {
            if (!task.IsCompleted && cancellationToken.CanBeCanceled)
            {
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
                {
                    if (await WhenAny(task, cancelled.Task) != task)
                        throw new OperationCanceledException(cancellationToken);
                }
            }

            await task;
        }

        /// <inheritdoc cref="WithCancellation(Task, CancellationToken)" />
        internal static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken cancellationToken)
        {
            await WithCancellation((Task)task, cancellationToken);
            return await task;
        }

        /// <summary>
        ///     Awaits <paramref name="task" />, or throws <see cref="TimeoutException" /> once <paramref name="timeout" />
        ///     elapses first and <see cref="OperationCanceledException" /> once <paramref name="cancellationToken" /> is
        ///     cancelled first. Neither stops the task. A finished task starts no timer.
        /// </summary>
        internal static Task WithTimeout(Task task, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            WithTimeout(task, ToMilliseconds(timeout), cancellationToken, Delay);

        /// <inheritdoc cref="WithTimeout(Task, TimeSpan, CancellationToken)" />
        /// <param name="delay">The clock the timeout runs on, which tests replace.</param>
        internal static async Task WithTimeout(Task task, int millisecondsTimeout, CancellationToken cancellationToken,
            Func<int, CancellationToken, Task> delay)
        {
            if (!task.IsCompleted)
            {
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (await WhenAny(task, delay(millisecondsTimeout, timer.Token)) != task)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new TimeoutException("The operation timed out.");
                }

                timer.Cancel();
            }

            await task;
        }

        /// <summary>
        ///     Runs <paramref name="attempt" /> until it succeeds or <paramref name="nextDelay" /> returns null.
        ///     After each failure <paramref name="nextDelay" /> gets the zero-based attempt that failed and its
        ///     exception, and returns the wait before the next attempt; null rethrows the failure. An
        ///     <see cref="OperationCanceledException" /> thrown directly by an attempt is never retried.
        /// </summary>
        internal static async Task<T> RetryAsync<T>(Func<int, CancellationToken, Task<T>> attempt,
            Func<int, Exception, TimeSpan?> nextDelay, CancellationToken cancellationToken = default)
        {
            if (attempt == null) throw new ArgumentNullException(nameof(attempt));
            if (nextDelay == null) throw new ArgumentNullException(nameof(nextDelay));

            for (int index = 0;; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                TimeSpan delay;
                try
                {
                    return await attempt(index, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    TimeSpan? next = nextDelay(index, ex);
                    if (next == null) throw;
                    delay = next.Value;
                }

                if (delay > TimeSpan.Zero)
                    await Delay(delay, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
        }

        /// <inheritdoc cref="SemaphoreSlim.WaitAsync(CancellationToken)" />
        internal static Task WaitAsync(SemaphoreSlim gate, CancellationToken cancellationToken = default) =>
            UsePlayerLoop ? Queue.WaitAsync(gate, cancellationToken) : gate.WaitAsync(cancellationToken);

        /// <summary><c>Task.WhenAny</c> that also completes in a WebGL player.</summary>
        /// <remarks>
        ///     In a WebGL player <c>Task.WhenAny</c> never completed when one of its tasks came from a
        ///     <see cref="TaskCompletionSource{T}" /> created with <see cref="TaskCreationOptions.RunContinuationsAsynchronously" />
        ///     (measured): the runtime queues the <c>WhenAny</c> completion to the thread pool. There, each task is
        ///     awaited on the captured context instead, which the player loop pumps.
        /// </remarks>
        internal static Task<Task> WhenAny(Task first, Task second)
        {
            if (!UsePlayerLoop) return Task.WhenAny(first, second);

            var winner = new TaskCompletionSource<Task>();
            ReportWhenDone(first, winner);
            ReportWhenDone(second, winner);
            return winner.Task;
        }

        /// <inheritdoc cref="WhenAny(Task, Task)" />
        internal static Task<Task<T>> WhenAny<T>(Task<T> first, Task<T> second)
        {
            if (!UsePlayerLoop) return Task.WhenAny(first, second);

            var winner = new TaskCompletionSource<Task<T>>();
            ReportWhenDone(first, winner);
            ReportWhenDone(second, winner);
            return winner.Task;
        }

        /// <summary>
        ///     Called from <c>UnityScheduler.LateUpdate</c> every frame while <see cref="UsePlayerLoop" /> is true,
        ///     after the frame's <c>Update</c> calls and coroutines, so a hidden-tab reply beats its timeout.
        /// </summary>
        internal static void Tick() => Queue.Tick();

        private static async void ReportWhenDone<TTask>(TTask task, TaskCompletionSource<TTask> winner)
            where TTask : Task
        {
            try
            {
                await task.ConfigureAwait(true);
            }
            catch
            {
                // The caller inspects the task that won, as it would after Task.WhenAny.
            }

            winner.TrySetResult(task);
        }

        private static int ToMilliseconds(TimeSpan delay)
        {
            double milliseconds = delay.TotalMilliseconds;
            if (milliseconds == Timeout.Infinite) return Timeout.Infinite;
            if (milliseconds < 0 || milliseconds > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(delay));
            return (int)Math.Ceiling(milliseconds);
        }

        private static PlayerLoopTimerQueue CreateDefaultQueue() =>
            new(() => UnityEngine.Time.realtimeSinceStartupAsDouble)
            {
                ReportException = ex => ConvaiLogger.Error($"Exception in scheduled action: {ex}", LogCategory.Events)
            };
    }
}
