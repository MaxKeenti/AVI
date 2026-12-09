using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Embodiment.Readings;
using Convai.Modules.BodyLanguage.Data;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using UnityEngine;

namespace Convai.Modules.BodyLanguage.Core
{
    internal struct BodyLanguageSeeds
    {
        public uint Breath, Gesticulation, Fidget, Listening, Stance, Sway, MacroCycle;
    }

    /// <summary>
    /// Ordered observations from the character. A speech configuration or budget callback may
    /// replace another service, so the pipeline reads each source at its original position.
    /// </summary>
    internal interface IBodyLanguageFrameSources
    {
        DialogueState State { get; }
        EmotionStateFrame Emotion { get; }
        IExertionSource Exertion { get; }
        IConversationalMotionBudget MotionBudget { get; }
        IGazeSource Gaze { get; }
        ICoSpeechPerformanceSource CoSpeech { get; }
    }

    /// <summary>Live sources retain their existing read positions inside cognition.</summary>
    internal struct BodyLanguageCognitionFrame
    {
        public ConvaiBodyLanguageProfile Profile;
        public float DeltaTime, Time;
        public IBodyLanguageFrameSources Sources;
        public ISpeechEnergyProvider SpeechEnergy;
        public ISpeechPulseSource SpeechPulse;
        public IConversationalGesturePerformer GesturePerformer;
    }

    /// <summary>Sampled after the controller restores the previous frame's bone writes.</summary>
    internal struct BodyLanguagePoseFrame
    {
        public ConvaiBodyLanguageProfile Profile;
        public float DeltaTime, CameraLodScale;
        public Quaternion AnimatedTorsoLocalRotation;
        public bool HasAnimatedPoseSample, HasLegChain, LegChainNearFullExtension, HasHeadChain;
    }

    /// <summary>Separate lanes preserve the original addition order in the controller's writer.</summary>
    internal struct BodyLanguagePose
    {
        public bool WeightShiftsEnabled, LegCompensationEnabled, HasHeadGesture, StabilizeHead;
        public Vector3 Pelvis, HeadGesture, NeckGesture;
        public Vector2 Spine, Posture, BallisticSpine, BreathHeadStabilization;
        public float ShoulderLift, ShoulderShrug, ShoulderFlinch, ShoulderTension;
        public float HandMicroWeight, MaxFingerCurlDegrees, MaxWristMicroDegrees, ArmAmplitudeScale;
    }
}
