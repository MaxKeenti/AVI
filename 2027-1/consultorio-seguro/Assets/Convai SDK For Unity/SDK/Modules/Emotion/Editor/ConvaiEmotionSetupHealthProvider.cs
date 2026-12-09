using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Emotion.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Reports what Emotions makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="EmotionSetupService" /> and
    ///     <see cref="EmotionTroubleshooter" />, never a second opinion: this provider, the four tools
    ///     and the component inspector all read the same checks and offer the same fixes.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiEmotionSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 120;

        static ConvaiEmotionSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiEmotionSetupHealthProvider());

        public string ModuleId => ModuleIds.Emotion;

        public string DisplayName => "Emotions";

        public int Order => DisplayOrder;

        /// <summary>Any character: one without the component is told how to add it.</summary>
        public bool AppliesTo(GameObject characterRoot) => characterRoot != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            ConvaiEmotionReport report = ConvaiEmotionReport.For(characterRoot);

            if (!report.IsPresent)
            {
                return new ConvaiSetupHealthResult(
                    ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    report.Summary, string.Empty,
                    new[]
                    {
                        new ConvaiSetupFinding(
                            $"{ModuleId}.not-installed", ConvaiModuleFindingSeverity.Info, "Emotions",
                            "This character has no Emotion component, so its face never reacts to " +
                            "what is said. Add it with Add Component → Convai → Embodiment → Emotion; " +
                            "it starts on Responsive detection, so it works as soon as it is added.")
                    },
                    DisplayOrder, ConvaiEmotionReport.Tone);
            }

            var findings = new List<ConvaiSetupFinding>(6);

            // Ok rows only prove what passed; every other row is reported at its own severity.
            IReadOnlyList<ConvaiSetupFinding> checks = report.Preflight.Checks;
            for (int i = 0; i < checks.Count; i++)
                if (checks[i].Severity != ConvaiModuleFindingSeverity.Ok)
                    findings.Add(checks[i]);

            findings.AddRange(report.Findings);

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName, report.State, report.Summary,
                DescribeBlocker(report), findings, DisplayOrder, ConvaiEmotionReport.Tone);
        }

        private static string DescribeBlocker(in ConvaiEmotionReport report) => report.State switch
        {
            ConvaiCapabilityReadiness.Blocked => report.Blocker,
            ConvaiCapabilityReadiness.Inert =>
                "Emotion detection is Off on this character, so it never receives anything to feel " +
                "and its face will not move. Set it to Responsive on the Emotion component's " +
                "Advanced section.",
            _ => string.Empty
        };
    }
}
