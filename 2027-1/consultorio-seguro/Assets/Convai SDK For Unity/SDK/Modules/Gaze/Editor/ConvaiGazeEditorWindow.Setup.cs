using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.Gaze.Core;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>One capability row on the Setup tab: the model plus the checkbox's live state.</summary>
    internal struct GazeCapabilityInfoRow
    {
        public GazeCapabilityId Id;
        public string DisplayName;
        public string Description;
        public bool Present;
    }

    internal sealed partial class ConvaiGazeEditorWindow
    {
        private System.Action _drawCapabilityRows;
        private System.Action _drawRigReportLink;

        private void RefreshCapabilityRows()
        {
            Transform root = GazeSetupService.ResolveRoot(Target);
            // Reused scratch list: this used to allocate a fresh one inside the draw pass.
            List<GazeCapabilityInfo> infos = _capabilityScratch;
            GazeCapabilities.Evaluate(root, infos);

            for (int i = 0; i < infos.Count; i++)
            {
                _capabilityRows.Add(new GazeCapabilityInfoRow
                {
                    Id = infos[i].Id,
                    DisplayName = infos[i].DisplayName,
                    Description = infos[i].Description,
                    Present = infos[i].IsPresent
                });
            }
        }

        private void DrawSetupMode()
        {
            DrawSetupBody(_report.Preflight.Checks, _report.Findings, _report.Preflight.IsFunctional,
                GazeEditorStrings.SetupBlockedConsequence);
            ConvaiEditorSections.Draw(StateOwner, "OptionalComponents", GazeEditorStrings.SetupExtrasTitle,
                ConvaiEditorGlyphs.Discovery, _drawCapabilityRows ??= DrawCapabilityRows);
            ConvaiEditorSections.Draw(StateOwner, "RigReport", GazeEditorStrings.SetupRigTitle,
                ConvaiEditorGlyphs.Validation, _drawRigReportLink ??= DrawRigReportLink);
        }

        /// <summary>Reused button content for labels that come from data — a fix, a bone, a scene object.</summary>
        private static readonly GUIContent ButtonScratch = new();

        // ------------------------------------------------------------------ capabilities

        /// <summary>
        ///     The direct answer to "what are the other components, and do I need them?" — every
        ///     optional capability as a checkbox with one sentence, and never a class name.
        /// </summary>
        private void DrawCapabilityRows()
        {
            DrawText(GazeEditorStrings.SetupExtrasBody);
            GUILayout.Space(ConvaiEditorTheme.SpaceXS);

            for (int i = 0; i < _capabilityRows.Count; i++)
            {
                GazeCapabilityInfoRow row = _capabilityRows[i];

                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    bool next = EditorGUILayout.ToggleLeft(
                        new GUIContent(row.DisplayName, row.Description), row.Present);
                    if (EditorGUI.EndChangeCheck()) ToggleCapability(row.Id, next);

                    // Laid out rather than drawn into a fixed 14px row: a description that wraps
                    // to a second line was cut off and ran into the next checkbox.
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(ToggleLabelIndent);
                        ConvaiEditorTheme.WrappedLabel(row.Description, ConvaiEditorTheme.CaptionWrapped);
                    }
                }
            }
        }

        /// <summary>
        ///     Where a left toggle's label starts, so a hint lines up under the label rather than
        ///     under the checkbox. A position set by Unity's toggle, not a gap on the spacing scale.
        /// </summary>
        private const float ToggleLabelIndent = 18f;

        private void ToggleCapability(GazeCapabilityId id, bool wanted)
        {
            var selection = new List<GazeCapabilityId>(_capabilityRows.Count);
            for (int i = 0; i < _capabilityRows.Count; i++)
            {
                GazeCapabilityInfoRow row = _capabilityRows[i];
                bool keep = row.Id == id ? wanted : row.Present;
                if (keep) selection.Add(row.Id);
            }

            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(wanted ? "Add Gaze Feature" : "Remove Gaze Feature");
            GazeSetupService.ApplyCapabilities(Target, selection, null);
            Undo.CollapseUndoOperations(undoGroup);
        }

        // ------------------------------------------------------------------ rig report

        /// <summary>
        ///     The bones and the head's facing direction are reported once, by the Embodiment
        ///     window's rig report, for every feature that needs them.
        /// </summary>
        private void DrawRigReportLink()
        {
            DrawText(GazeEditorStrings.SetupRigBody);
            GUILayout.Space(ConvaiEditorTheme.SpaceXS);

            if (ConvaiEditorTheme.GhostButtonRow(OpenRigReportContent) != 0) return;

            Transform root = GazeSetupService.ResolveRoot(Target);
            EditorApplication.delayCall += () =>
            {
                if (root != null) Selection.activeGameObject = root.gameObject;
                // A menu path rather than a type: the Embodiment editor assembly references this one.
                EditorApplication.ExecuteMenuItem(ConvaiEditorMenu.EmbodimentEditor);
            };
        }

        private static readonly GUIContent OpenRigReportContent = new("Open Embodiment Editor");
    }
}
