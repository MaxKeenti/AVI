using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Diagnostics
{
    /// <summary>Draws setup rows and their verdict. A button press returns to its host for deferred execution.</summary>
    internal static class ConvaiSetupChecklist
    {
        internal const string Title = "Setup Check";
        internal const string SectionId = "SetupCheck";
        internal const string AllClear = "Everything here is set up.";
        private static readonly GUIContent Button = new();
        private static readonly Dictionary<int, string> BlockerTitles = new();

        internal static ConvaiFindingCommand DrawRows(IReadOnlyList<ConvaiSetupFinding> rows, ConvaiSetupTone tone,
            bool issuesOnly = false, bool setUpResolvesWarnings = false)
        {
            ConvaiFindingCommand pressed = default;
            if (rows == null) return pressed;
            for (int i = 0; i < rows.Count; i++)
            {
                ConvaiSetupFinding row = rows[i];
                if (issuesOnly && !row.IsIssue) continue;

                ConvaiSetupStatus.Row(row.Severity, row.Title, row.Message, tone);
                if (!OffersButton(row, setUpResolvesWarnings)) continue;
                Button.text = row.IsFixable ? row.FixLabel : row.OpenLabel;
                if (Theme.GhostButtonRow(Button) == 0)
                    pressed = new ConvaiFindingCommand(row.IsFixable ? ConvaiFindingCommandKind.Fix : ConvaiFindingCommandKind.Open, row);
                GUILayout.Space(Theme.SpaceM);
            }
            return pressed;
        }

        internal static bool OffersButton(in ConvaiSetupFinding row, bool setUpResolvesWarnings) =>
            (!setUpResolvesWarnings || row.Severity == ConvaiModuleFindingSeverity.Error)
            && ConvaiSetupStatus.TryGetAction(row, out _, out _);

        internal static bool HasIssue(IReadOnlyList<ConvaiSetupFinding> rows) =>
            ConvaiSetupStatus.Worst(rows) >= ConvaiModuleFindingSeverity.Warning;

        internal static string BlockerTitle(int blockingRows)
        {
            if (blockingRows == 1) return "One Thing Needs You First";
            if (!BlockerTitles.TryGetValue(blockingRows, out string title))
                BlockerTitles[blockingRows] = title = $"{blockingRows} Things Need You First";
            return title;
        }

        internal static void DrawVerdict(IReadOnlyList<ConvaiSetupFinding> rows, string consequence)
        {
            if (!HasIssue(rows))
            {
                Theme.WrappedLabel(AllClear, Theme.CaptionWrapped);
                return;
            }
            if (string.IsNullOrEmpty(consequence)) return;
            int blockers = 0;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Severity == ConvaiModuleFindingSeverity.Error) blockers++;
            if (blockers > 0) Theme.ErrorBox(BlockerTitle(blockers), consequence);
        }

        internal static Color? Accent(IReadOnlyList<ConvaiSetupFinding> rows, ConvaiSetupTone tone) =>
            ConvaiSetupStatus.SectionAccent(ConvaiSetupStatus.Worst(rows), tone);

        internal static string Summary(IReadOnlyList<ConvaiSetupFinding> rows, ConvaiSetupTone tone)
        {
            var worst = ConvaiSetupStatus.Worst(rows);
            if (worst == ConvaiModuleFindingSeverity.Warning && tone != ConvaiSetupTone.Required)
                return ConvaiSetupStatus.Word(worst, tone);
            return ConvaiSetupStatus.Chip(true, worst, tone).Content.text;
        }

        /// <summary>Applies the selected action after IMGUI finishes, then refreshes its host.</summary>
        internal static void RunLater(ConvaiFindingCommand command, Action rechecked, Func<bool> canRun = null)
        {
            if (!command.HasCommand) return;
            EditorApplication.delayCall += () =>
            {
                try
                {
                    if (canRun != null && !canRun()) return;
                    if (command.Kind == ConvaiFindingCommandKind.Open) command.Finding.Open?.Invoke();
                    else if (command.Kind == ConvaiFindingCommandKind.Fix)
                    {
                        Undo.IncrementCurrentGroup();
                        int group = Undo.GetCurrentGroup();
                        Undo.SetCurrentGroupName(command.Finding.FixLabel);
                        try { command.Finding.Fix?.Invoke(); }
                        finally { Undo.CollapseUndoOperations(group); }
                    }
                }
                finally
                {
                    ConvaiSetupHealthRegistry.Invalidate();
                    rechecked?.Invoke();
                }
            };
        }
    }
}
