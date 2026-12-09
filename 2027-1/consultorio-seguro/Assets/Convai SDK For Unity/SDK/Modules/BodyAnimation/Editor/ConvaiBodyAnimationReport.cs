using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Everything the Convai body animation tools know about one character, gathered once.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every verdict here comes from <see cref="BodyAnimationSetupService" /> and
    ///         <see cref="BodyAnimationTroubleshooter" /> — the same code the component inspector
    ///         and the Body Animation Editor window draw. The report never evaluates a
    ///         character itself, so an assistant and the editor cannot describe the same character
    ///         differently.
    ///     </para>
    ///     <para>
    ///         Shared by the diagnose tool and the setup health provider so those two cannot drift apart
    ///         either.
    ///     </para>
    /// </remarks>
    internal readonly struct ConvaiBodyAnimationReport
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;

        private ConvaiBodyAnimationReport(
            ConvaiBodyAnimationController controller,
            BodyAnimationPreflight preflight,
            BodyAnimationTroubleshooterInput input,
            List<ConvaiSetupFinding> findings,
            ConvaiBodyAnimationSet set,
            ConvaiBodyAnimationConfig config,
            Animator animator,
            IReadOnlyList<ConvaiSetupFinding> checks,
            ConvaiModuleFindingSeverity worst)
        {
            Controller = controller;
            IsSceneComponent = controller != null && !EditorUtility.IsPersistent(controller);
            Preflight = preflight;
            Input = input;
            Findings = findings;
            Set = set;
            Config = config;
            Animator = animator;
            Checks = checks;
            Worst = worst;
        }

        internal ConvaiBodyAnimationController Controller { get; }
        internal BodyAnimationPreflight Preflight { get; }
        internal BodyAnimationTroubleshooterInput Input { get; }
        internal List<ConvaiSetupFinding> Findings { get; }
        internal ConvaiBodyAnimationSet Set { get; }
        internal ConvaiBodyAnimationConfig Config { get; }
        internal Animator Animator { get; }

        /// <summary>The displayed checklist, including the content warning when no clips are available.</summary>
        internal IReadOnlyList<ConvaiSetupFinding> Checks { get; }
        internal bool IsConfigured => IsPresent && Preflight.IsConfigured;
        internal ConvaiModuleFindingSeverity Worst { get; }

        internal bool IsSceneComponent { get; }
        internal ConvaiChipFacts ChipFacts => ConvaiChipFacts.For(
            Controller, IsSceneComponent, IsConfigured, Worst, Tone,
            started: Controller != null && Controller.IsRuntimeBuilt);

        internal bool IsPresent => Controller != null;

        /// <summary>Whether the character will actually animate at runtime.</summary>
        internal bool IsWorking => State == ConvaiCapabilityReadiness.Working;

        /// <remarks>
        ///     <c>Inert</c> means the rig is fine but no animation content is assigned: the
        ///     character is unfinished rather than broken.
        /// </remarks>
        internal ConvaiCapabilityReadiness State
        {
            get
            {
                if (Controller == null) return ConvaiCapabilityReadiness.NotInstalled;
                if (Preflight.HasBlocker) return ConvaiCapabilityReadiness.Blocked;
                return Input.HasSetAssigned
                    ? ConvaiCapabilityReadiness.Working
                    : ConvaiCapabilityReadiness.Inert;
            }
        }

        /// <summary>The one line a survey shows without expanding anything.</summary>
        internal string Summary => State switch
        {
            ConvaiCapabilityReadiness.NotInstalled =>
                "Not on this character — it will not idle, talk or gesture.",
            ConvaiCapabilityReadiness.Blocked => Blocker,
            ConvaiCapabilityReadiness.Inert =>
                "Set up, but no animation content is assigned yet, so the character stays still.",
            _ => Set != null
                ? $"Animating from the '{Set.DisplayName}' animation set."
                : "Animating."
        };

        /// <summary>The first preflight row that stops setup completing, or an empty string.</summary>
        internal string Blocker
        {
            get
            {
                IReadOnlyList<ConvaiSetupFinding> checks = Preflight.Checks;
                if (checks == null) return string.Empty;

                for (int i = 0; i < checks.Count; i++)
                    if (checks[i].Severity == ConvaiModuleFindingSeverity.Error)
                        return $"{checks[i].Title}: {checks[i].Message}.";

                return string.Empty;
            }
        }

        /// <summary>
        ///     Gathers the report for <paramref name="characterRoot" />. Read-only and safe to call
        ///     from any diagnostic path; returns a <see cref="ConvaiCapabilityReadiness.NotInstalled" />
        ///     report rather than throwing when the character has no controller.
        /// </summary>
        internal static ConvaiBodyAnimationReport For(GameObject characterRoot)
        {
            ConvaiBodyAnimationController controller = characterRoot != null
                ? characterRoot.GetComponentInChildren<ConvaiBodyAnimationController>(true)
                : null;

            return For(controller);
        }

        internal static ConvaiBodyAnimationReport For(ConvaiBodyAnimationController controller)
        {
            var findings = new List<ConvaiSetupFinding>(16);
            if (controller == null)
            {
                return new ConvaiBodyAnimationReport(
                    null, default, default, findings, null, null, null,
                    Array.Empty<ConvaiSetupFinding>(), ConvaiModuleFindingSeverity.Ok);
            }

            var serialized = new SerializedObject(controller);
            BodyAnimationTroubleshooterInput input = BodyAnimationTroubleshooter.GatherFrom(
                controller,
                serialized.FindProperty("profile"),
                serialized.FindProperty("_animatorOverride"),
                out ConvaiBodyAnimationSet set,
                out Animator animator);

            ConvaiBodyAnimationConfig config = BodyAnimationSetupService.ResolveAssignedConfig(controller);
            BodyAnimationTroubleshooter.Evaluate(controller, set, config, in input, findings);

            BodyAnimationPreflight preflight = BodyAnimationSetupService.Inspect(controller);
            IReadOnlyList<ConvaiSetupFinding> checks = DisplayChecks(preflight.Checks, preflight.NeedsContent);
            return new ConvaiBodyAnimationReport(
                controller,
                preflight,
                input,
                findings,
                set,
                config,
                animator,
                checks,
                ConvaiSetupStatus.Worst(checks, findings, preflight.IsConfigured));
        }

        /// <summary>Raises the content row to a suggestion when setup needs clips from the project.</summary>
        internal static IReadOnlyList<ConvaiSetupFinding> DisplayChecks(
            IReadOnlyList<ConvaiSetupFinding> checks, bool needsContent)
        {
            if (!needsContent || checks == null) return checks;

            var rows = new List<ConvaiSetupFinding>(checks);
            for (int i = 0; i < rows.Count; i++)
            {
                ConvaiSetupFinding row = rows[i];
                if (row.Id != BodyAnimationSetupService.CheckContent) continue;
                rows[i] = new ConvaiSetupFinding(row.Id, ConvaiModuleFindingSeverity.Warning, row.Title,
                    row.Message, row.FixLabel, row.Fix, row.FixPreview, row.Locate, row.LocateHint,
                    row.DocsUrl, row.OpenLabel, row.Open, row.OpenHint);
            }
            return rows;
        }

        /// <summary>Locomotion slots this set fills, out of <see cref="BodyAnimationContentCoverage.TotalSlots" />.</summary>
        internal static int CountFilledLocomotionSlots(ConvaiBodyAnimationSet set)
        {
            if (set == null) return 0;

            var assigned = new List<(string slot, LocomotionClip clip)>();
            set.Locomotion.CollectAssigned(assigned);
            return assigned.Count;
        }

        /// <summary>Talk entries carrying an Additive Clip, which is the better walk-and-talk tier.</summary>
        internal static int CountTalkEntriesWithAdditiveClip(ConvaiBodyAnimationSet set)
        {
            if (set == null) return 0;

            int count = 0;
            IReadOnlyList<TalkEntry> talks = set.Talks;
            for (int i = 0; i < talks.Count; i++)
                if (talks[i] != null && talks[i].IsValid && talks[i].AdditiveClip != null)
                    count++;
            return count;
        }

        /// <summary>Names of the valid entries in a variant pool, for a content listing.</summary>
        internal static string[] VariantClipNames<T>(IReadOnlyList<T> pool) where T : class
        {
            if (pool == null) return Array.Empty<string>();

            var names = new List<string>(pool.Count);
            for (int i = 0; i < pool.Count; i++)
            {
                AnimationClip clip = pool[i] switch
                {
                    IdleEntry idle when idle.IsValid => idle.Clip,
                    TalkEntry talk when talk.IsValid => talk.Clip,
                    _ => null
                };
                if (clip != null) names.Add(clip.name);
            }

            return names.ToArray();
        }
    }
}
