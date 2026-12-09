using Convai.Editor.Inspectors;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Ownership;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     The read-only answer to "is this character ready, and what will the setup button do?" —
    ///     computed fresh on every inspector repaint, so it never promises something it cannot
    ///     deliver.
    /// </summary>
    /// <remarks>
    ///     Each row is a <see cref="ConvaiSetupFinding" />: <c>Ok</c> when satisfied, <c>Info</c>
    ///     when absent by legitimate choice or when only animation content can satisfy it,
    ///     <c>Warning</c> with a Fix when setup can resolve it, and <c>Error</c> when the user must
    ///     act first.
    /// </remarks>
    internal readonly struct BodyAnimationPreflight
    {
        public BodyAnimationPreflight(IReadOnlyList<ConvaiSetupFinding> checks)
        {
            Checks = checks;
        }

        public IReadOnlyList<ConvaiSetupFinding> Checks { get; }

        /// <summary>True when nothing is blocked and nothing remains for setup to do.</summary>
        public bool IsConfigured
        {
            get
            {
                if (Checks == null) return false;
                for (int i = 0; i < Checks.Count; i++)
                {
                    if (Checks[i].IsIssue) return false;
                }
                return !NeedsContent;
            }
        }

        /// <summary>
        ///     True when at least one row is blocked — setup cannot complete on its own.
        /// </summary>
        /// <remarks>
        ///     Missing animation content deliberately does not count. A character with a sound rig
        ///     and no clips is not broken, it is unfinished, and the two have different answers: one
        ///     needs the rig fixed, the other needs content. The content row is therefore reported
        ///     as <c>Info</c>, never <c>Error</c>, and <see cref="NeedsContent" /> carries the
        ///     distinction.
        /// </remarks>
        public bool HasBlocker
        {
            get
            {
                if (Checks == null) return false;
                for (int i = 0; i < Checks.Count; i++)
                {
                    if (Checks[i].Severity == ConvaiModuleFindingSeverity.Error) return true;
                }
                return false;
            }
        }

        /// <summary>
        ///     True when the only thing standing between this character and a working setup is
        ///     animation content.
        /// </summary>
        public bool NeedsContent
        {
            get
            {
                if (Checks == null) return false;
                for (int i = 0; i < Checks.Count; i++)
                {
                    if (Checks[i].Id == BodyAnimationSetupService.CheckContent &&
                        Checks[i].Severity == ConvaiModuleFindingSeverity.Info)
                        return true;
                }
                return false;
            }
        }
    }

    /// <summary>What the setup button should do, beyond the mandatory content assignment.</summary>
    internal struct BodyAnimationSetupOptions
    {
        /// <summary>Add NavMesh movement so the character can walk, jog, turn, and stop.</summary>
        public bool IncludeMovement;

        public static BodyAnimationSetupOptions Default => new() { IncludeMovement = true };
    }

    /// <summary>Outcome of a setup run, rendered identically by every caller.</summary>
    internal readonly struct BodyAnimationSetupResult
    {
        public BodyAnimationSetupResult(bool changed, string summary, IReadOnlyList<string> notes, bool hasCaveat = false)
        {
            Changed = changed;
            Summary = summary;
            Notes = notes;
            HasCaveat = hasCaveat;
        }

        /// <summary>Whether anything was actually written.</summary>
        public bool Changed { get; }

        /// <summary>One-line result the surface shows immediately.</summary>
        public string Summary { get; }

        /// <summary>Everything that happened, and everything that could not be done.</summary>
        public IReadOnlyList<string> Notes { get; }

        /// <summary>
        ///     Whether setup left something the user must know about, such as movement added to a
        ///     scene with no baked NavMesh. A setup with a caveat is reported, not toasted.
        /// </summary>
        public bool HasCaveat { get; }
    }

    /// <summary>
    ///     The single code path that configures body animation on a character. The controller
    ///     inspector, the Troubleshooter window, and any scripted setup all go through here, so every
    ///     surface produces the same result and the same wording.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <see cref="Inspect" /> is read-only and safe to call every repaint; it drives the
    ///         setup card's checklist. <see cref="Apply" /> mutates, in one undo group.
    ///     </para>
    ///     <para>
    ///         Adding the component itself is deliberately NOT this service's job — that is Unity's
    ///         own <c>Add Component</c>, which is the gesture every Unity user already knows. This
    ///         service starts from a controller that already exists.
    ///     </para>
    /// </remarks>
    internal static class BodyAnimationSetupService
    {
        internal const string CheckRig = ModuleIds.BodyAnimation + ".setup.rig";
        internal const string CheckCharacter = ModuleIds.BodyAnimation + ".setup.character";
        internal const string CheckContent = ModuleIds.BodyAnimation + ".setup.content";
        internal const string CheckMovement = ModuleIds.BodyAnimation + ".setup.movement";

        /// <summary>Where "Show Me" lands for every Body Animation finding.</summary>
        internal const string LocateHint = "Body Animation component";

        /// <summary>GUID of the SDK's shipped default profile (Female set + tuned config).</summary>
        private const string DefaultProfileGuid = "c836e2e8642f55544ab1c8051087d0c3";

        // ------------------------------------------------------------------ preflight

        /// <summary>
        ///     Evaluates the character without changing anything. Every row states what was found,
        ///     so the user can see what setup will and will not be able to do before pressing it.
        /// </summary>
        internal static BodyAnimationPreflight Inspect(ConvaiBodyAnimationController controller)
        {
            var checks = new List<ConvaiSetupFinding>(4);
            if (controller == null) return new BodyAnimationPreflight(checks);

            checks.Add(InspectRig(controller));
            checks.Add(InspectCharacter(controller));
            checks.Add(InspectContent(controller));
            checks.Add(InspectMovement(controller));
            return new BodyAnimationPreflight(checks);
        }

        private static ConvaiSetupFinding InspectRig(ConvaiBodyAnimationController controller) =>
            InspectRig(controller.ResolveTargetAnimator(), controller);

        /// <summary>
        ///     The rig verdict on its own, for a caller that does not have a controller yet — a
        ///     setup path deciding whether a character can host the module at all. The
        ///     controller-based checklist routes through this same method, so "not Humanoid" is
        ///     worded once and cannot be answered two ways.
        /// </summary>
        internal static ConvaiSetupFinding InspectRig(
            Animator animator, ConvaiBodyAnimationController controller = null)
        {
            if (animator == null)
            {
                return Row(controller, CheckRig, ConvaiModuleFindingSeverity.Error, "Humanoid Rig",
                    "no Animator found on this character");
            }

            if (animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman)
            {
                return Row(controller, CheckRig, ConvaiModuleFindingSeverity.Error, "Humanoid Rig",
                    $"'{animator.name}' is not Humanoid — set the model's Rig → Animation Type to Humanoid");
            }

            return Row(controller, CheckRig, ConvaiModuleFindingSeverity.Ok, "Humanoid Rig",
                animator.avatar.name);
        }

        private static ConvaiSetupFinding InspectCharacter(ConvaiBodyAnimationController controller)
        {
            var character = controller.GetComponentInParent<ConvaiCharacter>(true);
            if (character != null)
            {
                return Row(controller, CheckCharacter, ConvaiModuleFindingSeverity.Ok, "Convai Character",
                    character.name);
            }

            // A context without a character still routes behavior correctly (a custom rig, a test
            // scene), so this is not a blocker — but it is worth naming, since profile delivery and
            // cross-module handshakes are character-scoped.
            var context = controller.GetComponentInParent<EmbodimentContext>(true);
            return context != null
                ? Row(controller, CheckCharacter, ConvaiModuleFindingSeverity.Ok, "Convai Character",
                    $"none — using the embodiment context on '{context.name}'")
                : ConvaiCharacterScopeNotice.Finding(controller, CheckCharacter, "Body Animation");
        }

        private static ConvaiSetupFinding InspectContent(ConvaiBodyAnimationController controller)
        {
            ConvaiBodyAnimationSet set = ResolveAssignedSet(controller);
            if (set != null)
            {
                return Row(controller, CheckContent, ConvaiModuleFindingSeverity.Ok, "Animation Content",
                    set.DisplayName);
            }

            // Missing clips are unfinished rather than broken, so that row is Info: readiness
            // Inert carries the verdict.
            return TryLoadDefaultProfile() != null
                ? new ConvaiSetupFinding(
                    CheckContent, ConvaiModuleFindingSeverity.Warning, "Animation Content",
                    "none assigned — the SDK's default set can be assigned for you",
                    DescribeFix(BodyAnimationFixId.AssignDefaultContent),
                    () => ApplyFix(controller, BodyAnimationFixId.AssignDefaultContent),
                    locate: controller, locateHint: LocateHint)
                : Row(controller, CheckContent, ConvaiModuleFindingSeverity.Info, "Animation Content",
                    "no animation clips in this project yet — import the Convai samples, or build a " +
                    "set from your own clip folder");
        }

        private static ConvaiSetupFinding InspectMovement(ConvaiBodyAnimationController controller)
        {
            ConvaiNavMeshLocomotion locomotion = FindLocomotion(controller);
            if (locomotion != null)
            {
                return Row(controller, CheckMovement, ConvaiModuleFindingSeverity.Ok, "Movement",
                    "walking, jogging, animated turns and stops");
            }

            return Row(controller, CheckMovement, ConvaiModuleFindingSeverity.Info, "Movement",
                "not set up — the character idles, talks, gestures and points in place");
        }

        private static ConvaiSetupFinding Row(
            ConvaiBodyAnimationController controller, string id, ConvaiModuleFindingSeverity severity,
            string title, string detail) =>
            new(id, severity, title, detail, locate: controller, locateHint: LocateHint);

        // ------------------------------------------------------------------ apply

        /// <summary>
        ///     Configures the character in a single undo step and reports exactly what happened.
        ///     Anything it cannot do is reported rather than silently skipped.
        /// </summary>
        internal static BodyAnimationSetupResult Apply(
            ConvaiBodyAnimationController controller, BodyAnimationSetupOptions options)
        {
            var notes = new List<string>(4);
            if (controller == null)
                return new BodyAnimationSetupResult(false, "No Body Animation component to set up.", notes);

            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Set Up Body Animation");
            bool changed = false;

            bool noNavMesh = false;
            changed |= AssignDefaultContent(controller, notes);
            if (options.IncludeMovement) changed |= AddMovement(controller, notes, out noNavMesh);

            Undo.CollapseUndoOperations(undoGroup);

            string summary = changed
                ? "Body animation is set up on this character."
                : "Nothing to change — this character was already set up.";
            return new BodyAnimationSetupResult(changed, summary, notes, noNavMesh);
        }

        /// <summary>
        ///     Applies one character-scoped repair from a Troubleshooter finding. Set-scoped repairs
        ///     live in <see cref="BodyAnimationFixes" />.
        /// </summary>
        internal static bool ApplyFix(ConvaiBodyAnimationController controller, BodyAnimationFixId fix)
        {
            if (controller == null) return false;
            var notes = new List<string>(1);

            switch (fix)
            {
                case BodyAnimationFixId.AssignDefaultContent:
                    return AssignDefaultContent(controller, notes);

                case BodyAnimationFixId.AddMovement:
                    return AddMovement(controller, notes, out _);

                case BodyAnimationFixId.ClearAnimatorController:
                    return ClearAnimatorController(controller);

                default:
                    return false;
            }
        }

        /// <summary>Button text for a character-scoped fix, or <c>null</c> when this service cannot perform it.</summary>
        internal static string DescribeFix(BodyAnimationFixId fix) => fix switch
        {
            BodyAnimationFixId.AssignDefaultContent => "Assign Default Content",
            BodyAnimationFixId.AddMovement => "Add Movement",
            BodyAnimationFixId.ClearAnimatorController => "Clear Controller",
            _ => null
        };

        // ------------------------------------------------------------------ individual steps

        /// <summary>
        ///     Gives the character its own Body Animation profile, carrying the animation content the
        ///     SDK ships.
        /// </summary>
        /// <remarks>
        ///     This used to assign the shipped profile itself, which is how a brand-new character
        ///     ended up reading a settings asset from inside the package — un-editable in a normally
        ///     installed project, replaced by the next update, and shared with every other character
        ///     that ran setup.
        ///     <para>
        ///         The two halves are separated instead. The <b>animation set</b> is content: clips
        ///         that are consumed, not tuned, and it stays in the package and is referenced. The
        ///         <b>config</b> is tuning, and is deliberately left <c>null</c> — the runtime falls
        ///         back to <c>ConvaiBodyAnimationConfig.CreateDefault()</c>, which is the same
        ///         starting point the shipped asset described, and a config asset is born only if the
        ///         user actually changes something.
        ///     </para>
        /// </remarks>
        private static bool AssignDefaultContent(ConvaiBodyAnimationController controller, List<string> notes)
        {
            if (ResolveAssignedSet(controller) != null) return false;

            ConvaiBodyAnimationProfile shipped = TryLoadDefaultProfile();
            if (shipped == null || shipped.AnimationSet == null)
            {
                notes.Add(
                    "No Body Animation content was found in this project, so none was assigned. " +
                    "Assign an Animation Set or Profile yourself, or create one from a clip folder " +
                    "in the Body Animation editor.");
                return false;
            }

            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            profile.Initialize(shipped.AnimationSet, null, shipped.AutoCreateConversationFlow);

            ConvaiCopyOnWriteResult created = ConvaiCopyOnWrite.CreateAndAssign(
                profile, controller, "BodyAnimation", "_BodyAnimation", "profile");

            if (!created.Succeeded)
            {
                notes.Add(created.FailureReason);
                return false;
            }

            notes.Add(
                $"Created '{System.IO.Path.GetFileNameWithoutExtension(created.AssetPath)}' for this " +
                "character — idle, talk, gestures, pointing and locomotion content, with personality " +
                "on the SDK defaults until you change it.");
            return true;
        }

        private static bool AddMovement(
            ConvaiBodyAnimationController controller, List<string> notes, out bool noNavMesh)
        {
            noNavMesh = false;
            if (FindLocomotion(controller) != null) return false;

            GameObject target = ResolveMovementOwner(controller);
            Undo.AddComponent<ConvaiNavMeshLocomotion>(target);
            notes.Add($"Added NavMesh movement to '{target.name}' — call MoveTo() to walk the character.");

            if (!HasBakedNavMesh())
            {
                noNavMesh = true;
                notes.Add(
                    "This scene has no baked NavMesh, so movement requests will not go anywhere yet. " +
                    "Everything else — idle, talk, gestures, pointing — works regardless.");
            }

            return true;
        }

        private static bool ClearAnimatorController(ConvaiBodyAnimationController controller)
        {
            Animator animator = controller.ResolveTargetAnimator();
            if (animator == null || animator.runtimeAnimatorController == null) return false;

            Undo.RecordObject(animator, "Clear Animator Controller");
            animator.runtimeAnimatorController = null;
            EditorUtility.SetDirty(animator);
            return true;
        }

        // ------------------------------------------------------------------ resolution helpers

        /// <summary>The set the controller would actually use: its profile's, or its direct field.</summary>
        internal static ConvaiBodyAnimationSet ResolveAssignedSet(ConvaiBodyAnimationController controller) =>
            controller != null ? controller.AssignedAnimationSet : null;

        /// <summary>
        ///     The config asset the controller would actually use: its profile's, or its direct
        ///     field. <c>null</c> means no asset is assigned and the runtime falls back to built-in
        ///     defaults — there is no asset to write to in that case.
        /// </summary>
        internal static ConvaiBodyAnimationConfig ResolveAssignedConfig(ConvaiBodyAnimationController controller) =>
            controller != null ? controller.AssignedConfig : null;

        /// <summary>
        ///     Saves a new profile for this character alone, carrying <paramref name="set" /> and
        ///     <paramref name="config" /> and the character's current auto-create setting, and
        ///     assigns it. An existing profile asset is never written: it may be shared or shipped.
        /// </summary>
        internal static bool TryAssignOwnProfile(
            ConvaiBodyAnimationController controller,
            ConvaiBodyAnimationSet set,
            ConvaiBodyAnimationConfig config,
            out string assetPath,
            out string failureReason)
        {
            assetPath = string.Empty;
            failureReason = string.Empty;
            if (controller == null)
            {
                failureReason = "There is no Body Animation character here.";
                return false;
            }

            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            profile.Initialize(set, config, controller.AssignedAutoCreateConversationFlow);
            ConvaiCopyOnWriteResult created = ConvaiCopyOnWrite.CreateAndAssign(
                profile, controller, "BodyAnimation", "_BodyAnimationProfile", "profile");
            if (!created.Succeeded)
            {
                failureReason = created.FailureReason;
                return false;
            }

            assetPath = created.AssetPath;
            return true;
        }

        /// <summary>
        ///     Loads the SDK's shipped default profile by GUID, falling back to a project-wide search
        ///     so a relocated or re-imported package still resolves.
        /// </summary>
        internal static ConvaiBodyAnimationProfile TryLoadDefaultProfile()
        {
            string path = AssetDatabase.GUIDToAssetPath(DefaultProfileGuid);
            if (!string.IsNullOrEmpty(path))
            {
                var byGuid = AssetDatabase.LoadAssetAtPath<ConvaiBodyAnimationProfile>(path);
                if (byGuid != null && byGuid.AnimationSet != null) return byGuid;
            }

            string[] candidates = AssetDatabase.FindAssets($"t:{nameof(ConvaiBodyAnimationProfile)}");
            for (int i = 0; i < candidates.Length; i++)
            {
                string candidatePath = AssetDatabase.GUIDToAssetPath(candidates[i]);
                var profile = AssetDatabase.LoadAssetAtPath<ConvaiBodyAnimationProfile>(candidatePath);
                if (profile != null && profile.AnimationSet != null) return profile;
            }

            return null;
        }

        private static ConvaiNavMeshLocomotion FindLocomotion(ConvaiBodyAnimationController controller)
        {
            ConvaiNavMeshLocomotion locomotion = controller.GetComponentInParent<ConvaiNavMeshLocomotion>(true);
            return locomotion != null
                ? locomotion
                : controller.GetComponentInChildren<ConvaiNavMeshLocomotion>(true);
        }

        /// <summary>
        ///     Movement belongs on the transform that carries the character, since the NavMeshAgent
        ///     moves that transform and the animation layer drives its rotation — split them across
        ///     two GameObjects and the two authorities fight.
        /// </summary>
        private static GameObject ResolveMovementOwner(ConvaiBodyAnimationController controller)
        {
            var character = controller.GetComponentInParent<ConvaiCharacter>(true);
            if (character != null) return character.gameObject;

            var context = controller.GetComponentInParent<EmbodimentContext>(true);
            return context != null ? context.gameObject : controller.gameObject;
        }

        private static bool HasBakedNavMesh()
        {
            NavMeshTriangulation triangulation = NavMesh.CalculateTriangulation();
            return triangulation.indices != null && triangulation.indices.Length > 0;
        }
    }
}
