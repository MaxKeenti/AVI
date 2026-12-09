using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Core.Behaviors;
using Convai.Modules.BodyLanguage.Core.Diagnostics;
using Convai.Modules.BodyLanguage.Core.Gestures;
using Convai.Modules.BodyLanguage.Core.Policy;
using Convai.Modules.BodyLanguage.Core.Pose;
using Convai.Modules.BodyLanguage.Data;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.ProceduralPose;
using Convai.Runtime.Embodiment.Speech;
using UnityEngine;

namespace Convai.Modules.BodyLanguage.Core
{
    /// <summary>
    /// Owns body-language decisions and pose channels. Cognition pauses only for the
    /// controller to provision speech sources; Solve reads the restored animated pose.
    /// No method writes a bone. All frame values are structs and all random streams persist.
    /// </summary>
    internal sealed class BodyLanguageFramePipeline
    {

        private readonly BodyLanguagePolicyEngine _policy = new();
        private readonly PostureSolver _postureSolver = new();
        private readonly BreathSolver _breathSolver = new();
        private readonly AnimatedBreathMotionEstimator _breathMotionEstimator = new();
        private readonly PostureDirector _postureDirector = new();
        private readonly BreathingDirector _breathingDirector = new();
        private readonly EmotionBodyModulator _emotionModulator = new();
        private readonly ReactionDirector _reactionDirector = new();
        private readonly HeadGestureDirector _headGestureDirector = new();
        private readonly GestureChannel _headGestureChannel = new();
        private readonly GesticulationDirector _gesticulationDirector = new();
        private readonly FidgetDirector _fidgetDirector = new();
        private readonly ListeningPostureDirector _listeningPostureDirector = new();
        private readonly StanceDirector _stanceDirector = new();
        private readonly PosturalSwayDirector _swayDirector = new();
        private readonly MacroCycleDirector _macroCycleDirector = new();
        private int _lastCoSpeechGestureSequence;
        private int _scriptedArmGestureSequence;
        private bool _armGestureIsScripted;
        private ISpeechPulseSource _configuredPulseSource;
        private bool _pulseConfigPending;
        private readonly List<HeadGestureHandle> _headGestureHandles = new(2);
        private BodyLanguageReading _currentReading = BodyLanguageReading.None;
        private ModuleTrace _trace;
        private DialogueState _lastState;
        private bool _hasLastState;
        private bool _headGestureFallbackLogged;
        private bool _headGestureFallbackActiveThisFrame;
        private bool _legCompensationActiveThisFrame;
        private GestureSuppression _lastLoggedSuppression = GestureSuppression.None;
        private bool _hasLoggedSuppression;
        private float _anticipatoryInhaleAt = float.NegativeInfinity;
        private float _arousalLevel = 0.5f;
        private float _masterWeight;
        private float _postureSuppressionWeight = 1f;
        private float? _expressivenessOverride;
        private float _effectiveExpressiveness = 0.5f;
        private float _amplitudeGain = 1f;
        private float _frequencyGain = 1f;
        private float _richnessGain = 1f;
        private float _posturePulseValue;
        private float _lateralShiftValue;
        private float _occupancySmoothed;
        private float _handMicroWeight;
        private float _firehoseTimer;
        private const float HandMicroWeightSlewPerSecond = 2f;
        private const float ThinkingAsymmetryBias = 0.2f;
        private const float OpennessSustainFloor = 0.85f;
        private const float TensionSustainFloor = 0.80f;
        private const float LeanSustainFloor = 0.75f;
        private const float InterruptedFreezeSeconds = 0.3f;
        private const float ReactingInhaleIntensity = 0.6f;
        private const float FirehoseIntervalSeconds = 0.1f;
        private const float LegFreePelvisOffsetCapCentimeters = 1.2f;
        private const float AnticipatoryInhaleSuppressionWindowSeconds = 1.5f;

        private readonly ProceduralArmGestureSolver _coSpeechArmSolver;
        private DialogueState _frameState;

        public BodyLanguageFramePipeline(ProceduralArmGestureSolver armSolver)
        {
            _coSpeechArmSolver = armSolver;
            _headGestureChannel.BindDirector(_headGestureDirector);
        }

        public IHeadGestureChannel HeadGestureChannel => _headGestureChannel;
        public int HeadGestureConsumerCount => _headGestureChannel.ConsumerCount;
        public BreathEventKind ActiveBreathEvent => _breathingDirector.ActiveEvent;
        public BodyLanguageReading Current => _currentReading;
        public float MasterWeight => _masterWeight;
        public float Expressiveness
        {
            get => _effectiveExpressiveness;
            set => _expressivenessOverride = Mathf.Clamp01(value);
        }

        public void Initialize(in BodyLanguageSeeds seeds, ModuleTrace trace)
        {
            _trace = trace;
            _breathSolver.Seed(seeds.Breath);
            _gesticulationDirector.Seed(seeds.Gesticulation);
            _fidgetDirector.Seed(seeds.Fidget);
            _listeningPostureDirector.Seed(seeds.Listening);
            _stanceDirector.Seed(seeds.Stance);
            _swayDirector.Seed(seeds.Sway);
            _macroCycleDirector.Seed(seeds.MacroCycle);
            _pulseConfigPending = true;
            _masterWeight = 0f;
        }

        public void ProfileApplied(bool runtimeInitialized)
        {
            _expressivenessOverride = null;
            if (runtimeInitialized) _pulseConfigPending = true;
        }

        public bool RequestHeadGesture(HeadGestureKind kind, float intensity, out int requestId) =>
            _headGestureDirector.TryRequest(kind, intensity, out requestId);
        public void Track(HeadGestureHandle handle) => _headGestureHandles.Add(handle);
        public void NotifyUserPause() => _listeningPostureDirector.NotifyUserPause();
        public void NotifyAnticipatoryInhale(float time)
        {
            _breathingDirector.TriggerEvent(BreathEventKind.InhaleBeforeSpeaking);
            _anticipatoryInhaleAt = time;
        }

        public void CompleteAllScriptedHandles()
        {
            for (int i = _headGestureHandles.Count - 1; i >= 0; i--)
            {
                HeadGestureHandle handle = _headGestureHandles[i];
                _headGestureDirector.CancelRequest(handle.RequestId);
                handle.MarkCompleted();
            }
            _headGestureHandles.Clear();
        }

        public void ReleaseHeadGestureHandle(HeadGestureHandle handle)
        {
            if (handle == null) return;
            handle.MarkCompleted();
            _headGestureHandles.Remove(handle);
        }

        private void ProcessHeadGestureHandles()
        {
            for (int i = _headGestureHandles.Count - 1; i >= 0; i--)
            {
                HeadGestureHandle handle = _headGestureHandles[i];
                if (!_headGestureDirector.HasRequestEnded(handle.RequestId)) continue;

                handle.MarkCompleted();
                _headGestureHandles.RemoveAt(i);
            }
        }

        private void UpdateExpressivenessGains(ConvaiBodyLanguageProfile profile)
        {
            _effectiveExpressiveness = Mathf.Clamp01(_expressivenessOverride ?? profile.ResolveExpressiveness());
            _amplitudeGain = ExpressivenessCurves.AmplitudeGain(_effectiveExpressiveness);
            _frequencyGain = ExpressivenessCurves.FrequencyGain(_effectiveExpressiveness);
            _richnessGain = ExpressivenessCurves.RichnessGain(_effectiveExpressiveness);
        }

        private CoSpeechGestureRequest BuildScriptedArmGesture(in GestureCue cue, int sequence)
        {
            float seconds = cue.Kind switch
            {
                GestureCueKind.Greeting => 1.35f,
                GestureCueKind.HandToChest => 1.45f,
                GestureCueKind.PalmToPlayer => 1.2f,
                GestureCueKind.IndicateObject => 1.1f,
                GestureCueKind.Uncertain => 1.25f,
                _ => 0.82f
            };
            CoSpeechHandedness handedness = cue.Kind is GestureCueKind.Uncertain or GestureCueKind.Negative or GestureCueKind.Emphatic
                ? CoSpeechHandedness.Bilateral
                : sequence % 2 == 0 ? CoSpeechHandedness.Left : CoSpeechHandedness.Right;
            return new CoSpeechGestureRequest(
                sequence, cue.Kind, cue.Intensity * _emotionModulator.GestureIntensityScale, 1f,
                seconds * 0.28f, seconds * 0.17f, seconds * 0.17f, seconds * 0.38f, handedness);
        }

        private static float ScaleByGain(float baseValue, float gain) => gain == 1f ? baseValue : baseValue * gain;

        /// <summary>
        ///     Divides <paramref name="intervalSeconds" /> by <paramref name="frequencyGain" /> — a
        ///     higher gain yields a shorter, more frequent interval. Same ==1 fast path as
        ///     <see cref="ScaleByGain" />.
        /// </summary>
        private static float DivideByGain(float intervalSeconds, float frequencyGain) =>
            frequencyGain == 1f ? intervalSeconds : intervalSeconds / frequencyGain;

        private static bool IsArmRegionFree(in MotionRegionWeights regions, CoSpeechHandedness handedness) => handedness switch
        {
            CoSpeechHandedness.Left => regions.LeftArm > 0f,
            CoSpeechHandedness.Right => regions.RightArm > 0f,
            CoSpeechHandedness.Bilateral => regions.LeftArm > 0f && regions.RightArm > 0f,
            _ => regions.Arms > 0f
        };

        private static float StateDuckWeight(DialogueState state) => state switch
        {
            DialogueState.Idle => 1f,
            DialogueState.Attending => 1f,
            DialogueState.Listening => 1f,
            DialogueState.Thinking => 0.5f,
            DialogueState.Settling => 0.5f,
            DialogueState.Speaking => 0f,
            DialogueState.Reacting => 0f,
            DialogueState.Interrupted => 0f,
            _ => 1f
        };

        /// <summary>
        ///     The suppression consumed by the duck logic: the budget's
        ///     <see cref="IConversationalMotionBudget.HardSuppression" />. Upper-body talk alone is
        ///     covered by the budget's occupancy instead. No budget (no Body Animation) means none.
        /// </summary>
        private static GestureSuppression ResolveSuppression(IConversationalMotionBudget budget) =>
            budget?.HardSuppression ?? GestureSuppression.None;

        /// <summary>
        ///     Idle hand-micro's per-state weight multiplier: fully alive while
        ///     Idle/Listening/Thinking; a small residual (0.35) while Speaking so authored talk
        ///     clips own the hands mostly, with just enough life left in the pauses; silent
        ///     everywhere else (Reacting/Interrupted/Settling/Attending — busy or transitional).
        /// </summary>
        private static float StateHandMicroWeight(DialogueState state) => state switch
        {
            DialogueState.Idle => 1f,
            DialogueState.Listening => 1f,
            DialogueState.Thinking => 1f,
            DialogueState.Speaking => 0.35f,
            _ => 0f
        };

        private void HandleStateEntry(DialogueState state, ConvaiBodyLanguageProfile profile, float time)
        {
            switch (state)
            {
                case DialogueState.Interrupted:
                    _policy.BeginHold(InterruptedFreezeSeconds);
                    _gesticulationDirector.ClearPosturePulse();
                    _posturePulseValue = 0f;
                    if (profile.EnableCatchBreath)
                        _breathingDirector.TriggerEvent(BreathEventKind.CatchBreath);
                    break;
                case DialogueState.Reacting:
                    if (profile.EnableCatchBreath)
                        _breathingDirector.TriggerEvent(BreathEventKind.CatchBreath, ReactingInhaleIntensity);
                    _reactionDirector.TryTrigger(ReactionKind.SurpriseFlinch, 0.5f, bypassRefractory: false);
                    break;
                case DialogueState.Settling:
                    if (profile.EnableSigh)
                        _breathingDirector.TriggerEvent(BreathEventKind.Sigh);
                    break;
                case DialogueState.Speaking:
                    bool alreadyDrewAnticipatoryBreath =
                        (time - _anticipatoryInhaleAt) < AnticipatoryInhaleSuppressionWindowSeconds;
                    if (profile.EnableInhaleBeforeSpeaking && !alreadyDrewAnticipatoryBreath)
                        _breathingDirector.TriggerEvent(BreathEventKind.InhaleBeforeSpeaking);
                    break;
            }
        }

        public void TriggerReaction(ConvaiBodyLanguageProfile profile, ReactionKind kind, float intensity)
        {

            switch (kind)
            {
                case ReactionKind.CatchBreath:
                    if (profile.EnableCatchBreath)
                        _breathingDirector.TriggerEvent(BreathEventKind.CatchBreath, intensity);
                    break;
                case ReactionKind.Sigh:
                    if (profile.EnableSigh)
                        _breathingDirector.TriggerEvent(BreathEventKind.Sigh, intensity);
                    break;
                default:
                    if (profile.EnableReactions)
                        _reactionDirector.TryTrigger(kind, intensity, bypassRefractory: true);
                    break;
            }
        }

        public void BeginCognition(in BodyLanguageCognitionFrame frame)
        {
            ConvaiBodyLanguageProfile profile = frame.Profile;
            float deltaTime = frame.DeltaTime;
            // Expressiveness dial: resolved once per tick, before any director
            // runs, so every amplitude/interval/optional-behavior feed below reads this SAME
            // tick's gains.
            UpdateExpressivenessGains(profile);

            DialogueState state = _frameState = frame.Sources.State;

            // Arm on-entry beats for a genuine state transition BEFORE the policy and directors
            // tick this frame: the Interrupted freeze must hold this very frame's pre-interrupt
            // posture, and a breath event should start advancing in this frame's breath tick.
            // _lastState is updated (with the trace) at the end of the tick, so this compares
            // against the previous frame's state.
            if (_hasLastState && state != _lastState)
                HandleStateEntry(state, profile, frame.Time);

            BodyLanguageStatePolicy statePolicy = profile.GetPolicy(state);
            _policy.Tick(in statePolicy, profile.PolicyTransitionSeconds, deltaTime);

            EmotionStateFrame emotion = frame.Sources.Emotion;
            _emotionModulator.Tick(profile, in emotion);
            // Physiological coherence: captured once here, right
            // after the modulator ticks, so both the fidget-gap feed later in THIS tick and the
            // sway amplitude in LateUpdate read the same tick's arousal. Breath rate is already
            // emotion-scaled via BreathRateScale inside BreathingDirector.Tick below — arousal is
            // NOT double-applied there.
            _arousalLevel = _emotionModulator.Arousal01;
            // Reactions: reads the SAME frame the modulator just blended
            // from, so an autonomous flinch/bounce spike detection sees this tick's fresh scores.
            _reactionDirector.Tick(in emotion, deltaTime);

            BodyLanguageStatePolicy smoothed = _policy.Current;
            _postureDirector.Tick(in smoothed, _emotionModulator, profile.PostureTargetSlewSeconds, deltaTime);

        }

        public void CompleteCognition(in BodyLanguageCognitionFrame frame)
        {
            ConvaiBodyLanguageProfile profile = frame.Profile;
            float deltaTime = frame.DeltaTime;
            DialogueState state = _frameState;
            BodyLanguageStatePolicy smoothed = _policy.Current;
            ISpeechEnergyProvider speechEnergyProvider = frame.SpeechEnergy;
            ISpeechPulseSource speechPulseSource = frame.SpeechPulse;
            if (speechPulseSource != null && (_pulseConfigPending || speechPulseSource != _configuredPulseSource))
            {
                speechPulseSource.Configure(profile.BuildSignalConfig());
                _configuredPulseSource = speechPulseSource;
                _pulseConfigPending = false;
            }
            bool hasSpeechEnergyProvider = speechEnergyProvider != null && speechEnergyProvider.IsAvailable;
            float energy = hasSpeechEnergyProvider ? speechEnergyProvider.Current : 0f;

            // Idle macro-cycle depth scale: reads whatever value the macro-cycle
            // director currently holds — this tick's own _macroCycleDirector.Tick call happens
            // later below (right after the sway director), so this is last tick's settled value.
            // An accepted, imperceptible one-tick defer at this director's multi-minute timescale
            // (same idiom as the speech-gap-inhale arm-this-tick/apply-next-tick defer above).
            float macroDepthScale = 1f + 0.12f * _macroCycleDirector.Energy01;
            // Exertion → breath: folds locomotion effort from the optional
            // IExertionSource (Body Animation) into the breathing rate/depth multipliers. No
            // source registered (module absent, or the producer's PublishExertion is off)
            // degrades to exactly today's behavior — both multipliers stay at the identity 1.
            float exertion01 = Mathf.Clamp01(frame.Sources.Exertion?.Exertion01 ?? 0f);
            float exertionRateMultiplier = 1f + profile.ExertionRateBoost * exertion01;
            float exertionDepthMultiplier = 1f + profile.ExertionDepthBoost * exertion01;
            _breathingDirector.Tick(
                in smoothed, _emotionModulator, profile.PostureTargetSlewSeconds, deltaTime,
                energy, state == DialogueState.Speaking, macroDepthScale,
                exertionRateMultiplier, exertionDepthMultiplier);
            _headGestureDirector.Tick(
                deltaTime,
                profile.HeadGestureNodMaxPitchDegrees,
                profile.HeadGestureShakeMaxYawDegrees,
                profile.HeadGestureTiltMaxRollDegrees,
                profile.HeadGestureRefractorySeconds,
                profile.HeadGestureRefractoryVarianceSeconds);
            if (_headGestureHandles.Count > 0)
                ProcessHeadGestureHandles();

            IConversationalMotionBudget budget = frame.Sources.MotionBudget;
            GestureSuppression suppression = ResolveSuppression(budget);
            // Standing report, not a one-shot event (interface contract): re-reported every
            // cognition tick; a neutral disable-time report lives in OnDisable.
            budget?.ReportConversationalIntensity(_emotionModulator.GestureIntensityScale);

            SpeechPulse pulse = speechPulseSource.PulseThisFrame();

            _gesticulationDirector.Tick(
                state,
                smoothed.GesticulationEnabled,
                smoothed.GesticulationIntensity,
                in pulse,
                hasSpeechEnergyProvider,
                suppression,
                _emotionModulator.GestureIntensityScale,
                _emotionModulator.GestureRateScale,
                deltaTime,
                DivideByGain(profile.BeatMinIntervalSeconds, _frequencyGain),
                DivideByGain(profile.BeatIntervalVarianceSeconds, _frequencyGain),
                ScaleByGain(profile.BeatHeadIntensity, _amplitudeGain),
                ScaleByGain(profile.PosturePulseAmplitude, _amplitudeGain),
                profile.PosturePulseAttackSeconds,
                profile.PosturePulseDecaySeconds,
                profile.EnergyToIntensityGain,
                DivideByGain(profile.StatisticalCadenceIntervalSeconds, _frequencyGain),
                DivideByGain(profile.StatisticalCadenceVarianceSeconds, _frequencyGain),
                profile.UpperBodySuppressionPostureWeight,
                _trace);

            if (_gesticulationDirector.WantsHeadBeat)
                _headGestureDirector.TryRequestBeat(HeadGestureKind.Nod, _gesticulationDirector.HeadBeatIntensity);
            // Phrase-end nod: a distinct request from the ordinary beat above —
            // both go through the same fire-now-or-drop TryRequestBeat slot, so at most one of
            // the two actually starts a program this tick (whichever the director set first is
            // irrelevant; only one of WantsHeadBeat/WantsPhraseEndNod is ever true per tick, since
            // GesticulationDirector.Tick returns immediately after arming either one).
            if (_gesticulationDirector.WantsPhraseEndNod)
                _headGestureDirector.TryRequestBeat(
                    HeadGestureKind.Nod, _gesticulationDirector.PhraseEndNodIntensity, GesticulationDirector.PhraseEndNodDurationSeconds);

            _posturePulseValue = _gesticulationDirector.PosturePulseValue;

            // Speech-coupled breathing: a confident Release pulse (a phrase
            // gap) while Speaking arms a gentle top-up inhale — breath already escapes gesture
            // suppression (see the breath-input carve-out below), so this is the cheapest way to
            // make the body read as breathing DURING speech, not just between utterances. Placed
            // here (after the gesticulation director's own Tick, above) rather than immediately
            // after `pulse` is computed so `IsStatisticalCadenceActive` is this SAME tick's fresh
            // value, not last tick's — no existing line is reordered to get this. This tick's
            // `BreathingDirector.Tick()` already ran earlier (right after `_postureDirector.Tick`,
            // before `pulse` existed), so arming the event now still only takes visible effect
            // starting next tick's envelope advance — a one-tick defer that is unavoidable
            // wherever within this tick the call is placed, and imperceptible for a breath cue.
            // SpeechPulse
            // is a struct (allocation-free); BreathingDirector owns all anti-pumping (refractory,
            // confidence floor, envelope lockout, conservative fallback mode).
            if (state == DialogueState.Speaking)
                _breathingDirector.TryTriggerSpeechGapInhale(
                    pulse.Kind, pulse.Strength, _gesticulationDirector.IsStatisticalCadenceActive);

            // Gaze-aversion gate: read-only consume of the Gaze module's
            // reading — a missing/absent Gaze source degrades to "never averting" (tilt-holds
            // still schedule normally), never a throw. Covers both Listening's own tilt-hold and
            // a Thinking look-away that bleeds into a later Listening beat.
            bool gazeIsAverting = (frame.Sources.Gaze?.Current ?? GazeReading.None).IsAverting;

            _listeningPostureDirector.Tick(
                state,
                smoothed.ListeningPostureEnabled,
                smoothed.ListeningLeanIn,
                gazeIsAverting,
                deltaTime,
                DivideByGain(profile.ListeningTiltCadenceSeconds, _frequencyGain),
                ScaleByGain(profile.ListeningTiltIntensity, _amplitudeGain));

            if (_listeningPostureDirector.WantsTiltHold && !gazeIsAverting)
                _headGestureDirector.TryRequest(HeadGestureKind.Tilt, _listeningPostureDirector.TiltHoldIntensity);

            // Idle macro-cycle fidget cadence: same one-tick-defer accepted
            // above for breath — higher macro energy makes fidgets slightly busier (a shorter
            // gap between cycles). Composes with the arousal-driven gap scale:
            // 1.15 - 0.3*arousal — at neutral arousal (0.5) this is exactly 1, so a character
            // with no active emotion is left entirely unscaled.
            float macroFidgetGapScale = 1f - 0.15f * _macroCycleDirector.Energy01;
            float arousalFidgetGapScale = 1.15f - 0.3f * _arousalLevel;
            _fidgetDirector.Tick(
                state,
                smoothed.FidgetsEnabled,
                smoothed.FidgetRate,
                suppression,
                _listeningPostureDirector.StillnessFactor,
                deltaTime,
                DivideByGain(profile.FidgetGapSeconds, _frequencyGain) * macroFidgetGapScale * arousalFidgetGapScale,
                profile.FidgetEaseSeconds,
                profile.FidgetHoldSeconds);

            // Stance: the periodic pelvis weight-shift/yaw schedule.
            _stanceDirector.Tick(
                state,
                profile.EnableWeightShifts,
                suppression,
                DivideByGain(profile.WeightShiftIntervalSeconds, _frequencyGain),
                DivideByGain(profile.WeightShiftIntervalVarianceSeconds, _frequencyGain),
                profile.WeightShiftTransferSeconds,
                deltaTime,
                _richnessGain);

            // Postural sway: this director is the sole consumer of the smoothed policy's
            // per-state AmbientDrift knob.
            _swayDirector.Tick(profile.EnableAmbientSway, smoothed.AmbientDrift, deltaTime);

            // Idle macro-cycle (idle presence): ticked right after sway so this
            // frame's fresh Energy01 is available to the sway amplitude consumer in LateUpdate
            // below (breath/fidget above already consumed the PREVIOUS tick's value — see their
            // own comments for why that one-tick defer is unavoidable and imperceptible here).
            _macroCycleDirector.Tick(profile.EnableIdleMacroCycles, deltaTime);

            // Thinking asymmetry ("Thinking has a body"): a small static bias
            // composes additively with the fidget program's own weight-shift so a thinking pose
            // reads as subtly asymmetric even between fidget cycles, not just during them.
            float thinkingAsymmetry = state == DialogueState.Thinking ? ThinkingAsymmetryBias : 0f;
            _lateralShiftValue = Mathf.Clamp(_fidgetDirector.WeightShiftValue + thinkingAsymmetry, -1f, 1f);

            // Suppression drives TWO weights: the shared master weight — FullBody
            // fades posture AND breath fully out (the active full-body motion owns the
            // skeleton), anything else ramps to 1, fully active while the rig is usable — and a
            // posture-only factor that follows the talk overlay's occupancy, where the rule is
            // "posture at reduced weight, BREATH STAYS":
            // the factor multiplies only the posture solve's weight in LateUpdate, never the
            // breath solve's. Both ramp through the SAME PostureFadeSeconds knob already used
            // for enable/disable fades — never a second fade constant, never a snap between
            // suppression levels.
            float fadeStep = profile.PostureFadeSeconds > 0f ? deltaTime / profile.PostureFadeSeconds : 1f;
            MotionRegionWeights regions = MotionRegionArbitrator.Resolve(
                suppression, budget?.UpperBodyOccupancy01 ?? 0f, profile.UpperBodySuppressionPostureWeight);
            _masterWeight = Mathf.MoveTowards(_masterWeight, regions.Master, fadeStep);

            // Continuous posture duck: a target proportional to the talk overlay's live
            // occupancy — posture reduces smoothly as the overlay swells and recovers in its
            // speech-pause dips. No budget (no Body Animation) ⇒ occupancy 0, full posture.
            _postureSuppressionWeight = Mathf.MoveTowards(_postureSuppressionWeight, regions.Posture, fadeStep);

            // Hand-micro's occupancy gate — same fade step as the posture duck
            // above so both settle on the same cadence.
            _occupancySmoothed = Mathf.MoveTowards(_occupancySmoothed, 1f - regions.HandMicro, fadeStep);

            CoSpeechPerformanceReading coSpeech = frame.Sources.CoSpeech?.Current ?? CoSpeechPerformanceReading.None;
            if (!_armGestureIsScripted && coSpeech.PhrasePhase is CoSpeechPhrasePhase.Interrupted or
                CoSpeechPhrasePhase.Releasing or CoSpeechPhrasePhase.None)
                _coSpeechArmSolver.Cancel();
            if (coSpeech.HasGesture && coSpeech.GestureSequence != _lastCoSpeechGestureSequence)
            {
                _lastCoSpeechGestureSequence = coSpeech.GestureSequence;
                CoSpeechGestureRequest gesture = coSpeech.Gesture;
                if (IsArmRegionFree(in regions, gesture.Handedness) && profile.EnableProceduralGestureFallback &&
                    _coSpeechArmSolver.TryStart(in gesture))
                    _armGestureIsScripted = false;
            }

            if (!_hasLoggedSuppression || suppression != _lastLoggedSuppression)
            {
                if (_hasLoggedSuppression && _trace != null && _trace.IsEnabled(TraceVerbosity.State))
                    _trace.State($"Gesture suppression {_lastLoggedSuppression} → {suppression}.");
                _lastLoggedSuppression = suppression;
                _hasLoggedSuppression = true;
            }

            if (!_hasLastState || state != _lastState)
            {
                if (_hasLastState && _trace != null && _trace.IsEnabled(TraceVerbosity.State))
                    _trace.State($"Dialogue state {_lastState} → {state} — policy re-targeted.");
                _lastState = state;
                _hasLastState = true;
            }
                }

        public bool TryEmitGestureCue(in GestureCue cue, in BodyLanguageCognitionFrame frame)
        {
            ConvaiBodyLanguageProfile profile = frame.Profile;
            IConversationalGesturePerformer performer = frame.GesturePerformer;
            IConversationalMotionBudget budget = frame.Sources.MotionBudget;
            GestureSuppression suppression = ResolveSuppression(budget);

            bool accepted = _gesticulationDirector.TryEmitCue(
                in cue, performer, suppression,
                _emotionModulator.GestureIntensityScale,
                profile.SemanticCueRefractorySeconds,
                ScaleByGain(profile.BeatHeadIntensity, _amplitudeGain),
                ScaleByGain(profile.PosturePulseAmplitude, _amplitudeGain),
                _trace);

            if (_gesticulationDirector.WantsHeadBeat)
                _headGestureDirector.TryRequestBeat(HeadGestureKind.Nod, _gesticulationDirector.HeadBeatIntensity);
            _posturePulseValue = _gesticulationDirector.PosturePulseValue;

            MotionRegionWeights cueRegions = MotionRegionArbitrator.Resolve(
                suppression, budget?.UpperBodyOccupancy01 ?? 0f, profile.UpperBodySuppressionPostureWeight);
            if (!accepted && _gesticulationDirector.ProceduralFallbackRequested &&
                profile.EnableProceduralGestureFallback)
            {
                CoSpeechGestureRequest gesture = BuildScriptedArmGesture(
                    in cue, Mathf.Max(_scriptedArmGestureSequence, _lastCoSpeechGestureSequence) + 1);
                if (IsArmRegionFree(in cueRegions, gesture.Handedness) && _coSpeechArmSolver.TryStart(in gesture))
                {
                    _scriptedArmGestureSequence = gesture.Sequence;
                    _armGestureIsScripted = true;
                }
            }

            return accepted;
        }

        public BodyLanguagePose Solve(in BodyLanguagePoseFrame frame)
        {
            ConvaiBodyLanguageProfile profile = frame.Profile;
            float deltaTime = frame.DeltaTime;
            var pose = new BodyLanguagePose { WeightShiftsEnabled = profile.EnableWeightShifts };
            // Adaptive-layering estimate: reads this frame's
            // just-restored animated/static base pose off the compositor — a talking/reacting
            // body (or a masterWeight-suppressed one) is excluded via StateDuckWeight/the
            // suppression carve-out below so it never pollutes the estimate.
            float breathDuckWeight = StateDuckWeight(_lastState) * (_postureSuppressionWeight < 1f ? 0f : 1f);
            _breathMotionEstimator.Tick(
                frame.AnimatedTorsoLocalRotation, frame.HasAnimatedPoseSample,
                breathDuckWeight, deltaTime);

            // Sustained posture silhouette gets HALF-STRENGTH amplitude coupling:
            // a Subtle character still holds its openness/lean/tension "shape" — only the
            // TRANSIENT motion (posture pulses, listening lean-in, lateral weight-shift, all
            // folded in below) gets the full gain.
            float sustainedAmplitudeGain = Mathf.Lerp(1f, _amplitudeGain, 0.5f);

            var postureInput = new PostureSolveInput
            {
                DeltaTime = deltaTime,
                // Sustained/transient posture-source separation: openness and tension
                // are 100% sustained (state-policy + emotion bias, from PostureDirector) — the
                // solver floors their effective weight under suppression instead of ducking them
                // to zero with the transient channels.
                OpennessTarget = _postureDirector.OpennessTarget,
                // Lean is split at the source: the sustained state+emotion bias survives
                // suppression at LeanSustainFloor, while the posture-pulse envelope (Gesticulation)
                // and the listening lean-in bias are fully
                // transient and ducks with _postureSuppressionWeight like today. The solver
                // combines and clamps both together (double-lean guard) before scaling —
                // PostureSolver's own spring still smooths the combined target, so neither a beat
                // nor a listening engage/decay ever pops the posture (no separate bone writes, no
                // second guard).
                SustainedLeanTarget = _postureDirector.LeanTarget,
                TransientLeanTarget = _posturePulseValue + _listeningPostureDirector.LeanInBias,
                TensionTarget = _postureDirector.TensionTarget,
                // Lateral weight-shift (fidget program + Thinking asymmetry) is entirely
                // transient — it ducks fully under suppression, no sustain floor.
                LateralShiftTarget = _lateralShiftValue,
                // MasterWeight is fade/enable only (enable ramp, disable, FullBody suppression
                // fade) — it NEVER carries UpperBody suppression anymore; SuppressionWeight below
                // is the transient-only duck that the sustain floors exempt the sustained
                // channels from. This is the "posture at reduced weight, breath
                // stays" now further refined so posture's SUSTAINED silhouette also stays,
                // reduced only to its floor, while its TRANSIENT motion still ducks fully.
                MasterWeight = _masterWeight,
                SuppressionWeight = _postureSuppressionWeight,
                OpennessSustainFloor = OpennessSustainFloor,
                LeanSustainFloor = LeanSustainFloor,
                TensionSustainFloor = TensionSustainFloor,
                MaxOpennessDegrees = ScaleByGain(profile.MaxOpennessDegrees, sustainedAmplitudeGain),
                MaxLeanDegrees = ScaleByGain(profile.MaxLeanDegrees, sustainedAmplitudeGain),
                MaxTensionDegrees = ScaleByGain(profile.MaxTensionDegrees, sustainedAmplitudeGain),
                // Fidget/thinking weight-shift is transient MOTION, not sustained silhouette —
                // full amplitude gain, unlike the half-strength sustained channels above.
                MaxLateralShiftDegrees = ScaleByGain(profile.MaxLateralShiftDegrees, _amplitudeGain),
                SpringSharpness = profile.PostureSpringSharpness,
                MaxAngularSpeedDegreesPerSecond = profile.PostureMaxAngularSpeed
            };
            _postureSolver.Solve(in postureInput);

            // Adaptive layering: duck the procedural breath depth against a
            // baked idle-clip breathing estimate — off ⇒ the multiplier is exactly 1f, leaving
            // the director's own depth untouched.
            float breathDepth = _breathingDirector.Depth *
                (profile.EnableBreathAdaptiveLayering ? _breathMotionEstimator.DuckFactor : 1f);

            var breathInput = new BreathSolveInput
            {
                DeltaTime = deltaTime,
                // Breath RATE is NEVER scaled by expressiveness: it is physiology,
                // not performance.
                RateCpm = _breathingDirector.RateCpm,
                Depth = breathDepth,
                Irregularity = _breathingDirector.Irregularity,
                EventKind = _breathingDirector.ActiveEvent,
                MasterWeight = _masterWeight,
                // Breath chest/shoulder/lateral degrees all derive from these two max fields
                // (ChestLateralDegrees is a share of MaxChestExpansionDegrees) — gaining both here
                // propagates the amplitude gain to all three shaped outputs.
                MaxChestExpansionDegrees = ScaleByGain(profile.MaxBreathChestExpansionDegrees, _amplitudeGain),
                MaxShoulderLiftDegrees = ScaleByGain(profile.MaxBreathShoulderLiftDegrees, _amplitudeGain)
            };
            _breathSolver.Solve(in breathInput);

            // Stance: pelvis lateral offset + obliquity + yaw, spine counter-curve,
            // feet pinned by the compositor's own leg pass (TwoBoneLegSolver) when the leg chain
            // resolves and compensation is enabled. When compensation is unavailable the fed
            // offset is clamped to a small skinning-safe travel instead — the compositor applies
            // whatever it is given (single responsibility). Also requires
            // the leg chain NOT be near full extension this frame — a T-pose/straight-leg rig's
            // bend plane is numerically meaningless, so compensation is unavailable exactly as if
            // the chain had not resolved at all, capping the pelvis offset below and never
            // running the solver (the compositor enforces this same gate independently too — see
            // ProceduralPoseCompositor.ApplyPelvis).
            bool legCompensationActive = profile.EnableLegCompensation && frame.HasLegChain &&
                !frame.LegChainNearFullExtension;
            float pelvisOffsetCm = ScaleByGain(profile.MaxPelvisOffsetCentimeters, _amplitudeGain);
            if (!legCompensationActive) pelvisOffsetCm = Mathf.Min(pelvisOffsetCm, LegFreePelvisOffsetCapCentimeters);
            pose.LegCompensationEnabled = legCompensationActive;
            _legCompensationActiveThisFrame = legCompensationActive;

            float maxPelvisObliquityDegreesGained = ScaleByGain(profile.MaxPelvisObliquityDegrees, _amplitudeGain);

            if (profile.EnableWeightShifts)
            {
                // Stance pre-load (anticipation): obliquity leads the lateral
                // travel by the pre-load window, so the pelvis obliquity argument is fed from
                // PelvisObliquity01 (leading), not PelvisLateral01 (which the pelvis lateral
                // translation and yaw arguments still correctly use).
                pose.Pelvis = new Vector3(
                    _stanceDirector.PelvisLateral01 * pelvisOffsetCm * 0.01f * _masterWeight,
                    _stanceDirector.PelvisObliquity01 * maxPelvisObliquityDegreesGained * _masterWeight,
                    _stanceDirector.PelvisYaw01 * ScaleByGain(profile.MaxPelvisYawDegrees, _amplitudeGain) * _masterWeight);
            }

            // Sway + stance counter-curve fold into the one spine-chain call below.
            // Idle macro-cycle: this tick's FRESH Energy01 (the Cognition tick's
            // _macroCycleDirector.Tick call above already ran this frame, unlike breath/fidget's
            // one-tick-deferred reads) nudges sway amplitude ±15%. Composes with the arousal
            // coherence multiplier (0.85 + 0.3*arousal — exactly 1 at
            // neutral arousal) and the camera-distance LOD scale (exactly 1 when off/no camera),
            // so a character with neither active is left entirely unscaled.
            float maxSwayDegreesGained =
                ScaleByGain(profile.MaxSwayDegrees, _amplitudeGain) *
                (1f + 0.15f * _macroCycleDirector.Energy01) *
                (0.85f + 0.3f * _arousalLevel) *
                frame.CameraLodScale;
            float swaySagittal = profile.EnableAmbientSway
                ? _swayDirector.SwaySagittal01 * maxSwayDegreesGained * _masterWeight
                : 0f;
            float swayLateral = profile.EnableAmbientSway
                ? _swayDirector.SwayLateral01 * maxSwayDegreesGained * _masterWeight
                : 0f;
            float stanceCounterLateral = profile.EnableWeightShifts
                ? _stanceDirector.SpineCounterLateral01 * maxPelvisObliquityDegreesGained * 1.2f * _masterWeight
                : 0f;

            // Reactions: a startle flinch straightens the spine (negative
            // sagittal) and jumps the shoulders; an amused bounce adds a light positive chest
            // bounce. Routed through the compositor's BALLISTIC spine lane —
            // still the same one guarded write per bone, but filtered under the fast gestural
            // caps so the tonic lane's postural limits never blunt a flinch's attack. Only one
            // of Flinch/Bounce is ever non-zero at a time (ReactionDirector plays at most one
            // reaction), and both already scale by their own envelope's intensity; the master
            // weight is applied here since, unlike the posture and breath solvers, this
            // director has no MasterWeight input of its own.
            float reactionFlinchDegrees = profile.EnableReactions
                ? _reactionDirector.FlinchValue * ScaleByGain(profile.MaxFlinchDegrees, _amplitudeGain) * _masterWeight
                : 0f;
            float reactionBounceDegrees = profile.EnableReactions
                ? _reactionDirector.BounceValue * ScaleByGain(profile.MaxAmusementBounceDegrees, _amplitudeGain) * _masterWeight
                : 0f;

            // Tonic lane: slow postural motion (posture, breath, sway, stance counter-curve).
            pose.Spine = new Vector2(
                _breathSolver.ChestSagittalDegrees + swaySagittal,
                _postureSolver.SpineLateralDegrees + _breathSolver.ChestLateralDegrees + swayLateral + stanceCounterLateral);
            pose.Posture = new Vector2(_postureSolver.OpennessDegrees, _postureSolver.LeanDegrees);
            // Ballistic lane: reaction flinch/bounce transients.
            pose.BallisticSpine = new Vector2(-reactionFlinchDegrees + reactionBounceDegrees, 0f);
            pose.ShoulderLift = _breathSolver.ShoulderLiftDegrees;
            // Shrug: a one-shot procedural shoulder lift, additive to the breath
            // lift above — ballistic lane (fast gestural transient), summed with the tonic
            // breath lift by the compositor after filtering. Richness-gated TOO
            // ("richness gates repertoire") — at Subtle (richness 0) the shrug vanishes entirely.
            pose.ShoulderShrug = _gesticulationDirector.ShrugValue * ScaleByGain(profile.MaxShrugDegrees, _amplitudeGain) * _richnessGain * _masterWeight;
            // Startle shoulder jump: shoulders jump with the flinch, half its
            // spine amplitude — reactionFlinchDegrees already carries the master weight and gain.
            pose.ShoulderFlinch = reactionFlinchDegrees * 0.5f;
            pose.ShoulderTension = _postureSolver.ShoulderTensionDegrees;
            // Head stabilization against breath: counter-pitches the
            // head/neck against the breath's sagittal chest swing so the head reads level while
            // the ribcage moves. Not independently gained — it already tracks the (gained)
            // ChestSagittalDegrees it stabilizes against. Self-actuates ONLY when nothing has
            // registered on the head-gesture channel — mirrors SolveHeadGestureFallback's own
            // gate below ("applied by Gaze when present, by the compositor fallback
            // when not"). A registered consumer (Gaze) already counters animated head/torso
            // deviation — including breath — as part of its own head tracking; the compositor
            // must never double-write Head/Neck once a consumer owns them.
            // Gesture-ducked: a counter-pitch composed under an
            // active head gesture (e.g. a nod) reads as the stabilization fighting the gesture, so
            // it fades out to the extent a gesture is currently playing (full weight while no
            // gesture, none while one is at full weight). TryGetOffset is a pure read of the
            // director's current state — this peek never itself actuates anything.
            if (_headGestureChannel.ConsumerCount == 0)
            {
                pose.StabilizeHead = true;
                float gestureDuck = 1f;
                if (_headGestureChannel.TryGetOffset(out HeadGestureOffset gestureOffset))
                    gestureDuck = 1f - Mathf.Clamp01(gestureOffset.Weight);
                pose.BreathHeadStabilization = new Vector2(
                    _breathSolver.ChestSagittalDegrees, profile.BreathHeadStabilization * gestureDuck);
            }

            SolveHeadGestureFallback(frame.HasHeadChain, ref pose);

            // Idle hand/wrist micro-life: own independent guard, own weight gate
            // — state-scaled, master-weight-scaled, and ducked by the same occupancy the
            // continuous posture duck above uses, so authored talk gestures never fight it.
            // Richness-gated ("richness gates repertoire") — at Subtle (richness 0)
            // hand micro-life is fully absent; clamped to 0..1 since this is a gate/weight,
            // not an amplitude (its own degree
            // amplitude is gained separately below via MaxFingerCurlDegrees/MaxWristMicroDegrees).
            // Camera-distance LOD multiplies this weight target too —
            // HandMicroSolver.Tick re-clamps its own weight01 to 0..1, so the LOD's up-to-1.3×
            // far-camera boost never needs a second clamp here.
            float handMicroTarget = profile.EnableHandMicro
                ? _masterWeight * (1f - _occupancySmoothed) * StateHandMicroWeight(_lastState) * Mathf.Clamp01(_richnessGain) * frame.CameraLodScale
                : 0f;
            _handMicroWeight = Mathf.MoveTowards(
                _handMicroWeight, handMicroTarget, HandMicroWeightSlewPerSecond * deltaTime);

            pose.HandMicroWeight = _handMicroWeight;
            pose.MaxFingerCurlDegrees = ScaleByGain(profile.MaxFingerCurlDegrees, _amplitudeGain);
            pose.MaxWristMicroDegrees = ScaleByGain(profile.MaxWristMicroDegrees, _amplitudeGain);
            pose.ArmAmplitudeScale = profile.ProceduralGestureAmplitude * _amplitudeGain;
            return pose;
        }

        private void SolveHeadGestureFallback(bool hasHeadChain, ref BodyLanguagePose pose)
        {
            _headGestureFallbackActiveThisFrame = false;

            if (_headGestureChannel.ConsumerCount > 0 || !hasHeadChain)
            {
                _headGestureFallbackLogged = false;
                return;
            }

            if (!_headGestureChannel.TryGetOffset(out HeadGestureOffset offset) || offset.Weight <= 0f)
                return;

            _headGestureFallbackActiveThisFrame = true;
            pose.HasHeadGesture = true;

            if (!_headGestureFallbackLogged)
            {
                _headGestureFallbackLogged = true;
                if (_trace != null && _trace.IsEnabled(TraceVerbosity.State))
                    _trace.State("No head-gesture consumer — self-actuating conservatively.");
            }

            float weight = Mathf.Clamp01(offset.Weight) * Mathf.Clamp01(_masterWeight);
            float pitch = offset.PitchDegrees * weight;
            float yaw = offset.YawDegrees * weight;
            float roll = offset.RollDegrees * weight;

            if (Mathf.Abs(pitch) >= 1e-5f || Mathf.Abs(yaw) >= 1e-5f || Mathf.Abs(roll) >= 1e-5f)
                pose.HeadGesture = new Vector3(pitch, yaw, roll);

            // The neck lead is weighted exactly like the head offset above. It drives the neck
            // while it is non-zero; once it settles ahead of the head, the neck follows the head
            // offset for the remaining frames.
            float neckPitch = pitch;
            float neckYaw = yaw;
            float neckRoll = roll;
            if (_headGestureChannel.TryGetNeckLeadOffset(out HeadGestureOffset neckLead))
            {
                float neckWeight = Mathf.Clamp01(neckLead.Weight) * Mathf.Clamp01(_masterWeight);
                float leadPitch = neckLead.PitchDegrees * neckWeight;
                float leadYaw = neckLead.YawDegrees * neckWeight;
                float leadRoll = neckLead.RollDegrees * neckWeight;

                if (Mathf.Abs(leadPitch) >= 1e-5f || Mathf.Abs(leadYaw) >= 1e-5f || Mathf.Abs(leadRoll) >= 1e-5f)
                {
                    neckPitch = leadPitch;
                    neckYaw = leadYaw;
                    neckRoll = leadRoll;
                }
            }

            pose.NeckGesture = new Vector3(
                neckPitch * ProceduralPoseCompositor.NeckGestureShare,
                neckYaw * ProceduralPoseCompositor.NeckGestureShare,
                neckRoll * ProceduralPoseCompositor.NeckGestureShare);
        }

        public void CompletePose(GestureSuppression suppression, float deltaTime)
        {
            // BreathSolver.Phase is radians in [0, 2π); BodyLanguageReading documents breath
            // phase as normalized [0, 1) (Domain stays UnityEngine-Mathf-free), so it is
            // rescaled here rather than exposing the radian convention outside the module.
            float normalizedBreathPhase = _breathSolver.Phase / (2f * Mathf.PI);

            _currentReading = new BodyLanguageReading(
                _lastState,
                _postureSolver.Openness,
                _postureSolver.Lean,
                _postureSolver.Tension,
                normalizedBreathPhase,
                suppression,
                _headGestureDirector.IsPlaying,
                _headGestureDirector.ActiveKind,
                _gesticulationDirector.LastCueKind,
                _stanceDirector.PelvisLateral01,
                _effectiveExpressiveness,
                _reactionDirector.ActiveReaction);
            TraceFirehose(deltaTime);
        }

        private void TraceFirehose(float deltaTime)
        {
            if (_trace == null || !_trace.IsEnabled(TraceVerbosity.Firehose)) return;

            _firehoseTimer += deltaTime;
            if (_firehoseTimer < FirehoseIntervalSeconds) return;
            _firehoseTimer = 0f;

            _trace.Firehose(
                $"Posture openness={_postureSolver.Openness:0.00} lean={_postureSolver.Lean:0.00} " +
                $"tension={_postureSolver.Tension:0.00} lateral={_postureSolver.LateralShift:0.00} " +
                $"weight={_masterWeight:0.00} breathPhase={_breathSolver.Phase:0.00} breathWave={_breathSolver.Waveform:0.00}");
        }

        public void CaptureSnapshot(BodyLanguageSnapshot snapshot, ConvaiBodyLanguageProfile profile)
        {
            if (snapshot == null) return;

            snapshot.ActivePolicy = _policy.Current;
            snapshot.TargetPolicy = _policy.Target;
            snapshot.ProfileName = profile != null ? profile.name : "-";
            snapshot.PostureOpennessTarget = _postureDirector.OpennessTarget;
            snapshot.PostureLeanTarget = _postureDirector.LeanTarget;
            snapshot.PostureTensionTarget = _postureDirector.TensionTarget;
            snapshot.PostureOpennessCurrent = _postureSolver.Openness;
            snapshot.PostureLeanCurrent = _postureSolver.Lean;
            snapshot.PostureTensionCurrent = _postureSolver.Tension;
            snapshot.MasterWeight = _masterWeight;
            snapshot.BreathPhase = _breathSolver.Phase;
            snapshot.BreathWaveform = _breathSolver.Waveform;
            snapshot.BreathRateCpm = _breathingDirector.RateCpm;
            snapshot.BreathDepth = _breathingDirector.Depth;
            snapshot.BreathBakedAmplitudeDegrees = _breathMotionEstimator.BakedAmplitudeDegrees;
            snapshot.BreathDuckFactor = _breathMotionEstimator.DuckFactor;
            snapshot.HeadGestureIsPlaying = _headGestureDirector.IsPlaying;
            snapshot.HeadGestureActiveKind = _headGestureDirector.ActiveKind;
            snapshot.HeadGestureProgress = _headGestureDirector.ActiveProgress;
            snapshot.HeadGestureConsumerCount = _headGestureChannel.ConsumerCount;
            snapshot.HeadGestureFallbackActive = _headGestureFallbackActiveThisFrame;
            snapshot.PostureSuppressionWeight = _postureSuppressionWeight;
            snapshot.LastGestureCueKind = _gesticulationDirector.LastCueKind;
            snapshot.LastGestureCueAccepted = _gesticulationDirector.LastCueAccepted;
            snapshot.ProceduralGestureFallbackActive = _coSpeechArmSolver.IsActive;
            snapshot.GesticulationStatisticalCadenceActive = _gesticulationDirector.IsStatisticalCadenceActive;
            snapshot.GesticulationPosturePulseValue = _gesticulationDirector.PosturePulseValue;
            snapshot.PostureLateralShiftTarget = _lateralShiftValue;
            snapshot.PostureLateralShiftCurrent = _postureSolver.LateralShift;
            snapshot.FidgetWeightShift = _fidgetDirector.WeightShiftValue;
            snapshot.ListeningLeanIn = _listeningPostureDirector.LeanInBias;
            snapshot.ListeningStillnessFactor = _listeningPostureDirector.StillnessFactor;
            snapshot.ListeningWantsTiltHold = _listeningPostureDirector.WantsTiltHold;
            snapshot.StanceLateral = _stanceDirector.PelvisLateral01;
            snapshot.StanceIsShifting = _stanceDirector.IsShifting;
            snapshot.SwaySagittal = _swayDirector.SwaySagittal01;
            snapshot.SwayLateral = _swayDirector.SwayLateral01;
            snapshot.MacroCycleEnergy = _macroCycleDirector.Energy01;
            snapshot.ArousalLevel = _arousalLevel;
            snapshot.LegCompensationActive = _legCompensationActiveThisFrame;
            snapshot.ActiveReactionKind = _reactionDirector.ActiveReaction;
            snapshot.ReactionFlinch = _reactionDirector.FlinchValue;
            snapshot.ReactionBounce = _reactionDirector.BounceValue;
            snapshot.Expressiveness = _effectiveExpressiveness;
            snapshot.AmplitudeGain = _amplitudeGain;
            snapshot.FrequencyGain = _frequencyGain;
            snapshot.RichnessGain = _richnessGain;

            // Motion meter: the compositor's post-cap applied spine swing, the
            // breath solver's own pre-composition sagittal output, and this tick's stance
            // pelvis travel — mirrors the LateUpdate math without duplicating the master-weight
            // gate logic (0 when the corresponding channel is disabled/unbound).
            snapshot.BreathAppliedSagittalDegrees = _breathSolver.ChestSagittalDegrees;
            if (profile != null && profile.EnableWeightShifts)
            {
                float pelvisOffsetCmForSnapshot = ScaleByGain(profile.MaxPelvisOffsetCentimeters, _amplitudeGain);
                float pelvisObliquityForSnapshot = ScaleByGain(profile.MaxPelvisObliquityDegrees, _amplitudeGain);
                snapshot.StanceLateralCentimeters = _stanceDirector.PelvisLateral01 * pelvisOffsetCmForSnapshot * _masterWeight;
                snapshot.StanceObliquityDegrees = _stanceDirector.PelvisObliquity01 * pelvisObliquityForSnapshot * _masterWeight;
            }

            _trace?.CopyRecentEntries(snapshot.RecentTrace);
        }

        public void ResetDecisions()
        {
            _policy.Reset();
            _postureDirector.Reset();
            _breathingDirector.Reset();
            _emotionModulator.Reset();
            _reactionDirector.Reset();
            _headGestureDirector.Reset();
            _gesticulationDirector.Reset();
            _fidgetDirector.Reset();
            _listeningPostureDirector.Reset();
            _stanceDirector.Reset();
            _swayDirector.Reset();
            _macroCycleDirector.Reset();
        }

        public void RebindPose()
        {
            _lastCoSpeechGestureSequence = 0;
            _scriptedArmGestureSequence = 0;
            _armGestureIsScripted = false;
            ResetPose();
        }

        public void ResetPose()
        {
            _postureSolver.Reset();
            _breathSolver.Reset();
            _breathMotionEstimator.Reset();
            _masterWeight = 0f;
        }

        public void ResetState()
        {
            _lastCoSpeechGestureSequence = 0;
            _scriptedArmGestureSequence = 0;
            _armGestureIsScripted = false;
            _masterWeight = 0f;
            _postureSuppressionWeight = 1f;
            _occupancySmoothed = 0f;
            _handMicroWeight = 0f;
            _lastState = DialogueState.Idle;
            _hasLastState = false;
            _headGestureFallbackLogged = false;
            _headGestureFallbackActiveThisFrame = false;
            _legCompensationActiveThisFrame = false;
            _lastLoggedSuppression = GestureSuppression.None;
            _hasLoggedSuppression = false;
            _posturePulseValue = 0f;
            _lateralShiftValue = 0f;
            _expressivenessOverride = null;
            _effectiveExpressiveness = 0.5f;
            _amplitudeGain = 1f;
            _frequencyGain = 1f;
            _richnessGain = 1f;
            _currentReading = BodyLanguageReading.None;
            _anticipatoryInhaleAt = float.NegativeInfinity;
            _arousalLevel = 0.5f;
        }

        // One owner and one reader family: keep channel registration beside its director.
        // The internal core remains reachable to the unchanged shared-limit contract tests.
        internal sealed class GestureChannel : IHeadGestureChannel
        {
            // Small fixed set is expected (typically exactly one: the gaze module). A List keeps
            // registration order stable for diagnostics without needing a bigger collection type.
            private readonly System.Collections.Generic.List<object> _consumers = new(2);

            private HeadGestureDirector _director;

            /// <summary>Number of currently registered consumers.</summary>
            public int ConsumerCount => _consumers.Count;

            /// <summary>
            ///     The director this channel reads <see cref="TryGetOffset" /> from. Assigned once
            ///     by the owning controller; a channel with no director assigned always reports no
            ///     active offset.
            /// </summary>
            public void BindDirector(HeadGestureDirector director) => _director = director;

            public void RegisterConsumer(object consumer)
            {
                if (consumer == null) return;
                if (_consumers.Contains(consumer)) return;
                _consumers.Add(consumer);
            }

            public void UnregisterConsumer(object consumer)
            {
                if (consumer == null) return;
                _consumers.Remove(consumer);
            }

            public bool TryGetOffset(out HeadGestureOffset offset)
            {
                if (_director == null || !_director.IsPlaying)
                {
                    offset = HeadGestureOffset.None;
                    return false;
                }

                offset = _director.Current.Clamped();
                return offset.Weight > 0f;
            }

            /// <summary>
            ///     Mirrors <see cref="TryGetOffset" /> for <see cref="HeadGestureDirector.CurrentNeckLead" />
            ///     (neck-lead sequencing) — kept as a pass-through so callers (the
            ///     controller's fallback actuation) keep talking to the channel, not the director,
            ///     exactly like every other read on this type.
            /// </summary>
            public bool TryGetNeckLeadOffset(out HeadGestureOffset offset)
            {
                if (_director == null || !_director.IsPlaying)
                {
                    offset = HeadGestureOffset.None;
                    return false;
                }

                offset = _director.CurrentNeckLead.Clamped();
                return offset.Weight > 0f;
            }
        }
    }
}
