using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;

namespace Convai.Editor.Embodiment.Setup
{
    /// <summary>
    ///     Builds the embodiment layer's <see cref="ConvaiSetupFinding" /> rows. Ids are local to the
    ///     layer (<c>rig.no-animator</c>); the setup-health provider prefixes them with the layer id.
    /// </summary>
    internal static class EmbodimentFindings
    {
        public static ConvaiSetupFinding Ok(string id, string title, string message = null) =>
            new(id, ConvaiModuleFindingSeverity.Ok, title, message);

        /// <summary>
        ///     Something worth knowing. May still offer a fix — "add the entry for this feature" is
        ///     informational, not a problem, but it is still a one-click action.
        /// </summary>
        public static ConvaiSetupFinding Info(
            string id, string title, string message, string fixLabel = null, System.Action fix = null) =>
            new(id, ConvaiModuleFindingSeverity.Info, title, message, fixLabel, fix);

        public static ConvaiSetupFinding Warning(
            string id, string title, string message, string fixLabel = null, System.Action fix = null) =>
            new(id, ConvaiModuleFindingSeverity.Warning, title, message, fixLabel, fix);

        public static ConvaiSetupFinding Error(
            string id, string title, string message, string fixLabel = null, System.Action fix = null) =>
            new(id, ConvaiModuleFindingSeverity.Error, title, message, fixLabel, fix);
    }

    /// <summary>
    ///     The result of inspecting one thing's setup: an ordered list of findings plus the
    ///     three-state verdict every embodiment inspector header shows.
    /// </summary>
    internal readonly struct EmbodimentSetupReport
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;

        private readonly IReadOnlyList<ConvaiSetupFinding> _findings;

        public EmbodimentSetupReport(IReadOnlyList<ConvaiSetupFinding> findings)
        {
            _findings = findings ?? System.Array.Empty<ConvaiSetupFinding>();
        }

        /// <summary>
        ///     The findings, never <c>null</c>.
        /// </summary>
        /// <remarks>
        ///     Guarded through the property rather than only in the constructor, because a
        ///     <c>default(EmbodimentSetupReport)</c> — which is how callers spell "nothing to report
        ///     here", for instance a character with no preset — bypasses the constructor entirely and
        ///     would otherwise leave every member on this struct throwing.
        /// </remarks>
        public IReadOnlyList<ConvaiSetupFinding> Findings =>
            _findings ?? System.Array.Empty<ConvaiSetupFinding>();

        /// <summary>The worst severity present, or <see cref="ConvaiModuleFindingSeverity.Ok" />.</summary>
        public ConvaiModuleFindingSeverity WorstSeverity
        {
            get
            {
                ConvaiModuleFindingSeverity worst = ConvaiModuleFindingSeverity.Ok;
                for (int i = 0; i < Findings.Count; i++)
                    if (Findings[i].Severity > worst) worst = Findings[i].Severity;
                return worst;
            }
        }

        /// <summary>Whether anything here stops the character behaving correctly.</summary>
        public bool HasBlocker => WorstSeverity == ConvaiModuleFindingSeverity.Error;

        /// <summary>Whether any work in this report offers a one-click fix.</summary>
        public bool HasFixes => FixableCount > 0;

        /// <summary>How many repairs belong in Fix All, excluding optional suggestions.</summary>
        public int FixableCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Findings.Count; i++)
                    if (IsBatchFix(Findings[i])) count++;
                return count;
            }
        }

        internal static bool IsBatchFix(in ConvaiSetupFinding finding) =>
            finding.IsFixable && (finding.Severity == ConvaiModuleFindingSeverity.Error ||
                (finding.Severity == ConvaiModuleFindingSeverity.Warning && Tone == ConvaiSetupTone.Required));

        /// <summary>
        ///     The kit chip for this report's state: <c>Action Needed</c> for a blocker, otherwise
        ///     <c>Ready</c>. Embodiment is optional, so a warning is an offer and leaves it Ready.
        /// </summary>
        public ConvaiEditorChip Chip => ConvaiSetupStatus.Chip(true, WorstSeverity, Tone);

        /// <summary>The word on <see cref="Chip" />, for reports read as text (the MCP tools).</summary>
        public string HeaderStatus => Chip.Content.text;
    }
}
