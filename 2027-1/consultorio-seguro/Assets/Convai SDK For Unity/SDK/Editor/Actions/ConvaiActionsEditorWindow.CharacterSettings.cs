using Convai.Editor.UI;
using static Convai.Editor.Actions.ConvaiActionsAuthoring;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Character Settings mode of the Actions Editor window: surfaces the picked Convai
    ///     Character's <see cref="ConvaiActionDispatcher" /> and
    ///     <see cref="ConvaiActionFeedbackRelay" /> settings inside the window instead of
    ///     requiring a trip to their own component inspectors. Deliberately edits the same
    ///     <see cref="SerializedObject" /> pipeline those component inspectors use, with
    ///     the same labels, tooltips, and plain-language explanation sentences
    ///     (<see cref="Convai.Editor.Inspectors.ConvaiActionDispatcherPolicyExplanations" /> /
    ///     <see cref="Convai.Editor.Inspectors.ConvaiActionFeedbackModeExplanations" />) — two
    ///     views, one truth; edits made here and on the component reflect each other immediately.
    /// </summary>
    internal sealed partial class ConvaiActionsEditorWindow
    {
        private const string SettingsRunGlyph = Glyphs.Run;
        private const string SettingsBehaviorGlyph = Glyphs.Blink;
        // "Action Feedback" and "Events" sit in the same header stack; Feedback takes the
        // hand-off mark (spoken outcomes are routed from the dispatcher into speech) so it stays
        // distinct from the Events section immediately below it.
        private const string SettingsFeedbackGlyph = Glyphs.Routing;
        private const string SettingsEventsGlyph = Glyphs.Events;

        // Bindings are cached and only rebuilt when the hierarchy changes, the picked character
        // changes, or a bound component dies — never per repaint (no per-frame component searches).
        private bool _settingsBindingsDirty = true;
        private ConvaiCharacter _settingsCharacter;

        private ConvaiActionDispatcher _settingsDispatcher;
        private SerializedObject _dispatcherSerialized;
        private SerializedProperty _soBatchPolicy;
        private SerializedProperty _soFailurePolicy;
        private SerializedProperty _soSpeechGateTimeout;
        private SerializedProperty _soStepTimeout;
        private SerializedProperty _soCancelOnUserSpeech;
        private SerializedProperty _soPerformanceReactions;

        private ConvaiActionFeedbackRelay _settingsRelay;
        private SerializedObject _relaySerialized;
        private SerializedProperty _soFailureFeedbackMode;
        private SerializedProperty _soSuccessFeedbackMode;
        private SerializedProperty _soDroppedCommandFeedbackMode;
        private SerializedProperty _soFeedbackCooldown;
        private SerializedProperty _soScriptedFailureLines;

        // Labels mirror the relay's own component inspector exactly (parity: same label, same tooltip); the
        // tooltip comes from the runtime [Tooltip], captured once per rebuild — never per repaint.
        private GUIContent _relayFailureModeLabel;
        private GUIContent _relaySuccessModeLabel;
        private GUIContent _relayDroppedModeLabel;
        private GUIContent _relayCooldownLabel;

        private int _scriptedSummaryCount = -1;
        private GUIContent _scriptedSummaryContent;

        /// <summary>Hierarchy-changed hook: components may have been added, removed, or destroyed.</summary>
        private void MarkSettingsBindingsStale()
        {
            _settingsBindingsDirty = true;
            Repaint();
        }

        private void DisposeCharacterSettingsBindings()
        {
            _dispatcherSerialized?.Dispose();
            _dispatcherSerialized = null;
            _settingsDispatcher = null;
            _relaySerialized?.Dispose();
            _relaySerialized = null;
            _settingsRelay = null;
            _settingsCharacter = null;
            _settingsBindingsDirty = true;
        }

        private void EnsureSettingsBindings()
        {
            bool dispatcherDied = _dispatcherSerialized != null && _settingsDispatcher == null;
            bool relayDied = _relaySerialized != null && _settingsRelay == null;
            if (!_settingsBindingsDirty && _settingsCharacter == Target && !dispatcherDied && !relayDied)
                return;

            DisposeCharacterSettingsBindings();
            _settingsBindingsDirty = false;
            _settingsCharacter = Target;
            if (Target == null)
                return;

            _settingsDispatcher = Target.GetComponentInChildren<ConvaiActionDispatcher>(true);
            if (_settingsDispatcher != null)
            {
                _dispatcherSerialized = new SerializedObject(_settingsDispatcher);
                _soBatchPolicy = _dispatcherSerialized.FindProperty("_batchPolicy");
                _soFailurePolicy = _dispatcherSerialized.FindProperty("_failurePolicy");
                _soSpeechGateTimeout = _dispatcherSerialized.FindProperty("_speechGateTimeoutSeconds");
                _soStepTimeout = _dispatcherSerialized.FindProperty("_defaultStepTimeoutSeconds");
                _soCancelOnUserSpeech = _dispatcherSerialized.FindProperty("_cancelOnUserSpeech");
                _soPerformanceReactions = _dispatcherSerialized.FindProperty("_enablePerformanceReactions");
            }

            _settingsRelay = Target.GetComponentInChildren<ConvaiActionFeedbackRelay>(true);
            if (_settingsRelay != null)
            {
                _relaySerialized = new SerializedObject(_settingsRelay);
                _soFailureFeedbackMode = _relaySerialized.FindProperty("_failureFeedbackMode");
                _soSuccessFeedbackMode = _relaySerialized.FindProperty("_successFeedbackMode");
                _soDroppedCommandFeedbackMode = _relaySerialized.FindProperty("_droppedCommandFeedbackMode");
                _soFeedbackCooldown = _relaySerialized.FindProperty("_cooldownSeconds");
                _soScriptedFailureLines = _relaySerialized.FindProperty("_scriptedFailureLines");

                _relayFailureModeLabel = new GUIContent("Failure Feedback Mode", _soFailureFeedbackMode.tooltip);
                _relaySuccessModeLabel = new GUIContent("Success Feedback Mode", _soSuccessFeedbackMode.tooltip);
                _relayDroppedModeLabel = new GUIContent(
                    "Dropped Command Feedback", _soDroppedCommandFeedbackMode.tooltip);
                _relayCooldownLabel = new GUIContent("Speech Cooldown (s)", _soFeedbackCooldown.tooltip);
                _scriptedSummaryCount = -1;
            }
        }

        private void DrawCharacterSettingsMode(ConvaiActionConfigSource source)
        {
            EnsureSettingsBindings();

            Theme.WrappedLabel(ConvaiActionsEditorStrings.CharacterSettingsIntro, Theme.MutedWrapped);
            GUILayout.Space(Theme.SpaceL);

            bool playing = EditorApplication.isPlaying;

            DrawDispatcherSettingsCards(playing);
            DrawFeedbackSettingsCard(playing);
            DrawEventsNoteCard();

        }

        #region Dispatcher settings

        private void DrawDispatcherSettingsCards(bool playing)
        {
            if (_settingsDispatcher == null || _dispatcherSerialized == null)
            {
                if (ConvaiEditorSections.Begin(SectionStateHostId, "SettingsRun",
                    ConvaiActionsEditorStrings.DispatcherRunSectionTitle.text, SettingsRunGlyph))
                {
                    try
                    {
                        using var sectionBody = ConvaiEditorSections.Body();
                        using (new EditorGUI.DisabledScope(playing))
                        Theme.WarningBox(ConvaiActionsEditorStrings.NoActionRunnerTitle,
                            ConvaiActionsEditorStrings.SettingsMissingDispatcherBody.text,
                            ConvaiActionsEditorStrings.SettingsAddDispatcherButton.text,
                            _requestAddDispatcher ??= () => _addDispatcherRequested = true);
                    }
                    finally { ConvaiEditorSections.End(); }
                }
                return;
            }

            _dispatcherSerialized.Update();
            if (ConvaiEditorSections.Begin(SectionStateHostId, "SettingsRun",
                ConvaiActionsEditorStrings.DispatcherRunSectionTitle.text, SettingsRunGlyph))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    using var editing = new EditorGUI.DisabledScope(playing);
                    DrawSettingsField(_soBatchPolicy, ConvaiActionsEditorStrings.DispatcherWhileBusyField);
                    DrawSettingsFieldHint(Inspectors.ConvaiActionDispatcherPolicyExplanations.ExplainBatchPolicy(
                        (ConvaiActionBatchPolicy)_soBatchPolicy.intValue));

                    DrawSettingsField(_soFailurePolicy, ConvaiActionsEditorStrings.DispatcherFailureField);
                    DrawSettingsFieldHint(Inspectors.ConvaiActionDispatcherPolicyExplanations.ExplainFailurePolicy(
                        (ConvaiActionBatchFailurePolicy)_soFailurePolicy.intValue));

                    DrawSettingsField(_soSpeechGateTimeout, ConvaiActionsEditorStrings.DispatcherSpeechGateField);
                    ClampNonnegativeSetting(_soSpeechGateTimeout);

                    DrawSettingsField(_soStepTimeout, ConvaiActionsEditorStrings.DispatcherStepTimeoutField);
                    ClampNonnegativeSetting(_soStepTimeout);
                    DrawSettingsFieldHint(ConvaiActionsEditorStrings.ExplainStepTimeout(_soStepTimeout.floatValue));
                }
                finally { ConvaiEditorSections.End(); }
            }

            if (ConvaiEditorSections.Begin(SectionStateHostId, "SettingsBehavior",
                ConvaiActionsEditorStrings.DispatcherBehaviorSectionTitle.text, SettingsBehaviorGlyph))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    using var editing = new EditorGUI.DisabledScope(playing);
                    DrawSettingsField(_soCancelOnUserSpeech, ConvaiActionsEditorStrings.DispatcherCancelOnSpeechField);
                    EditorGUILayout.Space(Theme.SpaceXXS);
                    DrawSettingsField(_soPerformanceReactions, ConvaiActionsEditorStrings.DispatcherReactionsField);
                }
                finally { ConvaiEditorSections.End(); }
            }

            CommitSettings(_dispatcherSerialized);
        }

        private void AddDispatcherComponent()
        {
            if (Target == null) return;
            ConvaiActionsAuthoring.AddDispatcherComponent(Target);
            MarkSettingsBindingsStale();
        }

        #endregion

        #region Feedback relay settings

        private void DrawFeedbackSettingsCard(bool playing)
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "SettingsFeedback",
                ConvaiActionsEditorStrings.SettingsFeedbackSectionTitle.text, SettingsFeedbackGlyph))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    if (_settingsRelay == null || _relaySerialized == null)
                    {
                        using (Theme.PanelScope(null, bottomSpace: 0f))
                        {
                            Theme.WrappedLabel(ConvaiActionsEditorStrings.SettingsMissingRelayBody, Theme.BodyWrapped);
                            GUILayout.Space(Theme.SpaceS);
                            using (new EditorGUI.DisabledScope(playing))
                            {
                                GUIContent addRelay = ConvaiActionsEditorStrings.SettingsAddRelayButton;
                                if (Theme.PrimaryButton(LabelSizedButtonRect(addRelay, 28f), addRelay))
                                    AddRelayComponent();
                            }
                        }
                        return;
                    }

                    _relaySerialized.Update();
                    using (new EditorGUI.DisabledScope(playing))
                    {
                        DrawSettingsField(_soFailureFeedbackMode, _relayFailureModeLabel);
                        DrawSettingsFieldHint(Inspectors.ConvaiActionFeedbackModeExplanations.Explain(
                            (ConvaiActionFeedbackMode)_soFailureFeedbackMode.intValue));

                        DrawSettingsField(_soSuccessFeedbackMode, _relaySuccessModeLabel);
                        DrawSettingsFieldHint(Inspectors.ConvaiActionFeedbackModeExplanations.Explain(
                            (ConvaiActionFeedbackMode)_soSuccessFeedbackMode.intValue));

                        DrawSettingsField(_soDroppedCommandFeedbackMode, _relayDroppedModeLabel);
                        DrawSettingsFieldHint(Inspectors.ConvaiActionFeedbackModeExplanations.Explain(
                            (ConvaiActionFeedbackMode)_soDroppedCommandFeedbackMode.intValue));

                        DrawSettingsField(_soFeedbackCooldown, _relayCooldownLabel);
                        ClampNonnegativeSetting(_soFeedbackCooldown);
                    }

                    CommitSettings(_relaySerialized);

                    EditorGUILayout.Space(Theme.SpaceS);
                    GUILayout.Label(ConvaiActionsEditorStrings.SettingsScriptedLinesLabel, Theme.MicroLabel);
                    GUILayout.Space(Theme.SpaceXXS);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Theme.WrappedLabel(BuildScriptedSummary(_soScriptedFailureLines.arraySize), Theme.MutedWrapped);
                        GUILayout.Space(Theme.SpaceS);
                        if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.SettingsEditRelayOnComponentButton))
                            SelectAndPing(_settingsRelay);
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        /// <summary>
        ///     Adding the relay also pulls in a dispatcher automatically when one is missing —
        ///     <see cref="ConvaiActionFeedbackRelay" /> declares
        ///     <c>[RequireComponent(typeof(ConvaiActionDispatcher))]</c> and Unity satisfies it on add.
        /// </summary>
        private void AddRelayComponent()
        {
            if (Target == null || EditorApplication.isPlaying)
                return;

            EnsureActionFeedbackForCharacter(Target);
            ConvaiActionSetupReport.Invalidate();
            MarkSettingsBindingsStale();
        }

        /// <summary>Cached per line count so repainting the summary row never allocates.</summary>
        private GUIContent BuildScriptedSummary(int failureLineCount)
        {
            if (_scriptedSummaryCount != failureLineCount || _scriptedSummaryContent == null)
            {
                _scriptedSummaryCount = failureLineCount;
                _scriptedSummaryContent = ConvaiActionsEditorStrings.BuildScriptedLinesSummary(failureLineCount);
            }

            return _scriptedSummaryContent;
        }

        #endregion

        #region Events note

        /// <summary>
        ///     Event wiring stays on the component inspector (UnityEvent GUIs are poor guests inside a
        ///     scrolling window pane); this card only says where to find it and takes you there.
        /// </summary>
        private void DrawEventsNoteCard()
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "SettingsEvents",
                ConvaiActionsEditorStrings.DispatcherEventsSectionTitle.text, SettingsEventsGlyph))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.SettingsEventsNoteBody, Theme.MutedWrapped);

                    if (_settingsDispatcher != null)
                    {
                        GUILayout.Space(Theme.SpaceS);
                        GUIContent selectDispatcher = ConvaiActionsEditorStrings.SettingsSelectDispatcherButton;
                        if (Theme.GhostButton(LabelSizedButtonRect(selectDispatcher, 22f), selectDispatcher))
                            SelectAndPing(_settingsDispatcher);
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private static void SelectAndPing(Component component)
        {
            if (component == null)
                return;

            Selection.activeObject = component.gameObject;
            EditorGUIUtility.PingObject(component);
        }

        #endregion

        #region Shared field helpers

        /// <summary>
        ///     Draws a serialized field via the rect-based
        ///     <see cref="EditorGUI.PropertyField(Rect, SerializedProperty, GUIContent, bool)" />,
        ///     which skips <see cref="HeaderAttribute" /> decorators — the runtime components'
        ///     [Header] groups would otherwise render duplicate raw headings inside the themed cards
        ///     (same technique as the runtime components' own Convai inspectors).
        /// </summary>
        private static void DrawSettingsField(SerializedProperty property, GUIContent label)
        {
            float height = EditorGUI.GetPropertyHeight(property, label, true);
            Rect rect = EditorGUILayout.GetControlRect(true, height);
            EditorGUI.PropertyField(rect, property, label, true);
        }

        /// <summary>Plain-language hint under a dropdown, indented to the field column.</summary>
        private static void DrawSettingsFieldHint(string hint)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth + Theme.SpaceXS);
                Theme.WrappedLabel(hint, Theme.MutedWrapped);
            }

            EditorGUILayout.Space(Theme.SpaceS);
        }

        #endregion
    }
}
