using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Narrative;
using Convai.Domain.Abstractions;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Editor.UI;
using Convai.Runtime.NarrativeDesign;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiNarrativeDesignTrigger" />: the assigned character,
    ///     the backend-fetched trigger to fire, activation settings, auto-recovery, diagnostics,
    ///     events, collider validation, and Play-mode Live rows with a scene-view proximity gizmo.
    /// </summary>
    [CustomEditor(typeof(ConvaiNarrativeDesignTrigger))]
    internal sealed class ConvaiNarrativeDesignTriggerEditor : ConvaiInspectorEditor
    {
        private const string TitleText = "Narrative Design Trigger";
        private const string SubtitleText = "Fires a narrative trigger";

        private const string PurposeText =
            "Fires a backend-defined narrative trigger when its activation condition is met.";

        private const string SectionCharacterId = "Character";
        private const string SectionTriggerId = "Trigger";
        private const string SectionActivationId = "Activation";
        private const string SectionAutoRecoveryId = "AutoRecovery";
        private const string SectionDiagnosticsId = "Diagnostics";
        private const string SectionEventsId = "Events";

        private const string Yes = "Yes";
        private const string No = "No";

        private static readonly GUIContent CharacterSection = new("Character");
        private static readonly GUIContent TriggerSection = new("Trigger");
        private static readonly GUIContent ActivationSection = new("Activation Settings");
        private static readonly GUIContent AutoRecoverySection = new("Auto-Recovery Settings");
        private static readonly GUIContent DiagnosticsSection = new("Diagnostics");
        private static readonly GUIContent EventsSection = new("Events");

        private static readonly GUIContent CharacterLabel = new("Character", "The Convai Character this trigger sends to.");
        private static readonly GUIContent RefreshButton = new(
            "Refresh", "Loads this character's narrative triggers from Convai.");
        private static readonly GUIContent RefreshBusyReason = new("Refreshing from Convai…");
        private static readonly GUIContent RefreshNeedsCharacterReason = new("Needs a Convai Character with a Character ID.");
        private const string EmptyWithCharacter = "Press Refresh to load this character's triggers from Convai.";
        private const string EmptyWithoutCharacter = "Assign a Convai Character in the Character section. Its triggers load from Convai when you do.";

        private static readonly GUIContent AutoResolveLabel = new("Auto Resolve Character",
            "When none is assigned, uses the Convai Character on a parent object, or one the Convai Manager owns.");

        /// <summary>What the trigger picker shows before any triggers have been fetched.</summary>
        private static readonly string[] NoTriggerOptions = { "-- No triggers loaded --" };

        private static readonly GUIContent TriggerIdLabel = new("ID");
        private static readonly GUIContent TriggerMessageLabel = new("Message");
        private static readonly GUIContent TriggerDestinationLabel = new("Destination");
        private static readonly GUIContent ModeLabel = new("Mode");

        /// <summary>One segment per <see cref="TriggerActivationMode" /> value, in declaration order.</summary>
        private static readonly GUIContent[] ActivationModeOptions =
        {
            new("Collision", "Fires when a tagged object enters this object's trigger collider."),
            new("Proximity", "Fires when the player comes within the radius."),
            new("Manual", "Fires only when InvokeTrigger() is called from code or an event."),
            new("Time Based", "Fires after the player enters the zone and the delay has passed.")
        };

        private static readonly GUIContent PlayerTagLabel = new("Player Tag");
        private static readonly GUIContent PlayerLayerLabel = new("Player Layer");
        private static readonly GUIContent DelayLabel = new("Delay (s)");
        private static readonly GUIContent RadiusLabel = new("Radius (m)");
        private static readonly GUIContent TriggerOnceLabel = new("Trigger Once");
        private static readonly GUIContent InvokeButton = new("Invoke");
        private static readonly GUIContent ResetButton = new("Reset");
        private static readonly GUIContent HasTriggeredLabel = new("Has Triggered");
        private static readonly GUIContent PlayerInZoneLabel = new("Player In Zone");
        private static readonly GUIContent CurrentStatusLabel = new("Current Status");
        private static readonly GUIContent CharacterReadyLabel = new("Character Ready");
        private static readonly GUIContent LastErrorLabel = new("Last Error");

        private static readonly GUIContent AutoFindPlayerLabel = new(
            "Auto Find Player", "Automatically find the player for proximity detection");

        private static readonly GUIContent ResetOnSceneLoadLabel = new(
            "Reset On Scene Load", "Automatically reset trigger when scene reloads");

        private static readonly GUIContent EnableDiagnosticsLabel = new(
            "Enable Diagnostics", "Log detailed diagnostic info to console");

        private static readonly GUIContent ValidateOnStartLabel = new(
            "Validate On Start", "Run validation checks when the game starts");

        private static readonly GUIContent PrintDiagnosticsButton = new("Print Diagnostics To Console");

        private static readonly GUIContent OnTriggerActivatedLabel = new("On Trigger Activated");
        private static readonly GUIContent OnPlayerEnterZoneLabel = new("On Player Enter Zone");
        private static readonly GUIContent OnPlayerExitZoneLabel = new("On Player Exit Zone");

        private static readonly GUIContent OnTriggerFailedLabel = new(
            "On Trigger Failed", "Called with error message when trigger fails");

        private static readonly GUIContent OnTriggerQueuedLabel = new(
            "On Trigger Queued", "Called when the trigger is held until the character can send it");

        private SerializedProperty _activationModeProp;
        private SerializedProperty _autoFindCharacterProp;

        private SerializedProperty _autoFindPlayerProp;
        private SerializedProperty _availableTriggersProp;

        private SerializedProperty _characterComponentProp;

        private SerializedProperty _enableDiagnosticsProp;
        private string _fetchError;
        private bool _isFetching;

        private MonoBehaviour _lastCharacterComponent;
        private SerializedProperty _onPlayerEnterZoneProp;
        private SerializedProperty _onPlayerExitZoneProp;

        private SerializedProperty _onTriggerActivatedProp;
        private SerializedProperty _onTriggerFailedProp;
        private SerializedProperty _onTriggerQueuedProp;
        private SerializedProperty _playerLayerProp;
        private SerializedProperty _playerTagProp;
        private SerializedProperty _proximityRadiusProp;
        private SerializedProperty _resetOnSceneLoadProp;
        private SerializedProperty _timeDelayProp;
        private ConvaiNarrativeDesignTrigger _trigger;

        private SerializedProperty _triggerIdProp;
        private SerializedProperty _triggerNameProp;
        private SerializedProperty _triggerOnceProp;
        private SerializedProperty _validateOnStartProp;
        private string _lastCharacterId;

        /// <summary>The trigger's setup findings, read in the throttled refresh.</summary>
        private List<ConvaiSetupFinding> _findings;
        private readonly List<ConvaiSetupFinding> _characterFindings = new();
        private readonly List<ConvaiSetupFinding> _otherFindings = new();

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        /// <summary>The setup status of the findings drawn at the top of the body.</summary>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, ConvaiSetupStatus.Worst(_findings));

        protected override void OnEnable()
        {
            base.OnEnable();

            _trigger = (ConvaiNarrativeDesignTrigger)target;

            _characterComponentProp = serializedObject.FindProperty("_characterComponent");
            _autoFindCharacterProp = serializedObject.FindProperty("_autoFindCharacter");
            _triggerIdProp = serializedObject.FindProperty("_triggerId");
            _triggerNameProp = serializedObject.FindProperty("_triggerName");
            _activationModeProp = serializedObject.FindProperty("_activationMode");
            _proximityRadiusProp = serializedObject.FindProperty("_proximityRadius");
            _timeDelayProp = serializedObject.FindProperty("_timeDelay");
            _triggerOnceProp = serializedObject.FindProperty("_triggerOnce");
            _playerLayerProp = serializedObject.FindProperty("_playerLayer");
            _playerTagProp = serializedObject.FindProperty("_playerTag");
            _availableTriggersProp = serializedObject.FindProperty("_availableTriggers");

            _autoFindPlayerProp = serializedObject.FindProperty("_autoFindPlayer");
            _resetOnSceneLoadProp = serializedObject.FindProperty("_resetOnSceneLoad");

            _enableDiagnosticsProp = serializedObject.FindProperty("_enableDiagnostics");
            _validateOnStartProp = serializedObject.FindProperty("_validateOnStart");

            _onTriggerActivatedProp = serializedObject.FindProperty("_onTriggerActivated");
            _onPlayerEnterZoneProp = serializedObject.FindProperty("_onPlayerEnterZone");
            _onPlayerExitZoneProp = serializedObject.FindProperty("_onPlayerExitZone");
            _onTriggerFailedProp = serializedObject.FindProperty("_onTriggerFailed");
            _onTriggerQueuedProp = serializedObject.FindProperty("_onTriggerQueued");

            _lastCharacterComponent = _characterComponentProp.objectReferenceValue as MonoBehaviour;
            // Only known cache provenance can establish a stale selection on inspector opening.
            // Older scenes have cached triggers but no reference; preserve their selection and
            // start tracking the current character so later changes still invalidate the cache.
            _lastCharacterId = _trigger.AvailableTriggers?.Count > 0 &&
                !string.IsNullOrEmpty(_trigger.LastFetchedCharacterReference)
                ? _trigger.LastFetchedCharacterReference
                : GetTrackedCharacterReference();
        }

        private void OnSceneGUI()
        {
            if (_trigger == null)
                return;

            TriggerActivationMode mode = _trigger.ActivationMode;

            if (mode == TriggerActivationMode.Proximity)
            {
                float radius = _trigger.ProximityRadius;
                // Brand green: the same colour that means "Convai reach" everywhere else.
                Handles.color = Theme.Fade(Theme.Accent, 0.5f);
                Handles.DrawWireDisc(_trigger.transform.position, Vector3.up, radius);

                Handles.color = Theme.Fade(Theme.Accent, 0.1f);
                Handles.DrawSolidDisc(_trigger.transform.position, Vector3.up, radius);

                EditorGUI.BeginChangeCheck();
                float newRadius = Handles.RadiusHandle(Quaternion.identity, _trigger.transform.position, radius);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_trigger, "Change Proximity Radius");
                    _proximityRadiusProp.floatValue = newRadius;
                    serializedObject.ApplyModifiedProperties();
                }

                Handles.Label(_trigger.transform.position + (Vector3.up * 0.5f),
                    $"Proximity: {radius:F1}m",
                    Theme.CardTitle);
            }
        }

        protected override void OnRefresh()
        {
            _findings = _trigger != null ? NarrativeSetupTroubleshooter.EvaluateTrigger(_trigger, _isFetching) : null;
            _characterFindings.Clear();
            _otherFindings.Clear();
            if (_findings == null) return;
            foreach (ConvaiSetupFinding finding in _findings)
            {
                if (finding.Id == NarrativeSetupTroubleshooter.TriggerUnboundId ||
                    finding.Id == NarrativeSetupTroubleshooter.TriggerCharacterInvalidId)
                    _characterFindings.Add(finding);
                else
                    _otherFindings.Add(finding);
            }
        }

        protected override void DrawBody()
        {
            RunAfterPass(ConvaiSetupStatus.Boxes(_otherFindings, Tone));

            DrawCharacterCard();
            DrawTriggerSelectionCard();
            DrawActivationCard();
            DrawAutoRecoveryCard();
            DrawDiagnosticsCard();
            DrawEventsCard();

            CheckCharacterChange();
        }

        protected override bool HasLiveRows => true;

        /// <summary>Activation state, then the trigger's runtime status, then the actions that drive them.</summary>
        protected override void DrawLiveRows()
        {
            Theme.KeyValueRow(HasTriggeredLabel, _trigger.HasTriggered ? Yes : No);
            Theme.KeyValueRow(PlayerInZoneLabel, _trigger.PlayerInZone ? Yes : No);
            Theme.KeyValueRow(
                CurrentStatusLabel, ObjectNames.NicifyVariableName(_trigger.CurrentStatus.ToString()));
            Theme.KeyValueRow(CharacterReadyLabel, _trigger.IsCharacterReady ? Yes : No);

            string lastError = _trigger.LastErrorMessage;
            if (!string.IsNullOrEmpty(lastError))
                Theme.KeyValueRow(LastErrorLabel, lastError, Theme.StatusError);

            GUILayout.Space(Theme.SpaceXS);
            int clicked = Theme.GhostButtonRow(InvokeButton, ResetButton);
            if (clicked == 0)
                _trigger.InvokeTrigger();
            else if (clicked == 1)
                _trigger.ResetTrigger();

            GUILayout.Space(Theme.SpaceXS);
            if (Theme.GhostButtonLayout(PrintDiagnosticsButton))
                _trigger.PrintDiagnostics();
        }

        /// <summary>
        ///     Shows the expected character type while keeping an assigned custom character agent editable.
        /// </summary>
        private void DrawCharacterField()
        {
            UnityEngine.Object current = _characterComponentProp.objectReferenceValue;
            if (current != null && !(current is ConvaiCharacter))
            {
                EditorGUILayout.PropertyField(_characterComponentProp, CharacterLabel);
                return;
            }
            Rect row = EditorGUILayout.GetControlRect();
            GUIContent label = EditorGUI.BeginProperty(row, CharacterLabel, _characterComponentProp);
            EditorGUI.BeginChangeCheck();
            UnityEngine.Object selected = EditorGUI.ObjectField(row, label, current, typeof(ConvaiCharacter), true);
            if (EditorGUI.EndChangeCheck()) _characterComponentProp.objectReferenceValue = selected;
            EditorGUI.EndProperty();
        }

        private void DrawCharacterCard() =>
            DrawSection(SectionCharacterId, CharacterSection, Glyphs.Identity, DrawCharacter);

        private void DrawCharacter()
        {
            EditorGUI.BeginChangeCheck();
            DrawCharacterField();
            if (EditorGUI.EndChangeCheck())
                serializedObject.ApplyModifiedProperties();

            EditorGUILayout.PropertyField(_autoFindCharacterProp, AutoResolveLabel);
            RunAfterPass(ConvaiSetupStatus.Boxes(_characterFindings, Tone));
        }

        private void DrawTriggerSelectionCard() =>
            DrawSection(SectionTriggerId, TriggerSection, Glyphs.Content, DrawTriggerSelection);

        private void DrawTriggerSelection()
        {
            if (!string.IsNullOrEmpty(_fetchError))
                Theme.ErrorBox("Refresh Failed", _fetchError);

            bool hasCharacterId = !string.IsNullOrEmpty(_trigger.GetCharacterId());
            bool enabled = !_isFetching && hasCharacterId;
            GUIContent reason = enabled ? null : _isFetching ? RefreshBusyReason : RefreshNeedsCharacterReason;
            Rect pickerRect = Theme.FieldWithActions(
                RefreshButton, enabled, null, false, out int fetchClicked);
            if (fetchClicked == 0)
                EditorApplication.delayCall += () =>
                {
                    if (this == null || _trigger == null || _isFetching ||
                        string.IsNullOrEmpty(_trigger.GetCharacterId())) return;
                    FetchTriggers();
                };
            if (reason != null) Theme.FieldCaption(reason);

            int triggerCount = _availableTriggersProp?.arraySize ?? 0;

            if (triggerCount > 0)
            {
                IReadOnlyList<CachedNarrativeTrigger> triggers = _trigger.AvailableTriggers;
                string[] triggerOptions = new string[triggerCount + 1];
                triggerOptions[0] = "-- Select Trigger --";
                string selectedId = _triggerIdProp.stringValue;
                int selectedIndex = -1;

                for (int i = 0; i < triggerCount; i++)
                {
                    CachedNarrativeTrigger t = triggers[i];
                    triggerOptions[i + 1] = !string.IsNullOrEmpty(t.TriggerName) ? t.TriggerName : t.TriggerId;
                    if (selectedIndex < 0 && !string.IsNullOrEmpty(selectedId) &&
                        string.Equals(t.TriggerId, selectedId, StringComparison.Ordinal))
                        selectedIndex = i;
                }

                EditorGUI.BeginChangeCheck();
                int newIndex = EditorGUI.Popup(pickerRect, selectedIndex + 1, triggerOptions);
                if (EditorGUI.EndChangeCheck())
                {
                    selectedIndex = newIndex - 1;

                    if (selectedIndex >= 0 && selectedIndex < triggerCount)
                    {
                        CachedNarrativeTrigger selected = triggers[selectedIndex];
                        _triggerIdProp.stringValue = selected.TriggerId;
                        _triggerNameProp.stringValue = selected.TriggerName;
                    }
                    else
                    {
                        _triggerIdProp.stringValue = "";
                        _triggerNameProp.stringValue = "";
                    }
                }

                if (selectedIndex >= 0 && selectedIndex < triggerCount)
                {
                    CachedNarrativeTrigger selectedTrigger = triggers[selectedIndex];
                    GUILayout.Space(Theme.SpaceXXS);
                    Theme.KeyValueRow(TriggerIdLabel, selectedTrigger.TriggerId);
                    Theme.KeyValueRow(TriggerMessageLabel, selectedTrigger.TriggerMessage ?? "(none)");
                    Theme.KeyValueRow(TriggerDestinationLabel, selectedTrigger.DestinationSection ?? "(none)");
                }
            }
            else
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUI.Popup(pickerRect, 0, NoTriggerOptions);
                Theme.InfoBox("No Triggers Loaded", _isFetching ? RefreshBusyReason.text
                    : hasCharacterId ? EmptyWithCharacter : EmptyWithoutCharacter);
            }
        }

        private void DrawActivationCard()
        {
            DrawSection(SectionActivationId, ActivationSection, Glyphs.Command, () =>
            {
                Theme.EnumSegments(ModeLabel, ActivationModeOptions, _activationModeProp);

                var mode = (TriggerActivationMode)_activationModeProp.enumValueIndex;

                EditorGUILayout.Space(Theme.SpaceXXS);

                switch (mode)
                {
                    case TriggerActivationMode.Collision:
                        EditorGUILayout.PropertyField(_playerTagProp, PlayerTagLabel);
                        EditorGUILayout.PropertyField(_playerLayerProp, PlayerLayerLabel);
                        break;

                    case TriggerActivationMode.TimeBased:
                        EditorGUILayout.PropertyField(_playerTagProp, PlayerTagLabel);
                        EditorGUILayout.PropertyField(_playerLayerProp, PlayerLayerLabel);
                        EditorGUILayout.PropertyField(_timeDelayProp, DelayLabel);
                        break;

                    case TriggerActivationMode.Proximity:
                        EditorGUILayout.PropertyField(_proximityRadiusProp, RadiusLabel);
                        EditorGUILayout.PropertyField(_playerTagProp, PlayerTagLabel);
                        EditorGUILayout.PropertyField(_playerLayerProp, PlayerLayerLabel);
                        break;

                    case TriggerActivationMode.Manual:
                        Theme.InfoBox("Manual Activation", "Call InvokeTrigger() from code.");
                        break;
                }

                EditorGUILayout.Space(Theme.SpaceXXS);

                EditorGUILayout.PropertyField(_triggerOnceProp, TriggerOnceLabel);
            });
        }

        private void DrawAutoRecoveryCard()
        {
            DrawSection(SectionAutoRecoveryId, AutoRecoverySection, Glyphs.Routing, () =>
            {
                EditorGUILayout.PropertyField(_autoFindPlayerProp, AutoFindPlayerLabel);
                EditorGUILayout.PropertyField(_resetOnSceneLoadProp, ResetOnSceneLoadLabel);
            }, defaultExpanded: false);
        }

        private void DrawDiagnosticsCard()
        {
            DrawSection(SectionDiagnosticsId, DiagnosticsSection, Glyphs.Validation, () =>
            {
                EditorGUILayout.PropertyField(_enableDiagnosticsProp, EnableDiagnosticsLabel);
                EditorGUILayout.PropertyField(_validateOnStartProp, ValidateOnStartLabel);
            }, defaultExpanded: false, accent: Theme.StatusWarn);
        }

        private void DrawEventsCard()
        {
            DrawSection(SectionEventsId, EventsSection, Glyphs.Events, () =>
            {
                EditorGUILayout.PropertyField(_onTriggerActivatedProp, OnTriggerActivatedLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onPlayerEnterZoneProp, OnPlayerEnterZoneLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onPlayerExitZoneProp, OnPlayerExitZoneLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onTriggerFailedProp, OnTriggerFailedLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onTriggerQueuedProp, OnTriggerQueuedLabel);
            }, defaultExpanded: false);
        }

        private void FetchTriggers() => _ = FetchTriggersAsync();

        private async Task FetchTriggersAsync()
        {
            if (_isFetching)
                return;

            string characterId = _trigger.GetCharacterId();
            if (string.IsNullOrEmpty(characterId))
            {
                _fetchError = "No character assigned.";
                return;
            }

            _isFetching = true;
            _fetchError = null;
            InvalidateRefresh();
            Repaint();

            try
            {
                string reference = _trigger.GetCharacterReadReference();
                // Selected Live/release references are preserved; custom bare-ID sources retain authoring reads.
                var service = NarrativeDesignDataService.ForAuthoring(
                    _trigger.Character is Convai.Domain.Abstractions.ICharacterVersionSource);
                NarrativeFetchResult<List<NarrativeTriggerInfo>> result =
                    await service.FetchTriggersAsync(reference);

                if (this == null || _trigger == null ||
                    !string.Equals(reference, GetTrackedCharacterReference(), StringComparison.Ordinal))
                    return;

                if (result.Success)
                {
                    Undo.RecordObject(_trigger, "Refresh Triggers");
                    _trigger.SetAvailableTriggers(result.Data, reference);
                    _lastCharacterId = reference;
                    EditorUtility.SetDirty(_trigger);
                    _fetchError = null;
                }
                else
                    _fetchError = result.Error;
            }
            catch (Exception ex)
            {
                _fetchError = ex.Message;
            }
            finally
            {
                _isFetching = false;
                InvalidateRefresh();
                Repaint();
            }
        }

        private void CheckCharacterChange()
        {
            var currentCharacter = _characterComponentProp.objectReferenceValue as MonoBehaviour;
            string currentCharacterId = GetTrackedCharacterReference();
            bool characterReferenceChanged = currentCharacter != _lastCharacterComponent;
            bool characterIdChanged = !string.Equals(currentCharacterId, _lastCharacterId, StringComparison.Ordinal);

            if (!characterReferenceChanged && !characterIdChanged)
                return;

            _lastCharacterComponent = currentCharacter;
            _lastCharacterId = currentCharacterId;

            Undo.RecordObject(_trigger, "Clear Narrative Design Trigger Selection");
            _trigger.SetAvailableTriggers(null, null);
            EditorUtility.SetDirty(_trigger);
            InvalidateRefresh();

            if (currentCharacter != null && !string.IsNullOrEmpty(currentCharacterId))
            {
                if (currentCharacter is IConvaiCharacterAgent)
                {
                    EditorApplication.delayCall += () =>
                    {
                        if (_trigger != null && !_isFetching)
                            FetchTriggers();
                    };
                }
            }
        }

        private string GetTrackedCharacterReference()
        {
            try
            {
                return _trigger?.GetCharacterReadReference();
            }
            catch (ArgumentException)
            {
                // Invalid selections clear stale cached choices; fetching shows the validation error.
                return null;
            }
        }
    }
}
