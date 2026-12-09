using Convai.Domain.Embodiment.Modules;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Runtime.Diagnostics;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.BodyAnimation.Editor.Inspectors
{
    /// <summary>
    ///     The Body Animation component's inspector, and the module's primary product surface.
    ///     It has three states:
    ///     <list type="bullet">
    ///         <item><b>Setup</b> — freshly added. A preflight checklist and one button.</item>
    ///         <item><b>Needs Attention</b> — configured, but something regressed. Findings with fixes.</item>
    ///         <item><b>Ready</b> — the personality controls, a content summary, and live state.</item>
    ///     </list>
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Deliberately narrow: this carries the common path only — is the character ready, and how
    ///         does it feel. Content authoring (pools, the 26 locomotion slots, pointing directions, clip
    ///         preview) and the full ~100-field tuning surface live in the Body Animation editor window,
    ///         reached from the footer link. Cramming those in here is what makes component inspectors
    ///         unusable.
    ///     </para>
    ///     <para>
    ///         Drawn entirely with the shared Convai editor design system, so it reads as the same
    ///         product as the Actions inspectors and adapts to the Light editor skin — the flat renderer
    ///         this replaced hardcoded dark greys and drew dark blocks on a light background.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(ConvaiBodyAnimationController))]
    internal sealed class ConvaiBodyAnimationControllerEditor : ConvaiInspectorEditor
    {
        private const string SectionPersonality = "Personality";
        private const string SectionContent = "Content";
        private const string SectionAdvanced = "Advanced";
        private const int TraceTailLength = 4;

        private const string PurposeText =
            "Animates the whole character from code — idle variants, talk gestures while speaking, " +
            "walking and jogging with animated turns and stops, backend-triggered actions, and " +
            "pointing. No Animator Controller asset is needed.";

        private const string NotBuiltText = "The animation graph has not been built for this character yet.";

        private static readonly GUIContent PersonalityTitle = new("Personality");
        private static readonly GUIContent ContentTitle = new("Content");
        private static readonly GUIContent AdvancedTitle = new("Advanced");

        private static readonly GUIContent TileIdles = new("Idle", "Idle variants this character can rest in.");
        private static readonly GUIContent TileTalks = new("Talk", "Gesture clips played while the character speaks.");
        private static readonly GUIContent TileActions = new("Actions", "Backend-triggered animations this set provides.");

        private static readonly GUIContent SetUpButton = new(
            "Set Up This Character",
            "Assigns default content and optional movement so this character animates out of the box.");

        /// <summary>The setup button while a blocked check stops it: its own label, with the reason on hover.</summary>
        private static readonly GUIContent BlockedButton = new(
            SetUpButton.text,
            "Setup can assign content and add movement, but it cannot author a rig.");

        private static readonly GUIContent IncludeMovementToggle = new(
            "Include Movement (Walking, Turns, Stops)",
            "Adds NavMesh movement so the character can walk to places. Leave off for a stationary " +
            "character — it will still idle, talk, gesture, and point.");

        private static readonly GUIContent OpenEditorButton = new(
            "Open Body Animation Editor",
            "Clip pools, locomotion slots, pointing directions and the full tuning surface.");

        private SerializedProperty _profile;
        private SerializedProperty _animationSet;
        private SerializedProperty _config;
        private SerializedProperty _animatorOverride;
        private SerializedProperty _autoCreateConversationFlow;

        private bool _includeMovement = true;

        private readonly BodyAnimationSnapshot _snapshot = new();

        /// <summary>The findings worth acting on, the subset drawn above the sections.</summary>
        private readonly List<ConvaiSetupFinding> _issues = new();

        // Preflight and findings are evaluated on the template's throttled refresh, never per
        // section draw — the status chip and three sections all read the same snapshot.
        private ConvaiBodyAnimationReport _report;


        protected override string Title => "Body Animation";

        protected override string Subtitle => "Idle, talk, locomotion & gestures";

        protected override string Purpose => PurposeText;

        protected override ConvaiChipFacts? ChipFacts => _report.ChipFacts;
        protected override ConvaiSetupTone Tone => ConvaiBodyAnimationReport.Tone;
        protected override string TroubleshooterModuleId => ModuleIds.BodyAnimation;

        protected override void OnEnable()
        {
            base.OnEnable();
            _profile = serializedObject.FindProperty("profile");
            _animationSet = serializedObject.FindProperty("_animationSet");
            _config = serializedObject.FindProperty("_config");
            _animatorOverride = serializedObject.FindProperty("_animatorOverride");
            _autoCreateConversationFlow = serializedObject.FindProperty("_autoCreateConversationFlow");
        }

        protected override void OnRefresh()
        {
            var controller = (ConvaiBodyAnimationController)target;
            _report = ConvaiBodyAnimationReport.For(controller);
            _issues.Clear();
            if (!_report.IsConfigured) return;

            for (int i = 0; i < _report.Findings.Count; i++)
                if (_report.Findings[i].IsIssue)
                    _issues.Add(_report.Findings[i]);
        }

        /// <summary>
        ///     Findings sit above the section stack, not inside it. The house order for sections is
        ///     configuration, then live telemetry, then advanced — and a problem is none of those: it is
        ///     something to read before touching any of them, which is exactly what this hook is for.
        /// </summary>
        protected override void DrawHeaderExtras() => RunAfterPass(ConvaiSetupStatus.Boxes(_issues, Tone));

        protected override void DrawBody()
        {
            var controller = (ConvaiBodyAnimationController)target;

            if (!_report.Preflight.IsConfigured)
            {
                DrawSetupCheck(_report.Checks, _drawSetUpControls ??= DrawSetUpControls, BodyAnimationEditorStrings.SetupBlockedConsequence,
                    setUpResolvesWarnings: true);
                return;
            }

            DrawPersonalitySection(controller);
            DrawContentSection(controller);
            DrawAdvancedSection();
        }

        // ------------------------------------------------------------------ setup state

        /// <summary>
        ///     What a user sees the moment they add the component. Not a wall of empty object
        ///     fields — a checklist that states what is and is not ready before they press anything,
        ///     and one button.
        /// </summary>
        private System.Action _drawSetUpControls;

        private void DrawSetUpControls()
        {
            var controller = (ConvaiBodyAnimationController)target;
            bool blocked = _report.Preflight.HasBlocker;
            EditorGUILayout.Space(Theme.SpaceS);
            _includeMovement = EditorGUILayout.ToggleLeft(IncludeMovementToggle, _includeMovement);
            EditorGUILayout.Space(Theme.SpaceS);

            using (new EditorGUI.DisabledScope(blocked))
            {
                if (Theme.PrimaryButtonLayout(blocked ? BlockedButton : SetUpButton))
                {
                    // Setup may only assign a profile, which rebuilds nothing: refresh the
                    // checklist and chip as soon as it has run.
                    ConvaiBodyAnimationControllerEditor editor = this;
                    ConvaiBodyAnimationEditorWindow.RunSetup(controller, _includeMovement, () =>
                    {
                        if (editor == null) return;
                        editor.InvalidateRefresh();
                        editor.Repaint();
                    });
                }
            }

            // Without this the content row is the only place the next step appears, and a row detail
            // is a statement of fact, not an instruction. A project with no clips is the normal
            // starting point, so it gets a route out rather than a red mark.
            if (!blocked && _report.Preflight.NeedsContent)
            {
                Theme.WarningBox(
                    "No Animation Clips In This Project Yet",
                    "Setup will finish everything else on this character, but it needs clips before it " +
                    "can move. Use the Convai samples to get the ones the SDK provides (in a UPM install, " +
                    "import them from the Package Manager first), or build a set from a folder of your own clips.",
                    "Create Animation Set…",
                    ConvaiBodyAnimationSetBuilderWindow.Open);
            }
        }

        // ------------------------------------------------------------------ findings

        // ------------------------------------------------------------------ personality

        /// <summary>
        ///     The three controls that make one animation set read as different people, plus the
        ///     archetype presets. Everything here writes to the config asset, which may be shared —
        ///     see the sharing notice.
        /// </summary>
        private void DrawPersonalitySection(ConvaiBodyAnimationController controller)
        {
            ConvaiBodyAnimationConfig config = BodyAnimationSetupService.ResolveAssignedConfig(controller);

            // The summary names the asset this section's controls write — the config — which is
            // not the same asset as the Profile that routes it. Naming the Profile here would put
            // the wrong file's name over the sliders that change a different one.
            DrawSection(SectionPersonality, PersonalityTitle, Glyphs.Profile, () =>
            {
                using (ConvaiPersonalityBlockScope block = BodyAnimationPersonality.BeginBlock(config, controller))
                {
                    if (block.HasAsset)
                        BodyAnimationPersonality.DrawSliders(config,
                            BodyAnimationSetupService.ResolveAssignedSet(controller), controller);
                }
            }, summary: ConvaiEditorProfileField.Summarize(config, BodyAnimationPersonality.IsCustomized(config)));
        }

        // ------------------------------------------------------------------ content

        private void DrawContentSection(ConvaiBodyAnimationController controller)
        {
            ConvaiBodyAnimationSet set = BodyAnimationSetupService.ResolveAssignedSet(controller);

            // The set's name rides in the header summary — a collapsed section still says which
            // content this character is on. It used to be concatenated into the title instead,
            // which is the framework's summary slot done by hand.
            DrawSection(SectionContent, ContentTitle, Glyphs.Content, () =>
            {
                // The three routing fields come first, above the clip counts they explain. They
                // used to sit under the tiles, which put the fact that identifies this character
                // below a readout of what that fact produced.
                ConvaiEditorProfileField.Draw(_profile, BodyAnimationEditorStrings.ProfileField);
                EditorGUILayout.PropertyField(_animationSet, new GUIContent(
                    "Animation Set",
                    "The clips this character uses for idles, talking, and actions. Ignored when " +
                    "the Profile above is assigned."));
                EditorGUILayout.PropertyField(_config, new GUIContent(
                    "Body Animation Config",
                    "Tuning for how the character moves and reacts — speeds, transitions, and " +
                    "diagnostics. Ignored when the Profile above is assigned."));

                if (set == null)
                    return;

                EditorGUILayout.Space(Theme.SpaceM);
                using (new EditorGUILayout.HorizontalScope())
                {
                    Theme.StatTile(TileIdles, set.Idles.Count.ToString());
                    GUILayout.Space(Theme.SpaceS);
                    Theme.StatTile(TileTalks, set.Talks.Count.ToString());
                    GUILayout.Space(Theme.SpaceS);
                    Theme.StatTile(TileActions, set.Actions.Count.ToString());
                }

                EditorGUILayout.Space(Theme.SpaceS);
                GUILayout.Label($"{set.Listens.Count} listen · {set.Thinks.Count} think",
                    Theme.MicroLabel);
                Theme.WrappedLabel(BodyAnimationFixes.DescribeLocomotionCoverage(set),
                    Theme.CaptionWrapped);
            }, summary: set != null ? set.DisplayName : ConvaiEditorProfileField.BuiltInDefaultsSummary);
        }

        // ------------------------------------------------------------------ live

        /// <summary>Configured characters only: an unconfigured one shows its setup checklist instead.</summary>
        protected override bool HasLiveRows => _report.Preflight.IsConfigured;

        protected override void DrawLiveRows()
        {
            var controller = (ConvaiBodyAnimationController)target;
            if (!controller.IsRuntimeBuilt)
            {
                Theme.Paragraph(NotBuiltText, Theme.CaptionWrapped);
                return;
            }

            controller.CaptureSnapshot(_snapshot);

            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(ConvaiDialogueStateLabels.RowLabel, ConvaiDialogueStateLabels.Name(_snapshot.DialogueState), Theme.AccentBright);
                Theme.LiveCell(BodyAnimationEditorStrings.LiveLocomotionStateLabel,
                    string.IsNullOrEmpty(_snapshot.LocomotionState) ? "—" : _snapshot.LocomotionState,
                    Theme.StatusInfo);

                float slide = Mathf.Abs(_snapshot.AgentSpeed - _snapshot.AnimationSpeed);
                Theme.LiveCell(BodyAnimationEditorStrings.LiveFootSlideLabel, $"{slide:0.00} m/s",
                    slide > 0.35f ? Theme.StatusWarn : Theme.TextPrimary);
            }

            if (_snapshot.RecentTrace.Count == 0)
                return;

            EditorGUILayout.Space(Theme.SpaceXS);
            using (Theme.PanelScope(null, 0f))
            {
                int first = Mathf.Max(0, _snapshot.RecentTrace.Count - TraceTailLength);
                for (int i = first; i < _snapshot.RecentTrace.Count; i++)
                {
                    TraceEntry entry = _snapshot.RecentTrace[i];
                    GUILayout.Label($"[{entry.Time:0.0}s] {entry.Message}", Theme.MicroLabel);
                }
            }
        }

        // ------------------------------------------------------------------ advanced

        private void DrawAdvancedSection()
        {
            DrawSection(SectionAdvanced, AdvancedTitle, Glyphs.Contract, () =>
            {
                EditorGUILayout.PropertyField(_animatorOverride, new GUIContent(
                    "Animator Override",
                    "Explicit Animator target. Empty = the first Animator found in children."));
                EditorGUILayout.PropertyField(_autoCreateConversationFlow, new GUIContent(
                    "Auto-Add Conversation Flow",
                    "Automatically adds the component that detects when the character is speaking, " +
                    "so talking animations play with no extra setup."));
            }, defaultExpanded: false);
        }

        protected override void DrawFooter()
        {
            if (!_report.Preflight.IsConfigured) return;

            var controller = (ConvaiBodyAnimationController)target;
            // The only documented route to the deeper surface. Content authoring and the full
            // tuning surface live there, never here (see the class remarks).
            if (Theme.GhostButtonLayout(OpenEditorButton))
                ConvaiBodyAnimationEditorWindow.ShowFor(controller);
        }
    }
}
