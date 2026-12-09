using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Embodiment.Components;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Embodiment.Setup
{
    /// <summary>
    ///     Reports what the Embodiment layer makes of a character — the rig every feature depends on,
    ///     and the preset that hands them their settings — to every shared Convai surface.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A mis-detected face rig is the documented usual cause of "expression does nothing", so
    ///         the rig belongs in the same report as the features that depend on it.
    ///     </para>
    ///     <para>
    ///         <b>Deliberately does not build a <c>ConvaiEmbodimentReport</c>.</b> That report asks
    ///         <see cref="ConvaiSetupHealthRegistry" /> about every feature — and this runs inside
    ///         it. Reading the two services directly is both the non-recursive answer and the correct
    ///         one: this provider's subject is the layer, not the features, which report themselves.
    ///     </para>
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiEmbodimentSetupHealthProvider : IConvaiSetupHealthProvider
    {
        /// <summary>Straight after Actions: a broken rig is why every feature below it does nothing.</summary>
        private const int DisplayOrder = 20;

        static ConvaiEmbodimentSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiEmbodimentSetupHealthProvider());

        public string ModuleId => EmbodimentModuleCatalog.LayerModuleId;

        public string DisplayName => "Embodiment";

        public int Order => DisplayOrder;

        public bool AppliesTo(GameObject characterRoot) =>
            characterRoot != null && characterRoot.GetComponentInParent<ConvaiCharacter>(true) != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            if (!AppliesTo(characterRoot))
                return new ConvaiSetupHealthResult(ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    string.Empty, null, null, 100, EmbodimentSetupReport.Tone);

            EmbodimentSetupReport rig = EmbodimentRigSetupService.Inspect(characterRoot);
            var findings = new List<ConvaiSetupFinding>(8);
            Collect(rig, null, findings);

            var presetBinding = characterRoot.GetComponentInChildren<ConvaiEmbodimentPresetBinding>(true);
            if (presetBinding != null)
            {
                Collect(EmbodimentPresetTroubleshooter.Evaluate(presetBinding.Preset, characterRoot),
                    presetBinding, findings);
            }

            List<EmbodimentModuleDescriptor> present = EmbodimentModuleCatalog.ModulesOn(characterRoot);
            int declared = EmbodimentModuleCatalog.Modules.Count;

            string blocker = rig.HasBlocker ? FirstErrorMessage(rig) : string.Empty;

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName,
                rig.HasBlocker
                    ? ConvaiCapabilityReadiness.Blocked
                    : present.Count == 0
                        ? ConvaiCapabilityReadiness.Inert
                        : ConvaiCapabilityReadiness.Working,
                rig.HasBlocker
                    ? blocker
                    : present.Count == 0
                        ? $"Rig {rig.HeaderStatus.ToLowerInvariant()}, but no expressive features are " +
                          "on this character yet, so it stays still and neutral."
                        : $"Rig {rig.HeaderStatus.ToLowerInvariant()}. " +
                          $"{present.Count} of {declared} features on this character.",
                blocker,
                findings,
                DisplayOrder, EmbodimentSetupReport.Tone);
        }

        /// <summary>
        ///     Carries a setup report's findings across with the layer id prefixed and the subject to
        ///     locate attached. <c>Ok</c> rows are dropped: they are confirmations, and a report that lists them
        ///     shows a healthy character as having a page of problems.
        /// </summary>
        private static void Collect(
            in EmbodimentSetupReport report, UnityEngine.Object locate, List<ConvaiSetupFinding> findings)
        {
            IReadOnlyList<ConvaiSetupFinding> source = report.Findings;
            for (int i = 0; i < source.Count; i++)
            {
                ConvaiSetupFinding finding = source[i];
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;

                findings.Add(new ConvaiSetupFinding(
                    $"{EmbodimentModuleCatalog.LayerModuleId}.{finding.Id}",
                    finding.Severity,
                    finding.Title,
                    finding.Message,
                    finding.FixLabel,
                    finding.Fix,
                    locate: locate));
            }
        }

        private static string FirstErrorMessage(in EmbodimentSetupReport report)
        {
            IReadOnlyList<ConvaiSetupFinding> findings = report.Findings;
            for (int i = 0; i < findings.Count; i++)
                if (findings[i].Severity == ConvaiModuleFindingSeverity.Error)
                    return findings[i].Message;

            return string.Empty;
        }
    }
}
