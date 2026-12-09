using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyLanguage.Editor.AI;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyLanguage.Editor
{
    /// <summary>
    ///     Reports what Body Language makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="BodyLanguageSetupService" />, never a second opinion: this
    ///     provider, the three tools and the component inspector all read the same preflight.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiBodyLanguageSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 110;

        static ConvaiBodyLanguageSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiBodyLanguageSetupHealthProvider());

        public string ModuleId => ModuleIds.BodyLanguage;

        public string DisplayName => "Body Language";

        public int Order => DisplayOrder;

        /// <summary>Any character: one without the component is told how to add it.</summary>
        public bool AppliesTo(GameObject characterRoot) => characterRoot != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            ConvaiBodyLanguageReport report = ConvaiBodyLanguageReport.For(characterRoot);

            if (!report.IsPresent)
            {
                return new ConvaiSetupHealthResult(
                    ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    report.Summary, string.Empty,
                    new[]
                    {
                        new ConvaiSetupFinding(
                            $"{ModuleId}.not-installed", ConvaiModuleFindingSeverity.Info, "Body Language",
                            "This character has no Body Language component. Add it with " +
                            "Add Component → Convai → Embodiment → Body Language, and it will breathe, " +
                            "shift its weight and gesture as it talks as soon as you press Play. It " +
                            "needs no profile and no animation clips.")
                    },
                    DisplayOrder, ConvaiBodyLanguageReport.Tone);
            }

            // Ok rows only prove what passed; every other row is reported at its own severity.
            IReadOnlyList<ConvaiSetupFinding> checks = report.Preflight.Checks;
            var findings = new List<ConvaiSetupFinding>(checks.Count);
            for (int i = 0; i < checks.Count; i++)
                if (checks[i].Severity != ConvaiModuleFindingSeverity.Ok)
                    findings.Add(checks[i]);

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName, report.State, report.Summary,
                report.State == ConvaiCapabilityReadiness.Blocked ? report.Blocker : string.Empty,
                findings, DisplayOrder, ConvaiBodyLanguageReport.Tone);
        }
    }
}
