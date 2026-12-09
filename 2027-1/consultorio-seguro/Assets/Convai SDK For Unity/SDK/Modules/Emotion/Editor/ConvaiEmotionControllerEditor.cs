using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Embodiment.Semantics;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using UnityEditor;
using UnityEngine;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     The Emotion component's inspector, and the module's primary product surface.
    ///     It has three states:
    ///     <list type="bullet">
    ///         <item><b>Not Set Up</b> — freshly added. A preflight checklist and one button.</item>
    ///         <item><b>Needs Attention</b> — configured, but something is wrong. Findings with fixes.</item>
    ///         <item><b>Ready</b> — the personality controls, and live state.</item>
    ///     </list>
    /// </summary>
    /// <remarks>
    ///     Deliberately narrow: this carries the common path only — is the character ready, and what
    ///     kind of person is it. The full settings surface, the expression content and the deeper
    ///     live monitor live in the Emotion editor window, reached from the footer link. Cramming
    ///     those in here is what makes component inspectors unusable.
    /// </remarks>
    [CustomEditor(typeof(ConvaiEmotionController))]
    internal sealed class ConvaiEmotionControllerEditor : ConvaiInspectorEditor
    {
        private const string SectionPersonality = "Personality";
        private const string SectionAdvanced = "Advanced";

        private static readonly GUIContent SetUpButton = new(
            "Set Up Emotions", "Creates and assigns an Emotion Profile for this character.");

        /// <summary>The setup button while a blocked check stops it: its own label, with the reason on hover.</summary>
        private static readonly GUIContent BlockedButton = new(
            SetUpButton.text,
            "Setup cannot give the character a face or move it onto a Convai character.");

        private static readonly GUIContent TryItButton = new(
            "Try It", "Holds this expression on the live character so you can see it.");

        private static readonly GUIContent StopButton = new(
            "Stop", "Releases the held expression and returns to normal reactions.");

        private static readonly GUIContent OpenEditorButton = new(
            "Open Emotion Editor",
            "Opens the Emotion Editor: the full settings surface, expression content and the deeper " +
            "live monitor.");


        private static readonly GUIContent FaceRigLabel = new("Rig Type");

        private const string InitialMoodUseProfileOption = "(Use the profile's resting mood)";
        private const string InitialMoodNoneOption = "Neutral — no resting mood";


        private SerializedProperty _detectionMode;
        private SerializedProperty _profile;
        private SerializedProperty _lockEmotion;
        private SerializedProperty _lockedEmotionLabel;
        private SerializedProperty _lockedIntensity;
        private SerializedProperty _initialMoodLabel;
        private SerializedProperty _initialMoodIntensity;
        private SerializedProperty _actionSuccessMoodLabel;
        private SerializedProperty _actionFailureMoodLabel;
        private SerializedProperty _actionMoodIntensity;
        private SerializedProperty _actionMoodHoldSeconds;
        private SerializedProperty _actionMoodTransitionSeconds;

        private CharacterDemeanor _setupCharacterType = CharacterDemeanor.Warm;

        // Transient authoring aid, deliberately not serialized.
        private string _previewEmotionLabel;
        private float _previewIntensity = 1f;

        protected override void OnEnable()
        {
            base.OnEnable();
            _detectionMode = serializedObject.FindProperty("detectionMode");
            _profile = serializedObject.FindProperty("profile");
            _lockEmotion = serializedObject.FindProperty("lockEmotion");
            _lockedEmotionLabel = serializedObject.FindProperty("lockedEmotionLabel");
            _lockedIntensity = serializedObject.FindProperty("lockedIntensity");
            _initialMoodLabel = serializedObject.FindProperty("initialMoodLabel");
            _initialMoodIntensity = serializedObject.FindProperty("initialMoodIntensity");
            _actionSuccessMoodLabel = serializedObject.FindProperty("actionSuccessMoodLabel");
            _actionFailureMoodLabel = serializedObject.FindProperty("actionFailureMoodLabel");
            _actionMoodIntensity = serializedObject.FindProperty("actionMoodIntensity");
            _actionMoodHoldSeconds = serializedObject.FindProperty("actionMoodHoldSeconds");
            _actionMoodTransitionSeconds = serializedObject.FindProperty("actionMoodTransitionSeconds");
        }

        // Preflight, findings and the scene lookups the draw paths need are refreshed together in
        // OnRefresh, so the status chip and every section read the same snapshot.
        private ConvaiEmotionReport _report;

        /// <summary>The findings that count as work, the only ones drawn above the sections.</summary>
        private readonly List<ConvaiSetupFinding> _issues = new(4);

        private ConvaiModuleFindingSeverity _worst;

        private bool _hasOtherCharacters;
        private bool _hasActionDispatcher;

        protected override string Title => "Emotion";

        protected override string Subtitle => "Facial expression, mood and reactions";

        protected override string Purpose =>
            "Gives the character a face that reacts to the conversation — expressions as it " +
            "speaks and listens, a resting mood it settles back to, and small movements so it " +
            "never looks frozen.";

        protected override ConvaiChipFacts? ChipFacts => _report.ChipFacts;
        protected override ConvaiSetupTone Tone => ConvaiEmotionReport.Tone;
        protected override string TroubleshooterModuleId => ModuleIds.Emotion;

        protected override void OnRefresh()
        {
            var controller = (ConvaiEmotionController)target;
            _report = ConvaiEmotionReport.For(controller);
            _hasOtherCharacters = EmotionPersonality.HasOtherCharacters(controller);
            _hasActionDispatcher = EmotionTroubleshooter.HasActionDispatcher(controller);

            _issues.Clear();
            if (_report.IsConfigured)
            {
                for (int i = 0; i < _report.Findings.Count; i++)
                    if (_report.Findings[i].IsIssue) _issues.Add(_report.Findings[i]);
            }
            _worst = _report.IsConfigured ? _report.Worst : ConvaiModuleFindingSeverity.Ok;
        }

        /// <summary>
        ///     Findings sit above the section stack, not inside it. The house order for sections is
        ///     configuration, then live telemetry, then advanced — and a problem is none of those: it is
        ///     something to read before touching any of them, which is exactly what this hook is for.
        /// </summary>
        protected override void DrawHeaderExtras()
        {
            if (!_report.Preflight.IsConfigured || _worst < ConvaiModuleFindingSeverity.Warning) return;

            RunAfterPass(ConvaiSetupStatus.Boxes(_issues, Tone));
        }

        protected override void DrawBody()
        {
            var controller = (ConvaiEmotionController)target;

            if (!_report.Preflight.IsConfigured)
                DrawSetupCheck(_report.Preflight.Checks, _drawSetUpControls ??= DrawSetUpControls, EmotionEditorStrings.SetupBlockedConsequence,
                    setUpResolvesWarnings: true);
            else
            {
                DrawPersonalitySection(controller);
                DrawAdvancedSection(controller, _report.Preflight);
            }
        }

        // ------------------------------------------------------------------ setup state

        /// <summary>
        ///     What a user sees the moment they add the component. Not a wall of empty object
        ///     fields — a checklist that states what is and is not ready before they press
        ///     anything, and one button.
        /// </summary>
        private System.Action _drawSetUpControls;

        private void DrawSetUpControls()
        {
            var controller = (ConvaiEmotionController)target;
            _setupCharacterType = ConvaiEmotionEditorWindow.DrawCharacterTypePicker(_setupCharacterType);
            bool blocked = _report.Preflight.HasBlocker;
            using (new EditorGUI.DisabledScope(blocked))
            {
                if (Theme.PrimaryButtonLayout(blocked ? BlockedButton : SetUpButton))
                    ConvaiEmotionEditorWindow.RunSetup(controller, _setupCharacterType, () =>
                    {
                        if (this == null) return;
                        InvalidateRefresh();
                        Repaint();
                    });
            }
        }

        // ------------------------------------------------------------------ personality

        /// <summary>
        ///     The controls that make one emotion system read as different people. Everything here
        ///     writes to the profile asset, which may be shared — see the sharing notice.
        /// </summary>
        private void DrawPersonalitySection(ConvaiEmotionController controller)
        {
            ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(controller);

            DrawSection(SectionPersonality, "Personality", ConvaiEditorGlyphs.Profile, () =>
            {
                ConvaiEditorProfileField.Draw(_profile, EmotionEditorStrings.ProfileField);

                using (ConvaiPersonalityBlockScope block = EmotionPersonality.BeginBlock(profile, controller))
                {
                    if (block.HasAsset) EmotionPersonality.DrawControls(profile, _hasOtherCharacters, controller);
                }
            }, summary: ConvaiEditorProfileField.Summarize(profile, EmotionPersonality.IsCustomized(profile)));
        }

        // ------------------------------------------------------------------ live

        /// <summary>Only a set-up character has a live expression to read or preview.</summary>
        protected override bool HasLiveRows => _report.Preflight.IsConfigured;

        protected override void DrawLiveRows()
        {
            var controller = (ConvaiEmotionController)target;
            EmotionReading current = controller.Current;
            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(EmotionEditorStrings.LiveFeeling, current.DominantLabel,
                    current.IsNeutral ? Theme.StatusIdle : Theme.AccentBright, 110f, !current.IsNeutral);
                Theme.LiveCell(EmotionEditorStrings.LiveStrength, current.DominantScore.ToString("0.00"),
                    current.DominantScore > 0.1f ? Theme.AccentBright : Theme.StatusIdle, 90f);
                Theme.LiveCell(EmotionEditorStrings.LiveMood, current.MoodLabel,
                    current.MoodScore > 0.01f ? Theme.StatusInfo : Theme.StatusIdle, 110f);
                Theme.LiveCell(EmotionEditorStrings.LiveHeldFor, $"{current.DominantHoldSeconds:0.0}s", Theme.TextPrimary, 80f);
            }

            DrawPreviewRow(controller);
        }

        /// <summary>
        ///     A one-off preview row calling the controller's public
        ///     <see cref="ConvaiEmotionController.LockEmotion" />/
        ///     <see cref="ConvaiEmotionController.UnlockEmotion" /> on the live instance. Part of the
        ///     Live rows, so it only exists in Play Mode.
        /// </summary>
        private void DrawPreviewRow(ConvaiEmotionController controller)
        {
            EditorGUILayout.Space(Theme.SpaceXS);
            using (new EditorGUILayout.HorizontalScope())
            {
                ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(controller);
                string[] labels = BuildEmotionLabels(profile, _previewEmotionLabel);
                int currentIndex = IndexOfLabel(labels, _previewEmotionLabel);
                if (currentIndex < 0) currentIndex = 0;

                int nextIndex = EditorGUILayout.Popup(
                    currentIndex, EmotionLabelCatalog.DisplayNames(labels), GUILayout.MinWidth(100));
                if (nextIndex >= 0 && nextIndex < labels.Length) _previewEmotionLabel = labels[nextIndex];

                _previewIntensity = EditorGUILayout.Slider(_previewIntensity, 0f, 1f, GUILayout.MinWidth(90));

                float tryWidth = Theme.GhostButtonWidth(TryItButton);
                Rect tryRect = GUILayoutUtility.GetRect(tryWidth, 20f, GUILayout.Width(tryWidth));
                if (Theme.GhostButton(tryRect, TryItButton))
                {
                    string label = string.IsNullOrWhiteSpace(_previewEmotionLabel)
                        ? "neutral"
                        : _previewEmotionLabel;
                    controller.LockEmotion(label, _previewIntensity);
                }

                using (new EditorGUI.DisabledScope(!_lockEmotion.boolValue))
                {
                    float stopWidth = Theme.GhostButtonWidth(StopButton);
                    Rect stopRect = GUILayoutUtility.GetRect(stopWidth, 20f, GUILayout.Width(stopWidth));
                    if (Theme.GhostButton(stopRect, StopButton))
                        controller.UnlockEmotion();
                }
            }
        }

        // ------------------------------------------------------------------ advanced

        private void DrawAdvancedSection(ConvaiEmotionController controller, in EmotionPreflight preflight)
        {
            RigConventionDescription rig = Describe(in preflight);

            DrawSection(SectionAdvanced, "Advanced", ConvaiEditorGlyphs.Contract, () =>
            {
                DrawDetectionMode();

                EditorGUILayout.Space(Theme.SpaceXS);
                Theme.KeyValueRow(FaceRigLabel, rig.Text);
                if (rig.Warn)
                    Theme.InfoBox("Unrecognized Face Rig",
                        "Convai could not match this character's blendshape names to a convention it " +
                        "knows, so expressions will be limited. Assign a Custom Rig Convention Map " +
                        "to map them yourself.");

                EditorGUILayout.Space(Theme.SpaceXS);
                DrawInitialMood(controller);

                EditorGUILayout.Space(Theme.SpaceXS);
                DrawHoldExpression(controller);

                EditorGUILayout.Space(Theme.SpaceXS);
                DrawMoodAfterActions();
            }, defaultExpanded: false);
        }

        private readonly struct RigConventionDescription
        {
            internal RigConventionDescription(string text, bool warn)
            {
                Text = text;
                Warn = warn;
            }

            internal string Text { get; }
            internal bool Warn { get; }
        }

        private static RigConventionDescription Describe(in EmotionPreflight preflight)
        {
            if (preflight.Convention == Domain.Embodiment.Semantics.RigConvention.Unknown)
                return new RigConventionDescription("Not recognized", true);

            return new RigConventionDescription(
                $"{EmotionSetupService.DescribeConvention(preflight.Convention)} " +
                $"({Mathf.RoundToInt(preflight.ConventionConfidence * 100f)}% match)",
                false);
        }

        /// <summary>
        ///     Detection as three plain choices, followed by what the selected one actually does.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The enum's own names — <c>Nrclex</c>, <c>Llm</c> — are the wire contract and stay
        ///         exactly as they are; neither means anything to the person choosing. The mapping
        ///         between what is shown and what is written lives in
        ///         <see cref="EmotionDetectionModes" />, never inferred from the enum's declaration
        ///         order: doing that shipped the two providers swapped.
        ///     </para>
        ///     <para>
        ///         Both live modes are a genuine choice rather than a good one and a lesser one, so
        ///         the description below the picker states what the selected mode is better at
        ///         <em>and</em> what it gives up, and it is always visible — this is a decision a
        ///         user should be able to revisit without leaving the Inspector.
        ///     </para>
        /// </remarks>
        private void DrawDetectionMode()
        {
            var currentMode = (EmotionDetectionMode)_detectionMode.intValue;
            int currentIndex = EmotionDetectionModes.IndexOf(currentMode);

            int nextIndex = Theme.LabeledSegments(
                EmotionEditorStrings.DetectionField, EmotionDetectionModes.Options, currentIndex, _detectionMode);

            EmotionDetectionMode nextMode = EmotionDetectionModes.ValueAt(nextIndex);
            if (nextMode != currentMode) _detectionMode.intValue = (int)nextMode;

            if (nextMode == EmotionDetectionMode.Off)
            {
                Theme.InfoBox("Emotions Off", EmotionDetectionModes.DescriptionFor(nextMode));
                return;
            }

            Theme.WrappedLabel(EmotionDetectionModes.DescriptionFor(nextMode), Theme.CaptionWrapped);
        }

        /// <summary>
        ///     Per-character resting-mood override, shown as a dropdown with the two meaningful
        ///     special cases spelled out, plus an always-visible line resolving which one actually
        ///     wins.
        /// </summary>
        private void DrawInitialMood(ConvaiEmotionController controller)
        {
            ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(controller);
            string currentLabel = _initialMoodLabel.stringValue;
            string[] labels = BuildEmotionLabels(profile, currentLabel);

            var options = new List<string>(labels.Length + 2)
                { InitialMoodUseProfileOption, InitialMoodNoneOption };
            for (int i = 0; i < labels.Length; i++)
            {
                if (string.Equals(labels[i], "neutral", System.StringComparison.OrdinalIgnoreCase)) continue;
                options.Add(labels[i]);
            }

            bool forcedNeutral = !string.IsNullOrWhiteSpace(currentLabel) &&
                string.Equals(currentLabel, "neutral", System.StringComparison.OrdinalIgnoreCase);

            int currentIndex = 0;
            if (forcedNeutral) currentIndex = 1;
            else if (!string.IsNullOrWhiteSpace(currentLabel))
            {
                int found = IndexOfLabel(options, currentLabel);
                if (found > 0) currentIndex = found;
            }

            // The two leading entries are this dropdown's own wording, not emotion names, so only
            // the emotions themselves are capitalized for display.
            string[] shown = options.ToArray();
            for (int i = 2; i < shown.Length; i++) shown[i] = EmotionLabelCatalog.DisplayName(shown[i]);

            int nextIndex = EditorGUILayout.Popup(
                new GUIContent("This Character Rests At",
                    "Overrides the profile's resting mood for this character alone, so two " +
                    "characters can share one profile and still rest differently."),
                currentIndex, shown);

            if (nextIndex == 0) _initialMoodLabel.stringValue = string.Empty;
            else if (nextIndex == 1) _initialMoodLabel.stringValue = "neutral";
            else if (nextIndex > 1 && nextIndex < options.Count)
            {
                _initialMoodLabel.stringValue = options[nextIndex];
                if (_initialMoodIntensity.floatValue <= 0f)
                    _initialMoodIntensity.floatValue =
                        EmotionPersonalityTable.DefaultRestingMoodIntensity;
            }

            forcedNeutral = string.Equals(_initialMoodLabel.stringValue, "neutral",
                System.StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(_initialMoodLabel.stringValue) && !forcedNeutral)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    _initialMoodIntensity.floatValue = EditorGUILayout.Slider(
                        new GUIContent("How Strong"), _initialMoodIntensity.floatValue, 0.05f, 1f);
                }
            }

            DrawEffectiveRestingMoodLine(controller);
        }

        /// <summary>
        ///     Always-visible one-line summary of the resolved resting mood, so the precedence chain
        ///     is legible without cross-referencing the personality asset.
        /// </summary>
        /// <remarks>
        ///     Reads <see cref="EmotionSetupService.ResolveEffectiveRestingMood" /> rather than
        ///     resolving the chain again here. This line used to compare the override label to the
        ///     literal string "neutral" and treat any non-empty label as winning, which disagreed
        ///     with the runtime on a custom vocabulary and reported a typo as though it had taken
        ///     effect.
        /// </remarks>
        private void DrawEffectiveRestingMoodLine(ConvaiEmotionController controller)
        {
            // The dropdown writes through the SerializedObject, so the controller's own fields are
            // still one apply behind while the user is interacting with it.
            serializedObject.ApplyModifiedProperties();

            EmotionRestingMood resting = EmotionSetupService.ResolveEffectiveRestingMood(controller);
            Theme.WrappedLabel(resting.Explanation, Theme.CaptionWrapped);

            if (!string.IsNullOrEmpty(resting.Suppressed))
                Theme.WrappedLabel(resting.Suppressed, Theme.CaptionWrapped);

            if (!resting.LabelResolves)
            {
                Theme.WrappedLabel(
                    $"This character's vocabulary has no emotion called " +
                    $"'{_initialMoodLabel.stringValue}', so the setting is ignored.",
                    Theme.CaptionWrapped);
            }
        }

        private void DrawHoldExpression(ConvaiEmotionController controller)
        {
            EditorGUILayout.PropertyField(_lockEmotion, new GUIContent(
                "Hold One Expression",
                "Freezes the face on a chosen expression and ignores everything the character " +
                "feels. For testing and cutscenes."));

            if (!_lockEmotion.boolValue) return;

            using (new EditorGUI.IndentLevelScope())
            {
                ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(controller);
                string[] labels = BuildEmotionLabels(profile, _lockedEmotionLabel.stringValue);
                int currentIndex = IndexOfLabel(labels, _lockedEmotionLabel.stringValue);
                if (currentIndex < 0) currentIndex = IndexOfLabel(labels, "neutral");
                if (currentIndex < 0) currentIndex = 0;

                int nextIndex = EditorGUILayout.Popup(
                    new GUIContent("Expression"), currentIndex, EmotionLabelCatalog.DisplayNames(labels));
                if (nextIndex >= 0 && nextIndex < labels.Length)
                    _lockedEmotionLabel.stringValue = labels[nextIndex];

                EditorGUILayout.PropertyField(_lockedIntensity, new GUIContent("How Strong"));
            }
        }

        /// <summary>
        ///     The brief mood reaction after a Convai action succeeds or fails.
        /// </summary>
        /// <remarks>
        ///     These five fields were serialized but drawn by no inspector and reachable through no
        ///     fallback, so the feature they configure could not be used or discovered. They are
        ///     shown as inert with the reason when the character has no Action Runner, rather
        ///     than as controls that silently do nothing.
        /// </remarks>
        private void DrawMoodAfterActions()
        {
            Theme.GroupCaption("Mood After Actions");

            using (new EditorGUI.DisabledScope(!_hasActionDispatcher))
            {
                EditorGUILayout.PropertyField(_actionSuccessMoodLabel, new GUIContent(
                    "When It Succeeds", "Mood the character briefly moves toward after an action works."));
                EditorGUILayout.PropertyField(_actionFailureMoodLabel, new GUIContent(
                    "When It Fails", "Mood the character briefly moves toward after an action fails."));
                EditorGUILayout.PropertyField(_actionMoodIntensity, new GUIContent("How Strong"));
                EditorGUILayout.PropertyField(_actionMoodHoldSeconds, new GUIContent(
                    "How Long It Lasts", "Seconds the reaction holds before it lifts off on its own."));
                EditorGUILayout.PropertyField(_actionMoodTransitionSeconds, new GUIContent("Ease In And Out Over"));
            }

            if (!_hasActionDispatcher)
            {
                Theme.WrappedLabel(
                    "This character has no Action Runner, so there are no action outcomes to " +
                    "react to yet.", Theme.CaptionWrapped);
            }
        }

        protected override void DrawFooter()
        {
            if (!_report.Preflight.IsConfigured) return;

            var controller = (ConvaiEmotionController)target;
            EditorGUILayout.Space(Theme.SpaceS);
            // The only documented route to the deeper surface. Full settings and expression content
            // live there, never here (see the class remarks).
            if (Theme.GhostButtonLayout(OpenEditorButton))
                ConvaiEmotionEditorWindow.ShowFor(controller);
        }

        // ------------------------------------------------------------------ label helpers

        /// <summary>
        ///     The emotions this character's vocabulary defines, with <paramref name="currentLabel" />
        ///     kept selectable if the vocabulary no longer defines it. Resolved through
        ///     <see cref="EmotionLabelCatalog" />, which caches — this is called from three draw
        ///     paths on an inspector that repaints every frame in Play Mode, and it used to
        ///     synthesize and destroy a taxonomy asset on each one.
        /// </summary>
        private static string[] BuildEmotionLabels(ConvaiEmotionProfile profile, string currentLabel) =>
            EmotionLabelCatalog.LabelsFor(profile, currentLabel);

        private static int IndexOfLabel(IReadOnlyList<string> labels, string label) =>
            EmotionLabelCatalog.IndexOf(labels, label);
    }
}
