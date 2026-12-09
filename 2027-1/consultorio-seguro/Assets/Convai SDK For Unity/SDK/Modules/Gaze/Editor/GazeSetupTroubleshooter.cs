using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Embodiment.Rig;
using Convai.Runtime.Embodiment;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>Which mechanism actually drives a character's eyes, decided deterministically.</summary>
    internal enum GazeEyeBackend
    {
        /// <summary>A paired LeftEye/RightEye bone mapping drives the eyes.</summary>
        EyeBones,

        /// <summary>No eye bones, but a complete binocular EyeLook* blendshape set drives them.</summary>
        EyeLookBlendshapes,

        /// <summary>Neither resolved — gaze degrades to head-only motion.</summary>
        HeadOnly
    }

    /// <summary>
    ///     Everything the Gaze Setup Troubleshooter needs to evaluate a character's setup. Gathered
    ///     from the scene/asset state so <see cref="GazeSetupTroubleshooter.Evaluate" /> stays a pure,
    ///     testable function.
    /// </summary>
    internal struct GazeSetupInput
    {
        /// <summary>
        ///     The bones behind the boolean fields below. Populated by
        ///     <see cref="GazeSetupTroubleshooter.GatherFrom" />; left at its default by callers that
        ///     construct an input by hand, which <see cref="GazeSetupTroubleshooter.Evaluate" />
        ///     never reads.
        /// </summary>
        public ConvaiRigBones Bones;

        /// <summary>Whether an Animator was found under the character root.</summary>
        public bool HasAnimator;

        /// <summary>Whether the Animator's avatar is Humanoid.</summary>
        public bool IsHumanoid;

        /// <summary>Whether the semantic rig binding resolves a Head bone.</summary>
        public bool HasHeadBone;

        /// <summary>Whether the semantic rig binding resolves a Neck bone.</summary>
        public bool HasNeckBone;

        /// <summary>Whether the semantic rig binding resolves a LeftEye bone.</summary>
        public bool HasLeftEyeBone;

        /// <summary>Whether the semantic rig binding resolves a RightEye bone.</summary>
        public bool HasRightEyeBone;

        /// <summary>Blendshape names containing "eyelook" (case-insensitive) across renderers.</summary>
        public int EyeLookShapeCount;

        /// <summary>Whether horizontal EyeLook shapes resolve for both left and right eyes.</summary>
        public bool HasCompleteEyeLookBackend;

        /// <summary>Whether the player's view is the Convai Manager's Player Camera or a camera tagged MainCamera.</summary>
        public bool HasMainCamera;

        /// <summary>Whether a Gaze Profile asset is assigned.</summary>
        public bool HasProfileAsset;

        /// <summary>Whether the controller will auto-create a Gaze Player Anchor when no provider exists.</summary>
        public bool AutoCreatePlayerAnchor;

        /// <summary>
        ///     Count of target providers this character polls: <see cref="IGazeTargetProvider" />
        ///     components under its root, enabled Gaze Targets elsewhere in the scene, and the
        ///     published characters it looks at.
        /// </summary>
        public int ProviderCount;

        /// <summary>Whether this character is set to follow other people's turns.</summary>
        public bool AttendsSpeakers;

        /// <summary>Whether it may attend other characters (mode, not just the switch).</summary>
        public bool AttendsCharacters;

        /// <summary>Whether it looks at other characters at all (no Character Target, or one with Look At Others on).</summary>
        public bool LooksAtOtherCharacters;

        /// <summary>How many OTHER gaze characters in the scene can be looked at (no Character Target saying otherwise).</summary>
        public int PublishedCharacterCount;

        /// <summary>How many other Convai characters with a gaze controller are in the scene.</summary>
        public int OtherGazeCharacterCount;

        /// <summary>Number of authored semantic rig bindings under the character root.</summary>
        public int RigBindingCount;

        /// <summary>
        ///     True when the detected generic bones are name-based candidates rather than
        ///     mappings resolved by an authored semantic rig binding.
        /// </summary>
        public bool HasInferredBoneCandidates;
    }

    /// <summary>
    ///     Evaluates the setup gathered from a character's rig, camera, and profile into
    ///     actionable findings — the "SETUP" section of the <c>ConvaiGazeController</c>
    ///     inspector answers "what did the gaze stack actually resolve on THIS character?"
    /// </summary>
    internal static class GazeSetupTroubleshooter
    {
        /// <summary>
        ///     Evaluates <paramref name="input" /> into <paramref name="results" />
        ///     (cleared first). Reads nothing but the input, so it is directly unit-testable without
        ///     a scene; <paramref name="controller" /> is only what each finding's Fix and "Show Me"
        ///     act on, and may be null when the input was built by hand.
        /// </summary>
        internal static void Evaluate(
            ConvaiGazeController controller, in GazeSetupInput input, List<ConvaiSetupFinding> results)
        {
            results.Clear();

            if (input.RigBindingCount > 1)
            {
                Add(results, controller, RigOwnershipId, ConvaiModuleFindingSeverity.Error, "Several Character Rigs",
                    "Multiple Character Rig components exist under this character. Keep " +
                    "exactly one on the character's root; the root one wins at runtime, " +
                    "but duplicate authoring is rejected to prevent ambiguous setup.",
                    GazeFixId.RemoveDuplicateRigBinding);
            }

            if (!input.HasAnimator && input.HasHeadBone)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Info,
                    input.HasInferredBoneCandidates ? "Custom Rig Candidate" : "Custom Rig",
                    input.HasInferredBoneCandidates
                        ? "No Animator was found. Recognized bone names are a setup candidate, not an " +
                          "authored semantic mapping yet. Add Character Rig and verify the Head/Eye " +
                          "assignments before shipping; local +Z must be visual forward and +Y up."
                        : "No Animator was found, but the semantic Head mapping is valid. Gaze can " +
                          "drive this animator-free rig when local +Z is visual forward and +Y is up. " +
                          "Ensure another system restores the authored base pose before Convai's " +
                          "expression pass.");
            }
            else if (input.HasAnimator && !input.IsHumanoid && input.HasHeadBone)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Info,
                    input.HasInferredBoneCandidates ? "Generic Rig Candidate" : "Generic Rig",
                    input.HasInferredBoneCandidates
                        ? "The Generic Animator has recognized bone-name candidates, not verified semantic " +
                          "mappings. Add Character Rig and verify the Head/Eye assignments; the rig " +
                          "root's local +Z must be visual forward and +Y up."
                        : "The Generic Animator is supported through semantic bone mapping when the " +
                          "rig root's local +Z axis is the character's visual forward and +Y is up. " +
                          "Verify the Head/Eye assignments and imported root orientation before shipping.");
            }

            if (!input.HasHeadBone)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Error, "Head Bone",
                    "No Head bone is mapped — head/eye gaze stays inert until it exists. " +
                    "Assign Head in Character Rig or use a recognized bone name.",
                    GazeFixId.AddRigBinding);
            }
            else if (!input.HasNeckBone)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Info, "Neck Bone",
                    "No Neck bone is mapped — head rotation carries the full swing (still " +
                    "correct, slightly stiffer). Map a Neck bone in the avatar for the " +
                    "softest result.");
            }

            if (input.HasLeftEyeBone && input.HasRightEyeBone)
            {
                Add(results, controller, EyesId, ConvaiModuleFindingSeverity.Ok, "Eyes",
                    "Eye bones resolved — eyes are driven by bone rotation.");
            }
            else if (input.HasCompleteEyeLookBackend)
            {
                Add(results, controller, EyesId, ConvaiModuleFindingSeverity.Info, "Eyes",
                    $"No eye bones were resolved, so the EyeLook* blendshapes will " +
                    $"drive the eyes ({input.EyeLookShapeCount} shapes found).");
            }
            else if (input.HasLeftEyeBone || input.HasRightEyeBone)
            {
                Add(results, controller, EyesId, ConvaiModuleFindingSeverity.Warning, "Eyes",
                    "Only one eye bone resolved and no complete set of EyeLook* blendshapes for " +
                    "both eyes was found, so gaze safely falls back to head-only gaze. Map the missing eye " +
                    "or provide horizontal EyeLook shapes for both eyes.");
            }
            else
            {
                Add(results, controller, EyesId, ConvaiModuleFindingSeverity.Warning, "Eyes",
                    "No eye bones and no EyeLook* blendshapes were found — the eyes will " +
                    "gracefully use head-only gaze. Map LeftEye/RightEye bones or provide " +
                    "EyeLook* shapes for full-fidelity eye motion.");
            }

            if (!input.HasMainCamera)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Warning, "Player Camera",
                    "No camera carries the MainCamera tag and the Convai Manager has no Player " +
                    "Camera — the fallback picks the first enabled Game-view camera, which may " +
                    "be wrong in multi-camera scenes. Tag your view camera as MainCamera or set " +
                    "\"Who Is The Player?\" on the Gaze component.",
                    GazeFixId.UseSceneCameraAsPlayer);
            }

            if (!input.HasProfileAsset)
            {
                Add(results, controller, ConvaiModuleFindingSeverity.Info, "Profile",
                    "No profile asset is assigned — SDK runtime defaults are used. Assign a " +
                    "Gaze Profile to author state policies and idle life.",
                    GazeFixId.AssignDefaultProfile);
            }

            // A room where the listeners ignore whoever is talking is the thing users report, and
            // it is never a bug in the rig — it is either the mode, or the other characters not
            // publishing themselves as somebody who can be looked at.
            if (input.OtherGazeCharacterCount > 0)
            {
                if (!input.AttendsSpeakers)
                {
                    Add(results, controller, ConvaiModuleFindingSeverity.Info, "Conversation Attention",
                        "There are other Convai characters in this scene, and this one is " +
                        "set never to follow their turns or the player's. Set Follows The " +
                        "Conversation to Anyone if it should turn to whoever is talking.");
                }
                else if (input.AttendsCharacters && input.PublishedCharacterCount == 0)
                {
                    Add(results, controller, ConvaiModuleFindingSeverity.Warning, "Conversation Attention",
                        "This character follows the conversation, but every other character in " +
                        "the scene has a Looks At Other Characters component with Publish Self off, so it will " +
                        "never turn to one of them. Turn Publish Self on for each character " +
                        "that should be lookable.");
                }
                else if (input.AttendsCharacters && !input.LooksAtOtherCharacters)
                {
                    Add(results, controller, ConvaiModuleFindingSeverity.Warning, "Conversation Attention",
                        "This character follows other characters' turns but its Looks At Other " +
                        "Characters component has Look At Others off, so it cannot see them. Turn it on, or " +
                        "set Follows The Conversation to Player.");
                }
            }

            if (input.ProviderCount == 0 && !input.AutoCreatePlayerAnchor)
            {
                Add(results, controller, PlayerAnchorId, ConvaiModuleFindingSeverity.Warning, "Player Anchor",
                    "No Player Anchor exists and Create A Player Anchor Automatically is off — the " +
                    "character will only show ambient idle life. Add a Player Anchor or turn on " +
                    "Create A Player Anchor Automatically.",
                    GazeFixId.AddPlayerAnchor);
            }
        }

        // Ids of findings whose titles were renamed: they keep the id their old title gave them.
        private const string RigOwnershipId = ModuleIds.Gaze + ".rig-binding-ownership";
        private const string EyesId = ModuleIds.Gaze + ".eye-backend";
        private const string PlayerAnchorId = ModuleIds.Gaze + ".target-providers";

        /// <summary>Adds one finding, its id derived from its title as every surface has always named it.</summary>
        private static void Add(
            List<ConvaiSetupFinding> results, ConvaiGazeController controller,
            ConvaiModuleFindingSeverity severity, string title, string message, GazeFixId fix = GazeFixId.None) =>
            Add(results, controller, $"{ModuleIds.Gaze}.{title.ToLowerInvariant().Replace(' ', '-')}",
                severity, title, message, fix);

        /// <summary>Adds one finding under an explicit id.</summary>
        private static void Add(
            List<ConvaiSetupFinding> results, ConvaiGazeController controller, string id,
            ConvaiModuleFindingSeverity severity, string title, string message, GazeFixId fix = GazeFixId.None) =>
            results.Add(GazeSetupService.Finding(controller, id, severity, title, message, fix));

        /// <summary>
        ///     Gathers the setup state of <paramref name="controller" />'s character straight
        ///     from the scene/assets (editor-only; not part of the runtime assembly).
        /// </summary>
        internal static GazeSetupInput GatherFrom(
            ConvaiGazeController controller, SerializedProperty profileProp, bool autoCreateAnchor)
        {
            var input = new GazeSetupInput { AutoCreatePlayerAnchor = autoCreateAnchor };
            if (controller == null) return input;

            EmbodimentContext context = controller.GetComponentInParent<EmbodimentContext>(true);
            Transform root = context != null ? context.transform : controller.transform;

            input.Bones = ConvaiRigBoneResolver.Resolve(root);
            input.HasAnimator = input.Bones.HasAnimator;
            input.IsHumanoid = input.Bones.IsHumanoid;
            input.RigBindingCount = input.Bones.RigBindingCount;
            input.HasHeadBone = input.Bones.Head != null;
            input.HasNeckBone = input.Bones.Neck != null;
            input.HasLeftEyeBone = input.Bones.LeftEye != null;
            input.HasRightEyeBone = input.Bones.RightEye != null;
            input.HasInferredBoneCandidates = input.Bones.InferredFromNames;

            StandardRigBinding binding = ConvaiRigBoneResolver.ResolveBinding(root);
            input.EyeLookShapeCount = Mathf.Max(CountEyeLookShapes(root), CountResolvedEyeLookShapes(binding));
            input.HasCompleteEyeLookBackend = HasCompleteEyeLookBackend(root, binding);
            input.HasMainCamera = GazeSetupService.ResolveSceneView(out GazeAnchorSource viewSource, out _) != null &&
                                  viewSource == GazeAnchorSource.MainCamera;
            input.HasProfileAsset = profileProp != null && profileProp.objectReferenceValue != null;
            GazeSpeakerAttention attention = controller.AttendToSpeaker;
            input.AttendsSpeakers = attention != GazeSpeakerAttention.Off;
            input.AttendsCharacters = attention is GazeSpeakerAttention.Characters or GazeSpeakerAttention.Anyone;

            CharacterGazeTargetProvider own = root.GetComponentInChildren<CharacterGazeTargetProvider>(true);
            input.LooksAtOtherCharacters = own == null || !own.enabled || own.LookAtOthers;

            CountOtherCharacters(root, out int others, out int published);
            input.OtherGazeCharacterCount = others;
            input.PublishedCharacterCount = published;

            input.ProviderCount = CountOwnProviders(root) +
                                  CountSceneGazeTargets() +
                                  (input.LooksAtOtherCharacters ? published : 0);

            return input;
        }

        /// <summary>
        ///     Counts the other Convai characters in the open scenes that run gaze, and how many of
        ///     them can be looked at: all but those whose Character Target has Publish Self off. Edit-time only: no character publishes a gaze
        ///     presence outside Play Mode, so this walks the components instead.
        /// </summary>
        private static void CountOtherCharacters(Transform root, out int others, out int published)
        {
            others = 0;
            published = 0;

            ConvaiGazeController[] controllers = ConvaiObjectFind.All<ConvaiGazeController>(true);
            for (int i = 0; i < controllers.Length; i++)
            {
                ConvaiGazeController other = controllers[i];
                if (other == null || other.transform.IsChildOf(root)) continue;

                others++;
                EmbodimentContext otherContext = other.GetComponentInParent<EmbodimentContext>(true);
                Transform otherRoot = otherContext != null ? otherContext.transform : other.transform;
                CharacterGazeTargetProvider provider =
                    otherRoot.GetComponentInChildren<CharacterGazeTargetProvider>(true);
                if (provider == null || !provider.enabled || provider.PublishesSelf) published++;
            }
        }

        /// <summary>
        ///     Counts the provider components under this character, leaving out Gaze Targets, which
        ///     the controller polls scene-wide like any other.
        /// </summary>
        private static int CountOwnProviders(Transform root)
        {
            int count = 0;
            IGazeTargetProvider[] providers = root.GetComponentsInChildren<IGazeTargetProvider>(true);
            for (int i = 0; i < providers.Length; i++)
                if (providers[i] is not ConvaiGazeTarget) count++;

            return count;
        }

        /// <summary>
        ///     Counts the enabled Gaze Targets in the scene, the scene-wide providers every character
        ///     polls. Edit-time only, like <see cref="CountOtherCharacters" />.
        /// </summary>
        private static int CountSceneGazeTargets()
        {
            int count = 0;
            ConvaiGazeTarget[] targets = ConvaiObjectFind.All<ConvaiGazeTarget>(false);
            for (int i = 0; i < targets.Length; i++)
                if (targets[i] != null && targets[i].enabled) count++;

            return count;
        }

        /// <summary>
        ///     Which mechanism will actually drive the eyes. Deterministic and shared, so no surface
        ///     can describe a backend the solver would not choose: a paired eye-bone mapping wins,
        ///     then a complete binocular EyeLook* set, otherwise head-only.
        /// </summary>
        internal static GazeEyeBackend ResolveEyeBackend(in GazeSetupInput input)
        {
            if (input.HasLeftEyeBone && input.HasRightEyeBone) return GazeEyeBackend.EyeBones;
            return input.HasCompleteEyeLookBackend
                ? GazeEyeBackend.EyeLookBlendshapes
                : GazeEyeBackend.HeadOnly;
        }

        private static int CountEyeLookShapes(Transform root)
        {
            int count = 0;
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Mesh mesh = renderers[i] != null ? renderers[i].sharedMesh : null;
                if (mesh == null) continue;

                int blendShapeCount = mesh.blendShapeCount;
                for (int b = 0; b < blendShapeCount; b++)
                {
                    string shapeName = mesh.GetBlendShapeName(b);
                    if (IsRecognizedEyeLookShape(shapeName))
                        count++;
                }
            }

            return count;
        }

        private static bool IsRecognizedEyeLookShape(string shapeName)
        {
            if (string.IsNullOrEmpty(shapeName)) return false;
            if (shapeName.IndexOf("eyelook", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            return string.Equals(shapeName, "Eye_L_Look_R", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(shapeName, "Eye_L_Look_L", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(shapeName, "Eye_R_Look_L", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(shapeName, "Eye_R_Look_R", StringComparison.OrdinalIgnoreCase);
        }

        private static int CountResolvedEyeLookShapes(StandardRigBinding binding)
        {
            if (binding == null) return 0;

            StandardBlendshape[] semantics =
            {
                StandardBlendshape.EyeLookUpLeft,
                StandardBlendshape.EyeLookDownLeft,
                StandardBlendshape.EyeLookInLeft,
                StandardBlendshape.EyeLookOutLeft,
                StandardBlendshape.EyeLookUpRight,
                StandardBlendshape.EyeLookDownRight,
                StandardBlendshape.EyeLookInRight,
                StandardBlendshape.EyeLookOutRight
            };

            int count = 0;
            for (int i = 0; i < semantics.Length; i++)
                if (binding.TryPeekBlendshape(semantics[i], out _, out _)) count++;
            return count;
        }

        private static bool HasCompleteEyeLookBackend(Transform root, StandardRigBinding binding)
        {
            if (binding != null)
            {
                return binding.TryPeekBlendshape(StandardBlendshape.EyeLookInLeft, out _, out _) &&
                       binding.TryPeekBlendshape(StandardBlendshape.EyeLookOutLeft, out _, out _) &&
                       binding.TryPeekBlendshape(StandardBlendshape.EyeLookInRight, out _, out _) &&
                       binding.TryPeekBlendshape(StandardBlendshape.EyeLookOutRight, out _, out _);
            }

            SkinnedMeshRenderer[] renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            bool rawInLeft = HasAnyShapeNamed(renderers, "eyeLookInLeft", "Eye_L_Look_R");
            bool rawOutLeft = HasAnyShapeNamed(renderers, "eyeLookOutLeft", "Eye_L_Look_L");
            bool rawInRight = HasAnyShapeNamed(renderers, "eyeLookInRight", "Eye_R_Look_L");
            bool rawOutRight = HasAnyShapeNamed(renderers, "eyeLookOutRight", "Eye_R_Look_R");
            return rawInLeft && rawOutLeft && rawInRight && rawOutRight;
        }

        private static bool HasAnyShapeNamed(SkinnedMeshRenderer[] renderers, params string[] names)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                Mesh mesh = renderers[i] != null ? renderers[i].sharedMesh : null;
                if (mesh == null) continue;
                for (int n = 0; n < names.Length; n++)
                    if (mesh.GetBlendShapeIndex(names[n]) >= 0) return true;
            }
            return false;
        }
    }
}
