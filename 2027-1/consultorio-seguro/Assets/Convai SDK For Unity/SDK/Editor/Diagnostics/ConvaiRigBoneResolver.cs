using System;
using Convai.Domain.Embodiment.Semantics;
using Convai.Runtime.Embodiment.Rig;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Diagnostics
{
    /// <summary>
    ///     The one edit-time answer to "which head, neck and eye bones does this character have, and
    ///     which way does the head face?". The Embodiment rig report and every Gaze setup surface read
    ///     it, so they cannot describe the same rig differently.
    /// </summary>
    /// <remarks>
    ///     Lives in <c>Convai.Editor</c> because both the Embodiment editor and the Gaze editor
    ///     assemblies reference it, and the Embodiment editor already references Gaze.
    /// </remarks>
    internal static class ConvaiRigBoneResolver
    {
        /// <summary>
        ///     Angle within which the head bone counts as facing the same way as the character. Wide
        ///     on purpose: this catches a rig exported sideways or backwards, not a few degrees of
        ///     authored head tilt in the bind pose.
        /// </summary>
        internal const float FacingToleranceDegrees = 45f;

        /// <summary>
        ///     Degrees between <paramref name="aim" />'s forward and the character's. Measured against
        ///     the character root rather than a bound chain's rest forward, which is captured from the
        ///     root and would read about 0° on every rig, mis-oriented ones included.
        /// </summary>
        internal static float FacingError(Transform aim, Transform root) =>
            Vector3.Angle(aim.forward, root.forward);

        /// <summary>
        ///     Whether the character's rig binding authors its own gaze axes. Read through the
        ///     serialized field so this works from Edit Mode without binding anything.
        /// </summary>
        internal static bool HasAuthoredGazeAxes(Transform root)
        {
            StandardRigBinding binding = ResolveBinding(root);
            if (binding == null) return false;

            SerializedProperty enabled =
                new SerializedObject(binding).FindProperty("gazeAxisCalibrationEnabled");
            return enabled != null && enabled.boolValue;
        }

        /// <summary>
        ///     Resolves the head, neck and eye bones the way the runtime does, from the character
        ///     root down: an authored rig binding wins, then the Humanoid avatar, then the built-in
        ///     name list. Read-only, so it is safe to call while drawing.
        /// </summary>
        internal static ConvaiRigBones Resolve(Transform root, bool reportMissingBones = true)
        {
            if (root == null) return default;

            Animator animator = root.GetComponentInChildren<Animator>(true);
            bool hasAnimator = animator != null;
            bool isHumanoid = animator != null && animator.isHuman && animator.avatar != null;

            StandardRigBinding[] bindings = root.GetComponentsInChildren<StandardRigBinding>(true);
            StandardRigBinding binding = ResolveBinding(root, bindings);

            Transform head = null;
            Transform neck = null;
            Transform leftEye = null;
            Transform rightEye = null;
            bool inferredFromNames = false;

            if (binding != null)
            {
                if (reportMissingBones)
                {
                    binding.TryGetBone(StandardBone.Head, out head);
                    binding.TryGetBone(StandardBone.Neck, out neck);
                    binding.TryGetBone(StandardBone.LeftEye, out leftEye);
                    binding.TryGetBone(StandardBone.RightEye, out rightEye);
                }
                else
                {
                    binding.TryPeekBone(StandardBone.Head, out head);
                    binding.TryPeekBone(StandardBone.Neck, out neck);
                    binding.TryPeekBone(StandardBone.LeftEye, out leftEye);
                    binding.TryPeekBone(StandardBone.RightEye, out rightEye);
                }
            }
            else if (!isHumanoid)
            {
                StandardRigBinding.TryFindByFallbackName(root, StandardBone.Head, out head);
                StandardRigBinding.TryFindByFallbackName(root, StandardBone.Neck, out neck);
                StandardRigBinding.TryFindByFallbackName(root, StandardBone.LeftEye, out leftEye);
                StandardRigBinding.TryFindByFallbackName(root, StandardBone.RightEye, out rightEye);
                inferredFromNames = head != null || neck != null || leftEye != null || rightEye != null;
            }

            if (isHumanoid)
            {
                head ??= animator.GetBoneTransform(HumanBodyBones.Head);
                neck ??= animator.GetBoneTransform(HumanBodyBones.Neck);
                leftEye ??= animator.GetBoneTransform(HumanBodyBones.LeftEye);
                rightEye ??= animator.GetBoneTransform(HumanBodyBones.RightEye);
            }

            return new ConvaiRigBones(
                head, neck, leftEye, rightEye, hasAnimator, isHumanoid, inferredFromNames, bindings.Length);
        }

        /// <summary>The binding that owns the rig: a root binding is authoritative, else the first found.</summary>
        internal static StandardRigBinding ResolveBinding(Transform root) =>
            ResolveBinding(root, root != null
                ? root.GetComponentsInChildren<StandardRigBinding>(true)
                : Array.Empty<StandardRigBinding>());

        private static StandardRigBinding ResolveBinding(Transform root, StandardRigBinding[] bindings)
        {
            StandardRigBinding binding = root != null ? root.GetComponent<StandardRigBinding>() : null;
            if (binding == null && bindings.Length > 0) binding = bindings[0];
            return binding;
        }
    }

    /// <summary>
    ///     The head, neck and eye bones a character resolves to, as transforms rather than booleans,
    ///     so a surface can name the bone it found. Built by <see cref="ConvaiRigBoneResolver.Resolve" />.
    /// </summary>
    internal readonly struct ConvaiRigBones
    {
        internal ConvaiRigBones(
            Transform head,
            Transform neck,
            Transform leftEye,
            Transform rightEye,
            bool hasAnimator,
            bool isHumanoid,
            bool inferredFromNames,
            int rigBindingCount)
        {
            Head = head;
            Neck = neck;
            LeftEye = leftEye;
            RightEye = rightEye;
            HasAnimator = hasAnimator;
            IsHumanoid = isHumanoid;
            InferredFromNames = inferredFromNames;
            RigBindingCount = rigBindingCount;
        }

        /// <summary>The head bone, or <c>null</c> when none resolved.</summary>
        public Transform Head { get; }

        /// <summary>The neck bone, or <c>null</c>. Optional: the head carries the swing without it.</summary>
        public Transform Neck { get; }

        public Transform LeftEye { get; }

        public Transform RightEye { get; }

        /// <summary>Whether an Animator was found under the character root.</summary>
        public bool HasAnimator { get; }

        /// <summary>Whether the Animator's avatar is Humanoid.</summary>
        public bool IsHumanoid { get; }

        /// <summary>Whether these came from the built-in name list rather than an authored mapping.</summary>
        public bool InferredFromNames { get; }

        /// <summary>Number of rig bindings under the character root.</summary>
        public int RigBindingCount { get; }
    }
}
