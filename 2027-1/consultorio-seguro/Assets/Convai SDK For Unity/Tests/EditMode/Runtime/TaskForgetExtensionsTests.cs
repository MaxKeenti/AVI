using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Logging;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class TaskForgetExtensionsTests
    {
        private TestLogSink _sink;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            _quiet = QuietConsole.HideAll();
            _sink = new TestLogSink();
            ConvaiLogger.RegisterSink(_sink);
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiLogger.UnregisterSink(_sink);
            _quiet.Dispose();
        }

        [Test]
        public void Forget_WithAnOperation_LogsTheFaultTypeAndNotItsMessage()
        {
            Task.FromException(new InvalidOperationException("secret payload")).Forget("Sending the thing");

            LogEntry error = _sink.Entries.Find(entry => entry.Level == LogLevel.Error);
            Assert.That(error.Message, Is.EqualTo("Sending the thing failed (InvalidOperationException)."));
            Assert.That(error.Message, Does.Not.Contain("secret payload"));
        }

        [Test]
        public void Forget_WithoutAnOperation_ObservesTheFaultSilently()
        {
            Task.FromException(new InvalidOperationException("already reported")).Forget();

            Assert.That(_sink.CountByLevel(LogLevel.Error), Is.Zero);
        }

        [Test]
        public void Forget_IgnoresCancellation()
        {
            Task.FromCanceled(new CancellationToken(true)).Forget("Cancelled work");
            Task.FromException(new OperationCanceledException()).Forget("Cancelled work");

            Assert.That(_sink.CountByLevel(LogLevel.Error), Is.Zero);
        }

        [Test]
        public void Forget_AcceptsNullAndCompletedTasks()
        {
            Assert.DoesNotThrow(() => ((Task)null).Forget("Nothing"));
            Assert.DoesNotThrow(() => Task.CompletedTask.Forget("Done"));
            Assert.That(_sink.CountByLevel(LogLevel.Error), Is.Zero);
        }
    }
}
