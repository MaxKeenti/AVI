using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Data;
using UnityEngine;

// Moved out of the Editor.AI assembly so ConvaiBodyLanguageSetupHealthProvider can read it. The
// namespace is deliberately unchanged.
namespace Convai.Modules.BodyLanguage.Editor.AI
{
    /// <summary>
    ///     Everything the Convai Body Language tools know about one character, gathered once.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every verdict here comes from <see cref="BodyLanguageSetupService" /> — the same code
    ///         the component inspector's <b>This Character</b> card draws. Nothing in this assembly
    ///         evaluates a character itself, so an assistant and the editor cannot describe the same
    ///         character differently.
    ///     </para>
    ///     <para>
    ///         Shared by all three tools and the setup health provider so those four cannot drift apart
    ///         either.
    ///     </para>
    /// </remarks>
    internal readonly struct ConvaiBodyLanguageReport
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;

        private ConvaiBodyLanguageReport(
            ConvaiBodyLanguageController controller,
            BodyLanguagePreflight preflight,
            BodyLanguageCoordination coordination,
            ConvaiBodyLanguageProfile assignedProfile,
            ConvaiBodyLanguageProfile effectiveProfile)
        {
            Controller = controller;
            Preflight = preflight;
            Coordination = coordination;
            AssignedProfile = assignedProfile;
            EffectiveProfile = effectiveProfile;
        }

        internal ConvaiBodyLanguageController Controller { get; }
        internal BodyLanguagePreflight Preflight { get; }
        internal BodyLanguageCoordination Coordination { get; }

        /// <summary>The personality asset on the component, or <c>null</c> when none is assigned.</summary>
        internal ConvaiBodyLanguageProfile AssignedProfile { get; }

        /// <summary>The personality the character actually runs on — assigned, or the SDK defaults.</summary>
        internal ConvaiBodyLanguageProfile EffectiveProfile { get; }

        /// <summary>Body Language needs no content or profile to be configured.</summary>
        internal bool IsConfigured => IsPresent;
        internal ConvaiModuleFindingSeverity Worst => ConvaiSetupStatus.Worst(Preflight.Checks);

        internal bool IsPresent => Controller != null;

        /// <summary>Whether no personality is assigned and the SDK defaults are in use.</summary>
        internal bool UsingSdkDefaults => AssignedProfile == null;

        /// <summary>Whether the character will actually move at runtime.</summary>
        internal bool IsWorking => State == ConvaiCapabilityReadiness.Working;

        /// <remarks>
        ///     Never <c>Inert</c>: this module needs no content and no profile, so a character that
        ///     is present and unblocked is working.
        /// </remarks>
        internal ConvaiCapabilityReadiness State
        {
            get
            {
                if (Controller == null) return ConvaiCapabilityReadiness.NotInstalled;
                return Preflight.HasBlocker
                    ? ConvaiCapabilityReadiness.Blocked
                    : ConvaiCapabilityReadiness.Working;
            }
        }

        /// <summary>The one line a survey shows without expanding anything.</summary>
        internal string Summary => State switch
        {
            // The module's own [EmbodimentModule] Absence text, said the same way here so a user
            // reading the survey and a user reading the Embodiment window hear one sentence.
            ConvaiCapabilityReadiness.NotInstalled =>
                "Not on this character — the body holds a still pose between animations, without " +
                "breathing or shifting its weight.",
            ConvaiCapabilityReadiness.Blocked => Blocker,
            _ => UsingSdkDefaults
                ? "Breathing, shifting its weight and gesturing, on the SDK defaults."
                : $"Breathing, shifting its weight and gesturing, tuned by '{AssignedProfile.name}'."
        };

        /// <summary>The first preflight row that stops the module working, or an empty string.</summary>
        internal string Blocker =>
            Preflight.TryGetBlocker(out ConvaiSetupFinding blocker)
                ? $"{blocker.Title}: {blocker.Message}."
                : string.Empty;

        /// <summary>
        ///     Gathers the report for <paramref name="characterRoot" />. Read-only and safe from any
        ///     diagnostic path; returns a <see cref="ConvaiCapabilityReadiness.NotInstalled" /> report
        ///     rather than throwing when the character has no controller.
        /// </summary>
        internal static ConvaiBodyLanguageReport For(GameObject characterRoot)
        {
            ConvaiBodyLanguageController controller = characterRoot != null
                ? characterRoot.GetComponentInChildren<ConvaiBodyLanguageController>(true)
                : null;

            return For(controller);
        }

        internal static ConvaiBodyLanguageReport For(ConvaiBodyLanguageController controller)
        {
            if (controller == null)
                return new ConvaiBodyLanguageReport(null, default, default, null, null);

            return new ConvaiBodyLanguageReport(
                controller,
                BodyLanguageSetupService.Inspect(controller),
                BodyLanguageSetupService.InspectCoordination(controller),
                BodyLanguageSetupService.ResolveAssignedProfile(controller),
                BodyLanguageSetupService.ResolveEffectiveProfile(controller));
        }
    }
}
