using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;

namespace Convai.Runtime.Diagnostics
{
    /// <summary>
    ///     Diagnostics channel for one character's module stack (gaze, body language, body
    ///     animation): a consistent owner prefix, one console verbosity gate, and a 64-entry
    ///     ring buffer that the Live panels, MCP snapshots and tests read back.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         State and Detail entries are always recorded; <see cref="Verbosity" /> gates only
    ///         the console. The gate answers "what does this character write to the console",
    ///         which ships at <see cref="TraceVerbosity.Off" />. The buffer answers "what did this
    ///         character just do", so a quiet console does not blind the Live panels.
    ///     </para>
    ///     <para>
    ///         Warnings and errors bypass the gate: always logged, always recorded.
    ///         <see cref="TraceVerbosity.Firehose" /> lines are logged but never recorded, so
    ///         per-tick dumps never evict the history the buffer exists to keep.
    ///     </para>
    ///     <para>
    ///         C# builds interpolated messages before the call, so call sites that fire often
    ///         test <see cref="IsDetail" /> (or <see cref="IsEnabled" />) before formatting.
    ///     </para>
    /// </remarks>
    internal sealed class ModuleTrace
    {
        /// <summary>Number of entries preserved in the ring buffer.</summary>
        public const int Capacity = 64;

        private readonly TraceEntry[] _entries = new TraceEntry[Capacity];
        private readonly Func<float> _clock;
        private readonly ILogger _logger;
        private readonly LogCategory _category;
        private int _count;
        private int _next;

        /// <summary>Owner tag included in every console line, e.g. the character name.</summary>
        public string Owner { get; }

        /// <summary>Console gate. Callers may change it at any time (profile or config hot-swap).</summary>
        public TraceVerbosity Verbosity { get; set; } = TraceVerbosity.Off;

        /// <summary>Total entries recorded since construction (monotonic, never wraps).</summary>
        public long TotalRecorded { get; private set; }

        public bool IsState => Verbosity >= TraceVerbosity.State;

        public bool IsDetail => Verbosity >= TraceVerbosity.Detail;

        public bool IsFirehose => Verbosity >= TraceVerbosity.Firehose;

        public ModuleTrace(string owner, LogCategory category, ILogger logger = null, Func<float> clock = null)
        {
            _category = category;
            Owner = string.IsNullOrEmpty(owner) ? category.ToString() : owner;
            _clock = clock ?? DefaultClock;
            _logger = (logger ?? ConvaiLogger.Instance).WithSource(nameof(ModuleTrace), category);
        }

        /// <summary>Whether <paramref name="level" /> currently passes the console gate.</summary>
        public bool IsEnabled(TraceVerbosity level) => Verbosity >= level;

        /// <summary>State-level trace: transitions, ownership and policy changes, lifecycle events.</summary>
        public void State(string message) => Trace(TraceVerbosity.State, message);

        /// <summary>Detail-level trace: selector and director decisions, scores, clamps.</summary>
        public void Detail(string message) => Trace(TraceVerbosity.Detail, message);

        /// <summary>Firehose-level trace: per-tick numeric dumps. Logged, never recorded.</summary>
        public void Firehose(string message)
        {
            if (Verbosity < TraceVerbosity.Firehose) return;
            _logger.Debug($"[{Owner}] {message}", _category);
        }

        /// <summary>Always logged and recorded regardless of verbosity.</summary>
        public void Warning(string message)
        {
            Record(TraceVerbosity.State, message);
            _logger.Warning($"[{Owner}] {message}", _category);
        }

        /// <summary>Always logged and recorded regardless of verbosity.</summary>
        public void Error(string message)
        {
            Record(TraceVerbosity.State, message);
            _logger.Error($"[{Owner}] {message}", _category);
        }

        /// <summary>
        ///     Copies the recorded entries (oldest first) into <paramref name="destination" />.
        ///     The list is cleared first. Returns the number of entries written.
        /// </summary>
        public int CopyRecentEntries(List<TraceEntry> destination)
        {
            if (destination == null) return 0;

            destination.Clear();
            int start = _count < Capacity ? 0 : _next;
            for (int i = 0; i < _count; i++)
                destination.Add(_entries[(start + i) % Capacity]);

            return _count;
        }

        private void Trace(TraceVerbosity level, string message)
        {
            Record(level, message);

            if (Verbosity < level) return;

            string line = $"[{Owner}] {message}";
            if (level == TraceVerbosity.State)
                _logger.Info(line, _category);
            else
                _logger.Debug(line, _category);
        }

        private void Record(TraceVerbosity level, string message)
        {
            _entries[_next] = new TraceEntry(_clock(), level, message);
            _next = (_next + 1) % Capacity;
            if (_count < Capacity) _count++;
            TotalRecorded++;
        }

        private static float DefaultClock() =>
            UnityEngine.Application.isPlaying ? UnityEngine.Time.time : 0f;
    }
}
