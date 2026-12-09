using System;
using System.Net.Http;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     When a failed room connect is tried again: after a timeout, an HTTP request failure or a wrapped
    ///     cancellation, waiting 1, 2 and then 4 seconds. <c>/connect</c> reports failures as an HTTP status and free
    ///     text with no retryable flag, so the decision reads the exception type only.
    /// </summary>
    internal static class RoomConnectRetry
    {
        private static readonly TimeSpan[] Delays =
        {
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4)
        };

        /// <summary>
        ///     The wait before the attempt after <paramref name="attempt" />, or null when <paramref name="exception" />
        ///     is not transient or <paramref name="maxAttempts" /> attempts have run.
        /// </summary>
        /// <param name="attempt">The zero-based attempt that failed.</param>
        internal static TimeSpan? NextDelay(int attempt, Exception exception, int maxAttempts = 4)
        {
            if (attempt < 0 || attempt >= maxAttempts - 1 || !IsTransientError(exception))
                return null;

            return Delays[Math.Min(attempt + 1, Delays.Length - 1)];
        }

        private static bool IsTransientError(Exception exception)
        {
            switch (exception)
            {
                case null:
                    return false;
                case TimeoutException:
                case HttpRequestException:
                case OperationCanceledException:
                    return true;
                case AggregateException aggregate:
                    foreach (Exception inner in aggregate.InnerExceptions)
                    {
                        if (IsTransientError(inner))
                            return true;
                    }

                    return false;
                default:
                    return IsTransientError(exception.InnerException);
            }
        }
    }
}
