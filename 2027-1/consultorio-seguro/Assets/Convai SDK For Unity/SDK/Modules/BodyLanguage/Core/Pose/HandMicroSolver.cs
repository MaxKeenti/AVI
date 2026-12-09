using Convai.Runtime.Embodiment.ProceduralPose;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.BodyLanguage.Core.Pose
{
    /// <summary>
    ///     Idle-life micro-motion for the wrists and finger proximal phalanges:
    ///     a slow, band-limited two-frequency curl/roll so held-still hands never read as dead
    ///     rigid props between authored gestures. Purely additive and swing-only, same recipe
    ///     as <see cref="BreathSolver" />'s waveform composition — sum of two sines at different
    ///     rates, normalized to roughly ±1 by construction (no clamp needed).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Owns its OWN <see cref="AnimatedAdditivePoseGuard" /> instance rather than sharing
    ///         <c>ProceduralPoseCompositor</c>'s guard: fingers/wrists are bones the compositor
    ///         never touches (it stays scoped to the spine/shoulder/head chain plus the pelvis
    ///         and legs), so this is a second, independent single-writer set — mirroring how
    ///         Gaze keeps its own guard for the eyes, an exclusive bone set none of the other
    ///         Runtime-shared guards ever write.
    ///     </para>
    ///     <para>
    ///         Deterministic: every finger and wrist gets its own phase, seeded once at
    ///         <see cref="Bind" /> from <see cref="DeterministicEmbodimentRandom" /> (a fixed
    ///         salt) so the same rig always produces the same micro-motion — a sum of two
    ///         low-frequency sines is band-limited by construction, so no additional filtering is
    ///         needed to keep this subtle.
    ///     </para>
    /// </remarks>
    internal sealed class HandMicroSolver
    {
        private const int FingerCount = 8; // Left Index/Middle/Ring/Little, then Right Index/Middle/Ring/Little.

        private const float FingerPrimaryRate = 0.35f;
        private const float FingerSecondaryRate = 0.13f;
        private const float WristPrimaryRate = 0.22f;
        private const float WristSecondaryRate = 0.09f;
        private const float SecondaryAmplitudeScale = 0.5f;
        private const float SecondaryPhaseScale = 1.7f;
        private const float NormalizeScale = 0.667f;

        /// <summary>Fixed salt so the same rig always seeds the same finger/wrist phases.</summary>
        private const uint PhaseSeedSalt = 0xF146E25u;

        private readonly AnimatedAdditivePoseGuard _guard = new();
        private readonly Transform[] _fingers = new Transform[FingerCount];
        private readonly float[] _fingerPhase = new float[FingerCount];

        private Transform _leftWrist;
        private Transform _rightWrist;
        private float _leftWristPhase;
        private float _rightWristPhase;

        /// <summary>Peak finger-proximal curl (degrees) at full weight — set by the caller from the profile each tick.</summary>
        public float MaxFingerCurlDegrees { get; set; } = 2.5f;

        /// <summary>Peak wrist micro-motion (degrees) at full weight — set by the caller from the profile each tick.</summary>
        public float MaxWristMicroDegrees { get; set; } = 2f;

        /// <summary>Whether both wrists resolved (the minimum bind requirement).</summary>
        public bool IsBound { get; private set; }

        /// <summary>Whether all eight proximal finger phalanges resolved. When <c>false</c>, bound wrists still animate (finger-degrade-to-wrist-only).</summary>
        public bool HasFingers { get; private set; }

        /// <summary>
        ///     Resolves both wrists and the eight proximal finger phalanges from
        ///     <paramref name="animator" />'s Humanoid avatar and reseeds every phase. Thumbs are
        ///     deliberately excluded — a generic curl reads wrong on the thumb's opposition axis.
        ///     A <c>null</c> animator (or a non-Humanoid one) unbinds.
        /// </summary>
        public void Bind(Animator animator)
        {
            _guard.RestoreStaleWrites();

            if (animator == null || !animator.isHuman)
            {
                _leftWrist = null;
                _rightWrist = null;
                for (int i = 0; i < FingerCount; i++) _fingers[i] = null;
                IsBound = false;
                HasFingers = false;
                return;
            }

            _leftWrist = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            _rightWrist = animator.GetBoneTransform(HumanBodyBones.RightHand);

            _fingers[0] = animator.GetBoneTransform(HumanBodyBones.LeftIndexProximal);
            _fingers[1] = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
            _fingers[2] = animator.GetBoneTransform(HumanBodyBones.LeftRingProximal);
            _fingers[3] = animator.GetBoneTransform(HumanBodyBones.LeftLittleProximal);
            _fingers[4] = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
            _fingers[5] = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
            _fingers[6] = animator.GetBoneTransform(HumanBodyBones.RightRingProximal);
            _fingers[7] = animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);

            IsBound = _leftWrist != null && _rightWrist != null;

            HasFingers = true;
            for (int i = 0; i < FingerCount; i++)
                HasFingers &= _fingers[i] != null;

            var random = new DeterministicEmbodimentRandom(DeterministicEmbodimentRandom.CreateSeed(animator, PhaseSeedSalt));
            for (int i = 0; i < FingerCount; i++)
                _fingerPhase[i] = random.Range(0f, Mathf.PI * 2f);
            _leftWristPhase = random.Range(0f, Mathf.PI * 2f);
            _rightWristPhase = random.Range(0f, Mathf.PI * 2f);
        }

        /// <summary>
        ///     Advances and writes this frame's micro-motion. Always restores last frame's stale
        ///     writes first (idempotent on a static rig); writes only when bound and
        ///     <paramref name="weight01" /> is above a tiny epsilon.
        /// </summary>
        /// <param name="time">Continuously increasing clock (seconds) driving the oscillators.</param>
        /// <param name="weight01">0..1 overall weight for this tick (already state/occupancy-gated by the caller).</param>
        /// <param name="dt">Unused by the oscillators themselves (phase is a function of <paramref name="time" />); kept for signature symmetry with the other pose solvers.</param>
        public void Tick(float time, float weight01, float dt)
        {
            _guard.RestoreStaleWrites();

            if (!IsBound || weight01 <= 1e-3f) return;

            float weight = Mathf.Clamp01(weight01);

            for (int i = 0; i < FingerCount; i++)
            {
                Transform bone = _fingers[i];
                if (bone == null) continue;

                float phase = _fingerPhase[i];
                float curl = (Mathf.Sin(time * FingerPrimaryRate + phase) +
                              SecondaryAmplitudeScale * Mathf.Sin(time * FingerSecondaryRate + phase * SecondaryPhaseScale)) *
                             NormalizeScale;
                ApplySwing(bone, curl * MaxFingerCurlDegrees * weight);
            }

            float leftWristCurl = (Mathf.Sin(time * WristPrimaryRate + _leftWristPhase) +
                                    SecondaryAmplitudeScale * Mathf.Sin(time * WristSecondaryRate + _leftWristPhase * SecondaryPhaseScale)) *
                                   NormalizeScale;
            ApplySwing(_leftWrist, leftWristCurl * MaxWristMicroDegrees * weight);

            float rightWristCurl = (Mathf.Sin(time * WristPrimaryRate + _rightWristPhase) +
                                     SecondaryAmplitudeScale * Mathf.Sin(time * WristSecondaryRate + _rightWristPhase * SecondaryPhaseScale)) *
                                    NormalizeScale;
            ApplySwing(_rightWrist, rightWristCurl * MaxWristMicroDegrees * weight);
        }

        /// <summary>Restores any residual write and clears the bound rig — call on disable and before a rebind.</summary>
        public void Reset()
        {
            _guard.RestoreStaleWrites();
            _leftWrist = null;
            _rightWrist = null;
            for (int i = 0; i < FingerCount; i++) _fingers[i] = null;
            IsBound = false;
            HasFingers = false;
        }

        private void ApplySwing(Transform bone, float sagittalDegrees)
        {
            if (bone == null) return;
            if (Mathf.Abs(sagittalDegrees) < 1e-4f) return;

            Transform reference = bone.parent != null ? bone.parent : bone;
            Quaternion preWrite = bone.localRotation;
            Quaternion delta = ProceduralPoseMath.SwingDelta(reference, sagittalDegrees, 0f);
            if (delta == Quaternion.identity) return;

            ProceduralPoseMath.ApplyWorldSwing(bone, delta);
            _guard.Record(bone, preWrite);
        }
    }
}
