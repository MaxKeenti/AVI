using System;
using System.Collections.Generic;
using System.Globalization;
using Convai.Editor.AI;
using Convai.Editor.ConfigurationWindow;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.Settings.Services;
using Convai.Modules.Vision;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Runtime.Vision.Sources;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;
using View = Convai.Editor.Inspectors.ConvaiRoomControlInspectorView;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiRoomManager" />: how the player talks, how the scene
    ///     connects and a rolling setup health report, then one collapsed card per room feature —
    ///     Listening, Interruptions, Vision, Reconnect — diagnostics, and the Play-mode readout.
    /// </summary>
    [CustomEditor(typeof(ConvaiRoomManager))]
    internal sealed class ConvaiRoomManagerEditor : ConvaiInspectorEditor
    {
        private Action _drawSetupCheckActions;

        private const string TitleText = "Convai Room Manager";
        private const string SubtitleText = "Conversation room and turns";

        private const string PurposeText =
            "Owns the conversation room for this scene — connection, turn-taking and reconnect behavior.";

        private const string SectionDiagnosticsId = "Diagnostics";

        /// <remarks>
        ///     Kept as "Scene" so a project that already collapsed or expanded this section keeps its
        ///     choice across the rename to Connection. The id is storage, not copy.
        /// </remarks>
        private const string SectionConnectionId = "Scene";

        private static readonly GUIContent ConnectionSection = new("Connection");
        private static readonly GUIContent DiagnosticsSection = new("Diagnostics");

        private static readonly GUIContent AddVisionComponentsButton = new("Add Missing Components");

        private static readonly GUIContent RecheckButton = new(
            "Recheck", "Run these checks again against the scene as it is now.");

        private static readonly GUIContent OpenProjectSettingsButton = new(
            "Open Settings", "Opens " + ConvaiEditorMenu.SettingsPage + ", where the API key and server live.");

        private static readonly GUIContent CopyConnectResponseButton = new(
            "Copy Connect Response",
            "Copy the whole connect response as JSON — room, session and trace IDs and anything else the " +
            "server sent — with SDK, Unity and platform details. The room token is redacted.");

        private static readonly GUIContent SessionGroup = new("Session");
        private static readonly GUIContent InEffectGroup = new("Settings In Effect");
        private static readonly GUIContent WiringGroup = new("Wiring");

        private static readonly GUIContent SessionStateLabel = new(
            "Session State", "Where this room is in its connect, run and disconnect cycle.");

        private static readonly GUIContent ConnectedLabel = new(
            "Connected", "Whether the room connection is open right now.");

        private static readonly GUIContent CurrentRoomLabel = new("Room", "The room this scene has joined.");

        private static readonly GUIContent SessionIdLabel = new(
            "Session ID", "Identifies this conversation to the service. Quote it in a support request.");

        private static readonly GUIContent ConnectResponseLabel = new(
            "Connect Response",
            "When the server last answered a connect in this Editor session. Kept after Play mode stops, " +
            "until the next connect.");

        private static readonly GUIContent CoreServerLabel = new(
            "Realtime Server", "Taken from " + ConvaiEditorMenu.SettingsPage + ", for every scene in the project.");

        private static readonly GUIContent VisionContextLabel = new(
            "Vision", "Whether the character is being sent camera frames.");

        private static readonly GUIContent EffectiveConnectionLabel = new(
            "Connection Type", "The connection this room will actually open, set by Vision.");

        private static readonly GUIContent RoomControllerLabel = new(
            "Room Controller", "The implementation driving this room. Diagnostic.");

        private static readonly GUIContent TransportLabel = new(
            "Transport", "The transport carrying this room's audio and messages. Diagnostic.");

        private const string NotConnectedValue = "Not connected";
        private const string NotCapturedValue = "Not captured yet";

        private SerializedProperty _autoMicStartDelaySecondsProp;

        /// <summary>The Validation checks, rebuilt by <see cref="OnRefresh" />.</summary>
        private List<ConvaiSetupFinding> _checks = new();

        private ConvaiModuleFindingSeverity _worst;
        private SerializedProperty _connectOnStartProp;
        private SerializedProperty _debugProp;
        private SerializedProperty _respondModesProp;
        private SerializedProperty _resumePolicyProp;
        private ConvaiRoomManager _roomManager;
        private SerializedProperty _roomPushToTalkKeyProp;
        private SerializedProperty _roomRejoinTtlSecondsProp;
        private SerializedProperty _serverEndpointProp;
        private SerializedProperty _spawnAgentOnRejoinProp;
        private SerializedProperty _startWaitTimeoutMsProp;
        private SerializedProperty _turnTakingOptionsProp;
        private SerializedProperty _userVadSettingsProp;
        private SerializedProperty _visionContextModeProp;
        private SerializedProperty _visionInputSettingsProp;

        /// <summary>The card properties, built once per enable.</summary>
        private ConvaiRoomControlProperties _roomProperties;

        private ConvaiConnectResponseSnapshot _connectResponseShown;
        private string _connectResponseReading = NotCapturedValue;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        /// <summary>
        ///     Outside Play mode, the scene's setup status from the Validation checks; in Play mode,
        ///     whether the room is connected.
        /// </summary>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, _worst, busy: _roomManager != null && _roomManager.IsConnected);

        protected override void OnEnable()
        {
            base.OnEnable();
            _drawSetupCheckActions = DrawSetupCheckActions;

            _roomManager = (ConvaiRoomManager)target;

            _serverEndpointProp = serializedObject.FindProperty("<ServerEndpoint>k__BackingField");
            _connectOnStartProp = serializedObject.FindProperty("<ConnectOnStart>k__BackingField");
            _turnTakingOptionsProp = serializedObject.FindProperty("_turnTakingOptions");
            _userVadSettingsProp = serializedObject.FindProperty("_userVadSettings");
            _visionContextModeProp = serializedObject.FindProperty("_visionContextMode");
            _visionInputSettingsProp = serializedObject.FindProperty("_visionInputSettings");
            _respondModesProp = serializedObject.FindProperty("_respondModes");
            _roomPushToTalkKeyProp = serializedObject.FindProperty("_pushToTalkKey");
            _debugProp = serializedObject.FindProperty("<Debug>k__BackingField");
            _roomRejoinTtlSecondsProp = serializedObject.FindProperty("_roomRejoinTtlSeconds");
            _resumePolicyProp = serializedObject.FindProperty("_resumePolicy");
            _spawnAgentOnRejoinProp = serializedObject.FindProperty("_spawnAgentOnRejoin");
            _startWaitTimeoutMsProp = serializedObject.FindProperty("_startWaitTimeoutMs");
            _autoMicStartDelaySecondsProp = serializedObject.FindProperty("_autoMicStartDelaySeconds");

            _roomProperties = new ConvaiRoomControlProperties
            {
                PushToTalkKey = _roomPushToTalkKeyProp,
                ServerEndpoint = _serverEndpointProp,
                TurnTakingOptions = _turnTakingOptionsProp,
                UserVadSettings = _userVadSettingsProp,
                VisionContextMode = _visionContextModeProp,
                VisionInputSettings = _visionInputSettingsProp,
                RespondModes = _respondModesProp,
                RoomRejoinTtlSeconds = _roomRejoinTtlSecondsProp,
                ResumePolicy = _resumePolicyProp,
                SpawnAgentOnRejoin = _spawnAgentOnRejoinProp,
                StartWaitTimeoutMs = _startWaitTimeoutMsProp,
                AutoMicStartDelaySeconds = _autoMicStartDelaySecondsProp
            };

            ApiKeyValidationService.SavedKeyChecked += OnSavedKeyChecked;
        }

        protected override void OnDisable()
        {
            ApiKeyValidationService.SavedKeyChecked -= OnSavedKeyChecked;
            base.OnDisable();
        }

        private void OnSavedKeyChecked()
        {
            InvalidateRefresh();
            Repaint();
        }

        /// <summary>The scene's setup checks are heavy, so they are rebuilt at most twice a second.</summary>
        protected override double RefreshIntervalSeconds => 0.5d;

        /// <summary>Rebuilds the scene's setup checks.</summary>
        protected override void OnRefresh()
        {
            _checks = ConvaiProjectSetupReport.CredentialsAndScene();
            _worst = ConvaiSetupStatus.Worst(_checks);
        }

        protected override void DrawBody()
        {
            // Without the connection properties there is no bespoke page left to draw, so fall
            // through to the attribute-driven renderer rather than showing an empty inspector.
            if (!HasRequiredProperties())
            {
                DrawGeneratedSections();
                return;
            }

            ConvaiRoomControlProperties room = _roomProperties;

            // Everyday decisions first and open; then one collapsed card per feature, each with a
            // summary so a closed card still says what state it is in. Flat cards rather than an
            // "Advanced" wrapper: a card inside a card inside a panel read as a rendering fault.
            DrawConversationSection(room);
            DrawConnectionSection();
            DrawSetupCheck(_checks, _drawSetupCheckActions, RoomBlockedConsequence);

            DrawRoomCard(View.ListeningSectionId, View.ListeningSection, Glyphs.Capture,
                View.ListeningSummary(room), () => View.DrawListening(room));
            DrawRoomCard(View.InterruptionsSectionId, View.InterruptionsSection, Glyphs.Reaction,
                View.InterruptionsSummary(room), () => View.DrawInterruptions(room));
            DrawRoomCard(View.VisionSectionId, View.VisionSection, Glyphs.Visibility,
                View.VisionSummary(room), () => View.DrawVision(room));
            DrawRoomCard(View.ReconnectSectionId, View.ReconnectSection, Glyphs.Routing,
                View.ReconnectSummary(room), () => View.DrawReconnect(room));

            DrawDiagnosticsSection();
        }

        private bool HasRequiredProperties() =>
            _visionContextModeProp != null &&
            _connectOnStartProp != null;

        /// <summary>One feature card, collapsed until opened.</summary>
        private void DrawRoomCard(string sectionId, GUIContent title, string glyph, string summary, Action body) =>
            DrawSection(sectionId, title, glyph, body, defaultExpanded: false, summary: summary);

        private void DrawConversationSection(ConvaiRoomControlProperties room)
        {
            DrawSection(View.ConversationSectionId, View.ConversationSection, Glyphs.Content, () =>
            {
                if (room?.TurnTakingOptions == null)
                {
                    Theme.WarningBox(
                        "Turn-Taking Unavailable",
                        "This Room Manager's saved data does not contain turn-taking settings. "
                        + "Remove the Convai Room Manager component and add it again to rebuild them.");
                    return;
                }

                View.DrawConversation(room);
            }, summary: View.ConversationSummary(room));
        }

        /// <summary>
        ///     The two decisions a scene makes about connecting, drawn together at the top.
        /// </summary>
        /// <remarks>
        ///     Vision decides whether the character can see the scene at all, and with it the connection
        ///     type, which makes it an ordinary first-day setup choice rather than advanced tuning — so it
        ///     sits here, in the open, and not inside a collapsed card where a reader would have to already
        ///     know it existed. The Vision card reads it but never offers it: a setting editable in two
        ///     places is a setting a user can disagree with themselves about.
        /// </remarks>
        private void DrawConnectionSection()
        {
            DrawSection(SectionConnectionId, ConnectionSection, Glyphs.Routing, () =>
            {
                Theme.EnumSegments(
                    ConvaiInspectorContent.VisionContextMode, ConvaiInspectorContent.VisionContextModeOptions,
                    _visionContextModeProp);
                EditorGUILayout.PropertyField(_connectOnStartProp, ConvaiInspectorContent.ConnectOnStart);

                DrawVideoRequirementsHint();
            });
        }

        /// <summary>
        ///     Vision On is the only choice with extra scene requirements, so what it needs is named
        ///     — and offered — where the choice is made, instead of only in Validation further down.
        /// </summary>
        private void DrawVideoRequirementsHint()
        {
            if (_visionContextModeProp.intValue != (int)ConvaiVisionContextMode.On)
                return;

            (bool hasPublisher, bool hasFrameSource) = ConvaiSceneReadiness.VisionComponents(_roomManager.gameObject);
            if (hasPublisher && hasFrameSource)
                return;

            Theme.WarningBox(
                "Vision Needs A Camera Feed",
                $"Vision sends camera frames to the character, which needs " +
                $"{GetMissingVideoRequirementsMessage(hasPublisher, hasFrameSource)} on this GameObject or a " +
                "child. Until then the character connects but sees nothing.",
                AddVisionComponentsButton.text,
                () => AddMissingVisionComponents(hasPublisher, hasFrameSource));
        }

        /// <summary>
        ///     Adds whichever of the two vision components is missing, on the Room Manager's own
        ///     GameObject, in one undoable step.
        /// </summary>
        /// <remarks>
        ///     <see cref="CameraVisionFrameSource" /> is the frame source to default to: it renders from a
        ///     scene camera, so it needs no device permission and no XR package, and a project that wants
        ///     the webcam or a Quest passthrough feed can swap the component afterwards.
        /// </remarks>
        private void AddMissingVisionComponents(bool hasPublisher, bool hasFrameSource)
        {
            if (_roomManager == null)
                return;

            GameObject host = _roomManager.gameObject;

            if (!hasPublisher)
                Undo.AddComponent<ConvaiVisionPublisher>(host);

            if (!hasFrameSource)
                Undo.AddComponent<CameraVisionFrameSource>(host);

            InvalidateRefresh();
            EditorUtility.SetDirty(host);
        }

        private const string RoomBlockedConsequence =
            "The scene cannot start a conversation until what is marked Blocked above is resolved.";

        /// <summary>Additional information and actions shown below the setup checks.</summary>
        private void DrawSetupCheckActions()
        {
            GUILayout.Space(Theme.SpaceXXS);
            int clicked = Theme.GhostButtonRow(RecheckButton, OpenProjectSettingsButton);
            if (clicked == 0)
                InvalidateRefresh();
            else if (clicked == 1)
                ConvaiConfigurationWindowEditor.OpenSettingsWindow();
        }

        /// <summary>
        ///     The last connect response, with the whole answer one click away for a backend bug
        ///     report, and the room's Debug setting. Kept out of the Live section because both outlast
        ///     Play mode: the response stays until the next connect, and Debug is a setting.
        /// </summary>
        private void DrawDiagnosticsSection()
        {
            DrawSection(SectionDiagnosticsId, DiagnosticsSection, Glyphs.Contract, () =>
            {
                ConvaiConnectResponseSnapshot response = RefreshConnectResponseReading();
                Theme.KeyValueRow(
                    ConnectResponseLabel, _connectResponseReading, response != null ? null : (Color?)Theme.TextMuted);

                // Copy appears once there is something to copy.
                if (response != null)
                {
                    GUILayout.Space(Theme.SpaceXS);
                    if (Theme.GhostButtonRow(CopyConnectResponseButton) == 0)
                        CopyConnectResponse(response);
                }

                Theme.HorizontalRule(Theme.Divider);
                EditorGUILayout.PropertyField(_debugProp, ConvaiInspectorContent.Debug);
            }, defaultExpanded: false);
        }

        /// <remarks>
        ///     Everything these rows report moves without anyone touching the Inspector: the session
        ///     state, whether the room is connected, the room and session it joined.
        /// </remarks>
        protected override bool HasLiveRows => true;

        /// <remarks>
        ///     Readings, not fields: the same two-column readout the Convai Manager's Live section
        ///     uses, so the two inspectors report a running scene in one voice.
        /// </remarks>
        protected override void DrawLiveRows()
        {
            string projectServerUrl =
                ConvaiSettings.Instance != null ? ConvaiSettings.Instance.ServerUrl : string.Empty;
            bool connected = _roomManager.IsConnected;

            Theme.GroupCaption(SessionGroup);
            Theme.KeyValueRow(
                SessionStateLabel,
                ObjectNames.NicifyVariableName(_roomManager.CurrentState.ToString()),
                connected ? Theme.StatusReady : Theme.TextMuted);
            Theme.KeyValueRow(
                ConnectedLabel,
                connected ? "Yes" : "No",
                connected ? Theme.StatusReady : Theme.TextMuted);
            Theme.KeyValueRow(CurrentRoomLabel, ValueOrNotConnected(_roomManager.CurrentRoomName));
            Theme.KeyValueRow(SessionIdLabel, ValueOrNotConnected(_roomManager.CurrentSessionId));

            GUILayout.Space(Theme.SpaceS);
            Theme.GroupCaption(InEffectGroup);
            Theme.KeyValueRow(
                EffectiveConnectionLabel, _roomManager.EffectiveConnectionType.ToString());
            Theme.KeyValueRow(
                VisionContextLabel,
                _roomManager.EffectiveVisionContextEnabled ? "On — sending frames" : "Off",
                _roomManager.EffectiveVisionContextEnabled ? Theme.StatusInfo : Theme.TextMuted);
            Theme.KeyValueRow(
                CoreServerLabel,
                string.IsNullOrWhiteSpace(projectServerUrl) ? "Not set" : projectServerUrl);

            bool hasWiring =
                !string.IsNullOrWhiteSpace(_roomManager.RoomControllerTypeName) ||
                !string.IsNullOrWhiteSpace(_roomManager.TransportTypeName);
            if (!hasWiring)
                return;

            GUILayout.Space(Theme.SpaceS);
            Theme.GroupCaption(WiringGroup);
            if (!string.IsNullOrWhiteSpace(_roomManager.RoomControllerTypeName))
                Theme.KeyValueRow(RoomControllerLabel, _roomManager.RoomControllerTypeName);
            if (!string.IsNullOrWhiteSpace(_roomManager.TransportTypeName))
                Theme.KeyValueRow(TransportLabel, _roomManager.TransportTypeName);
        }

        /// <summary>Formats the connect-response reading once per response rather than once per repaint.</summary>
        private ConvaiConnectResponseSnapshot RefreshConnectResponseReading()
        {
            ConvaiConnectResponseSnapshot snapshot = ConvaiConnectResponseLog.Latest;
            if (ReferenceEquals(snapshot, _connectResponseShown))
                return snapshot;

            _connectResponseShown = snapshot;
            _connectResponseReading = snapshot == null
                ? NotCapturedValue
                : $"Received {snapshot.ReceivedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
            return snapshot;
        }

        private static void CopyConnectResponse(ConvaiConnectResponseSnapshot response)
        {
            string json = ConvaiConnectResponseReport.Build(response);
            if (string.IsNullOrEmpty(json))
                return;

            EditorGUIUtility.systemCopyBuffer = json;
            ConvaiEditorFeedback.Toast("Connect response copied (token and end-user fields redacted)");
        }

        /// <summary>A live reading, or the one phrase that explains every blank one at once.</summary>
        private static string ValueOrNotConnected(string value) =>
            string.IsNullOrWhiteSpace(value) ? NotConnectedValue : value;

        private static string GetMissingVideoRequirementsMessage(bool hasPublisher, bool hasFrameSource)
        {
            if (!hasPublisher && !hasFrameSource)
                return "ConvaiVisionPublisher and a vision frame source";
            if (!hasPublisher)
                return "ConvaiVisionPublisher";
            return "a vision frame source";
        }
    }
}
