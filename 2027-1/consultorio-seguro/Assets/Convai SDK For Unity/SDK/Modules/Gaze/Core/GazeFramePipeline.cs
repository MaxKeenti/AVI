using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core.Behaviors;
using Convai.Modules.Gaze.Core.Policy;
using Convai.Modules.Gaze.Core.Shift;
using Convai.Modules.Gaze.Data;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using UnityEngine;

namespace Convai.Modules.Gaze.Core
{
    /// <summary>
    /// Ordered expression decisions up to the rig observation and shift plan. Cognition, root
    /// reorientation, head/eye solvers and every Transform read/write remain in the controller.
    /// The two random streams stay caller-owned because the retained eye stage also consumes them.
    /// </summary>
    internal sealed class GazeFramePipeline
    {
        private readonly AmbientExplorationDirector _ambient = new();
        private readonly AversionDirector _aversion = new();
        private readonly BackchannelDirector _backchannel = new();
        private readonly InterruptionReactionDirector _interruptionReaction = new();
        private readonly TurnTakingDirector _turnTaking = new();
        private readonly HeadGestureArbiter _headGestureArbiter = new();
        /// <summary>Owns the shift clock and division across the actuator ladder.</summary>
        private readonly GazeShiftDirector _shiftDirector = new();
        // A travel-path hand-off continues the same movement instead of restarting its onset.
        private GazeTargetKind _previousTargetKind = GazeTargetKind.None;
        // Separate from turn-taking: this edge raises blink probability, not a forced blink.
        private DialogueState _lastBlinkClusterState = DialogueState.Idle;
        private bool _hasBlinkClusterState;

        public GazeExpressionReading Current => new()
        {
            AmbientAngles = _ambient.CurrentAngles,
            AversionOffset = _aversion.Offset,
            EyeAversionOffset = _aversion.EyeOffset,
            HeadGestureOffset = _headGestureArbiter.Offset,
            YieldHeadDipOffset = _turnTaking.YieldHeadDipOffset,
            HeadParticipationScale = _turnTaking.HeadParticipationScale,
            HeadGestureRoll = _headGestureArbiter.RollDegrees,
            InterruptionTilt = _interruptionReaction.TiltDegrees,
            IsAverting = _aversion.IsAverting,
            IsNodding = _backchannel.IsNodding,
            ExternalHeadGestureActive = _headGestureArbiter.ExternalActive,
            YieldEngagementPinActive = _turnTaking.YieldEngagementPinActive,
            WantsReacquisition = _interruptionReaction.WantsReacquisition,
            WantsInterruptionBlink = _interruptionReaction.WantsBlink,
            WantsYieldBlink = _turnTaking.WantsYieldBlink,
            NodStarted = _backchannel.NodStartedThisTick
        };

        public void ConfigureMovement(ConvaiGazeProfile profile) =>
            _aversion.SetHeadMovementLaw(profile.HeadTurnBaseSeconds, profile.HeadTurnSecondsPerDegree);

        // Lifecycle is deliberately phased around the controller's retained bone/eye cleanup.
        public void ResetBlinkClusters()
        {
            _hasBlinkClusterState = false;
            _lastBlinkClusterState = DialogueState.Idle;
        }
        public void ResetAmbient() => _ambient.Reset();
        public void ResetShift() => _shiftDirector.Reset();
        public void ResetPreviousTarget() => _previousTargetKind = GazeTargetKind.None;
        public void ResetAversion() => _aversion.Reset();
        public void ResetGestures()
        {
            _backchannel.Reset();
            _interruptionReaction.Reset();
            _turnTaking.Reset();
            _headGestureArbiter.Reset();
        }

        public GazeShiftPlan PlanShift(in GazeShiftFrame frame)
        {
            GazeDirective directive = frame.Directive;
            GazeShiftPlan result = frame.HasShift
                ? _shiftDirector.Plan(in frame.Measurement, frame.Profile,
                    // The settled goal lets the actuator shape its motion; the acquisition ramp
                    // would make it track a moving goal and bypass that duration law.
                    directive.SettledEngagement, directive.HeadContribution,
                    ConvaiGazeController.RecruitsTorso(directive.Nature, frame.HasTorso),
                    directive.AllowBodyTurn, directive.GenerationId, frame.DeltaTime,
                    frame.AchievedEyeEccentricity, frame.AchievedHeadYaw,
                    _previousTargetKind == GazeTargetKind.TravelPath,
                    ConvaiGazeController.EyeRestBudgetFor(directive.Nature, directive.AllowBodyTurn, frame.Profile),
                    frame.Traveling, directive.BodyTurnForbidden)
                : GazeShiftPlan.Idle;
            _previousTargetKind = directive.HasEngagedTarget ? directive.Kind : GazeTargetKind.None;
            return result;
        }

        public GazeExpressionDecision PrepareExpression(ConvaiGazeProfile profile, float deltaTime,
            IGazeExpressionSources sources, ref GazeDirective directive,
            ref DeterministicEmbodimentRandom _random, ref DeterministicEmbodimentRandom _turnTakingRandom)
        {
            bool ambientActive = !directive.HasEngagedTarget && profile.EnableAmbientExploration;
            _ambient.Tick(profile, deltaTime, ambientActive, ref _random);

            // Is there still an idle fixation to hand over? The boolean above flips a whole frame
            // before the ladder has any share to give — the head's onset has not elapsed — so on
            // its own it drops the fixation and the head starts the wrong way before turning out.
            // While the look is not fully taken up (acquiring, or being released) the head goes
            // on holding the fixation until it joins the look. Only the head stage reads this:
            // the eyes are ballistic by design and must keep jumping.
            //
            // HasResumableFixation is the second half of the question, and it is not optional:
            // the director clears its angles to zero once the resume window has expired, and a
            // cleared zero is not a fixation to return to — it is an instruction to face front.
            // Handing the head back to one mid-conversation reads as the character briefly
            // looking away from you and snapping back.
            bool ambientHandover = profile.EnableAmbientExploration && !ambientActive &&
                                   _ambient.HasResumableFixation &&
                                   directive.TargetCommitment < 0.9999f;

            // This frame's confirmed state, as the Cognition tick resolved it — not a second read
            // of the source. Turn-taking, aversion and the backchannel must be acting on the same
            // beat the state policy above them was built from.
            DialogueState dialogueState = sources.DialogueState;
            ISpeechEnergyProvider speech = sources.SpeechEnergy;
            bool characterSpeaking = sources.CharacterHeard;
            bool hasSpeechActivitySignal = sources.HasSpeechActivitySignal;
            bool speechActive = hasSpeechActivitySignal && sources.SpeechActive;

            // Blink clustering, trigger (a): the Speaking-exit edge, from this director's own
            // small last-state cache (not TurnTakingDirector's — that one is a separate,
            // guaranteed forced blink for the floor-yield beat, not a probability spike).
            if (_hasBlinkClusterState && _lastBlinkClusterState == DialogueState.Speaking && dialogueState != DialogueState.Speaking)
                sources.Blink.NotifyClusterCue();
            _lastBlinkClusterState = dialogueState;
            _hasBlinkClusterState = true;

            // Turn-taking gaze choreography: planning break / floor-yield bookkeeping,
            // ticked before the aversion director so this tick's break decision can drive it
            // (see TurnTakingDirector remarks). The lock check reuses the same predicate the
            // Cognition tick used to build this frame's statePolicy.
            bool eyeContactLocked = sources.FocusActive;
            bool exactFocus = eyeContactLocked && sources.FocusFidelity == GazeFocusFidelity.Exact;
            bool finalTranscriptForTurn = sources.TryConsumeTranscript(dialogueState, out int transcriptWordCount);
            _turnTaking.Tick(
                dialogueState, profile, eyeContactLocked, finalTranscriptForTurn,
                transcriptWordCount, hasSpeechActivitySignal, speechActive,
                speech != null ? speech.Current : 0f, deltaTime, ref _turnTakingRandom);
            if (eyeContactLocked)
                _turnTaking.CancelPlanningBreak();

            // Blink clustering, trigger (b): reuses the same final-transcript pulse
            // TurnTakingDirector just consumed above — no second transcript subscription.
            if (sources.FinalTranscriptBlinkPending)
                sources.Blink.NotifyClusterCue();
            sources.FinalTranscriptBlinkPending = false;
            if (_turnTaking.PlanningBreakStarted && !exactFocus)
                _aversion.ForceBeat(
                    _turnTaking.StartedAversionMode,
                    _turnTaking.PlanningBreakDurationSeconds,
                    _turnTaking.StartedAversionStrength,
                    ref _turnTakingRandom);

            // While a turn-taking break is active it drives the aversion director with its
            // authored kind (opening cognitive vs. mid-turn natural); otherwise TurnTakingDirector
            // suppresses ordinary Speaking aversion so there is exactly one cadence owner.
            GazeAversionMode aversionMode = directive.AversionMode;
            float aversionStrength = directive.AversionStrength;
            // Emotional gaze signature: the active emotion's beat-direction bias, unless a
            // turn-taking is forcing a beat: its opening/mid-turn shape is intentional and
            // remains independent of the dominant emotion.
            GazeAversionBias aversionBias = sources.AversionBias;
            if (_turnTaking.PlanningBreakActive)
            {
                aversionMode = _turnTaking.StartedAversionMode;
                aversionStrength = _turnTaking.StartedAversionStrength;
                aversionBias = GazeAversionBias.CognitiveDefault;
            }
            else
            {
                // Proxemic intimacy regulation: a close player raises the aversion floor
                // (max, never lowers an already-higher authored/state strength) so contact
                // softens instead of staring harder — bypassed entirely while the eye-contact
                // lock is in force (a kiosk keeps staring; LockedToPlayer's own strength is
                // already 0 regardless).
                bool turnTakingOwnsSpeaking = dialogueState == DialogueState.Speaking &&
                                              profile.EnableTurnTakingGaze;
                aversionStrength = ConvaiGazeController.ComposeNaturalSpeakingAversion(
                    aversionStrength,
                    _turnTaking.AversionSuppressionFactor,
                    sources.ProxemicAversionFloor,
                    applyProxemicFloor: !eyeContactLocked,
                    turnTakingOwnsSpeaking);
            }

            _aversion.Tick(aversionMode, aversionStrength, aversionBias, directive.HasEngagedTarget, deltaTime, ref _random);

            // Floor-yield engagement pin: hold engagement at 1 for the pin's duration, exactly
            // like the target-loss search's engagement floor (Cognition tick) — mutating the
            // frame-local directive only affects this frame's expression output.
            if (_turnTaking.YieldEngagementPinActive)
            {
                directive.Engagement = Mathf.Max(directive.Engagement, 1f);
                // Pinned on both, or the pin would raise the eye/gate value while the ladder —
                // which divides the shift by the settled value — kept dividing the old one.
                directive.SettledEngagement = Mathf.Max(directive.SettledEngagement, 1f);
            }

            // Interruption startle beat: one-shot on the Speaking → Interrupted edge.
            // Ticked here (not Cognition) so its pulses are consumed the same frame by the
            // head-tilt and eye/blink stages below.
            _interruptionReaction.Tick(dialogueState, profile, deltaTime, ref _random);

            // Sense the external head-gesture channel BEFORE ticking the backchannel: the
            // arbiter's no-double-nod mechanism needs this tick's freshest external-active
            // state folded into the backchannel's own suppression input below, not last
            // frame's (see HeadGestureArbiter.SenseExternal remarks).
            _headGestureArbiter.SenseExternal(sources.HeadGestureChannel, _aversion.IsAverting, deltaTime);

            // Suppress (pause without re-arm) while the character produces speech — it must
            // never nod over its own words — while there is no engaged target: nodding at
            // nobody (player out of range or line-of-sight lost) reads as a glitch — or while
            // an external head-gesture program is active (or in its post-completion
            // refractory): this is the arbiter's no-double-nod mechanism, reusing the
            // director's own shipped cancel-fade path rather than any new cancellation logic.
            bool nodSuppressed = characterSpeaking || !directive.HasEngagedTarget || _headGestureArbiter.ExternalActive;
            _backchannel.Tick(
                profile, dialogueState == DialogueState.Listening, nodSuppressed, deltaTime, ref _random,
                pauseCue: sources.PlayerPauseCue);
            sources.PlayerPauseCue = false;

            _headGestureArbiter.Compose(_backchannel.GestureOffset);

            return new GazeExpressionDecision
            {
                AmbientActive = ambientActive,
                AmbientHandover = ambientHandover,
                EyeContactLocked = eyeContactLocked,
                ExactFocus = exactFocus
            };
        }
    }
}
