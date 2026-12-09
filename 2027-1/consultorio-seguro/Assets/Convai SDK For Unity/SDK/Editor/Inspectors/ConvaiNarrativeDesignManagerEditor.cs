using System.Collections.Generic;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Narrative;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiNarrativeDesignManager" />: the assigned character,
    ///     backend sync status, the synced narrative sections (with orphan indicators), template
    ///     keys, and section-change events.
    /// </summary>
    [CustomEditor(typeof(ConvaiNarrativeDesignManager))]
    internal sealed class ConvaiNarrativeDesignManagerEditor : ConvaiInspectorEditor
    {
        private const string TitleText = "Narrative Design Manager";
        private const string SubtitleText = "Narrative section sync";

        private const string PurposeText =
            "Syncs narrative sections and template keys from the backend for this character, and " +
            "routes section-change events into the scene.";

        private const string SectionCharacterId = "Character";
        private const string SectionSyncId = "SyncStatus";
        private const string SectionSectionsId = "Sections";
        private const string SectionTemplateKeysId = "TemplateKeys";
        private const string SectionEventsId = "Events";

        private static readonly GUIContent CharacterSection = new("Character");
        private static readonly GUIContent SyncSection = new("Sync Status");
        private static readonly GUIContent TemplateKeysSection = new("Template Keys");
        private static readonly GUIContent EventsSection = new("Events");

        private static readonly GUIContent CharacterLabel = new("Character", "The Convai Character whose narrative sections this manager syncs.");
        private static readonly GUIContent RefreshButton = new(
            "Refresh", "Loads this character's narrative sections from Convai.");
        private static readonly GUIContent RefreshBusyReason = new("Refreshing from Convai…");
        private static readonly GUIContent RefreshNeedsCharacterReason = new("Needs a Convai Character with a Character ID.");
        private const string EmptyWithCharacter = "Press Refresh in Sync Status to load this character's narrative sections from Convai.";
        private const string EmptyWithoutCharacter = "Assign a Convai Character in the Character section. Its narrative sections load from Convai when you do.";

        private static readonly GUIContent SectionCountLabel = new("Sections");
        private static readonly GUIContent LastSyncLabel = new("Last Sync");
        private static readonly GUIContent SectionIdLabel = new("Section ID");

        private static readonly GUIContent SendToServerButton = new(
            "Send To Server", "Re-send these template keys after editing them in Play Mode.");

        private static readonly GUIContent SendToServerOfflineButton = new(
            "Send To Server",
            "Keys are sent automatically when the character connects. Use this in Play Mode to re-send edits.");
        private static readonly GUIContent KeysLabel = new("Keys");

        /// <summary>
        ///     Explains the list once, above it, rather than repeating an example on every row.
        /// </summary>
        private static readonly string TemplateKeysNote =
            "Names your narrative design uses to fill in dynamic values, one per row — for example "
            + "player_name or current_quest. They must match the template variables set up for this "
            + "character on the Convai dashboard. They are sent automatically when the character connects; "
            + "Send To Server re-sends edits made in Play Mode.";
        private static readonly GUIContent OnSectionStartLabel = new("On Section Start");
        private static readonly GUIContent OnSectionEndLabel = new("On Section End");
        private static readonly GUIContent OnAnySectionChangedLabel = new("On Any Section Changed");
        private static readonly GUIContent OnSectionDataReceivedLabel = new("On Section Data Received");
        private static readonly GUIContent OnSectionsSyncedLabel = new("On Sections Synced");

        private const string CharacterChangeTitle = "Switch Character And Clear Sections?";

        private const string CharacterChangeMessage =
            "Switching to a different character permanently clears every narrative section configuration, " +
            "including the On Section Start and On Section End events you set up. This cannot be undone.";

        private const string CharacterChangeConfirm = "Clear And Switch";

        private readonly GUIContent _sectionsTitle = new(string.Empty);

        /// <summary>The manager's setup findings, read in the throttled refresh.</summary>
        private List<ConvaiSetupFinding> _findings;
        private readonly List<ConvaiSetupFinding> _characterFindings = new();
        private readonly List<ConvaiSetupFinding> _otherFindings = new();

        /// <summary>Whether the manager has a character, read with <see cref="_findings" />.</summary>
        private bool _hasCharacter;

        private SerializedProperty _characterComponentProp;
        private bool _hasPendingCharacterChange;
        private SerializedProperty _isFetchingProp;

        private MonoBehaviour _lastCharacterComponent;
        private SerializedProperty _lastSyncTimeProp;
        private string _lastTrackedCharacterId;
        private ConvaiNarrativeDesignManager _manager;
        private SerializedProperty _onAnySectionChangedProp;
        private SerializedProperty _onSectionDataReceivedProp;
        private SerializedProperty _onSectionsSyncedProp;
        private MonoBehaviour _pendingNewCharacter;
        private string _pendingNewCharacterId;
        private SerializedProperty _sectionConfigsProp;
        private SerializedProperty _templateKeysProp;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        /// <summary>
        ///     The setup status of the findings drawn at the top of the body: Not Set Up while no
        ///     character is assigned, otherwise the worst finding's chip.
        /// </summary>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(_hasCharacter, ConvaiSetupStatus.Worst(_findings));

        protected override void OnEnable()
        {
            base.OnEnable();

            _manager = (ConvaiNarrativeDesignManager)target;

            _characterComponentProp = serializedObject.FindProperty("_characterComponent");
            _sectionConfigsProp = serializedObject.FindProperty("_sectionConfigs");
            _templateKeysProp = serializedObject.FindProperty("_templateKeys");
            _isFetchingProp = serializedObject.FindProperty("_isFetching");
            _lastSyncTimeProp = serializedObject.FindProperty("_lastSyncTime");
            _onAnySectionChangedProp = serializedObject.FindProperty("_onAnySectionChanged");
            _onSectionDataReceivedProp = serializedObject.FindProperty("_onSectionDataReceived");
            _onSectionsSyncedProp = serializedObject.FindProperty("_onSectionsSynced");

            _lastCharacterComponent = _characterComponentProp.objectReferenceValue as MonoBehaviour;
            _lastTrackedCharacterId = GetCharacterIdFromComponent(_lastCharacterComponent);
        }

        protected override void OnRefresh()
        {
            _findings = _manager != null ? NarrativeSetupTroubleshooter.EvaluateManager(_manager) : null;
            _hasCharacter = _findings != null &&
                            !_findings.Exists(finding => finding.Id == NarrativeSetupTroubleshooter.ManagerUnboundId);
            _characterFindings.Clear();
            _otherFindings.Clear();
            if (_findings == null) return;
            foreach (ConvaiSetupFinding finding in _findings)
            {
                if (finding.Id == NarrativeSetupTroubleshooter.ManagerUnboundId ||
                    finding.Id == NarrativeSetupTroubleshooter.ManagerCharacterInvalidId)
                    _characterFindings.Add(finding);
                else
                    _otherFindings.Add(finding);
            }
        }

        protected override void OnBeforeInspectorGUI()
        {
            if (_manager == null)
                return;

            int count = _manager.ActiveSectionCount + _manager.OrphanedSectionCount;
            _sectionsTitle.text = count > 0 ? $"Narrative Sections ({count})" : "Narrative Sections";
        }

        protected override void DrawBody()
        {
            RunAfterPass(ConvaiSetupStatus.Boxes(_otherFindings, Tone));

            DrawCharacterCard();
            DrawSyncStatusCard();
            DrawSectionsCard();
            DrawTemplateKeysCard();
            DrawEventsCard();

            CheckCharacterChange();
        }

        /// <summary>
        ///     Shows the expected character type while keeping an assigned custom character agent editable.
        /// </summary>
        private void DrawCharacterField()
        {
            Object current = _characterComponentProp.objectReferenceValue;
            if (current != null && !(current is ConvaiCharacter))
            {
                EditorGUILayout.PropertyField(_characterComponentProp, CharacterLabel);
                return;
            }
            Rect row = EditorGUILayout.GetControlRect();
            GUIContent label = EditorGUI.BeginProperty(row, CharacterLabel, _characterComponentProp);
            EditorGUI.BeginChangeCheck();
            Object selected = EditorGUI.ObjectField(row, label, current, typeof(ConvaiCharacter), true);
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
            RunAfterPass(ConvaiSetupStatus.Boxes(_characterFindings, Tone));
        }

        private void DrawSyncStatusCard()
        {
            if (_manager == null)
                return;

            DrawSection(SectionSyncId, SyncSection, Glyphs.Routing, DrawSyncStatus);
        }

        private void DrawSyncStatus()
        {
            bool isFetching = _isFetchingProp?.boolValue ?? false;
            bool hasCharacterId = !string.IsNullOrEmpty(_manager.GetCharacterId());
            bool enabled = !isFetching && hasCharacterId;
            GUIContent reason = enabled ? null : isFetching ? RefreshBusyReason : RefreshNeedsCharacterReason;
            using (new EditorGUI.DisabledScope(!enabled))
            {
                if (Theme.GhostButtonRow(RefreshButton) == 0)
                    EditorApplication.delayCall += () =>
                    {
                        if (this == null || _manager == null || _manager.IsFetching ||
                            string.IsNullOrEmpty(_manager.GetCharacterId())) return;
                        _manager.FetchAndSyncFromBackendAsync(useDraft: true).AsTask().Forget("narrative sync");
                    };
            }
            if (reason != null) Theme.WrappedLabel(reason, Theme.CaptionWrapped);

            int activeCount = _manager.ActiveSectionCount;
            int orphanedCount = _manager.OrphanedSectionCount;

            string statusText = orphanedCount > 0
                ? $"{activeCount} sections, {orphanedCount} orphaned"
                : $"{activeCount} sections";

            GUILayout.Space(Theme.SpaceXS);
            Theme.KeyValueRow(SectionCountLabel, statusText, labelWidth: Theme.FieldColumnLabelWidth);

            string lastSync = _lastSyncTimeProp.stringValue;
            if (!string.IsNullOrEmpty(lastSync))
                Theme.KeyValueRow(LastSyncLabel, lastSync, labelWidth: Theme.FieldColumnLabelWidth);
        }

        private void DrawSectionsCard()
        {
            if (_manager == null)
                return;

            DrawSection(SectionSectionsId, _sectionsTitle, Glyphs.Content, () =>
            {
                if (_sectionConfigsProp == null || _sectionConfigsProp.arraySize == 0)
                    Theme.InfoBox("No Sections Yet", (_isFetchingProp?.boolValue ?? false)
                        ? RefreshBusyReason.text : !string.IsNullOrEmpty(_manager.GetCharacterId())
                            ? EmptyWithCharacter : EmptyWithoutCharacter);
                else
                {
                    GUILayout.Space(Theme.SpaceXS);

                    for (int i = 0; i < _sectionConfigsProp.arraySize; i++)
                    {
                        SerializedProperty sectionProp = _sectionConfigsProp.GetArrayElementAtIndex(i);
                        if (sectionProp != null)
                            DrawNarrativeSectionEntry(sectionProp, i);
                    }
                }
            });
        }

        private void DrawNarrativeSectionEntry(SerializedProperty sectionProp, int index)
        {
            SerializedProperty sectionIdProp = sectionProp.FindPropertyRelative("_sectionId");
            SerializedProperty sectionNameProp = sectionProp.FindPropertyRelative("_sectionName");
            SerializedProperty isOrphanedProp = sectionProp.FindPropertyRelative("_isOrphaned");
            SerializedProperty onStartProp = sectionProp.FindPropertyRelative("_onSectionStart");
            SerializedProperty onEndProp = sectionProp.FindPropertyRelative("_onSectionEnd");

            string sectionId = sectionIdProp?.stringValue ?? "";
            string sectionName = sectionNameProp?.stringValue ?? "";
            bool isOrphaned = isOrphanedProp?.boolValue ?? false;

            // Keyed by the narrative section's own id, so a fold survives a rename on the dashboard
            // and a re-sync that reorders the list.
            string foldId = string.IsNullOrEmpty(sectionId)
                ? $"NarrativeSection.{index}"
                : $"NarrativeSection.{sectionId}";

            string displayName = !string.IsNullOrEmpty(sectionName) ? sectionName : sectionId;

            if (isOrphaned)
                displayName = $"{Glyphs.Status.Warn} {displayName} (orphaned)";

            DrawSection(foldId, displayName, Glyphs.Events, () =>
            {
                Theme.KeyValueRow(SectionIdLabel, sectionId, labelWidth: Theme.FieldColumnLabelWidth);

                EditorGUILayout.Space(Theme.SpaceXXS);

                EditorGUILayout.PropertyField(onStartProp, OnSectionStartLabel);
                EditorGUILayout.PropertyField(onEndProp, OnSectionEndLabel);
            }, defaultExpanded: false, accent: isOrphaned ? Theme.StatusWarn : (Color?)null);
        }

        private void DrawTemplateKeysCard()
        {
            DrawSection(SectionTemplateKeysId, TemplateKeysSection, Glyphs.Content, () =>
            {
                if (_templateKeysProp != null)
                    EditorGUILayout.PropertyField(_templateKeysProp, KeysLabel, true);

                GUILayout.Space(Theme.SpaceXS);
                Theme.WrappedLabel(TemplateKeysNote, Theme.MutedWrapped);

                EditorGUILayout.Space(Theme.SpaceXS);

                bool isPlaying = UnityEngine.Application.isPlaying;
                using (new EditorGUI.DisabledScope(!isPlaying))
                {
                    if (Theme.GhostButtonRow(isPlaying ? SendToServerButton : SendToServerOfflineButton) == 0)
                        _manager.SendTemplateKeysUpdate();
                }
            }, defaultExpanded: false);
        }

        private void DrawEventsCard()
        {
            DrawSection(SectionEventsId, EventsSection, Glyphs.Events, () =>
            {
                EditorGUILayout.PropertyField(_onAnySectionChangedProp, OnAnySectionChangedLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onSectionDataReceivedProp, OnSectionDataReceivedLabel);
                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUILayout.PropertyField(_onSectionsSyncedProp, OnSectionsSyncedLabel);
            }, defaultExpanded: false);
        }

        private void CheckCharacterChange()
        {
            if (_characterComponentProp == null || _manager == null)
                return;

            var currentCharacter = _characterComponentProp.objectReferenceValue as MonoBehaviour;
            string currentCharacterId = GetCharacterIdFromComponent(currentCharacter);

            bool characterIdChanged = !string.IsNullOrEmpty(_lastTrackedCharacterId) &&
                                      !string.IsNullOrEmpty(currentCharacterId) &&
                                      _lastTrackedCharacterId != currentCharacterId;

            bool hasExistingSections = _manager.ActiveSectionCount > 0 || _manager.OrphanedSectionCount > 0;

            if (characterIdChanged && hasExistingSections)
            {
                if (!_hasPendingCharacterChange)
                {
                    _hasPendingCharacterChange = true;
                    _pendingNewCharacter = currentCharacter;
                    _pendingNewCharacterId = currentCharacterId;

                    EditorApplication.delayCall += ShowCharacterChangeDialog;
                }
            }
            else if (currentCharacter != _lastCharacterComponent && currentCharacter != null)
            {
                _lastCharacterComponent = currentCharacter;
                _lastTrackedCharacterId = currentCharacterId;

                if (currentCharacter is IConvaiCharacterAgent)
                    RequestAutoRefresh(_manager, currentCharacter);
            }
        }

        // Capture only when queuing, not on every draw that checks the character.
        private void RequestAutoRefresh(ConvaiNarrativeDesignManager manager, MonoBehaviour expectedCharacter)
        {
            EditorApplication.delayCall += () =>
            {
                if (manager == null || expectedCharacter == null || manager.IsFetching ||
                    manager.CharacterComponent != expectedCharacter) return;
                manager.FetchAndSyncFromBackendAsync(useDraft: true).AsTask().Forget("narrative sync");
                if (this != null) Repaint();
            };
        }

        /// <summary>
        ///     Runs from <see cref="EditorApplication.delayCall" />, outside the GUI pass, so it asks
        ///     synchronously. The inspector may have closed by then: it works on the captured manager
        ///     and reverts through a fresh <see cref="SerializedObject" />.
        /// </summary>
        private void ShowCharacterChangeDialog()
        {
            _hasPendingCharacterChange = false;

            ConvaiNarrativeDesignManager manager = _manager;
            if (manager == null)
                return;

            if (ConvaiEditorFeedback.Confirm(CharacterChangeTitle, CharacterChangeMessage, CharacterChangeConfirm))
            {
                manager.ClearAllSectionConfigs();

                EditorUtility.SetDirty(manager);
                InvalidateRefresh();

                _lastCharacterComponent = _pendingNewCharacter;
                _lastTrackedCharacterId = _pendingNewCharacterId;

                EditorApplication.delayCall += () =>
                {
                    if (manager != null && !manager.IsFetching)
                    {
                        manager.FetchAndSyncFromBackendAsync(useDraft: true).AsTask().Forget("narrative sync");
                        Repaint();
                    }
                };
            }
            else
            {
                using var serialized = new SerializedObject(manager);
                serialized.FindProperty("_characterComponent").objectReferenceValue = _lastCharacterComponent;
                serialized.ApplyModifiedProperties();
                InvalidateRefresh();
                Repaint();
            }

            _pendingNewCharacter = null;
            _pendingNewCharacterId = null;
        }

        private string GetCharacterIdFromComponent(MonoBehaviour component)
        {
            if (component is IConvaiCharacterAgent agent)
                return agent.CharacterId;
            return null;
        }
    }
}
