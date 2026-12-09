using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Core.Async;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public class ConvaiTimersRetryTests
    {
        // Retries a TimeoutException at once, up to four attempts, so EditMode never waits on a real backoff.
        private static TimeSpan? Immediate(int attempt, Exception exception) =>
            attempt < 3 && exception is TimeoutException ? TimeSpan.Zero : (TimeSpan?)null;

        [Test]
        public async Task RetryAsync_SucceedsOnFirstAttempt_ReturnsResult()
        {
            int result = await ConvaiTimers.RetryAsync((_, _) => Task.FromResult(42), Immediate);

            Assert.AreEqual(42, result);
        }

        [Test]
        public async Task RetryAsync_FailsThenSucceeds_RetriesAndReturns()
        {
            int attemptCount = 0;

            int result = await ConvaiTimers.RetryAsync(
                (attempt, _) =>
                {
                    attemptCount++;
                    if (attempt < 2)
                        throw new TimeoutException("Simulated timeout");
                    return Task.FromResult(99);
                },
                Immediate);

            Assert.AreEqual(99, result);
            Assert.AreEqual(3, attemptCount);
        }

        [Test]
        public async Task RetryAsync_ExhaustsRetries_ThrowsLastException()
        {
            TimeoutException ex = await CaptureAsync<TimeoutException>(() =>
                ConvaiTimers.RetryAsync<int>(
                    (attempt, _) => throw new TimeoutException($"Attempt {attempt}"),
                    Immediate));

            Assert.That(ex.Message, Does.Contain("Attempt 3"));
        }

        [Test]
        public async Task RetryAsync_NonTransientError_DoesNotRetry()
        {
            int attemptCount = 0;

            await CaptureAsync<ArgumentException>(() =>
                ConvaiTimers.RetryAsync<int>(
                    (_, _) =>
                    {
                        attemptCount++;
                        throw new ArgumentException("Bad argument");
                    },
                    Immediate));

            Assert.AreEqual(1, attemptCount);
        }

        [Test]
        public async Task RetryAsync_DirectCancellation_IsNotOfferedForRetry()
        {
            int attemptCount = 0;
            bool asked = false;

            await CaptureAsync<OperationCanceledException>(() =>
                ConvaiTimers.RetryAsync<int>(
                    (_, _) =>
                    {
                        attemptCount++;
                        throw new OperationCanceledException();
                    },
                    (_, _) =>
                    {
                        asked = true;
                        return TimeSpan.Zero;
                    }));

            Assert.AreEqual(1, attemptCount);
            Assert.That(asked, Is.False);
        }

        [Test]
        public async Task RetryAsync_Cancelled_ThrowsOperationCanceled()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await CaptureAsync<OperationCanceledException>(() =>
                ConvaiTimers.RetryAsync((_, _) => Task.FromResult(1), Immediate, cts.Token));
        }

        private static async Task<TException> CaptureAsync<TException>(Func<Task> action)
            where TException : Exception
        {
            try
            {
                await action();
            }
            catch (TException exception)
            {
                return exception;
            }

            Assert.Fail($"Expected exception of type {typeof(TException).Name}.");
            return null;
        }
    }
}
