namespace Convai.Runtime.Diagnostics
{
    /// <summary>
    ///     Console verbosity for a module's diagnostics trace (gaze, body language, body
    ///     animation). Each level includes everything below it.
    /// </summary>
    public enum TraceVerbosity
    {
        /// <summary>
        ///     No trace output on the console. Warnings and errors are still logged, and State and
        ///     Detail entries are still recorded for the Live panels. The shipped default.
        /// </summary>
        Off = 0,

        /// <summary>Transitions, ownership and policy changes, lifecycle events.</summary>
        State = 1,

        /// <summary>Adds selector and director decisions, scores, rolls and clamps.</summary>
        Detail = 2,

        /// <summary>Adds throttled per-tick value dumps. Logged, never recorded.</summary>
        Firehose = 3
    }
}
