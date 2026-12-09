using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     Reports what Gaze makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="GazeSetupService" /> and <see cref="GazeSetupTroubleshooter" />,
    ///     never a second opinion: this provider, the diagnose tool, the component inspector and the
    ///     Gaze editor window all read the same preflight and the same findings.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiGazeSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 130;

        static ConvaiGazeSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiGazeSetupHealthProvider());

        public string ModuleId => ModuleIds.Gaze;

        public string DisplayName => "Gaze";

        public int Order => DisplayOrder;

        /// <summary>Any character: one without the component is told how to add it.</summary>
        public bool AppliesTo(GameObject characterRoot) => characterRoot != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            ConvaiGazeReport report = ConvaiGazeReport.For(characterRoot);
            if (!report.IsPresent)
            {
                return new ConvaiSetupHealthResult(
                    ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    "Not on this character — it will never make eye contact.",
                    string.Empty,
                    new[]
                    {
                        new ConvaiSetupFinding(
                            $"{ModuleId}.not-installed", ConvaiModuleFindingSeverity.Info, "Gaze",
                            "This character has no Gaze component. Add it with " +
                            "Add Component → Convai → Embodiment → Gaze, and it will look at the " +
                            "player as soon as you press Play.")
                    },
                    DisplayOrder, ConvaiGazeReport.Tone);
            }

            GazePreflight preflight = report.Preflight;
            var findings = new List<ConvaiSetupFinding>(report.Findings.Count);
            for (int i = 0; i < report.Findings.Count; i++)
            {
                ConvaiSetupFinding finding = report.Findings[i];
                if (finding.Severity != ConvaiModuleFindingSeverity.Ok) findings.Add(finding);
            }

            GazeAnchorReport anchor = GazeSetupService.InspectAnchor(report.Controller);

            // Readiness is exactly the preflight's own verdict, with no inference layered on top.
            // An earlier revision reported "functional, but nothing resolves as the player" as
            // Inert, which reads well and is wrong: Gaze's own setup service calls that character
            // functional, so inventing a second verdict here made this survey and
            // Convai.DiagnoseGaze disagree about the same character.
            //
            // The anchorless case is not lost — it is what the summary says, and the module's own
            // findings carry it. It is a scene that has nothing to look at yet, not a broken
            // character.
            bool blocked = !preflight.IsFunctional;

            string blockerDetail = blocked
                ? preflight.TryGetBlocker(out ConvaiSetupFinding blocker)
                    ? blocker.Message
                    : "Cannot run on this character yet."
                : string.Empty;

            string summary = blocked
                ? blockerDetail
                : anchor.Anchor != null
                    ? $"Watching '{anchor.Anchor.name}'."
                    : "Working, but nothing in this scene resolves as the player yet.";

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName,
                blocked ? ConvaiCapabilityReadiness.Blocked : ConvaiCapabilityReadiness.Working,
                summary, blockerDetail, findings, DisplayOrder, ConvaiGazeReport.Tone);
        }
    }
}
