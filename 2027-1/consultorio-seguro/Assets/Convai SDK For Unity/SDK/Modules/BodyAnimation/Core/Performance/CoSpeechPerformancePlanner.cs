using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Core.Performance
{
    /// <summary>
    ///     Allocation-free tick-time co-speech planner. Semantic cues arrive already classified
    ///     through <see cref="NotifyGestureCue" />, and the phrase phase follows the character's
    ///     speech pulses. It publishes only semantic gestures: energy-driven accents (beats, nods,
    ///     posture pulses) belong to Body Language.
    /// </summary>
    internal sealed class CoSpeechPerformancePlanner : ICoSpeechPerformanceSource
    {
        private readonly ConvaiBodyAnimationConfig _config;
        private DeterministicEmbodimentRandom _random;
        private CoSpeechPerformanceReading _current;
        private GestureCueKind _pendingSemanticKind;
        private float _pendingConfidence;
        private int _generation;
        private int _gestureSequence;
        private bool _wasSpeaking;
        private float _speakingElapsed;
        private float _accentCooldown;
        private CoSpeechQualityTier _qualityTier;

        public CoSpeechPerformancePlanner(ConvaiBodyAnimationConfig config, int seed)
        {
            _config = config;
            _random = new DeterministicEmbodimentRandom(unchecked((uint)(seed ^ 0xC05F33C7)));
        }

        public CoSpeechPerformanceReading Current => _current;

        public void NotifyGestureCue(GestureCueKind kind, float confidence = 1f)
        {
            if (kind == GestureCueKind.None) return;
            _pendingSemanticKind = kind;
            _pendingConfidence = Mathf.Clamp01(confidence);
            _qualityTier = CoSpeechQualityTier.Transcript;
        }

        /// <param name="phraseActive">
        ///     Whether the character's speech pulses say a phrase is under way (from an onset until the
        ///     next release). Splits Speaking into the Speaking and Gap phases.
        /// </param>
        public void Tick(
            DialogueState state,
            float speechEnergy,
            bool phraseActive,
            float deltaTime,
            bool hasWorldTarget,
            Vector3 worldTarget)
        {
            float dt = Mathf.Max(0f, deltaTime);
            float energy = Mathf.Clamp01(speechEnergy);
            bool speaking = state == DialogueState.Speaking;

            if (speaking && !_wasSpeaking)
            {
                _generation++;
                _speakingElapsed = 0f;
            }
            else if (!speaking && _wasSpeaking)
            {
                _generation++;
                _pendingSemanticKind = GestureCueKind.None;
                _pendingConfidence = 0f;
            }

            _wasSpeaking = speaking;
            if (_accentCooldown > 0f) _accentCooldown = Mathf.Max(0f, _accentCooldown - dt);

            CoSpeechPhrasePhase phase;
            if (state == DialogueState.Interrupted)
            {
                phase = CoSpeechPhrasePhase.Interrupted;
                _pendingSemanticKind = GestureCueKind.None;
                _generation++;
            }
            else if (!speaking)
            {
                phase = _speakingElapsed > 0f ? CoSpeechPhrasePhase.Releasing : CoSpeechPhrasePhase.None;
            }
            else
            {
                _speakingElapsed += dt;
                phase = _speakingElapsed < _config.CoSpeechPreparationSeconds
                    ? CoSpeechPhrasePhase.Preparing
                    : phraseActive ? CoSpeechPhrasePhase.Speaking : CoSpeechPhrasePhase.Gap;

                if (_accentCooldown <= 0f && _pendingSemanticKind != GestureCueKind.None)
                {
                    // A pending semantic cue is something the character demonstrably meant — it
                    // was either classified from its own final spoken line or handed over by the
                    // referential-gesture director because the animation set authors no clip for
                    // it. Publishing it lets any registered peer performer (today: Convai Body
                    // Language's procedural arm solver) do it instead.
                    PublishGesture(
                        _pendingSemanticKind,
                        Mathf.Lerp(0.65f, 1f, energy),
                        _pendingConfidence,
                        hasWorldTarget,
                        worldTarget);
                    _pendingSemanticKind = GestureCueKind.None;
                }
            }

            CoSpeechGestureRequest gesture = _current.Gesture;
            float phraseProgress = speaking ? Mathf.Repeat(_speakingElapsed / 2.4f, 1f) : 0f;
            _current = new CoSpeechPerformanceReading(
                _generation,
                speaking,
                energy,
                phraseProgress,
                phase,
                _qualityTier,
                in gesture);
        }

        public void Reset()
        {
            _generation++;
            _pendingSemanticKind = GestureCueKind.None;
            _pendingConfidence = 0f;
            _gestureSequence = 0;
            _wasSpeaking = false;
            _speakingElapsed = 0f;
            _accentCooldown = 0f;
            _qualityTier = CoSpeechQualityTier.EnergyOnly;
            _current = CoSpeechPerformanceReading.None;
        }

        private void PublishGesture(
            GestureCueKind kind,
            float intensity,
            float confidence,
            bool hasWorldTarget,
            Vector3 worldTarget)
        {
            _gestureSequence++;
            CoSpeechHandedness handedness = ResolveHandedness(kind);
            var request = new CoSpeechGestureRequest(
                _gestureSequence,
                kind,
                intensity,
                confidence,
                _config.CoSpeechPreparationSeconds,
                _config.CoSpeechStrokeSeconds,
                kind == GestureCueKind.IndicateObject ? _config.CoSpeechReferentialHoldSeconds : 0.08f,
                _config.CoSpeechRetractionSeconds,
                handedness,
                hasWorldTarget && kind == GestureCueKind.IndicateObject,
                worldTarget);
            _current = new CoSpeechPerformanceReading(
                _generation, true, _current.SpeechEnergy, 0f, CoSpeechPhrasePhase.Speaking,
                confidence > 0.8f ? CoSpeechQualityTier.Transcript : CoSpeechQualityTier.EnergyOnly,
                in request);
            _accentCooldown = _config.CoSpeechAccentRefractorySeconds;
        }

        private CoSpeechHandedness ResolveHandedness(GestureCueKind kind)
        {
            if (kind is GestureCueKind.Uncertain or GestureCueKind.Negative)
                return CoSpeechHandedness.Bilateral;
            return _random.Value < 0.5f ? CoSpeechHandedness.Left : CoSpeechHandedness.Right;
        }
    }
}
