using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class RoomConnectRetryTests
    {
        private static IEnumerable<TestCaseData> ExceptionCases()
        {
            yield return Case(new TimeoutException(), true);
            yield return Case(new HttpRequestException(), true);
            yield return Case(new OperationCanceledException(), true);
            yield return Case(new TaskCanceledException(), true);
            yield return Case(new ArgumentException(), false);
            yield return Case(new InvalidOperationException(), false);
            yield return Case(new NullReferenceException(), false);
            yield return Case(null, false);
            yield return Case(new Exception("wrapper", new TimeoutException()), true);
            yield return Case(new AggregateException(new TimeoutException()), true);
            yield return Case(new AggregateException(new ArgumentException(), new TimeoutException()), true);
            yield return Case(new AggregateException(new ArgumentException(), new InvalidOperationException()), false);
            yield return Case(new Exception("outer", new Exception("inner", new TimeoutException())), true);
        }

        [TestCase(0, 1)]
        [TestCase(1, 2)]
        [TestCase(2, 4)]
        public void NextDelay_FollowsExponentialSchedule(int failedAttempt, int expectedSeconds) =>
            Assert.That(RoomConnectRetry.NextDelay(failedAttempt, new TimeoutException()),
                Is.EqualTo(TimeSpan.FromSeconds(expectedSeconds)));

        [Test]
        public void NextDelay_ClampsToTheLastDelayWhenMoreAttemptsAreAllowed() =>
            Assert.That(RoomConnectRetry.NextDelay(5, new TimeoutException(), 10),
                Is.EqualTo(TimeSpan.FromSeconds(4)));

        [TestCaseSource(nameof(ExceptionCases))]
        public void NextDelay_ClassifiesExceptionGraph(Exception exception, bool expected) =>
            Assert.That(RoomConnectRetry.NextDelay(0, exception).HasValue, Is.EqualTo(expected));

        [TestCase(-1, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        [TestCase(3, false)]
        [TestCase(10, false)]
        public void NextDelay_StopsAfterFourAttempts(int failedAttempt, bool expected) =>
            Assert.That(RoomConnectRetry.NextDelay(failedAttempt, new TimeoutException()).HasValue,
                Is.EqualTo(expected));

        private static TestCaseData Case(Exception exception, bool expected) => new(exception, expected);
    }
}
