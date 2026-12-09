using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core.Behaviors;
using Convai.Modules.Gaze.Core.Policy;
using Convai.Modules.Gaze.Core.Shift;
using Convai.Modules.Gaze.Data;
using Convai.Runtime.Embodiment.Speech;
using UnityEngine;

namespace Convai.Modules.Gaze.Core
{
    // Read at the existing observation points. In particular, transcript consumption and
    // external head-channel reads must not be captured ahead of ambient/aversion advancement.
    internal interface IGazeExpressionSources
    {
        DialogueState DialogueState { get; }
        ISpeechEnergyProvider SpeechEnergy { get; }
        bool CharacterHeard { get; }
        bool HasSpeechActivitySignal { get; }
        bool SpeechActive { get; }
        bool FocusActive { get; }
        GazeFocusFidelity FocusFidelity { get; }
        bool TryConsumeTranscript(DialogueState state, out int wordCount);
        bool FinalTranscriptBlinkPending { get; set; }
        BlinkDirector Blink { get; }
        GazeAversionBias AversionBias { get; }
        float ProxemicAversionFloor { get; }
        IHeadGestureChannel HeadGestureChannel { get; }
        bool PlayerPauseCue { get; set; }
    }

    internal struct GazeExpressionDecision
    {
        public bool AmbientActive;
        public bool AmbientHandover;
        public bool EyeContactLocked;
        public bool ExactFocus;
    }

    internal struct GazeExpressionReading
    {
        public Vector2 AmbientAngles;
        public Vector2 AversionOffset;
        public Vector2 EyeAversionOffset;
        public Vector2 HeadGestureOffset;
        public Vector2 YieldHeadDipOffset;
        public float HeadParticipationScale;
        public float HeadGestureRoll;
        public float InterruptionTilt;
        public bool IsAverting;
        public bool IsNodding;
        public bool ExternalHeadGestureActive;
        public bool YieldEngagementPinActive;
        public bool WantsReacquisition;
        public bool WantsInterruptionBlink;
        public bool WantsYieldBlink;
        public bool NodStarted;
    }

    // Captured by the controller after decisions, before root reorientation. Achieved angles
    // are the previous solver frame's values; the current head solve has not run yet.
    internal struct GazeShiftFrame
    {
        public ConvaiGazeProfile Profile;
        public GazeDirective Directive;
        public GazeShiftMeasurement Measurement;
        public bool HasShift;
        public bool HasTorso;
        public bool Traveling;
        public float DeltaTime;
        public float AchievedEyeEccentricity;
        public float AchievedHeadYaw;
    }
}
