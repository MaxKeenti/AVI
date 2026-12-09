using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment.Rig;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Embodiment.Setup
{
    /// <summary>
    ///     Checks whether a character's rig is understood well enough for the expressive features to
    ///     work, and sets it up in one step when it is not.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Rig resolution is the one setup step every feature depends on: gaze needs the eyes and
    ///         head, emotion needs the face meshes, body animation needs a humanoid avatar. It is also
    ///         the step that was hardest to see — the binding is created automatically at runtime and
    ///         appears in no shipped scene, so a user whose face rig was mis-detected had nowhere to
    ///         look and nothing to correct.
    ///     </para>
    ///     <para>
    ///         Auto-creation stays (it is what makes a character work with no setup), but it now has to
    ///         be <em>right</em>, and <see cref="Inspect" /> is how a user sees whether it is. Safe to
    ///         call every repaint: it reads the hierarchy and never mutates.
    ///     </para>
    /// </remarks>
    internal static class EmbodimentRigSetupService
    {
        /// <summary>
        ///     Confidence below which auto-detection is reported as a guess worth checking. Shared
        ///     with the rig inspector so a detection this report calls weak is never the same one the
        ///     inspector shows as healthy.
        /// </summary>
        private const float LowConfidence = RigConventionDisplay.LowConfidence;

        /// <summary>
        ///     Reports what the rig resolved to and what is missing, without changing anything.
        /// </summary>
        internal static EmbodimentSetupReport Inspect(GameObject characterRoot)
        {
            var findings = new List<ConvaiSetupFinding>();

            if (characterRoot == null)
            {
                findings.Add(EmbodimentFindings.Error(
                    "rig.no-character", "No character",
                    "Select the object with the Convai Character component."));
                return new EmbodimentSetupReport(findings);
            }

            if (characterRoot.GetComponentInParent<ConvaiCharacter>(true) == null)
            {
                findings.Add(EmbodimentFindings.Error(
                    "rig.not-a-character", "Not a Convai character",
                    "This object has no Convai Character component, so Convai will not drive it.",
                    "Add Convai Character",
                    () => Undo.AddComponent<ConvaiCharacter>(characterRoot)));
                return new EmbodimentSetupReport(findings);
            }

            var animator = characterRoot.GetComponentInChildren<Animator>(true);
            if (animator == null)
            {
                findings.Add(EmbodimentFindings.Warning(
                    "rig.no-animator", "No Animator (Optional)",
                    "This is fine for a character that does not use skeletal body movement. Features " +
                    "that need a Humanoid rig, such as Body Animation or Body Language, will report " +
                    "their own blocking setup issue."));
            }
            else if (!animator.isHuman)
            {
                findings.Add(EmbodimentFindings.Warning(
                    "rig.not-humanoid", "Rig is not Humanoid",
                    "Head and eye aiming use the humanoid bone map. Set the model's Rig type to " +
                    "Humanoid in its import settings to get gaze and posture."));
            }

            var binding = characterRoot.GetComponentInChildren<StandardRigBinding>(true);
            if (binding == null)
            {
                findings.Add(EmbodimentFindings.Info(
                    "rig.auto-resolved", "Rig will be worked out automatically",
                    "Convai resolves the bones and face meshes when the character starts. Add the rig " +
                    "component if you want to see the result now, or correct a mis-detected face rig.",
                    "Set Up Rig Now",
                    () => Apply(characterRoot)));
            }
            else
            {
                AddFaceRigFindings(binding, findings);
            }

            AddBoneFindings(characterRoot.transform, findings);
            return new EmbodimentSetupReport(findings);
        }

        private static void AddFaceRigFindings(StandardRigBinding binding, List<ConvaiSetupFinding> findings)
        {
            int faceMeshes = binding.FacialMeshes?.Count ?? 0;

            if (binding.DetectedConvention == RigConvention.Unknown)
            {
                findings.Add(EmbodimentFindings.Warning(
                    "rig.unknown-convention", "Face rig not recognized",
                    "Convai could not tell which blendshape naming convention this face uses, so " +
                    "expression and lip sync may not reach it. Pick the convention manually on the rig " +
                    "component, or supply a Custom Rig Convention Map."));
            }
            else if (binding.DetectionConfidence < LowConfidence)
            {
                findings.Add(EmbodimentFindings.Warning(
                    "rig.low-confidence",
                    $"Face rig detected as {RigConventionDisplay.DisplayName(binding.DetectedConvention)}, " +
                    "but only just",
                    $"Confidence is {binding.DetectionConfidence:P0}. Check that expression looks right; " +
                    "if it does not, set the convention manually on the rig component."));
            }
            else
            {
                findings.Add(EmbodimentFindings.Ok(
                    "rig.convention-ok",
                    $"Face rig: {RigConventionDisplay.DisplayName(binding.DetectedConvention)}",
                    $"Detected with {binding.DetectionConfidence:P0} confidence."));
            }

            if (faceMeshes == 0)
            {
                findings.Add(EmbodimentFindings.Warning(
                    "rig.no-face-meshes", "No face meshes found",
                    "Expression and lip sync write to blendshapes on skinned meshes, and none were " +
                    "found. Check that the character's head mesh has blendshapes."));
            }
            else
            {
                findings.Add(EmbodimentFindings.Ok(
                    "rig.face-meshes-ok",
                    faceMeshes == 1 ? "1 face mesh" : $"{faceMeshes} face meshes"));
            }
        }

        private static void AddBoneFindings(Transform root, List<ConvaiSetupFinding> findings)
        {
            ConvaiRigBones bones = ConvaiRigBoneResolver.Resolve(root);

            AddBoneFinding(bones.Head, StandardBone.Head, "Head", "head aiming and nods", findings);

            if (bones.Neck != null)
                findings.Add(EmbodimentFindings.Ok($"rig.bone.{StandardBone.Neck}", $"Neck: {bones.Neck.name}"));
            else if (bones.Head != null)
                findings.Add(EmbodimentFindings.Info(
                    $"rig.bone-missing.{StandardBone.Neck}", "Neck bone not found (Optional)",
                    "The head carries the full swing, which still looks right, only slightly stiffer."));

            AddBoneFinding(bones.LeftEye, StandardBone.LeftEye, "Left eye", "eye movement", findings);
            AddBoneFinding(bones.RightEye, StandardBone.RightEye, "Right eye", "eye movement", findings);
            AddFacingFinding(root, bones.Head != null ? bones.Head : bones.Neck, findings);
        }

        private static void AddBoneFinding(
            Transform resolved,
            StandardBone bone,
            string label,
            string whatItCosts,
            List<ConvaiSetupFinding> findings)
        {
            if (resolved != null)
            {
                findings.Add(EmbodimentFindings.Ok($"rig.bone.{bone}", $"{label}: {resolved.name}"));
                return;
            }

            findings.Add(EmbodimentFindings.Warning(
                $"rig.bone-missing.{bone}", $"{label} bone not found",
                $"Without it there is no {whatItCosts}. Use a Humanoid avatar with this bone mapped, or " +
                "assign it on the Character Rig component."));
        }

        /// <summary>
        ///     The head bone's local axes are the one rig requirement nothing else shows: a rig
        ///     exported sideways aims gaze at nothing. Measured as an angle against the character.
        /// </summary>
        private static void AddFacingFinding(Transform root, Transform aim, List<ConvaiSetupFinding> findings)
        {
            if (aim == null) return;

            if (ConvaiRigBoneResolver.HasAuthoredGazeAxes(root))
            {
                findings.Add(EmbodimentFindings.Ok(
                    "rig.head-facing", "Head axes: authored on the Character Rig"));
                return;
            }

            float error = ConvaiRigBoneResolver.FacingError(aim, root);
            if (error < ConvaiRigBoneResolver.FacingToleranceDegrees)
            {
                findings.Add(EmbodimentFindings.Ok(
                    "rig.head-facing", "Head faces the character's forward",
                    $"{error:0.0}° from the character's forward."));
                return;
            }

            findings.Add(EmbodimentFindings.Warning(
                "rig.head-facing-wrong", "Head bone faces the wrong way",
                $"The head bone points {error:0}° away from the character's forward, so gaze will aim in " +
                "the wrong direction. Re-export the rig with the head's local +Z pointing out of the " +
                "face and +Y up, or author gaze axes on the Character Rig."));
        }

        /// <summary>
        ///     Sets the character's rig up: adds the rig component if needed and resolves it, in one
        ///     undo group.
        /// </summary>
        internal static EmbodimentRigSetupResult Apply(GameObject characterRoot)
        {
            if (characterRoot == null)
                return new EmbodimentRigSetupResult(false, "No character to set up.");

            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Set Up Convai Rig");

            var notes = new List<string>();
            var binding = characterRoot.GetComponentInChildren<StandardRigBinding>(true);

            if (binding == null)
            {
                binding = Undo.AddComponent<StandardRigBinding>(characterRoot);
                notes.Add("Added the rig component.");
            }

            Undo.RecordObject(binding, "Resolve Convai Rig");
            binding.Rebuild();

            notes.Add(binding.DetectedConvention == RigConvention.Unknown
                ? "Could not recognize the face rig — set the convention manually."
                : $"Face rig: {RigConventionDisplay.DisplayName(binding.DetectedConvention)} " +
                  $"({binding.DetectionConfidence:P0} confidence), " +
                  $"{binding.FacialMeshes?.Count ?? 0} face mesh(es).");

            EditorUtility.SetDirty(binding);
            Undo.CollapseUndoOperations(group);

            return new EmbodimentRigSetupResult(
                true, string.Join(" ", notes), binding.DetectedConvention != RigConvention.Unknown);
        }
    }

    /// <summary>Outcome of <see cref="EmbodimentRigSetupService.Apply" />.</summary>
    internal readonly struct EmbodimentRigSetupResult
    {
        public EmbodimentRigSetupResult(bool changed, string summary, bool complete = false)
        {
            Changed = changed;
            Summary = summary;
            Complete = complete;
        }

        public bool Changed { get; }
        public string Summary { get; }

        /// <summary>Whether setup ran and recognised the face rig; false when it failed or left work to do.</summary>
        public bool Complete { get; }
    }
}
