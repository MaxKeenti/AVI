using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Logging;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>Captures injected diagnostics without depending on global sinks or console formatting.</summary>
    internal sealed class TestLogger : ILogger
    {
        /// <summary>Reports every level enabled and records nothing, for tests that only need an ILogger.</summary>
        public static readonly TestLogger Silent = new(record: false);

        private readonly bool _record;

        public TestLogger() : this(record: true) { }

        private TestLogger(bool record) => _record = record;

        public List<LogEntry> Entries { get; } = new();
        public bool Enabled { get; set; } = true;
        public LogLevel Level { get; set; } = LogLevel.Trace;
        public LogCategory? DisabledCategory { get; set; }
        public Dictionary<LogCategory, LogLevel> CategoryLevels { get; } = new();

        public List<string> DebugMessages => MessagesAt(LogLevel.Debug, LogLevel.Trace);
        public List<string> InfoMessages => MessagesAt(LogLevel.Info);
        public List<string> WarningMessages => MessagesAt(LogLevel.Warning);
        public List<string> ErrorMessages => MessagesAt(LogLevel.Error);

        public bool Contains(string text) => Entries.Any(entry => entry.Message.Contains(text));

        public bool IsEnabled(LogLevel level, LogCategory category) =>
            Enabled && level != LogLevel.Off && category != DisabledCategory &&
            level <= (CategoryLevels.TryGetValue(category, out LogLevel categoryLevel) ? categoryLevel : Level);

        // Retain even disabled calls so tests catch missing caller-side guards, not just sink filtering.
        public void Log(in LogEntry entry)
        {
            if (_record) Entries.Add(entry);
        }

        private List<string> MessagesAt(params LogLevel[] levels) => Entries
            .Where(entry => levels.Contains(entry.Level))
            .Select(entry => entry.HasException && entry.Message.Length == 0 ? entry.Exception.Message : entry.Message)
            .ToList();

        public void Log(LogLevel level, string message, LogCategory category = LogCategory.SDK) =>
            Log(LogEntry.CreateEvent(level, category, message));
        public void Log(LogLevel level, string message, IReadOnlyDictionary<string, object> context,
            LogCategory category = LogCategory.SDK) => Log(LogEntry.CreateEvent(level, category, message, context: context));
        public void Debug(string message, LogCategory category = LogCategory.SDK) => Log(LogLevel.Debug, message, category);
        public void Debug(string message, IReadOnlyDictionary<string, object> context, LogCategory category = LogCategory.SDK) =>
            Log(LogLevel.Debug, message, context, category);
        public void Info(string message, LogCategory category = LogCategory.SDK) => Log(LogLevel.Info, message, category);
        public void Info(string message, IReadOnlyDictionary<string, object> context, LogCategory category = LogCategory.SDK) =>
            Log(LogLevel.Info, message, context, category);
        public void Warning(string message, LogCategory category = LogCategory.SDK) => Log(LogLevel.Warning, message, category);
        public void Warning(string message, IReadOnlyDictionary<string, object> context, LogCategory category = LogCategory.SDK) =>
            Log(LogLevel.Warning, message, context, category);
        public void Error(string message, LogCategory category = LogCategory.SDK) => Log(LogLevel.Error, message, category);
        public void Error(string message, IReadOnlyDictionary<string, object> context, LogCategory category = LogCategory.SDK) =>
            Log(LogLevel.Error, message, context, category);
        public void Error(Exception exception, string message = null, LogCategory category = LogCategory.SDK) =>
            Log(LogEntry.CreateEvent(LogLevel.Error, category, message, exception: exception));
        public void Error(Exception exception, string message, IReadOnlyDictionary<string, object> context,
            LogCategory category = LogCategory.SDK) => Log(LogEntry.CreateEvent(LogLevel.Error, category, message, exception: exception, context: context));
    }
}
