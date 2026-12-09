using Convai.Runtime.Embodiment.Speech;
using UnityEngine;

namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     Steps a character's <see cref="SpeechPulseAnalyzer" /> once per frame from its speech energy, which
    ///     reads as silence while the provider is missing or unavailable. Runs with
    ///     <see cref="SpeechPulseAnalyzerConfig.Default" /> until Body Language pushes its profile's config.
    /// </summary>
    internal sealed class SpeechPulseSource : ISpeechPulseSource, IEmbodimentTickable
    {
        private readonly EmbodimentContext _context;
        private SpeechPulseAnalyzer _analyzer = new();

        internal SpeechPulseSource(EmbodimentContext context) => _context = context;

        public SpeechPulse Pulse { get; private set; }

        public int PulseFrame { get; private set; } = -1;

        public bool IsActive => _analyzer.IsActive;

        EmbodimentTickPhase IEmbodimentTickable.Phase => EmbodimentTickPhase.Cognition;

        int IEmbodimentTickable.TickOrder => EmbodimentTickOrders.SpeechPulses;

        void IEmbodimentTickable.EmbodimentTick(float deltaTime)
        {
            ISpeechEnergyProvider provider = _context != null ? _context.SpeechEnergyProvider : null;
            float energy = provider != null && provider.IsAvailable ? provider.Current : 0f;
            Step(energy, deltaTime, Time.frameCount);
        }

        public void Configure(SpeechPulseAnalyzerConfig config)
        {
            _analyzer = new SpeechPulseAnalyzer(config);
            Pulse = default;
            PulseFrame = -1;
        }

        /// <summary>Advances the analyzer one step and latches a fired pulse with <paramref name="frame" />.</summary>
        internal void Step(float energy, float deltaTime, int frame)
        {
            if (!_analyzer.Step(energy, deltaTime, out SpeechPulse pulse)) return;

            Pulse = pulse;
            PulseFrame = frame;
        }
    }
}
