using Convai.Editor.AI;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Diagnostics
{
    /// <summary>What the user asked a finding row to do. Nothing else about a row is interactive.</summary>
    internal enum ConvaiFindingCommandKind
    {
        None,
        Fix,
        Locate,
        Open,
        Docs
    }

    /// <summary>
    ///     A press on a finding row, returned rather than executed.
    /// </summary>
    /// <remarks>
    ///     Rows report; the window acts, after the layout pass is over. Running a fix from inside the
    ///     draw call mutates the very scene the pass is measuring, so the Repaint event lays out
    ///     against content the Layout event never saw — the classic IMGUI "layout mismatch" fault, and
    ///     the reason a hand-rolled row that fixes in place has to <c>break</c> out of its own loop.
    ///     Returning the command makes that whole class of bug unrepresentable.
    /// </remarks>
    internal readonly struct ConvaiFindingCommand
    {
        internal ConvaiFindingCommand(ConvaiFindingCommandKind kind, ConvaiSetupFinding finding)
        {
            Kind = kind;
            Finding = finding;
        }

        internal ConvaiFindingCommandKind Kind { get; }

        internal ConvaiSetupFinding Finding { get; }

        internal bool HasCommand => Kind != ConvaiFindingCommandKind.None;
    }

    /// <summary>
    ///     The one way a Convai finding is drawn, and the one place a capability's readiness is turned
    ///     into a colour. Severity becomes a word, a tint or a chip through <see cref="ConvaiSetupStatus" />.
    /// </summary>
    /// <remarks>
    ///     Every surface that reports setup health renders through this: the Troubleshooter's module
    ///     sections, its scene list, and the header chips that lead to them. When each surface mapped
    ///     severity to a colour itself, the same finding was amber in one place and red in another —
    ///     which is the specific way a status system stops being believed.
    /// </remarks>
    internal static class ConvaiFindingView
    {
        private static readonly GUIContent ShowMeContent = new(
            "Show Me", "Select this in the Hierarchy and highlight it.");

        private static readonly GUIContent LearnMoreContent = new("Learn More", "Open the documentation.");

        #region Palette

        /// <summary>
        ///     The colour of a whole capability, which is not the same question as the colour of a
        ///     finding.
        /// </summary>
        /// <remarks>
        ///     A capability with nothing to fix is not necessarily healthy: <b>Not Set Up</b> and
        ///     <b>Nothing Will Happen Yet</b> both report zero issues, and drawing them in the same
        ///     brand green as a working one tells a beginner their character is fine when it will do
        ///     nothing. Absence is muted, inertness is amber, and only <see cref="ConvaiCapabilityReadiness.Working" />
        ///     earns the accent.
        /// </remarks>
        internal static Color Tint(ConvaiSetupHealthResult result)
        {
            if (result.ErrorCount > 0) return ConvaiSetupStatus.Tint(ConvaiModuleFindingSeverity.Error);
            if (result.WarningCount > 0) return ConvaiSetupStatus.Tint(ConvaiModuleFindingSeverity.Warning, result.Tone);

            return result.Readiness switch
            {
                ConvaiCapabilityReadiness.NotInstalled => Theme.TextMuted,
                ConvaiCapabilityReadiness.Blocked => ConvaiSetupStatus.Tint(ConvaiModuleFindingSeverity.Error),
                ConvaiCapabilityReadiness.Inert => ConvaiSetupStatus.Tint(ConvaiModuleFindingSeverity.Warning, result.Tone),
                _ => Theme.Accent
            };
        }

        /// <summary>The colour of a whole character, for a scene-list row.</summary>
        internal static Color Tint(ConvaiSetupHealthSnapshot snapshot) => ConvaiSetupStatus.Tint(Worst(snapshot));

        /// <summary>The chip of a whole character, for the Troubleshooter's hero.</summary>
        internal static ConvaiEditorChip Chip(ConvaiSetupHealthSnapshot snapshot) =>
            ConvaiSetupStatus.Chip(true, Worst(snapshot));

        /// <summary>
        ///     A character's worst actionable finding. A required capability that is set up but will do nothing yet
        ///     counts as a warning, so the character is never shown as ready while it is inert.
        /// </summary>
        private static ConvaiModuleFindingSeverity Worst(ConvaiSetupHealthSnapshot snapshot) =>
            snapshot.ErrorCount > 0 ? ConvaiModuleFindingSeverity.Error
            : snapshot.IssueCount > 0 || snapshot.HasRequiredInertModule ? ConvaiModuleFindingSeverity.Warning
            : ConvaiModuleFindingSeverity.Ok;

        /// <summary>
        ///     What a capability's section says on its right-hand side when collapsed — one phrase, in
        ///     the shared chip vocabulary, never a code word.
        /// </summary>
        internal static string Summary(ConvaiSetupHealthResult result)
        {
            if (result.IssueCount > 0)
                return ConvaiEditorChips.ToFix(result.IssueCount);

            if (result.SuggestionCount > 0)
                return ConvaiSetupStatus.Word(ConvaiModuleFindingSeverity.Warning, result.Tone);

            return result.Readiness switch
            {
                ConvaiCapabilityReadiness.NotInstalled => ConvaiEditorChips.NotSetUp.Content.text,
                ConvaiCapabilityReadiness.Blocked => ConvaiSetupStatus.Word(ConvaiModuleFindingSeverity.Error),
                ConvaiCapabilityReadiness.Inert => "Nothing Will Happen Yet",
                _ => ConvaiEditorChips.Ready.Content.text
            };
        }

        #endregion

        /// <summary>
        ///     Draws one finding — severity bar, headline, message, and the things the user can do
        ///     about it — and returns what they pressed.
        /// </summary>
        /// <param name="flash">
        ///     Outlines the row, for a finding the user arrived at from a status chip. It is how a deep
        ///     link says "this one", and it is drawn over the panel rather than under it.
        /// </param>
        internal static ConvaiFindingCommand Draw(in ConvaiFindingRowView row, bool flash)
        {
            ConvaiSetupFinding finding = row.Finding;
            var command = new ConvaiFindingCommand(ConvaiFindingCommandKind.None, finding);
            Rect panel;
            using (var scope = Theme.PanelScope(row.Tint))
            {
                panel = scope.Rect;
                // Every string here was composed when the report was built, not now: this method runs on
                // every mouse move over the window.
                GUILayout.Label(row.Headline, Theme.CardName);
                Theme.WrappedLabel(row.Message, Theme.BodyWrapped);

                if (row.LocateHint != null)
                    GUILayout.Label(row.LocateHint, Theme.MicroLabel);

                if (HasAnyAction(finding))
                {
                    GUILayout.Space(Theme.SpaceS);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.FlexibleSpace();

                        if (row.FixButton != null && Button(row.FixButton))
                            command = new ConvaiFindingCommand(ConvaiFindingCommandKind.Fix, finding);

                        if (row.OpenButton != null && Button(row.OpenButton))
                            command = new ConvaiFindingCommand(ConvaiFindingCommandKind.Open, finding);

                        if (finding.CanLocate && Button(ShowMeContent))
                            command = new ConvaiFindingCommand(ConvaiFindingCommandKind.Locate, finding);

                        if (!string.IsNullOrEmpty(finding.DocsUrl) && Button(LearnMoreContent))
                            command = new ConvaiFindingCommand(ConvaiFindingCommandKind.Docs, finding);
                    }
                }
            }

            if (flash && Event.current.type == EventType.Repaint)
                Theme.StrokeRounded(panel, Theme.AccentBright, Theme.PanelRadius, 2f);

            return command;
        }

        private static bool HasAnyAction(ConvaiSetupFinding finding) =>
            finding.IsFixable || finding.CanOpen || finding.CanLocate || !string.IsNullOrEmpty(finding.DocsUrl);

        private static bool Button(GUIContent content)
        {
            bool pressed = Theme.GhostButtonInline(content);
            GUILayout.Space(Theme.SpaceS);
            return pressed;
        }
    }
}
