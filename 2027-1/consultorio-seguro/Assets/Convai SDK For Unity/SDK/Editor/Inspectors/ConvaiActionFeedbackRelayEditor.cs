using System;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Actions;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai inspector for <see cref="ConvaiActionFeedbackRelay" /> :
    ///     mode segments paired with a live plain-language explanation of the selected value, a
    ///     cooldown field, a scripted-line table (reason → line) with a token legend shown only
    ///     while a scripted mode is selected, a missing-dispatcher inline fix, and Live rows
    ///     showing the most recently composed feedback.
    /// </summary>
    /// <remarks>
    ///     Built on <see cref="ConvaiInspectorEditor" /> (Convai header/purpose/status-chip via its
    ///     declared hooks) and overrides <see cref="DrawBody" /> so every field can carry a
    ///     bespoke explanation instead of the framework's generic per-field auto layout — every
    ///     serialized field of the component is drawn exactly once, by this editor.
    /// </remarks>
    [CustomEditor(typeof(ConvaiActionFeedbackRelay))]
    internal sealed class ConvaiActionFeedbackRelayEditor : ConvaiInspectorEditor
    {
        private const string PurposeText =
            "Lets the Convai Character react to what actually happened — explaining failures in its " +
            "own words or staying silent.";

        private const string FailureModeSectionId = "FailureMode";
        private const string SuccessModeSectionId = "SuccessMode";
        private const string TimingSectionId = "Timing";
        private const string ScriptedLinesSectionId = "ScriptedLines";

        private static readonly GUIContent FailureModeSectionTitle = new("When An Action Fails");
        private static readonly GUIContent SuccessModeSectionTitle = new("When Everything Succeeds");
        private static readonly GUIContent TimingSectionTitle = new("Timing");
        private static readonly GUIContent ScriptedLinesSectionTitle = new("Scripted Lines");

        private static readonly GUIContent LastFeedbackLabel = new(
            "Last Feedback", "How the most recently composed feedback reached the character.");

        private static readonly GUIContent ComposedAtLabel = new(
            "Composed At", "When the most recent feedback was composed.");

        /// <summary>One segment per <see cref="ConvaiActionFeedbackMode" /> value, in declaration order.</summary>
        private static readonly GUIContent[] FeedbackModeOptions =
        {
            new("Off", ConvaiActionFeedbackModeExplanations.Explain(ConvaiActionFeedbackMode.Off)),
            new("Silent", ConvaiActionFeedbackModeExplanations.Explain(ConvaiActionFeedbackMode.SilentContext)),
            new("Narrate", ConvaiActionFeedbackModeExplanations.Explain(ConvaiActionFeedbackMode.NarrateInCharacter)),
            new("Scripted", ConvaiActionFeedbackModeExplanations.Explain(ConvaiActionFeedbackMode.ScriptedSpeech))
        };

        private static readonly GUIContent TokenLegendBody = new(
            "Tokens you can use in the lines below: {action} — the action's name. {target} — the " +
            "target's name, if there is one. {reason} — why it failed (failure lines only).");

        private static readonly GUIContent AddScriptedLineButton = new(
            "+ Add Line",
            "Adds another failure reason → line entry.");

        private static readonly GUIContent RemoveScriptedLineButton = new(
            Glyphs.Status.Fail,
            "Remove this line.");

        private const string MissingDispatcherTitle = "Missing Action Runner";

        private const string MissingDispatcherBody =
            "Action Feedback needs a Convai Action Runner on the same object to know when actions " +
            "start and finish.";

        private const string AddDispatcherButton = "Add Action Runner";

        private static readonly GUIContent NoFeedbackYetBody = new(
            "No feedback composed yet this session. This fills in the first time a batch finishes.");

        private SerializedProperty _failureMode;
        private SerializedProperty _successMode;
        private SerializedProperty _cooldown;
        private SerializedProperty _scriptedFailureLines;
        private SerializedProperty _scriptedSuccessLine;

        private GUIContent _failureModeLabel;
        private GUIContent _successModeLabel;
        private GUIContent _cooldownLabel;
        private GUIContent _successLineLabel;

        private ConvaiActionFeedbackRelay _relay;
        private ConvaiActionDispatcher _dispatcher;

        private bool _hasLastFeedback;
        private string _lastFeedbackFact = string.Empty;
        private bool _lastFeedbackNarrated;
        private DateTime _lastFeedbackTime;

        protected override string Title => "Action Feedback";
        protected override string Subtitle => "Reacts to action outcomes";
        protected override string Purpose => PurposeText;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true,
            _dispatcher == null ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok);

        protected override void OnEnable()
        {
            base.OnEnable();

            _failureMode = serializedObject.FindProperty("_failureFeedbackMode");
            _successMode = serializedObject.FindProperty("_successFeedbackMode");
            _cooldown = serializedObject.FindProperty("_cooldownSeconds");
            _scriptedFailureLines = serializedObject.FindProperty("_scriptedFailureLines");
            _scriptedSuccessLine = serializedObject.FindProperty("_scriptedSuccessLine");

            _failureModeLabel = new GUIContent("Failure Feedback Mode", _failureMode.tooltip);
            _successModeLabel = new GUIContent("Success Feedback Mode", _successMode.tooltip);
            _cooldownLabel = new GUIContent("Speech Cooldown (s)", _cooldown.tooltip);
            _successLineLabel = new GUIContent("Success Line", _scriptedSuccessLine.tooltip);

            _relay = target as ConvaiActionFeedbackRelay;
            if (_relay != null)
                _relay.OnFeedbackComposed += HandleFeedbackComposed;

            EditorApplication.hierarchyChanged += MarkDispatcherDirty;
        }

        protected override void OnDisable()
        {
            if (_relay != null)
                _relay.OnFeedbackComposed -= HandleFeedbackComposed;

            EditorApplication.hierarchyChanged -= MarkDispatcherDirty;
            base.OnDisable();
        }

        private void MarkDispatcherDirty()
        {
            InvalidateRefresh();
            Repaint();
        }

        protected override void OnRefresh() =>
            _dispatcher = _relay != null ? _relay.GetComponent<ConvaiActionDispatcher>() : null;

        private void HandleFeedbackComposed(string fact, bool narrated)
        {
            _hasLastFeedback = true;
            _lastFeedbackFact = fact ?? string.Empty;
            _lastFeedbackNarrated = narrated;
            _lastFeedbackTime = DateTime.Now;
            Repaint();
        }

        /// <summary>
        ///     Every serialized field of the relay is drawn here with its own plain-language
        ///     explanation, so the base's generic per-field section renderer is not used.
        /// </summary>
        protected override void DrawBody()
        {
            DrawMissingDispatcherWarning();
            DrawModeSection(FailureModeSectionId, FailureModeSectionTitle, _failureMode, _failureModeLabel);
            DrawModeSection(SuccessModeSectionId, SuccessModeSectionTitle, _successMode, _successModeLabel);
            DrawSection(TimingSectionId, TimingSectionTitle, Glyphs.Range, DrawCooldown);
            DrawScriptedLinesSectionIfNeeded();
        }

        protected override bool HasLiveRows => true;

        /// <summary>The most recently composed feedback: how it was delivered, when, and what it said.</summary>
        protected override void DrawLiveRows()
        {
            if (!_hasLastFeedback)
            {
                Theme.WrappedLabel(NoFeedbackYetBody, Theme.MutedWrapped);
                return;
            }

            Theme.KeyValueRow(
                LastFeedbackLabel,
                _lastFeedbackNarrated ? "Spoken" : "Silent",
                _lastFeedbackNarrated ? Theme.StatusReady : (Color?)null);
            Theme.KeyValueRow(ComposedAtLabel, _lastFeedbackTime.ToString("T"));

            using (Theme.PanelScope(_lastFeedbackNarrated ? Theme.StatusReady : (Color?)null, bottomSpace: Theme.SpaceXS))
            {
                Theme.WrappedLabel(_lastFeedbackFact, Theme.BodyWrapped);
            }
        }

        private void DrawMissingDispatcherWarning()
        {
            if (_dispatcher != null)
                return;

            Theme.WarningBox(MissingDispatcherTitle, MissingDispatcherBody, AddDispatcherButton, AddDispatcher);
        }

        private void AddDispatcher()
        {
            if (_relay == null)
                return;

            Undo.AddComponent<ConvaiActionDispatcher>(_relay.gameObject);
            InvalidateRefresh();
        }

        private void DrawModeSection(string sectionId, GUIContent title, SerializedProperty modeProperty, GUIContent label)
        {
            DrawSection(sectionId, title, Glyphs.Routing, () =>
            {
                Theme.EnumSegments(label, FeedbackModeOptions, modeProperty);

                var mode = (ConvaiActionFeedbackMode)modeProperty.intValue;
                Theme.FieldCaption(ConvaiActionFeedbackModeExplanations.Explain(mode));
            });
        }

        private void DrawCooldown()
        {
            EditorGUILayout.PropertyField(_cooldown, _cooldownLabel);
            if (_cooldown.floatValue < 0f)
                _cooldown.floatValue = 0f;
        }

        private void DrawScriptedLinesSectionIfNeeded()
        {
            bool failureIsScripted = (ConvaiActionFeedbackMode)_failureMode.intValue == ConvaiActionFeedbackMode.ScriptedSpeech;
            bool successIsScripted = (ConvaiActionFeedbackMode)_successMode.intValue == ConvaiActionFeedbackMode.ScriptedSpeech;
            if (!failureIsScripted && !successIsScripted)
                return;

            DrawSection(ScriptedLinesSectionId, ScriptedLinesSectionTitle, Glyphs.Identity, () =>
            {
                using (Theme.PanelScope(null, bottomSpace: Theme.SpaceS))
                {
                    Theme.WrappedLabel(TokenLegendBody, Theme.MutedWrapped);
                }

                if (successIsScripted)
                {
                    EditorGUILayout.PropertyField(_scriptedSuccessLine, _successLineLabel);
                    GUILayout.Space(Theme.SpaceS);
                }

                if (failureIsScripted)
                    DrawScriptedFailureTable();
            });
        }

        private const string ScriptedReasonColumnTooltip = "Which failure reason this line answers.";

        private void DrawScriptedFailureTable()
        {
            for (int i = 0; i < _scriptedFailureLines.arraySize; i++)
            {
                SerializedProperty element = _scriptedFailureLines.GetArrayElementAtIndex(i);
                SerializedProperty reasonProperty = element.FindPropertyRelative("_reason");
                SerializedProperty lineProperty = element.FindPropertyRelative("_line");

                Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
                var reasonRect = new Rect(row.x, row.y, 120f, row.height);
                var lineRect = new Rect(row.x + 126f, row.y, row.width - 126f - 24f, row.height);
                var removeRect = new Rect(row.xMax - 18f, row.y + 1f, 18f, 18f);

                EditorGUI.PropertyField(reasonRect, reasonProperty, GUIContent.none);
                EditorGUI.PropertyField(lineRect, lineProperty, GUIContent.none);

                // Overlaid, non-interactive tooltip zones: EditorGUI.PropertyField with an empty
                // label reserves no label space, so a real tooltip needs a separate hover target
                // drawn on top (Labels do not consume input, so the fields underneath stay clickable).
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.Label(reasonRect, new GUIContent(string.Empty, ScriptedReasonColumnTooltip));
                    GUI.Label(lineRect, new GUIContent(string.Empty, lineProperty.tooltip));
                }

                if (Theme.IconButton(removeRect, RemoveScriptedLineButton))
                {
                    _scriptedFailureLines.DeleteArrayElementAtIndex(i);
                    GUIUtility.ExitGUI();
                }

                GUILayout.Space(Theme.SpaceXXS);
            }

            GUILayout.Space(Theme.SpaceXS);
            if (Theme.GhostButtonLayout(AddScriptedLineButton, 20f))
                _scriptedFailureLines.InsertArrayElementAtIndex(_scriptedFailureLines.arraySize);
        }
    }
}
