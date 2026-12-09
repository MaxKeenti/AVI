namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     A character's speech pulses: the one <see cref="SpeechPulseAnalyzer" /> over its speech energy,
    ///     stepped once per frame so every module reads the same onsets, emphases and releases.
    /// </summary>
    internal interface ISpeechPulseSource
    {
        /// <summary>The last pulse that fired, latched until the next one.</summary>
        SpeechPulse Pulse { get; }

        /// <summary>The <c>Time.frameCount</c> on which <see cref="Pulse" /> fired.</summary>
        int PulseFrame { get; }

        /// <summary>Whether speech is active: true from an onset until the next release.</summary>
        bool IsActive { get; }

        /// <summary>Rebuilds the analyzer with <paramref name="config" />. Pulse state restarts clean.</summary>
        void Configure(SpeechPulseAnalyzerConfig config);
    }

    internal static class SpeechPulseSourceExtensions
    {
        /// <summary>The pulse that fired this frame, or a <see cref="SpeechPulseKind.None" /> pulse.</summary>
        public static SpeechPulse PulseThisFrame(this ISpeechPulseSource source) =>
            source != null && source.PulseFrame == UnityEngine.Time.frameCount ? source.Pulse : default;
    }
}
