using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Reports what Body Animation makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="ConvaiBodyAnimationReport" />, never a second opinion: this
    ///     provider, the diagnose tool, the component inspector and the Body Animation Editor window
    ///     all read the same findings, and offer the same fixes.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiBodyAnimationSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 100;

        static ConvaiBodyAnimationSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiBodyAnimationSetupHealthProvider());

        public string ModuleId => ModuleIds.BodyAnimation;

        public string DisplayName => "Body Animation";

        public int Order => DisplayOrder;

        /// <summary>Any character: one without the component is told how to add it.</summary>
        public bool AppliesTo(GameObject characterRoot) => characterRoot != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            ConvaiBodyAnimationReport report = ConvaiBodyAnimationReport.For(characterRoot);

            if (!report.IsPresent)
            {
                return new ConvaiSetupHealthResult(
                    ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    report.Summary, string.Empty,
                    new[]
                    {
                        new ConvaiSetupFinding(
                            $"{ModuleId}.not-installed", ConvaiModuleFindingSeverity.Info, "Body Animation",
                            "This character has no Body Animation component, so it stands perfectly " +
                            "still — no idle, no talking gestures. Add it with Add Component → " +
                            "Convai → Embodiment → Body Animation, and it idles and gestures as soon " +
                            "as you press Play.")
                    },
                    DisplayOrder, ConvaiBodyAnimationReport.Tone);
            }

            // Ok rows only prove what passed; every other finding is reported at its own severity.
            List<ConvaiSetupFinding> findings = report.Findings;
            var surveyed = new List<ConvaiSetupFinding>(findings.Count);
            for (int i = 0; i < findings.Count; i++)
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Ok)
                    surveyed.Add(findings[i]);

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName, report.State, report.Summary,
                DescribeBlocker(report), surveyed, DisplayOrder, ConvaiBodyAnimationReport.Tone);
        }

        private static string DescribeBlocker(in ConvaiBodyAnimationReport report) => report.State switch
        {
            ConvaiCapabilityReadiness.Blocked => report.Blocker,
            ConvaiCapabilityReadiness.Inert =>
                "No animation content is assigned, so this character stays still. Assign an " +
                "Animation Set on the Body Animation component, or build one in the Body Animation " +
                "Editor window.",
            _ => string.Empty
        };
    }
}
