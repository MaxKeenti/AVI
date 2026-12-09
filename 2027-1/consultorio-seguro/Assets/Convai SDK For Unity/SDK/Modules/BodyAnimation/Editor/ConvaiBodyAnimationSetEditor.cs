using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Editor.Ownership;
using Convai.Modules.BodyAnimation.Data;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Inspector for <see cref="ConvaiBodyAnimationSet" />: a content summary as stat tiles and a
    ///     validation report above the property drawers, so authoring problems (missing clips, loop
    ///     flags, alias collisions) surface without entering play mode.
    /// </summary>
    /// <remarks>
    ///     Shares one finding model with the Troubleshooter window and the controller inspector, so an
    ///     authoring problem reads identically wherever the user happens to find it — and now shares
    ///     one design system with them too.
    /// </remarks>
    [CustomEditor(typeof(ConvaiBodyAnimationSet))]
    internal sealed class ConvaiBodyAnimationSetEditor : ConvaiInspectorEditor
    {
        private static readonly GUIContent TileIdles = new("Idle", "Valid idle entries in this set.");
        private static readonly GUIContent TileTalks = new("Talk", "Valid talk entries in this set.");
        private static readonly GUIContent TileLocomotion = new("Move", "Assigned locomotion clips.");
        private static readonly GUIContent TileActions = new("Actions", "Valid action entries in this set.");

        // "Measure Clips", the same words the editor window's Content mode uses for the same run.
        // With the menu entry retired, these two buttons are the only ways in, so calling one of
        // them something else would read as a second, different tool.
        private static readonly GUIContent AnalyzeButton = new(
            "Measure Clips",
            "Samples every assigned locomotion clip and fills authored speed/distance/yaw curves and " +
            "foot plants (required for zero-slide NavMesh sync).");

        private static readonly GUIContent BootstrapButton = new(
            "Suggest Talk Phrases",
            "For talk entries with no phrases, creates three editable phrases. Preview and refine " +
            "the boundaries for the source performance before shipping.");

        private const string SectionTools = "ContentTools";
        private static readonly GUIContent ToolsTitle = new("Content Tools");

        private readonly List<ConvaiSetupFinding> _findings = new();
        private readonly List<(string slot, LocomotionClip clip)> _assignedLocomotion = new();

        private ConvaiModuleFindingSeverity _worst;

        protected override string Title => "Body Animation Set";

        protected override string Subtitle => "Animation content";

        protected override string Purpose => "The clips a character animates from: idles, talk gestures, movement and actions.";
        protected override ConvaiSetupTone Tone => ConvaiBodyAnimationReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, _worst);

        protected override void OnRefresh()
        {
            var set = (ConvaiBodyAnimationSet)target;
            BodyAnimationTroubleshooter.EvaluateSetAsset(set, _findings);
            for (int i = 0; i < _findings.Count; i++)
            {
                ConvaiSetupFinding finding = _findings[i];
                if (!finding.IsFixable) continue;
                System.Action fix = GuardsSdkAsset ? null : () => EditorApplication.delayCall += () =>
                {
                    if (set == null || ConvaiAssetOwnership.IsSdkAsset(set)) return;
                    finding.Fix();
                    if (this != null)
                    {
                        InvalidateRefresh();
                        Repaint();
                    }
                };
                _findings[i] = new ConvaiSetupFinding(finding.Id, finding.Severity, finding.Title, finding.Message,
                    fix == null ? null : finding.FixLabel, fix, finding.FixPreview, finding.Locate, finding.LocateHint,
                    finding.DocsUrl, finding.OpenLabel, finding.Open, finding.OpenHint);
            }
            // The same findings and tone as the Body Animation Editor and the controller inspector.
            _worst = ConvaiSetupStatus.Worst(_findings);
        }

        protected override void DrawHeaderExtras()
        {
            var set = (ConvaiBodyAnimationSet)target;

            DrawSummaryTiles(set);
            DrawFindings();
        }

        protected override void DrawBody()
        {
            DrawTools((ConvaiBodyAnimationSet)target);
            DrawGeneratedSections();
        }

        private void DrawSummaryTiles(ConvaiBodyAnimationSet set)
        {
            set.Locomotion.CollectAssigned(_assignedLocomotion);

            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.StatTile(TileIdles, Count(set.Idles, e => e != null && e.IsValid).ToString());
                GUILayout.Space(Theme.SpaceS);
                Theme.StatTile(TileTalks, Count(set.Talks, e => e != null && e.IsValid).ToString());
                GUILayout.Space(Theme.SpaceS);
                Theme.StatTile(TileLocomotion, _assignedLocomotion.Count.ToString());
                GUILayout.Space(Theme.SpaceS);
                Theme.StatTile(TileActions, Count(set.Actions, e => e != null && e.IsValid).ToString());
            }

            EditorGUILayout.Space(Theme.SpaceM);
        }

        /// <summary>
        ///     Renders the shared finding model. Findings that carry a mechanical repair get their
        ///     Fix button here too, so the user never has to leave the asset to resolve them.
        /// </summary>
        private void DrawFindings()
        {
            if (ConvaiSetupStatus.Worst(_findings) == ConvaiModuleFindingSeverity.Ok)
            {
                Theme.InfoBox("Content Validated", "No authoring problems were found in this set.");
                return;
            }

            RunAfterPass(ConvaiSetupStatus.Boxes(_findings, Tone));
        }

        /// <remarks>
        ///     Measure Clips runs after the pass: it asks before it overwrites, and a dialog opened
        ///     inside the section's layout group would corrupt it.
        /// </remarks>
        private void DrawTools(ConvaiBodyAnimationSet set)
        {
            DrawSection(SectionTools, ToolsTitle, ConvaiEditorGlyphs.Content, () =>
            {
                if (Theme.GhostButtonLayout(AnalyzeButton))
                {
                    EditorApplication.delayCall += () =>
                    {
                        if (set != null) ClipMotionAnalyzer.AnalyzeSet(set);
                    };
                }

                EditorGUILayout.Space(Theme.SpaceXS);

                if (Theme.GhostButtonLayout(BootstrapButton))
                {
                    int changed = TalkFragmentSuggestionUtility.Generate(set);
                    ConvaiEditorFeedback.Toast(changed > 0
                        ? $"Created editable phrase suggestions for {changed} talk clip(s). Preview and refine their safe boundaries."
                        : "No eligible talk entry was found. Entries may already have fragments.");
                }
            });
        }

        private static int Count<T>(IReadOnlyList<T> list, System.Predicate<T> predicate)
        {
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (predicate(list[i])) count++;
            }

            return count;
        }
    }
}
