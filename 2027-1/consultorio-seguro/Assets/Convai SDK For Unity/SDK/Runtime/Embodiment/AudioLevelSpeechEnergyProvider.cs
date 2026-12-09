using Convai.Runtime.Components;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Permissions;
using UnityEngine;

namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     A character's speech energy, read from its voice level (<see cref="ConvaiAudioOutput.VoiceLevel" />):
    ///     divided by the output's Volume, scaled by <see cref="Gain" /> into the 0..~1 envelope the embodiment
    ///     modules expect, and smoothed as an RMS over the last 80 ms of ticks.
    /// </summary>
    /// <remarks>
    ///     The level is measured as the player hears it, so some states read as silence while the character
    ///     talks: a muted output or one at volume 0, on native platforms a listener that is paused or at volume 0,
    ///     and a level that cannot be measured (no voice track yet, or a browser page whose audio is still locked).
    ///     A level is also not trusted until it has been seen near silence while the character was not speaking,
    ///     since a native voice reads its stream's constant carrier until the first block plays. In all of these
    ///     the provider is unavailable, and consumers fall back to what they do without one.
    /// </remarks>
    internal sealed class AudioLevelSpeechEnergyProvider : ISpeechEnergyProvider, IEmbodimentTickable
    {
        /// <summary>Scales a voice level (speech reads about 0.05 to 0.2) up to the analyzers' 0..~1 envelope.</summary>
        internal const float Gain = 4f;

        private const float WindowSeconds = 0.08f;

        /// <summary>A level below this (about -40 dBFS) while the character is not speaking shows it follows the voice.</summary>
        private const float SilentLevel = 0.01f;

        private readonly EmbodimentContext _context;
        private SpeechEnergyWindow _window = new(Mathf.Max(4, Mathf.CeilToInt(WindowSeconds * 120f)));
        private ConvaiAudioOutput _output;
        private bool _levelFollowsVoice;

        internal AudioLevelSpeechEnergyProvider(EmbodimentContext context) => _context = context;

        public float Current { get; private set; }

        public bool IsAvailable { get; private set; }

        EmbodimentTickPhase IEmbodimentTickable.Phase => EmbodimentTickPhase.Cognition;

        int IEmbodimentTickable.TickOrder => EmbodimentTickOrders.SpeechEnergy;

        void IEmbodimentTickable.EmbodimentTick(float deltaTime) => Sample(deltaTime);

        public void Sample(float deltaTime)
        {
            ConvaiCharacter character = _context != null ? _context.Character : null;
            ConvaiAudioOutput output = ResolveOutput(character);
            if (output == null)
            {
                Step(0f, 1f, false, false);
                return;
            }

            bool silenced = SpeechOutput.IsSilenced(output, ConvaiPlatform.IsBrowserPlayer);
            bool measurable = !silenced && output.IsVoiceLevelAvailable;
            Step(measurable ? output.VoiceLevel : 0f, output.Volume, measurable, character.IsSpeaking);
        }

        /// <summary>Advances the energy by one reading of the voice level.</summary>
        /// <param name="level">The output's voice level, as played.</param>
        /// <param name="volume">The output's Volume, which the level falls with.</param>
        /// <param name="measurable">Whether the level can be measured and is not silenced.</param>
        /// <param name="characterSpeaking">Whether the character is speaking, as the server says.</param>
        internal void Step(float level, float volume, bool measurable, bool characterSpeaking)
        {
            if (measurable && !characterSpeaking && level < SilentLevel) _levelFollowsVoice = true;

            IsAvailable = measurable && _levelFollowsVoice;
            if (!IsAvailable)
            {
                _window.Clear();
                Current = 0f;
                return;
            }

            _window.Push(Mathf.Clamp01(level / Mathf.Max(volume, SpeechOutput.MinAudibleVolume) * Gain));
            Current = Mathf.Clamp01(_window.ComputeRms());
        }

        private ConvaiAudioOutput ResolveOutput(ConvaiCharacter character)
        {
            if (_output != null || character == null) return _output;

            // A new output has not been seen near silence yet.
            _levelFollowsVoice = false;
            character.TryGetComponent(out _output);
            return _output;
        }
    }
}
