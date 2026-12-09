using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Diagnostics;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Pins the two halves of the module trace contract: the console gate ships closed, and the
    ///     in-memory ring buffer stays open behind it so the inspector's Live panel still has
    ///     something to show.
    /// </summary>
    public sealed class ModuleTraceTests
    {
        private readonly List<TraceEntry> _entries = new();

        private static ModuleTrace NewTrace(ILogger logger = null) =>
            new("TestCharacter", LogCategory.Gaze, logger ?? new TestLogger(), () => 0f);

        [Test]
        public void NewTrace_StartsSilent()
        {
            Assert.That(NewTrace().Verbosity, Is.EqualTo(TraceVerbosity.Off),
                "A trace constructed before its profile resolves must not be briefly chatty.");
        }

        [Test]
        public void StateEntries_AreRecordedEvenWhileTheConsoleGateIsClosed()
        {
            ModuleTrace trace = NewTrace();

            trace.State("Target changed to 'Player'.");
            trace.Detail("Arbiter picked 'Player'.");

            Assert.That(trace.CopyRecentEntries(_entries), Is.EqualTo(2),
                "A silent console must not also blind the Live panel — the ring buffer is not " +
                "gated by Verbosity.");
            Assert.That(_entries[0].Message, Is.EqualTo("Target changed to 'Player'."));
            Assert.That(_entries[0].Level, Is.EqualTo(TraceVerbosity.State));
            Assert.That(_entries[1].Level, Is.EqualTo(TraceVerbosity.Detail));
        }

        [Test]
        public void WarningsAndErrors_AreRecordedWhileSilent()
        {
            var logger = new TestLogger();
            ModuleTrace trace = NewTrace(logger);

            trace.Warning("Rig binding has no semantic Head mapping.");
            trace.Error("Something is badly wrong.");

            Assert.That(trace.CopyRecentEntries(_entries), Is.EqualTo(2),
                "Warnings and errors bypass the gate in both directions: logged and recorded.");
            Assert.That(logger.Entries, Has.Count.EqualTo(2));
            Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(logger.Entries[1].Level, Is.EqualTo(LogLevel.Error));
            Assert.That(logger.Entries[1].Source, Is.EqualTo(nameof(ModuleTrace)));
            Assert.That(logger.Entries[1].Category, Is.EqualTo(LogCategory.Gaze));
            Assert.That(logger.Entries[1].Message, Does.Contain("[TestCharacter] Something is badly wrong."));
        }

        [TestCase(TraceVerbosity.State, LogLevel.Info)]
        [TestCase(TraceVerbosity.Detail, LogLevel.Debug)]
        [TestCase(TraceVerbosity.Firehose, LogLevel.Debug)]
        public void EnabledEntries_UseTheOwnedLogger(TraceVerbosity verbosity, LogLevel level)
        {
            var logger = new TestLogger();
            ModuleTrace trace = NewTrace(logger);
            trace.Verbosity = verbosity;

            if (verbosity == TraceVerbosity.State) trace.State("state");
            else if (verbosity == TraceVerbosity.Detail) trace.Detail("detail");
            else trace.Firehose("firehose");

            Assert.That(logger.Entries, Has.Count.EqualTo(1));
            Assert.That(logger.Entries[0].Level, Is.EqualTo(level));
            Assert.That(logger.Entries[0].Source, Is.EqualTo(nameof(ModuleTrace)));
            Assert.That(logger.Entries[0].Category, Is.EqualTo(LogCategory.Gaze));
        }

        [Test]
        public void Firehose_IsNeverRecorded()
        {
            ModuleTrace trace = NewTrace();
            trace.Verbosity = TraceVerbosity.Firehose;

            trace.Firehose("per-tick dump");

            Assert.That(trace.CopyRecentEntries(_entries), Is.EqualTo(0),
                "Per-tick dumps must never evict the transition history the buffer exists to keep.");
        }

        [Test]
        public void IsEnabled_StillGatesDetailCallSites()
        {
            ModuleTrace trace = NewTrace();

            Assert.IsFalse(trace.IsEnabled(TraceVerbosity.Detail),
                "Detail call sites test this before interpolating, so a silent character allocates nothing.");

            trace.Verbosity = TraceVerbosity.Detail;
            Assert.IsTrue(trace.IsEnabled(TraceVerbosity.Detail));
        }

        [Test]
        public void RingBuffer_KeepsTheMostRecentEntries()
        {
            ModuleTrace trace = NewTrace();

            for (int i = 0; i < ModuleTrace.Capacity + 5; i++)
                trace.State($"entry {i}");

            Assert.That(trace.CopyRecentEntries(_entries), Is.EqualTo(ModuleTrace.Capacity));
            Assert.That(_entries[0].Message, Is.EqualTo("entry 5"), "Entries are copied oldest first.");
            Assert.That(_entries[^1].Message, Is.EqualTo($"entry {ModuleTrace.Capacity + 4}"));
            Assert.That(trace.TotalRecorded, Is.EqualTo(ModuleTrace.Capacity + 5));
        }

        // Call sites test IsState/IsDetail/IsFirehose before building an interpolated message, so
        // each property must agree with whether its level reaches the console at every verbosity.
        [Test]
        public void GateProperties_AgreeWithTheConsoleGate_AtEveryVerbosity([Values] TraceVerbosity verbosity)
        {
            var logger = new TestLogger();
            ModuleTrace trace = NewTrace(logger);
            trace.Verbosity = verbosity;

            Assert.That(trace.IsState, Is.EqualTo(verbosity >= TraceVerbosity.State));
            Assert.That(trace.IsDetail, Is.EqualTo(verbosity >= TraceVerbosity.Detail));
            Assert.That(trace.IsFirehose, Is.EqualTo(verbosity >= TraceVerbosity.Firehose));
            Assert.That(trace.IsEnabled(TraceVerbosity.State), Is.EqualTo(trace.IsState));
            Assert.That(trace.IsEnabled(TraceVerbosity.Detail), Is.EqualTo(trace.IsDetail));
            Assert.That(trace.IsEnabled(TraceVerbosity.Firehose), Is.EqualTo(trace.IsFirehose));

            trace.State("state probe");
            Assert.That(logger.Entries, Has.Count.EqualTo(trace.IsState ? 1 : 0), $"State at {verbosity}");

            trace.Detail("detail probe");
            int expected = (trace.IsState ? 1 : 0) + (trace.IsDetail ? 1 : 0);
            Assert.That(logger.Entries, Has.Count.EqualTo(expected), $"Detail at {verbosity}");

            trace.Firehose("firehose probe");
            expected += trace.IsFirehose ? 1 : 0;
            Assert.That(logger.Entries, Has.Count.EqualTo(expected), $"Firehose at {verbosity}");
        }
    }
}
