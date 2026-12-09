# Logging

This page covers custom loggers, sinks, log context, and code that inspects entries, for integrators who route SDK logs into their own tools. The logging facade is `ConvaiLogger`, and console delivery is synchronous. The logging controls in **Edit** > **Project Settings** > **Convai SDK** > **Diagnostics** are described in [Project settings](project-settings.md).

## Custom loggers and sources

Implement `ILogger.Log(in LogEntry entry)` and preserve its metadata when forwarding. Entries carry `Source`, `Context`, `UnityContext`, `CorrelationId`, `Exception`, and a Coordinated Universal Time (UTC) `Timestamp`; `Message` contains the message itself. Text sinks render the source prefix.

Check enablement with `ILogger.IsEnabled(level, category)`, or `ConvaiLogger.Instance.IsEnabled(level, category)` from static code. To make a console message select a scene object when clicked, use the `ConvaiLogger.Warning` or `ConvaiLogger.Error` overload that takes a `UnityEngine.Object` context. It travels on `LogEntry.UnityContext`.

Bind a source and default category once, usually in a constructor:

```csharp
_logger = logger.WithSource(nameof(AudioSession), LogCategory.Audio);
if (_logger.IsEnabled(LogLevel.Debug))
    _logger.Debug($"Received {sampleCount} samples");
_logger.Warning("Transport unavailable", LogCategory.Transport);
```

The explicit category overrides the bound default. A custom root logger resolves an unset category to `SDK`.

Static template methods check enablement before formatting:

```csharp
ConvaiLogger.Debug(LogCategory.Audio, "Received {0} samples", sampleCount);
```

Static Debug and Trace calls use conditional compilation. In nondevelopment players both severities are disabled unless `CONVAI_DEBUG_LOGGING` is defined, including structured, generic, source-bound and injected calls. Off and invalid severities are rejected. Interface calls cannot remove arbitrary argument expressions: guard expensive argument construction explicitly.

## Custom sinks and ownership

Implement `ILogSink.Write(in LogEntry entry)` and the thread-safe `IsEnabledFor(LogLevel level, LogCategory category)` filter, then register the sink with `ConvaiLogger.RegisterSink`. Build restrictions and configured category levels are upper bounds. A call is enabled only when at least one registered sink accepts it.

Each registration serializes writes, flushes, and disposal, and log delivery stays synchronous. Do not log from inside a sink callback: nested sink dispatch is rejected. A removal requested inside a sink callback is allowed, and the sink's disposal is deferred.

Three consecutive failures disable a registration; a successful write resets its failure count. Calling `RegisterSink` again on an existing registration restores it. Failures increment `LogDiagnostics` counters without recursively logging them. Do not manually dispose a registered sink; removal owns disposal. Re-registering a retired instance throws `ObjectDisposedException`; create a new sink after removal. Restoring a failure-disabled registration does not dispose or retire it.

The logger needs no initialization. Clearing sinks does not recreate them. Register a `UnityConsoleSink` explicitly when required. `ResetSession()` resets runtime logging state for a new session, including disabled domain reload. Reload/quit cleanup flushes and retires sinks.

## Context and formatting

All entry paths include ambient context. Property precedence is explicit, then scoped, then global. Published dictionaries are immutable snapshots: immutable scalar values retain their types; mutable/custom values become safe strings when ownership is transferred. Later caller mutation cannot change an existing entry. Unchanged ambient snapshots are reused.

`Timestamp` is the UTC event time, not a cached frame time. Console display converts to local time. Null messages become empty text. Throwing value formatters and malformed templates produce safe fallback text and increment `LogDiagnostics.FormattingFailures`. `LogFormatting.Format` manages nested formatting and retains buffers only up to 4,096 characters.

## Console stacks and exceptions

Choose which severities get a console stack with `ConvaiSettings.StackTraceLevels` / `SetStackTraceLevels`, a `LogStackTraceLevels` mask (default `Error`). Editor presets pass a mask to `LogOverrideEditing.ApplyPreset`. Settings changes publish to `LoggingConfig` directly.

An exception produces one console event. With its severity selected, the original exception chain and stack are formatted once. Otherwise the chain's types and messages are displayed. Unity's additional stack is suppressed for exceptions. Other entries use per-call stack options, without modifying the application's global stack configuration. `UnityConsoleSink.SetFilter` configures that sink's independent level/category thresholds.

Diagnostic ring buffers retain their own capture policy. Only explicitly throttled call sites suppress repeats. Throttle tracking is bounded to 1,024 keys, prunes keys inactive for 5 minutes on the next throttle check, uses monotonic time, and resets with configuration/session changes.

## See also

- [Project settings](project-settings.md): the Diagnostics section and its presets.
- [Troubleshooting](troubleshooting.md): what to look for in the Console when something fails.
