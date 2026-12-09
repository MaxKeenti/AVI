using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Editor.AI;
using Convai.Editor.ConfigurationWindow;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.Services;
using Convai.Editor.Settings;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using Convai.Editor.Utilities;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiCharacter" />: its identity, audio and session behaviour, a
    ///     validation section, and a Play-mode readout.
    /// </summary>
    [CustomEditor(typeof(ConvaiCharacter))]
    internal sealed class ConvaiCharacterEditor : ConvaiInspectorEditor
    {
        private Action _drawSetupCheckActions;

        private const string TitleText = "Convai Character";
        private const string SubtitleText = "Conversational character";

        private const string PurposeText =
            "One conversational character in this scene — its identity, audio output and session behavior.";

        private const string SectionIdentityId = "Identity";
        private const string SectionAudioId = "Audio";
        private const string SectionSessionId = "Session";
        private const string SectionMemoryId = "Memory";

        internal static readonly string[] PrimarySectionTitles =
        {
            "Identity", "Audio", "Session", "Memory", ConvaiSetupChecklist.Title
        };

        private static readonly GUIContent IdentitySection = new("Identity");
        private static readonly GUIContent AudioSection = new("Audio");
        private static readonly GUIContent SessionSection = new("Session");
        private static readonly GUIContent MemorySection = new("Memory");

        #region Labels

        private static readonly GUIContent CharacterIdLabel = new(
            "Character ID",
            "The ID from this character's page on the Convai dashboard, in the form " +
            "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.");

        private static readonly GUIContent CharacterNameLabel = new(
            "Character Name",
            "Shown in transcripts and logs. Fetch replaces it with the name set on the Convai dashboard.");

        private static readonly GUIContent NameTagColorLabel = new(
            "Name Tag Color", "Color of this character's name in transcripts and name tags.");

        private static readonly GUIContent PlayVoiceLabel = new(
            "Play Voice On Start",
            "Plays this character's voice from the moment the session starts. Turn it off for a text-only " +
            "character; the voice can still be switched on from code.");

        private static readonly GUIContent ReadyTimeoutLabel = new(
            "Ready Timeout (s)",
            "How long to wait for the character to be ready after connecting before reporting a failure. " +
            "0 waits for as long as it takes.");

        private static readonly GUIContent ResumeGroup = new("Resume");

        private static readonly GUIContent ResumeLabel = new(
            "Resume Last Conversation",
            "On connect, continue this character's last conversation instead of starting a fresh one.");

        private static readonly GUIContent SessionIdLabel = new(
            "Session ID",
            "The conversation the SDK holds for this character, filled in after a successful connect. " +
            "To resume a specific one, pass it in RoomSessionConnectOptions.");

        private static readonly GUIContent OpeningContextGroup = new("Opening Context");

        private static readonly GUIContent DynamicInfoLabel = new(
            "Initial Dynamic Info",
            "Sends the text below with the connect request, so the character knows it from its first reply " +
            "and keeps it in context.");

        private static readonly GUIContent DynamicInfoTextLabel = new(
            "Text", "What the character should know as the conversation starts — where the player is, what just happened.");

        private static readonly GUIContent DiagnosticsGroup = new("Diagnostics");

        private static readonly GUIContent MemoryEnabledLabel = new(
            "Long-Term Memory",
            "Whether this character remembers each end user across sessions. Stored on Convai, so it applies " +
            "to every app that uses the character.");

        private static readonly GUIContent EndUserIdLabel = new(
            "End-User ID",
            "Whether a connect must send an end-user ID while memory is on. Applies to every version of the " +
            "character at once.");

        private static readonly GUIContent[] EndUserIdOptions =
        {
            new("Required", "A connect without an end-user ID is refused."),
            new("Optional", "A connect without an end-user ID still works, but nothing from it is remembered.")
        };

        private static readonly GUIContent ConnectResponseLabel = new(
            "Connect Response",
            "The server's reply to the last room connect in this Editor session. It stays available after " +
            "Play mode stops, until the next connect.");

        private static readonly GUIContent InjectedLabel = new(
            "Registered With Manager", "Whether the Convai Manager has picked up this character.");

        private static readonly GUIContent SessionStateLabel = new(
            "Session State", "Where this character is in its connect, run and disconnect cycle.");

        private static readonly GUIContent CharacterReadyLabel = new(
            "Character Ready", "What this character believes about itself: whether it is ready to talk.");

        /// <remarks>
        ///     Ready and available are not the same answer, and the difference is the whole reason a
        ///     message can be sent to a connected room and reach nobody. In a room with a roster the
        ///     room decides, not this character.
        /// </remarks>
        private static readonly GUIContent PlayerCanTalkLabel = new(
            "Player Can Talk",
            "Whether a message sent now would reach this character. In a room with a roster the room " +
            "decides, not the character.");

        private static readonly GUIContent SpeakingLabel = new(
            "Speaking", "Whether this character's voice is playing right now.");

        #endregion

        #region Buttons

        private static readonly GUIContent CopyIdButton = new("Copy", "Copy the Character ID.");
        private static readonly GUIContent CopyIdEmptyButton = new("Copy", "There is no Character ID to copy yet.");

        private static readonly GUIContent FetchButton = new(
            "Fetch", "Replace the name with the one set on the Convai dashboard.");

        private static readonly GUIContent FetchInvalidIdButton = new(
            "Fetch", "Enter a valid Character ID first.");

        private static readonly GUIContent FetchNoApiKeyButton = new(
            "Fetch", "Add your API key in " + ConvaiEditorMenu.SettingsPage + " first.");

        private static readonly GUIContent FetchBusyButton = new("Fetch", "Fetching the name…");

        private static readonly GUIContent OpenDashboardButton = new(
            "Open In Dashboard", "Open this character's page on the Convai dashboard.");

        private static readonly GUIContent FindIdButton = new(
            "Find ID In Dashboard", "Open the Convai dashboard to copy your character's ID.");

        private static readonly GUIContent CopySessionIdButton = new(
            "Copy Session ID", "Copy this character's session ID.");

        private static readonly GUIContent CopySessionIdEmptyButton = new(
            "Copy Session ID", "There is no session ID yet. One is filled in after a successful connect.");

        private static readonly GUIContent CopyJsonButton = new(
            "Copy JSON",
            "Copy the whole connect response as JSON — room, session and trace IDs and anything else the " +
            "server sent — with SDK, Unity and platform details. The room token is redacted.");

        private static readonly GUIContent CopyJsonUnavailableButton = new(
            "Copy JSON", "Connect once in Play mode to capture the response.");

        private static readonly GUIContent RecheckButton = new(
            "Recheck", "Run these checks again against the scene as it is now.");

        private static readonly GUIContent ProjectSettingsButton = new(
            "Open Settings", "Opens " + ConvaiEditorMenu.SettingsPage + ", where the API key lives.");

        private static readonly GUIContent QuickstartButton = new(
            "Quickstart Guide", "Open the Unity SDK quickstart in your browser.");

        private static readonly GUIContent RefreshMemoryButton = new(
            "Refresh", "Read this character's memory settings from Convai again.");

        private static readonly GUIContent ManageMemoriesButton = new(
            "Manage Memories…",
            "Open Long-Term Memory for this character: see, add and delete what it remembers about each end user.");

        #endregion

        private const string NotCapturedYet = "Not captured yet";

        private ConvaiCharacter _character;
        private ConvaiCharacterVersionDropdownState _versionDropdown;
        private ConvaiCharacterMemorySettingsState _memorySettings;

        /// <summary>Other characters in the loaded scenes holding this character's Character ID.</summary>
        private readonly List<ConvaiCharacter> _idConflicts = new();

        /// <summary>The Validation checks, rebuilt by <see cref="OnRefresh" />.</summary>
        private readonly List<ConvaiSetupFinding> _checks = new();

        private ConvaiModuleFindingSeverity _worst;

        private bool _idConflictsDirty = true;
        private bool _sceneCharacterCountDirty = true;
        private bool _hasMultipleSceneCharacters;
        private ConvaiModuleFindingSeverity _managerSeverity;
        private string _idConflictsScannedId;
        private SerializedProperty _characterIdProp;
        private SerializedProperty _characterVersionModeProp;
        private SerializedProperty _characterVersionProp;
        private SerializedProperty _characterVersionReferenceProp;
        private SerializedProperty _characterNameProp;
        private SerializedProperty _characterReadyTimeoutProp;
        private SerializedProperty _dynamicInfoKeepInContextProp;
        private SerializedProperty _dynamicInfoTextProp;
        private SerializedProperty _enableRemoteAudioProp;
        private SerializedProperty _enableSessionResumeProp;
        private SerializedProperty _nameTagColorProp;

        private bool _isFetchingName;

        /// <summary>Why the last fetch failed, for the Character ID it was run against.</summary>
        private string _fetchError;

        private string _fetchErrorForId;

        /// <summary>Whether the failure was the request itself, where the API key is the usual cause.</summary>
        private bool _fetchErrorOffersSettings;

        /// <summary>The snapshot <see cref="_connectResponseReading" /> was formatted from, so it is formatted once.</summary>
        private ConvaiConnectResponseSnapshot _connectResponseShown;

        private string _connectResponseReading = NotCapturedYet;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        protected override string TroubleshooterModuleId => ConvaiCharacterSetupHealthProvider.CharacterModuleId;

        /// <summary>The chip derived from the same checks as the setup section.</summary>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, _worst);

        protected override void OnEnable()
        {
            base.OnEnable();
            _drawSetupCheckActions = DrawSetupCheckActions;

            _character = (ConvaiCharacter)target;
            _versionDropdown = new ConvaiCharacterVersionDropdownState(Repaint);
            _memorySettings = new ConvaiCharacterMemorySettingsState(Repaint);

            _characterIdProp = serializedObject.FindProperty("_characterId");
            _characterVersionModeProp = serializedObject.FindProperty("_characterVersionMode");
            _characterVersionProp = serializedObject.FindProperty("_characterVersion");
            _characterVersionReferenceProp = serializedObject.FindProperty("_characterVersionReference");
            _characterNameProp = serializedObject.FindProperty("_characterName");
            _nameTagColorProp = serializedObject.FindProperty("_nameTagColor");
            _enableRemoteAudioProp = serializedObject.FindProperty("_enableRemoteAudio");
            _enableSessionResumeProp = serializedObject.FindProperty("_enableSessionResume");
            _characterReadyTimeoutProp = serializedObject.FindProperty("_characterReadyTimeoutSeconds");
            _dynamicInfoTextProp = serializedObject.FindProperty("_initialDynamicInfoText");
            _dynamicInfoKeepInContextProp = serializedObject.FindProperty("_initialDynamicInfoKeepInContext");

            EditorApplication.hierarchyChanged += MarkIdConflictsDirty;
            ApiKeyValidationService.SavedKeyChecked += OnSavedKeyChecked;
            ConvaiSettingsViewContext.CredentialsChangedAnywhere += OnSavedKeyChecked;
            MarkIdConflictsDirty();
        }

        protected override void OnDisable()
        {
            _versionDropdown?.Dispose();
            _versionDropdown = null;
            _memorySettings?.Dispose();
            _memorySettings = null;
            EditorApplication.hierarchyChanged -= MarkIdConflictsDirty;
            ApiKeyValidationService.SavedKeyChecked -= OnSavedKeyChecked;
            ConvaiSettingsViewContext.CredentialsChangedAnywhere -= OnSavedKeyChecked;
            base.OnDisable();
        }

        /// <summary>
        ///     Rescans what the checks need and rebuilds them: the ID conflict, the Convai Manager, and
        ///     the character count the version feedback depends on. A malformed or shared Character ID
        ///     is reported once, by its Validation row.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The likeliest way to get a second character is to duplicate the first, and the
        ///         copy arrives holding its Character ID. Nothing in the editor used to mention it.
        ///         What the author saw instead was a scene that had worked yesterday connecting to
        ///         one character twice, or one character's voice arriving from the other's mouth —
        ///         symptoms that send a reader looking at audio and routing rather than at the ID.
        ///     </para>
        ///     <para>
        ///         A shared ID is an error rather than a warning, and not only in multi-character
        ///         scenes: the registry keys ownership, participants and audio by Character ID whatever
        ///         shape the room is, so the second character never gets routing of its own.
        ///     </para>
        /// </remarks>
        protected override void OnRefresh()
        {
            _checks.Clear();
            _worst = ConvaiModuleFindingSeverity.Ok;
            if (!HasRequiredProperties())
                return;

            RefreshIdConflicts();
            if (_sceneCharacterCountDirty)
            {
                _hasMultipleSceneCharacters =
                    ConvaiCharacterVersionEditorFields.HasMultipleCharactersInScene(_character);
                _sceneCharacterCountDirty = false;
            }

            ConvaiCharacterSetupHealthProvider.Evaluate(_character, _idConflicts, _managerSeverity,
                ConvaiProjectSetupReport.CheckCredentials(), _checks);
            _worst = ConvaiSetupStatus.Worst(_checks);
        }

        /// <summary>
        ///     Rescans for the conflict only when something that could change the answer has
        ///     changed.
        /// </summary>
        /// <remarks>
        ///     This walks every loaded scene, so even on the refresh hook's schedule it rescans only
        ///     when the answer can have moved. Two things move it and both are watched: the hierarchy
        ///     changing, which is where a duplicate arrives from, and this character's own ID being
        ///     edited, which is a serialized change no hierarchy event reports.
        /// </remarks>
        private void RefreshIdConflicts()
        {
            string currentId = _character != null ? _character.CharacterId : null;
            if (!_idConflictsDirty &&
                string.Equals(currentId, _idConflictsScannedId, StringComparison.Ordinal))
                return;

            if (_idConflictsDirty)
                _managerSeverity = ConvaiSceneReadiness.CheckSetupManager()?.Severity ?? ConvaiModuleFindingSeverity.Ok;

            _idConflictsDirty = false;
            _idConflictsScannedId = currentId;
            ConvaiCharacterIdConflicts.FindOthersSharingId(_character, _idConflicts);
        }

        private void OnSavedKeyChecked()
        {
            InvalidateRefresh();
            Repaint();
        }

        private void MarkIdConflictsDirty()
        {
            _idConflictsDirty = true;
            _sceneCharacterCountDirty = true;
            InvalidateRefresh();
            Repaint();
        }

        protected override void DrawBody()
        {
            // Without the identity properties there is no bespoke page left to draw, so fall through
            // to the attribute-driven renderer rather than showing an empty inspector.
            if (!HasRequiredProperties())
            {
                DrawGeneratedSections();
                return;
            }

            DrawIdentitySection();
            DrawAudioSection();
            DrawSessionSection();
            DrawMemorySection();
            DrawSetupCheck(_checks, _drawSetupCheckActions);
        }

        /// <remarks>Every reading changes without the Inspector being touched.</remarks>
        protected override bool HasLiveRows => true;

        /// <remarks>
        ///     Readings, not disabled fields: a greyed-out toggle is the shape of a form somebody has
        ///     switched off, and a reader tries to click it.
        /// </remarks>
        protected override void DrawLiveRows()
        {
            YesNoRow(InjectedLabel, _character.IsInjected);
            Theme.KeyValueRow(SessionStateLabel, ObjectNames.NicifyVariableName(_character.SessionState.ToString()));
            YesNoRow(CharacterReadyLabel, _character.IsCharacterReady);
            Theme.KeyValueRow(
                PlayerCanTalkLabel, ObjectNames.NicifyVariableName(_character.ConversationAvailability.ToString()));
            YesNoRow(SpeakingLabel, _character.IsSpeaking);

            string sessionId = _character.CharacterSessionId;
            bool hasSessionId = !string.IsNullOrEmpty(sessionId);
            Theme.KeyValueRow(
                SessionIdLabel, hasSessionId ? sessionId : "Not connected yet",
                hasSessionId ? null : (Color?)Theme.TextMuted);

            GUILayout.Space(Theme.SpaceXS);
            using (new EditorGUI.DisabledScope(!hasSessionId))
                if (Theme.GhostButtonRow(hasSessionId ? CopySessionIdButton : CopySessionIdEmptyButton) == 0)
                    CopyToClipboard(sessionId, "Session ID copied");
        }

        private static void YesNoRow(GUIContent label, bool value) =>
            Theme.KeyValueRow(label, value ? "Yes" : "No", value ? Theme.StatusReady : Theme.TextMuted);

        private bool HasRequiredProperties() =>
            _characterIdProp != null &&
            _characterNameProp != null &&
            _enableRemoteAudioProp != null &&
            _enableSessionResumeProp != null;

        private void DrawIdentitySection()
        {
            DrawSection(SectionIdentityId, IdentitySection, Glyphs.Identity, () =>
            {
                string characterId = _character.CharacterId ?? string.Empty;
                bool idIsValid = string.IsNullOrEmpty(ConvaiCharacterSetupHealthProvider.ValidateCharacterId(characterId));

                Rect idField = Theme.FieldWithActions(
                    characterId.Length > 0 ? CopyIdButton : CopyIdEmptyButton, characterId.Length > 0,
                    null, false, out int idClicked);

                EditorGUI.PropertyField(idField, _characterIdProp, CharacterIdLabel);

                if (idClicked == 0)
                    CopyToClipboard(characterId, "Character ID copied");

                GUIContent fetch = FetchButtonFor(idIsValid, out bool canFetch);
                Rect nameField = Theme.FieldWithActions(fetch, canFetch, null, false, out int nameClicked);
                EditorGUI.PropertyField(nameField, _characterNameProp, CharacterNameLabel);

                if (nameClicked == 0)
                    FetchCharacterNameFromApi();

                DrawFetchStatus(characterId);

                EditorGUILayout.PropertyField(_nameTagColorProp, NameTagColorLabel);
                ConvaiCharacterVersionEditorFields.Draw(_characterIdProp, _characterVersionModeProp,
                    _characterVersionProp, _characterVersionReferenceProp, _versionDropdown, showStatus: idIsValid);

                // Setup Check owns an invalid or missing Character ID. Version warnings become useful once it is valid.
                if (idIsValid) DrawVersionSelectionFeedback();

                GUILayout.Space(Theme.SpaceXS);
                if (Theme.GhostButtonRow(idIsValid ? OpenDashboardButton : FindIdButton) == 0)
                    UnityEngine.Application.OpenURL(idIsValid
                        ? ConvaiEditorLinks.CharacterDashboardUrl(characterId)
                        : ConvaiEditorLinks.DashboardHomeUrl);
            });
        }

        /// <summary>The Fetch button in its current state; its tooltip carries the reason it is disabled.</summary>
        private GUIContent FetchButtonFor(bool idIsValid, out bool enabled)
        {
            enabled = false;
            if (!idIsValid) return FetchInvalidIdButton;
            if (ConvaiSettings.Instance == null || !ConvaiSettings.Instance.HasApiKey) return FetchNoApiKeyButton;
            if (_isFetchingName) return FetchBusyButton;

            enabled = true;
            return FetchButton;
        }

        /// <summary>
        ///     What the last fetch is doing or did, under the field it writes to. A failure used to go
        ///     to the Console only, so from the Inspector a failed fetch and a fetch that returned the
        ///     same name looked identical: nothing happened.
        /// </summary>
        private void DrawFetchStatus(string characterId)
        {
            if (_isFetchingName)
            {
                Theme.WrappedLabel("Fetching the name from Convai…", Theme.CaptionWrapped);
                return;
            }

            if (string.IsNullOrEmpty(_fetchError) ||
                !string.Equals(_fetchErrorForId, characterId, StringComparison.Ordinal))
                return;

            if (_fetchErrorOffersSettings)
                Theme.WarningBox(
                    "Couldn't Fetch The Name",
                    _fetchError,
                    ProjectSettingsButton.text,
                    ConvaiConfigurationWindowEditor.OpenSettingsWindow);
            else
                Theme.WarningBox("Couldn't Fetch The Name", _fetchError);
        }

        private void DrawAudioSection()
        {
            DrawSection(SectionAudioId, AudioSection, Glyphs.Content, () =>
            {
                EditorGUILayout.PropertyField(_enableRemoteAudioProp, PlayVoiceLabel);

                if (!_character.EnableRemoteAudioOnStart || ConvaiSceneReadiness.AudioComponents(_character).Output)
                    return;

                Theme.WarningBox(
                    "Nothing Will Play The Voice",
                    "Play Voice On Start is on, but this GameObject has no Convai Audio Output to play it through.",
                    "Add Convai Audio Output",
                    () =>
                    {
                        Undo.AddComponent<ConvaiAudioOutput>(_character.gameObject);
                        EditorUtility.SetDirty(_character);
                    });
            });
        }

        private void DrawVersionSelectionFeedback()
        {
            if (!ConvaiCharacterVersionReference.TryCreate(_character.CharacterId,
                    _character.CharacterVersionMode, _character.CharacterVersion,
                    out _, out string error, _character.SelectedCharacterReference))
            {
                Theme.WarningBox("Character Version", error);
                return;
            }

            if (_hasMultipleSceneCharacters && _character.CharacterVersionMode == ConvaiCharacterVersionMode.Specific)
                Theme.WarningBox("Versioned Connections",
                    "This scene contains multiple Convai Characters. Multi-character rosters do not yet " +
                    "support released version selection. Choose Live for multi-character rooms.");
        }

        /// <summary>
        ///     How and when this character connects, the conversation it resumes, what it is told as
        ///     it starts, and the server's last answer — in that order, each group named.
        /// </summary>
        private void DrawSessionSection()
        {
            DrawSection(SectionSessionId, SessionSection, Glyphs.Routing, () =>
            {
                EditorGUILayout.PropertyField(_characterReadyTimeoutProp, ReadyTimeoutLabel);

                Theme.GroupCaption(ResumeGroup);
                EditorGUILayout.PropertyField(_enableSessionResumeProp, ResumeLabel);

                Theme.GroupCaption(OpeningContextGroup);
                EditorGUILayout.PropertyField(_dynamicInfoKeepInContextProp, DynamicInfoLabel);
                if (_dynamicInfoKeepInContextProp != null && _dynamicInfoKeepInContextProp.boolValue)
                    using (new EditorGUI.IndentLevelScope())
                        EditorGUILayout.PropertyField(_dynamicInfoTextProp, DynamicInfoTextLabel);

                Theme.GroupCaption(DiagnosticsGroup);
                DrawConnectResponseRow();
            });
        }

        /// <summary>
        ///     When the last connect answered and which room it put the scene in, with the whole answer
        ///     one click away for a backend bug report.
        /// </summary>
        private void DrawConnectResponseRow()
        {
            ConvaiConnectResponseSnapshot snapshot = ConvaiConnectResponseLog.Latest;
            if (!ReferenceEquals(snapshot, _connectResponseShown))
            {
                _connectResponseShown = snapshot;
                _connectResponseReading = snapshot == null
                    ? NotCapturedYet
                    : $"{snapshot.ReceivedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} · {snapshot.Details.RoomName}";
            }

            bool available = snapshot != null;
            Rect row = Theme.FieldWithActions(
                available ? CopyJsonButton : CopyJsonUnavailableButton, available, null, false, out int clicked);
            Rect value = EditorGUI.PrefixLabel(row, ConnectResponseLabel);
            GUI.Label(value, _connectResponseReading,
                available ? Theme.ReadingValue : Theme.ReadingValueTinted(Theme.TextMuted));

            if (clicked == 0)
                CopyToClipboard(
                    ConvaiConnectResponseReport.Build(
                        snapshot, _character.CharacterId, _character.CharacterName, _character.CharacterReference),
                    "Connect response copied (token and end-user fields redacted)");
        }

        /// <summary>
        ///     The character's long-term memory settings on Convai: whether it remembers end users, and whether
        ///     a connect must send an end-user ID. Collapsed by default, so selecting a character makes no request
        ///     until the section is opened.
        /// </summary>
        private void DrawMemorySection()
        {
            object context = MemoryContextKey(_character.CharacterId);
            ConvaiMemorySettingsSnapshot shown = _memorySettings.IsCurrentContext(context) ? _memorySettings.Settings : null;
            string summary = shown == null ? null : shown.Enabled ? "On" : "Off";
            DrawSection(SectionMemoryId, MemorySection, Glyphs.Visibility, () =>
            {
                string characterId = _character.CharacterId ?? string.Empty;
                bool idIsValid = string.IsNullOrEmpty(ConvaiCharacterSetupHealthProvider.ValidateCharacterId(characterId));
                bool hasApiKey = ConvaiSettings.Instance != null && ConvaiSettings.Instance.HasApiKey;
                EnsureMemoryContext(context, characterId, idIsValid, hasApiKey);

                if (!idIsValid)
                {
                    Theme.WrappedLabel("Enter a valid Character ID to see its memory settings.", Theme.CaptionWrapped);
                    return;
                }

                if (!hasApiKey)
                {
                    Theme.WarningBox(
                        "Needs An API Key",
                        "Memory settings are read and changed with the project's API key. Add it in " +
                        ConvaiEditorMenu.SettingsPage + ".",
                        ProjectSettingsButton.text,
                        ConvaiConfigurationWindowEditor.OpenSettingsWindow);
                    return;
                }

                DrawMemorySettingsRows();

                if (_character.CharacterVersionMode == ConvaiCharacterVersionMode.Specific)
                    Theme.InfoBox("Pinned Version",
                        "This character connects to a pinned version. Its memory on/off comes from that version's " +
                        "saved settings, so this switch won't change it. The End-user ID setting applies right away.");

                GUILayout.Space(Theme.SpaceXXS);
                if (Theme.GhostButtonRow(ManageMemoriesButton) == 0)
                    ConvaiConfigurationWindowEditor.OpenLongTermMemoryWindow(characterId);
            }, defaultExpanded: false, summary: summary);
        }

        private void DrawMemorySettingsRows()
        {
            ConvaiCharacterMemorySettingsState state = _memorySettings;
            ConvaiMemorySettingsSnapshot settings = state.Settings;
            bool busy = state.IsLoading;

            Rect row = Theme.FieldWithActions(RefreshMemoryButton, state.CanRefresh && !busy, null, false,
                out int clicked);
            using (new EditorGUI.DisabledScope(busy || settings == null))
            {
                bool enabled = settings?.Enabled ?? false;
                if (EditorGUI.Toggle(row, MemoryEnabledLabel, enabled) != enabled)
                    RequestMemoryEnabled(!enabled);
            }

            if (clicked == 0)
                _ = state.RefreshAsync();

            if (busy)
                Theme.WrappedLabel(state.IsSaving ? "Saving to Convai…" : "Loading memory settings…",
                    Theme.CaptionWrapped);
            else if (!string.IsNullOrEmpty(state.Error))
                Theme.WarningBox("Memory Settings Unavailable", state.Error);

            if (settings == null || !settings.Enabled) return;

            int index = settings.EndUserIdRequired ? 0 : 1;
            using (new EditorGUI.DisabledScope(busy))
            {
                int next = EditorGUILayout.Popup(EndUserIdLabel, index, EndUserIdOptions);
                if (next != index)
                {
                    bool required = next == 0;
                    ConfirmCharacterChange(
                        "Change End-User ID Setting?",
                        "Change",
                        () => _ = state.UpdateAsync(null, required));
                }
            }

            Theme.WrappedLabel(EndUserIdOptions[index].tooltip, Theme.CaptionWrapped);
        }

        private void RequestMemoryEnabled(bool enabled)
        {
            ConvaiCharacterMemorySettingsState state = _memorySettings;
            ConfirmCharacterChange(
                enabled ? "Turn On Long-Term Memory?" : "Turn Off Long-Term Memory?",
                enabled ? "Turn On" : "Turn Off",
                () => _ = state.UpdateAsync(enabled, null));
        }

        /// <summary>
        ///     Memory settings change the character for every app that uses it, so each change asks first. The dialog
        ///     waits for the GUI pass to end, and does nothing if this inspector moved on meanwhile.
        /// </summary>
        private void ConfirmCharacterChange(string title, string confirmLabel, Action apply)
        {
            ConvaiCharacterMemorySettingsState state = _memorySettings;
            ConvaiEditorFeedback.ConfirmThen(
                title,
                "This changes the character for every app that uses it.",
                confirmLabel,
                () =>
                {
                    if (this == null || state != _memorySettings) return;
                    apply();
                });
        }

        private void EnsureMemoryContext(object context, string characterId, bool idIsValid, bool hasApiKey)
        {
            if (_memorySettings.IsCurrentContext(context)) return;

            string unavailableReason = !idIsValid ? "Enter a valid Character ID."
                : !hasApiKey ? "Needs an API key."
                : null;
            _ = _memorySettings.SetContextAsync(
                context,
                token => ConvaiMemorySettingsAuthoring.GetAsync(characterId, token),
                (enabled, required, token) =>
                    ConvaiMemorySettingsAuthoring.UpdateAsync(characterId, enabled, required, token),
                unavailableReason);
        }

        /// <summary>
        ///     Memory settings live on the character record at the environment host, so the character, the key and
        ///     that host decide which settings are shown. Kept in memory only, never logged.
        /// </summary>
        private static object MemoryContextKey(string characterId)
        {
            ConvaiSettings settings = ConvaiSettings.Instance;
            return Tuple.Create(characterId?.Trim(), settings?.ApiKey, settings?.ApiEnvironment,
                settings?.RestBaseUrlOverride);
        }

        /// <summary>Additional information and actions shown below the setup checks.</summary>
        private void DrawSetupCheckActions()
        {
            GUILayout.Space(Theme.SpaceXXS);
            int clicked = Theme.GhostButtonRow(RecheckButton, ProjectSettingsButton, QuickstartButton);
            if (clicked == 0)
            {
                MarkIdConflictsDirty();
            }
            else if (clicked == 1)
                ConvaiConfigurationWindowEditor.OpenSettingsWindow();
            else if (clicked == 2)
                UnityEngine.Application.OpenURL(ConvaiEditorLinks.DocsUnitySdkUrl);
        }

        /// <summary>Copies <paramref name="text" /> and says so where the click happened.</summary>
        private static void CopyToClipboard(string text, string confirmation)
        {
            if (string.IsNullOrEmpty(text)) return;

            EditorGUIUtility.systemCopyBuffer = text;
            ConvaiEditorFeedback.Toast(confirmation);
        }

        private void FetchCharacterNameFromApi() => _ = FetchCharacterNameFromApiAsync(EditorWindow.focusedWindow);

        private async Task FetchCharacterNameFromApiAsync(EditorWindow notifyWindow)
        {
            if (_isFetchingName) return;

            string characterId = _character?.CharacterId;
            var settings = ConvaiSettings.Instance;
            if (!string.IsNullOrEmpty(ConvaiCharacterSetupHealthProvider.ValidateCharacterId(characterId)) || settings == null || !settings.HasApiKey)
                return;

            _isFetchingName = true;
            _fetchError = null;
            Repaint();

            string characterReference = _character.CharacterReference;
            string fetchedName = null;
            string error = null;
            bool requestFailed = false;
            try
            {
                fetchedName = (await ConvaiEditorRest.ReadCharacterNameAsync(characterReference))?.Trim();
                if (string.IsNullOrEmpty(fetchedName))
                    error = "Convai returned no name for this character.";
            }
            catch (Exception ex)
            {
                error = $"{ex.Message} Check the API key in {ConvaiEditorMenu.SettingsPage} and the Character ID.";
                requestFailed = true;
                ConvaiLogger.Error($"Failed to fetch character name: {ex.Message}", LogCategory.Editor);
            }

            EditorApplication.delayCall += () =>
            {
                _isFetchingName = false;
                if (this == null || _character == null || _characterNameProp == null)
                    return;

                if (error != null)
                {
                    _fetchError = error;
                    _fetchErrorForId = characterId;
                    _fetchErrorOffersSettings = requestFailed;
                    Repaint();
                    return;
                }

                if (!ConvaiCharacterVersionReference.TryCreate(_character.CharacterId,
                        _character.CharacterVersionMode, _character.CharacterVersion,
                        out string currentReference, out _, _character.SelectedCharacterReference) ||
                    currentReference != characterReference)
                {
                    Repaint();
                    return;
                }

                serializedObject.UpdateIfRequiredOrScript();
                if (_characterNameProp.stringValue == fetchedName)
                {
                    ConvaiEditorFeedback.Toast(notifyWindow, "Name already matches the dashboard");
                    Repaint();
                    return;
                }

                Undo.RecordObject(_character, "Fetch Convai Character Name");
                _characterNameProp.stringValue = fetchedName;
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(_character);
                ConvaiEditorFeedback.Toast(notifyWindow, $"Name set to “{fetchedName}”");
                Repaint();
            };
        }
    }
}
