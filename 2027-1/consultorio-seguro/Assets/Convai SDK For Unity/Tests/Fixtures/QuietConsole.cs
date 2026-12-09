using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.Fixtures
{
    /// <summary>
    ///     Keeps log output that a test expects out of the Unity console, for as long as it is not disposed.
    /// </summary>
    /// <remarks>
    ///     It replaces <c>Debug.unityLogger.logHandler</c>, so it covers Convai's console sink and any other
    ///     <c>Debug.Log*</c> call, on any thread. It cannot hide messages Unity logs from native code, such as a
    ///     missing audio listener. Dispose it in a <c>finally</c> block or a <c>TearDown</c>.
    /// </remarks>
    public sealed class QuietConsole : IDisposable, ILogHandler
    {
        private readonly ILogHandler _original;
        private readonly bool _captureErrors;
        private readonly List<(LogType Type, string Message)> _entries = new();
        private bool _disposed;

        private QuietConsole(bool captureErrors)
        {
            _original = Debug.unityLogger.logHandler;
            _captureErrors = captureErrors;
            Debug.unityLogger.logHandler = this;
        }

        /// <summary>Every message this scope kept out of the console, in order.</summary>
        public IReadOnlyList<(LogType Type, string Message)> Entries
        {
            get
            {
                lock (_entries) return _entries.ToArray();
            }
        }

        /// <summary>
        ///     Hides warnings and plain logs. Errors, assertions and exceptions still reach the console, so an
        ///     unexpected error still fails the test.
        /// </summary>
        public static QuietConsole HideWarnings() => new(false);

        /// <summary>
        ///     Hides everything, errors included. Use it only around code the test makes fail on purpose, and
        ///     assert on <see cref="Entries" /> or a log sink instead.
        /// </summary>
        public static QuietConsole HideAll() => new(true);

        /// <summary>Whether a hidden message of <paramref name="type" /> contains <paramref name="fragment" />.</summary>
        public bool Contains(LogType type, string fragment)
        {
            foreach ((LogType entryType, string message) in Entries)
                if (entryType == type && message.Contains(fragment))
                    return true;
            return false;
        }

        void ILogHandler.LogFormat(LogType logType, Object context, string format, params object[] args)
        {
            if (!_captureErrors && IsError(logType))
            {
                _original.LogFormat(logType, context, format, args);
                return;
            }

            string message = args == null || args.Length == 0 ? format : string.Format(format, args);
            lock (_entries) _entries.Add((logType, message));
        }

        void ILogHandler.LogException(Exception exception, Object context)
        {
            if (!_captureErrors)
            {
                _original.LogException(exception, context);
                return;
            }

            lock (_entries) _entries.Add((LogType.Exception, exception.ToString()));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ReferenceEquals(Debug.unityLogger.logHandler, this)) Debug.unityLogger.logHandler = _original;
        }

        private static bool IsError(LogType type) =>
            type == LogType.Error || type == LogType.Assert || type == LogType.Exception;
    }
}
