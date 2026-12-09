namespace Convai.Runtime.Diagnostics
{
    /// <summary>
    ///     One recorded module trace line. The ring buffer of these lets HUDs, inspectors and
    ///     tests replay a character's recent decisions without parsing the console.
    /// </summary>
    public readonly struct TraceEntry
    {
        /// <summary>Value of <c>Time.time</c> when the entry was recorded (0 outside play mode).</summary>
        public float Time { get; }

        /// <summary>Verbosity level the entry was recorded at.</summary>
        public TraceVerbosity Level { get; }

        /// <summary>Fully formatted message, without the owner prefix.</summary>
        public string Message { get; }

        public TraceEntry(float time, TraceVerbosity level, string message)
        {
            Time = time;
            Level = level;
            Message = message ?? string.Empty;
        }

        public override string ToString() => $"[{Time:F2}] {Message}";
    }
}
