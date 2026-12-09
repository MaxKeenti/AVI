using System.Collections.Generic;
using System.Text;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Executors;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     A repair the editor can perform on the user's behalf for a finding that has a purely
    ///     mechanical fix. <see cref="None" /> means the finding needs a human decision (choosing
    ///     content, re-authoring a rig) and is reported without a button.
    /// </summary>
    internal enum BodyAnimationFixId
    {
        /// <summary>No mechanical repair exists; the finding is informational or needs a human.</summary>
        None = 0,

        /// <summary>Assign the SDK's shipped default Body Animation Profile to the controller.</summary>
        AssignDefaultContent,

        /// <summary>Add a <c>ConvaiNavMeshLocomotion</c> so the character can walk.</summary>
        AddMovement,

        /// <summary>Run the Clip Motion Analyzer over the resolved set.</summary>
        AnalyzeClipMetadata,

        /// <summary>Build and assign the set's upper-body overlay mask.</summary>
        GenerateUpperBodyMask,

        /// <summary>Clear the redundant Animator Controller the PlayableGraph already overrides.</summary>
        ClearAnimatorController,

        /// <summary>Turn on beat gestures, so the set's Beat/Emphatic-tagged clips are actually played.</summary>
        EnableBeatGestures,

        /// <summary>Turn on ambient activities, so the set's Ambient-tagged clips are actually played.</summary>
        EnableAmbientActivities,

        /// <summary>Turn on referential gestures, so the set's referential-tagged clips are actually played.</summary>
        EnableReferentialGestures,

        /// <summary>Set the config's Action Strength back to full, so played actions are visible again.</summary>
        RestoreActionStrength
    }

    /// <summary>Stable <see cref="ConvaiSetupFinding.Id" /> values for Body Animation findings.</summary>
    internal static class BodyAnimationFindingIds
    {
        public const string NoAnimator = ModuleIds.BodyAnimation + ".rig.no-animator";
        public const string NotHumanoid = ModuleIds.BodyAnimation + ".rig.not-humanoid";
        public const string RedundantAnimatorController = ModuleIds.BodyAnimation + ".rig.redundant-animator-controller";
        public const string ApplyRootMotion = ModuleIds.BodyAnimation + ".rig.apply-root-motion";
        public const string NoSet = ModuleIds.BodyAnimation + ".content.no-set";
        public const string SetValid = ModuleIds.BodyAnimation + ".content.set-valid";
        public const string NoConfig = ModuleIds.BodyAnimation + ".content.no-config";
        public const string NoProfile = ModuleIds.BodyAnimation + ".content.no-profile";
        public const string NoTalk = ModuleIds.BodyAnimation + ".content.no-talk";
        public const string NoListen = ModuleIds.BodyAnimation + ".content.no-listen";
        public const string NoThink = ModuleIds.BodyAnimation + ".content.no-think";
        public const string NoBeatGesture = ModuleIds.BodyAnimation + ".content.no-beat-gesture";
        public const string NoUpperBodyMask = ModuleIds.BodyAnimation + ".content.no-upper-body-mask";
        public const string MissingClipMetadata = ModuleIds.BodyAnimation + ".content.missing-clip-metadata";
        public const string RigMotionScaleCalibrated = ModuleIds.BodyAnimation + ".rig.motion-scale-calibrated";
        public const string DormantBeatContent = ModuleIds.BodyAnimation + ".content.dormant-beat";
        public const string DormantAmbientContent = ModuleIds.BodyAnimation + ".content.dormant-ambient";
        public const string DormantReferentialContent = ModuleIds.BodyAnimation + ".content.dormant-referential";
        public const string SingleIdleVariant = ModuleIds.BodyAnimation + ".content.single-idle-variant";
        public const string SingleTalkVariant = ModuleIds.BodyAnimation + ".content.single-talk-variant";
        public const string NoEmotionAffinities = ModuleIds.BodyAnimation + ".content.no-emotion-affinities";
        public const string ActionStrengthZero = ModuleIds.BodyAnimation + ".config.action-strength-zero";
        public const string GestureNotInSet = ModuleIds.BodyAnimation + ".actions.gesture-not-in-set";
    }

    /// <summary>
    ///     Everything the Body Animation Troubleshooter needs to evaluate a character's setup. Gathered
    ///     from the scene/asset state so <see cref="BodyAnimationTroubleshooter.Evaluate" /> stays a
    ///     pure, testable function.
    /// </summary>
    internal struct BodyAnimationTroubleshooterInput
    {
        /// <summary>Whether an Animator was found under the character root.</summary>
        public bool HasAnimator;

        /// <summary>Whether the Animator has a valid Humanoid avatar.</summary>
        public bool IsHumanoid;

        /// <summary>Whether the Animator has a (redundant, overridden) Animator Controller assigned.</summary>
        public bool HasAnimatorController;

        /// <summary>Whether the Animator has Apply Root Motion enabled (auto-disabled at runtime).</summary>
        public bool ApplyRootMotion;

        /// <summary>Whether a Body Animation Profile asset is assigned.</summary>
        public bool HasProfileAsset;

        /// <summary>Whether an animation set is resolved (directly or via the profile).</summary>
        public bool HasSetAssigned;

        /// <summary>Whether a config asset is resolved (directly or via the profile).</summary>
        public bool HasConfigAssigned;

        /// <summary>True when the resolved set has at least one valid idle entry.</summary>
        public bool HasAnyIdle;

        /// <summary>True when the resolved set has at least one valid talk entry.</summary>
        public bool HasAnyTalk;

        /// <summary>True when the resolved set has at least one valid listen entry.</summary>
        public bool HasAnyListen;

        /// <summary>True when the resolved set has at least one valid think entry.</summary>
        public bool HasAnyThink;

        /// <summary>True when at least one valid action is tagged Beat or Emphatic.</summary>
        public bool HasBeatGesture;

        /// <summary>True when the resolved set has an upper-body overlay mask assigned.</summary>
        public bool HasUpperBodyMask;

        /// <summary>
        ///     True when the set actually needs that mask — it authors talk/listen/think, pointing,
        ///     or upper-body actions. A locomotion-only set does not, so the absence is not a fault.
        /// </summary>
        public bool NeedsUpperBodyMask;

        /// <summary>
        ///     How many assigned locomotion clips have no measured ground speed. Non-zero means the
        ///     Clip Motion Analyzer has not been run (or was run before clips changed), which is the
        ///     usual cause of sliding feet.
        /// </summary>
        public int LocomotionClipsMissingMetadata;

        /// <summary>
        ///     The findings <see cref="ConvaiBodyAnimationSet.CollectFindings" /> raises for the
        ///     resolved set, each with its stable id; null when no set is resolved.
        /// </summary>
        public List<BodyAnimationFinding> SetFindings;

        /// <summary>
        ///     The rig motion scale that would be resolved for this character (1 = no
        ///     correction, the common case). Computed the same way the runtime does, from the
        ///     walk clip's authored motion scale, via <c>MotionScaleResolver</c>.
        /// </summary>
        public float RigMotionScale;

        /// <summary>
        ///     What this (set, config) pair can actually perform: which switch-backed features have
        ///     content, which content sits behind a switch that is off, and how much variety the
        ///     pools carry. Computed with the same pure function the runtime uses, so the
        ///     Troubleshooter and the running character can never disagree about it.
        /// </summary>
        public BodyAnimationFeatureAvailability FeatureAvailability;

        /// <summary>
        ///     True when the resolved config's Action Strength is too low for any action to be
        ///     seen. Every action, whether the character chose it or code played it, then runs its
        ///     whole lifecycle with the Action layer at 0%. False when no config is assigned,
        ///     because the runtime defaults play actions at full strength.
        /// </summary>
        public bool ActionStrengthIsZero;

        /// <summary>
        ///     Play Gesture actions on the character's Convai Actions component that ask for a
        ///     gesture the resolved set does not have. Null or empty when there are none, when no set
        ///     is resolved, or when the character has no Convai Actions component.
        /// </summary>
        public List<BodyAnimationGestureActionIssue> UnplayableGestureActions;

        /// <summary>
        ///     The resolved set's action names as <see cref="ConvaiBodyAnimationSet.DescribeActionNames" />
        ///     lists them, quoted by <see cref="BodyAnimationFindingIds.GestureNotInSet" /> findings.
        ///     Only needed when <see cref="UnplayableGestureActions" /> has entries.
        /// </summary>
        public string AvailableGestureNames;
    }

    /// <summary>
    ///     Evaluates the setup gathered from a character's rig, content assignment, and set
    ///     authoring into actionable findings for the Body Animation Troubleshooter window — "what did
    ///     the body animation stack actually resolve on THIS character?"
    /// </summary>
    internal static class BodyAnimationTroubleshooter
    {
        /// <summary>
        ///     Evaluates <paramref name="input" /> into <paramref name="results" /> (cleared
        ///     first). The verdicts come from <paramref name="input" /> alone, so it is directly
        ///     unit-testable without a scene; <paramref name="controller" />, <paramref name="set" />
        ///     and <paramref name="config" /> are only what each finding's Fix and "Show Me" act on,
        ///     and any of them may be null.
        /// </summary>
        internal static void Evaluate(
            ConvaiBodyAnimationController controller, ConvaiBodyAnimationSet set, ConvaiBodyAnimationConfig config,
            in BodyAnimationTroubleshooterInput input, List<ConvaiSetupFinding> results)
        {
            results.Clear();
            var targets = new FixTargets(controller, set, config);

            if (!input.HasAnimator)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Error,
                    BodyAnimationFindingIds.NoAnimator, "Animator",
                    "No Animator was found under the character root — body animation needs a Humanoid " +
                    "Animator to build its animation graph, so Body Animation stays inactive. Add an Animator " +
                    "with a Humanoid avatar.");
                return;
            }

            if (!input.IsHumanoid)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Error,
                    BodyAnimationFindingIds.NotHumanoid, "Humanoid Avatar",
                    "The Animator's avatar is not a valid Humanoid rig — body animation cannot resolve a " +
                    "standard bone mapping. Set the model's Animation Type to Humanoid in its import settings.");
                return;
            }

            if (input.HasAnimatorController)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.RedundantAnimatorController, "Animator Controller",
                    "An Animator Controller is assigned; the body animation PlayableGraph replaces its " +
                    "output while active. Remove it to avoid confusion, or leave it as an inert fallback.",
                    BodyAnimationFixId.ClearAnimatorController);
            }

            if (input.ApplyRootMotion)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.ApplyRootMotion, "Apply Root Motion",
                    "Apply Root Motion is enabled on the Animator; the controller disables it automatically " +
                    "at runtime because Body Animation drives root displacement and rotation itself.");
            }

            if (!input.HasSetAssigned)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Error,
                    BodyAnimationFindingIds.NoSet, "Animation Set",
                    "This character has no Animation Set, so it stays still. Assign one to the " +
                    "component or to its profile — or, if this project has no animation clips yet, " +
                    "import the Convai samples or build a set from your own clip folder with " +
                    "Create Animation Set in the Body Animation editor.",
                    BodyAnimationFixId.AssignDefaultContent);
            }
            else
            {
                EvaluateSet(in targets, in input, results);
            }

            if (!input.HasConfigAssigned)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoConfig, "Config",
                    "No config asset is assigned (directly or via a profile) — SDK runtime defaults are " +
                    "used. Assign a Body Animation Config to tune transitions and behavior.");
            }
            else if (input.ActionStrengthIsZero)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Warning,
                    BodyAnimationFindingIds.ActionStrengthZero, "Action Strength",
                    "Action Strength is at or near 0 in the config, so every action and gesture plays without " +
                    "moving the character: it starts, runs and finishes, and the Action layer stays at 0% " +
                    "in the Live tab. Set Action Strength (Transitions & Idle) back to 1.",
                    BodyAnimationFixId.RestoreActionStrength);
            }

            if (!input.HasProfileAsset)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoProfile, "Profile",
                    "No profile asset is assigned — the controller's direct Animation Set/Config fields " +
                    "are used as-is. Assign a Body Animation Profile to bundle content per character " +
                    "archetype.");
            }
        }

        private static void EvaluateSet(
            in FixTargets targets, in BodyAnimationTroubleshooterInput input, List<ConvaiSetupFinding> results)
        {
            // Each set finding keeps its own id and its own severity; a release blocker is an Error.
            if (input.SetFindings != null && input.SetFindings.Count > 0)
            {
                for (int i = 0; i < input.SetFindings.Count; i++)
                    Add(results, targets, Translate(input.SetFindings[i].Severity),
                        $"{ModuleIds.BodyAnimation}.{input.SetFindings[i].Id}", "Set Issue",
                        input.SetFindings[i].Message);
            }
            else
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Ok,
                    BodyAnimationFindingIds.SetValid, "Animation Set",
                    "Set content validated cleanly — no authoring issues found.");
            }

            // The two set problems with a purely mechanical repair get their own findings rather
            // than hiding inside the generic issue list, so a surface can offer a Fix button
            // without parsing the issue text.
            if (input.NeedsUpperBodyMask && !input.HasUpperBodyMask)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Error,
                    BodyAnimationFindingIds.NoUpperBodyMask, "Upper Body Mask",
                    "The set has talk, pointing, or upper-body gesture content but no Upper Body " +
                    "Mask, so those layers would drive the FULL skeleton and fight locomotion. A standard " +
                    "mask can be generated for you.",
                    BodyAnimationFixId.GenerateUpperBodyMask);
            }

            if (input.LocomotionClipsMissingMetadata > 0)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Warning,
                    BodyAnimationFindingIds.MissingClipMetadata, "Clip Measurements",
                    $"{input.LocomotionClipsMissingMetadata} locomotion clip(s) have not been measured, so " +
                    "the character falls back to configured speeds instead of the clips' real ground speed " +
                    "— the usual cause of sliding feet. Directional starts and planted stops also stay off " +
                    "until their motion is measured.",
                    BodyAnimationFixId.AnalyzeClipMetadata);
            }

            // Nothing is wrong here — this just makes an automatic correction visible so it
            // is not mistaken for a bug when the user measures something. The common case (scale
            // 1, no correction) reports nothing, so this never adds noise to the shipped path.
            if (!Mathf.Approximately(input.RigMotionScale, 1f))
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.RigMotionScaleCalibrated, "Rig Scale",
                    $"This rig measures {input.RigMotionScale:F2}x the animation content's reference " +
                    "scale. Walk/jog speeds and stop distances are calibrated automatically.");
            }

            if (!input.HasAnyTalk)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Warning,
                    BodyAnimationFindingIds.NoTalk, "Talk",
                    "No valid talk entry — the character stays in its idle pose while speaking (the talk " +
                    "layer has nothing to play). Add at least one looping talk clip.");
            }

            if (!input.HasAnyListen)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoListen, "Listen",
                    "No Listen entries authored — listening acting is inactive (the layer releases " +
                    "instead of holding a listen pose while the player speaks). Add clips to enable it.");
            }

            if (!input.HasAnyThink)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoThink, "Think",
                    "No Think entries authored — thinking acting is inactive (the layer releases instead " +
                    "of holding a think pose during the LLM-latency beat). Add clips to enable it.");
            }

            if (!input.HasBeatGesture)
            {
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoBeatGesture, "Beat Gestures",
                    "No action is tagged with the Beat or Emphatic conversational cue, so clip-backed " +
                    "speech-rhythm accents have nothing to play and the setting stays off. Tag a short " +
                    "additive accent clip to enable them.");
            }

            EvaluateGestureActions(in targets, in input, results);
            EvaluateDormantContent(in targets, in input, results);
            EvaluateVariantCoverage(in targets, in input, results);
        }

        /// <summary>
        ///     One warning per Play Gesture action that asks for gestures the set does not have,
        ///     naming every missing gesture of that action. The wording follows where the names come
        ///     from, because that decides the fix: an action with no <c>gesture</c> parameter and no
        ///     Default Gesture asks for a gesture named after itself, which is easy to miss when the
        ///     action is called "Gesture".
        /// </summary>
        private static void EvaluateGestureActions(
            in FixTargets targets, in BodyAnimationTroubleshooterInput input, List<ConvaiSetupFinding> results)
        {
            List<BodyAnimationGestureActionIssue> issues = input.UnplayableGestureActions;
            if (issues == null || issues.Count == 0)
                return;

            string available = string.IsNullOrEmpty(input.AvailableGestureNames)
                ? "(none)"
                : input.AvailableGestureNames;

            int start = 0;
            while (start < issues.Count)
            {
                int end = start + 1;
                while (end < issues.Count && issues[end].ActionName == issues[start].ActionName)
                    end++;

                Add(results, targets, ConvaiModuleFindingSeverity.Warning,
                    BodyAnimationFindingIds.GestureNotInSet, "Gesture Action",
                    DescribeGestureActionIssues(issues, start, end, available));
                start = end;
            }
        }

        private static string DescribeGestureActionIssues(
            List<BodyAnimationGestureActionIssue> issues, int start, int end, string available)
        {
            BodyAnimationGestureActionIssue first = issues[start];
            switch (first.Source)
            {
                case GestureNameSource.ActionName:
                    return $"The '{first.ActionName}' action has no 'gesture' parameter and its Play Gesture " +
                           "behavior has no Default Gesture, so it plays the gesture named after the action — " +
                           $"but the Animation Set has no gesture called '{first.Gesture}', so performing it " +
                           "plays nothing. Set a Default Gesture on the behavior, add a 'gesture' parameter to " +
                           $"the action, or rename the action after a gesture the set has: {available}.";

                case GestureNameSource.DefaultGesture:
                    return $"The '{first.ActionName}' action plays its Play Gesture behavior's Default Gesture, " +
                           $"but the Animation Set has no gesture called '{first.Gesture}', so performing it " +
                           $"plays nothing. Change the Default Gesture to one the set has: {available}.";

                default:
                    return end - start == 1
                        ? $"The '{first.ActionName}' action lets the character choose the gesture " +
                          $"'{first.Gesture}', but the Animation Set has no gesture with that name, so choosing " +
                          "it plays nothing. Remove the choice or add that gesture to the set. Gestures the set " +
                          $"has: {available}."
                        : $"The '{first.ActionName}' action lets the character choose the gestures " +
                          $"{QuoteGestures(issues, start, end)}, but the Animation Set has none of them, so " +
                          "choosing one plays nothing. Remove those choices or add those gestures to the set. " +
                          $"Gestures the set has: {available}.";
            }
        }

        private static string QuoteGestures(List<BodyAnimationGestureActionIssue> issues, int start, int end)
        {
            var builder = new StringBuilder();
            for (int i = start; i < end; i++)
            {
                if (i > start)
                    builder.Append(i == end - 1 ? " and " : ", ");
                builder.Append('\'').Append(issues[i].Gesture).Append('\'');
            }

            return builder.ToString();
        }

        /// <summary>
        ///     The authoring mistake nothing else could catch: the set carries the clips, but the
        ///     setting that would play them is off, so the character silently ignores content the
        ///     user deliberately tagged. Reported as a warning (not info) precisely because the
        ///     user has already done the work and is owed the one click that completes it.
        /// </summary>
        private static void EvaluateDormantContent(
            in FixTargets targets, in BodyAnimationTroubleshooterInput input, List<ConvaiSetupFinding> results)
        {
            FeatureScratch.Clear();
            ConvaiBodyAnimationFeatures.DescribeSettings(in input.FeatureAvailability, FeatureScratch);
            for (int i = 0; i < FeatureScratch.Count; i++)
            {
                ConvaiBodyAnimationFeature feature = FeatureScratch[i];
                if (feature.State == BodyAnimationFeatureStateKind.ContentIdle && feature.DormantFindingId.Length > 0)
                    Add(results, targets, ConvaiModuleFindingSeverity.Warning,
                        feature.DormantFindingId, feature.Name, feature.Message, feature.Fix);
            }

            FeatureScratch.Clear();
        }

        // Editor main thread only, filled and emptied within one evaluation.
        private static readonly List<ConvaiBodyAnimationFeature> FeatureScratch = new(4);

        /// <summary>
        ///     Pool variety. A single-variant pool is a complete, working setup — but the settings
        ///     built to vary it (the idle variant interval, Calmness, Switch Talk Variant On Loop,
        ///     the talk-variant crossfade) then have nothing to act on, and nothing else in the
        ///     editor says so. Informational: this is guidance, not a defect.
        /// </summary>
        private static void EvaluateVariantCoverage(
            in FixTargets targets, in BodyAnimationTroubleshooterInput input, List<ConvaiSetupFinding> results)
        {
            BodyAnimationFeatureAvailability availability = input.FeatureAvailability;

            if (availability.IdleVariantCount == 1)
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.SingleIdleVariant, "Idle Variety",
                    "Only one idle variant is authored, so the character always plays the same idle and " +
                    "the idle variant interval has nothing to swap to. Add a second looping idle to make " +
                    "standing still read as alive.");

            if (availability.TalkVariantCount == 1)
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.SingleTalkVariant, "Talk Variety",
                    "Only one talk variant is authored, so Switch Talk Variant On Loop has nothing to " +
                    "switch to and a long answer repeats one gesture loop. Authoring motion phrases on " +
                    "that clip hides the repetition; a second talk clip removes it.");

            if (!availability.HasEmotionAffinities && availability.IdleVariantCount + availability.TalkVariantCount > 1)
                Add(results, targets, ConvaiModuleFindingSeverity.Info,
                    BodyAnimationFindingIds.NoEmotionAffinities, "Emotion-Aware Selection",
                    "No idle or talk variant carries an emotion affinity, so variant selection is purely " +
                    "weighted and the character picks the same way whatever it feels. Add affinities to " +
                    "bias specific variants toward specific emotions.");
        }

        private static ConvaiModuleFindingSeverity Translate(BodyAnimationValidationSeverity severity) =>
            severity switch
            {
                BodyAnimationValidationSeverity.Info => ConvaiModuleFindingSeverity.Info,
                BodyAnimationValidationSeverity.Warning => ConvaiModuleFindingSeverity.Warning,
                _ => ConvaiModuleFindingSeverity.Error
            };

        private static void Add(
            List<ConvaiSetupFinding> results,
            in FixTargets targets,
            ConvaiModuleFindingSeverity severity,
            string id,
            string title,
            string message,
            BodyAnimationFixId fix = BodyAnimationFixId.None)
        {
            System.Action apply = BodyAnimationFixes.Bind(
                fix, targets.Controller, targets.Set, targets.Config, out string fixLabel);
            results.Add(new ConvaiSetupFinding(
                id, severity, title, message, fixLabel, apply,
                locate: targets.Controller,
                locateHint: targets.Controller != null ? BodyAnimationSetupService.LocateHint : null));
        }

        /// <summary>What a finding's Fix and "Show Me" act on. Any of them may be null.</summary>
        private readonly struct FixTargets
        {
            public FixTargets(
                ConvaiBodyAnimationController controller, ConvaiBodyAnimationSet set, ConvaiBodyAnimationConfig config)
            {
                Controller = controller;
                Set = set;
                Config = config;
            }

            public ConvaiBodyAnimationController Controller { get; }
            public ConvaiBodyAnimationSet Set { get; }
            public ConvaiBodyAnimationConfig Config { get; }
        }

        /// <summary>
        ///     Gathers the setup state of <paramref name="controller" />'s character straight
        ///     from the scene/assets (editor-only; not part of the runtime assembly), also
        ///     resolving the set/animator the caller needs for live preview.
        /// </summary>
        internal static BodyAnimationTroubleshooterInput GatherFrom(
            ConvaiBodyAnimationController controller,
            SerializedProperty profileProp,
            SerializedProperty animatorOverrideProp,
            out ConvaiBodyAnimationSet resolvedSet,
            out Animator resolvedAnimator)
        {
            var input = new BodyAnimationTroubleshooterInput();
            resolvedSet = null;
            resolvedAnimator = null;
            if (controller == null) return input;

            Transform root = ResolveScanRoot(controller);
            var animatorOverride = animatorOverrideProp?.objectReferenceValue as Animator;
            Animator animator = animatorOverride != null ? animatorOverride : root.GetComponentInChildren<Animator>(true);
            resolvedAnimator = animator;

            input.HasAnimator = animator != null;
            input.IsHumanoid =
                animator != null && animator.avatar != null && animator.avatar.isValid && animator.isHuman;
            input.HasAnimatorController = animator != null && animator.runtimeAnimatorController != null;
            input.ApplyRootMotion = animator != null && animator.applyRootMotion;

            var profile = profileProp?.objectReferenceValue as ConvaiBodyAnimationProfile;
            input.HasProfileAsset = profile != null;

            ConvaiBodyAnimationSet set = controller.AssignedAnimationSet;
            ConvaiBodyAnimationConfig config = controller.AssignedConfig;

            resolvedSet = set;
            input.HasSetAssigned = set != null;
            input.HasConfigAssigned = config != null;
            input.ActionStrengthIsZero =
                config != null && config.ActionLayerWeight < BodyAnimationActionRequest.InvisibleStrength;
            input.RigMotionScale = 1f;

            if (set != null)
            {
                input.HasAnyIdle = set.HasAnyIdle;
                input.HasAnyTalk = set.HasAnyTalk;
                input.HasAnyListen = set.HasAnyListen;
                input.HasAnyThink = set.HasAnyThink;
                input.HasBeatGesture = set.HasActionForCue(GestureCueCategory.Beat);
                input.HasUpperBodyMask = set.UpperBodyMask != null;
                input.NeedsUpperBodyMask = NeedsUpperBodyMask(set);
                input.LocomotionClipsMissingMetadata = CountLocomotionClipsMissingMetadata(set);

                if (animator != null && input.IsHumanoid)
                {
                    ClipMotionMetadata walkMeta = set.Locomotion.Walk.Metadata;
                    float authoredWalkScale =
                        walkMeta != null && walkMeta.HasAuthoredMotionScale ? walkMeta.AuthoredMotionScale : 0f;
                    input.RigMotionScale = Core.Locomotion.MotionScaleResolver.Resolve(
                        animator.humanScale, animator.transform.lossyScale, authoredWalkScale);
                }

                var setFindings = new List<BodyAnimationFinding>();
                set.CollectFindings(setFindings);
                input.SetFindings = setFindings;

                BodyAnimationGestureActionAudit.Collect(controller, set, GestureIssuesScratch);
                if (GestureIssuesScratch.Count > 0)
                {
                    input.UnplayableGestureActions = new List<BodyAnimationGestureActionIssue>(GestureIssuesScratch);
                    input.AvailableGestureNames = set.DescribeActionNames(MaxGestureNamesInFinding);
                    GestureIssuesScratch.Clear();
                }

                // Computed against the config that will actually be live: the assigned one, or —
                // when none is assigned — the same runtime defaults the controller falls back to,
                // so "you tagged content but the switch is off" is answered correctly either way.
                input.FeatureAvailability = BodyAnimationFeatureAvailability.Compute(
                    set, config != null ? config : DefaultConfigProbe);
            }

            return input;
        }

        private const int MaxGestureNamesInFinding = 12;

        // Editor main thread only. Filled and emptied within one gather, so a healthy character
        // costs no allocation on the per-repaint path and nothing outlives the call.
        private static readonly List<BodyAnimationGestureActionIssue> GestureIssuesScratch = new();

        /// <summary>
        ///     A single shared, hidden config instance carrying the SDK's runtime defaults, used
        ///     only to answer "what would this set do with no config assigned?". Created once
        ///     rather than per repaint — <see cref="GatherFrom" /> runs on every inspector repaint,
        ///     and allocating a ScriptableObject there would churn continuously.
        /// </summary>
        private static ConvaiBodyAnimationConfig _defaultConfigProbe;

        private static ConvaiBodyAnimationConfig DefaultConfigProbe
        {
            get
            {
                if (_defaultConfigProbe != null) return _defaultConfigProbe;

                _defaultConfigProbe = ConvaiBodyAnimationConfig.CreateDefault();
                // CreateDefault marks the instance HideAndDontSave, which is exactly what keeps a
                // domain reload from collecting it — so it is released explicitly instead of
                // leaking one more instance on every script compile.
                AssemblyReloadEvents.beforeAssemblyReload -= ReleaseDefaultConfigProbe;
                AssemblyReloadEvents.beforeAssemblyReload += ReleaseDefaultConfigProbe;
                return _defaultConfigProbe;
            }
        }

        private static void ReleaseDefaultConfigProbe()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= ReleaseDefaultConfigProbe;
            if (_defaultConfigProbe == null) return;

            Object.DestroyImmediate(_defaultConfigProbe);
            _defaultConfigProbe = null;
        }

        /// <summary>
        ///     Whether the set authors any content that blends through the upper-body overlay mask.
        ///     A locomotion-only set never needs one, so its absence is not reported as a fault.
        ///     Mirrors the same condition <see cref="ConvaiBodyAnimationSet.CollectFindings" /> uses.
        /// </summary>
        private static bool NeedsUpperBodyMask(ConvaiBodyAnimationSet set)
        {
            if (set.HasAnyTalk || set.HasAnyListen || set.HasAnyThink || set.Pointing.HasAny) return true;

            IReadOnlyList<ActionEntry> actions = set.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                if (actions[i] != null && actions[i].MaskMode == ActionMaskMode.UpperBody) return true;
            }
            return false;
        }

        /// <summary>
        ///     Counts assigned locomotion clips with no measured ground speed. The runtime falls back
        ///     to the config's nominal speeds for those, which is what makes feet slide, and the
        ///     directional-start / planted-stop selectors refuse to run without measured motion.
        /// </summary>
        private static int CountLocomotionClipsMissingMetadata(ConvaiBodyAnimationSet set)
        {
            var assigned = new List<(string slot, LocomotionClip clip)>();
            set.Locomotion.CollectAssigned(assigned);

            int missing = 0;
            for (int i = 0; i < assigned.Count; i++)
            {
                LocomotionClip clip = assigned[i].clip;
                if (clip?.Metadata == null || !clip.Metadata.HasSpeed) missing++;
            }
            return missing;
        }

        /// <summary>
        ///     Evaluates a <see cref="ConvaiBodyAnimationSet" /> on its own — no character, no rig —
        ///     into the same finding model every other surface renders. This is what the set's own
        ///     inspector shows, so an authoring problem reads identically whether the user found it
        ///     from the asset or from the character.
        /// </summary>
        internal static void EvaluateSetAsset(
            ConvaiBodyAnimationSet set,
            List<ConvaiSetupFinding> results)
        {
            results.Clear();
            if (set == null) return;

            var setFindings = new List<BodyAnimationFinding>();
            set.CollectFindings(setFindings);

            var input = new BodyAnimationTroubleshooterInput
            {
                HasSetAssigned = true,
                HasAnyIdle = set.HasAnyIdle,
                HasAnyTalk = set.HasAnyTalk,
                HasAnyListen = set.HasAnyListen,
                HasAnyThink = set.HasAnyThink,
                HasBeatGesture = set.HasActionForCue(GestureCueCategory.Beat),
                HasUpperBodyMask = set.UpperBodyMask != null,
                NeedsUpperBodyMask = NeedsUpperBodyMask(set),
                LocomotionClipsMissingMetadata = CountLocomotionClipsMissingMetadata(set),
                // No rig is known when evaluating a set asset on its own — 1 = no correction,
                // so the calibration row (which needs a rig to compare against) never appears here.
                RigMotionScale = 1f,
                SetFindings = setFindings
            };

            EvaluateSet(new FixTargets(null, set, null), in input, results);
        }

        /// <summary>Resolves the character root the same way the runtime component does: the owning EmbodimentContext, or the controller's own transform.</summary>
        internal static Transform ResolveScanRoot(ConvaiBodyAnimationController controller)
        {
            EmbodimentContext context = controller.GetComponentInParent<EmbodimentContext>(true);
            return context != null ? context.transform : controller.transform;
        }
    }
}
