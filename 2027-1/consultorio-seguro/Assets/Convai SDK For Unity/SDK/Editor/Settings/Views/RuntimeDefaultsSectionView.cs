using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Settings;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Settings.Views
{
    /// <summary>
    ///     Runtime Defaults section: values that seed the runtime settings service
    ///     (transcripts, notifications, microphone, player identity, audio).
    /// </summary>
    internal sealed class RuntimeDefaultsSectionView : ConvaiSettingsSection
    {
        private const string SystemDefaultChoice = "System Default";

        private static readonly GUIContent TranscriptLabel =
            new("Transcript System", "Enable transcript UI/event flow by default.");

        private static readonly GUIContent NotificationLabel =
            new("Notification System", "Enable session-state and error notifications by default.");

        private static readonly GUIContent PlayerNameLabel =
            new("Player Display Name", "Default display name for the local player.");

        private static readonly GUIContent MicrophoneLabel = new(
            "Microphone", "Project-wide default microphone. System Default follows the OS device order.");

        private static readonly GUIContent RefreshButton =
            new("Refresh", "Re-enumerate connected microphone devices.");

        private static readonly GUIContent BackgroundPolicyLabel = new(
            "Background Policy",
            "Choose whether Convai continues audibly, pauses local presentation, or mutes while catching up when the app is backgrounded.");

        private readonly MicrophoneDeviceService _microphoneService =
            new(ConvaiManager.ResolvePlatformTransportProvider()?.CreateMicrophoneFactory());
        private readonly List<string> _deviceIds = new();
        private GUIContent[] _choices = { new(SystemDefaultChoice) };

        public RuntimeDefaultsSectionView(ConvaiSettingsViewContext context)
            : base(context, "Runtime Defaults", Glyphs.Profile)
        {
            RefreshMicrophoneChoices();
        }

        public override void Activate() => OnShown();

        internal override void OnShown() => RefreshMicrophoneChoices();

        protected override void DrawBody()
        {
            Theme.InfoBox(
                "Project-Wide Defaults",
                "These are the starting values in Play Mode and in builds. A settings menu in your game, or a script, can change them while it runs.");

            SerializedObject settings = Context.Settings;
            EditorGUILayout.PropertyField(settings.FindProperty("_transcriptSystemEnabled"), TranscriptLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("_notificationSystemEnabled"), NotificationLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("_defaultPlayerDisplayName"), PlayerNameLabel);

            SerializedProperty microphone = settings.FindProperty("_defaultMicrophoneDeviceId");
            Rect micRect = Theme.FieldWithActions(RefreshButton, true, null, false, out int clicked);
            int selected = Mathf.Max(0, _deviceIds.IndexOf(microphone.stringValue ?? string.Empty));
            int picked = EditorGUI.Popup(micRect, MicrophoneLabel, selected, _choices);
            if (picked != selected && picked < _deviceIds.Count)
                microphone.stringValue = _deviceIds[picked];
            if (clicked == 0)
                RefreshMicrophoneChoices();

            EditorGUILayout.PropertyField(settings.FindProperty("_backgroundPolicy"), BackgroundPolicyLabel);
        }

        protected override void ResetToDefaults()
        {
            Context.Settings.FindProperty("_transcriptSystemEnabled").boolValue = true;
            Context.Settings.FindProperty("_notificationSystemEnabled").boolValue = false;
            Context.Settings.FindProperty("_defaultPlayerDisplayName").stringValue = "Player";
            Context.Settings.FindProperty("_defaultMicrophoneDeviceId").stringValue = string.Empty;
            Context.Settings.FindProperty("_backgroundPolicy").enumValueIndex = 1;
            RefreshMicrophoneChoices();
        }

        private void RefreshMicrophoneChoices()
        {
            if (!HasValidSettings) return;

            string savedDeviceId = Context.Settings.FindProperty("_defaultMicrophoneDeviceId").stringValue ?? "";

            _deviceIds.Clear();
            var choices = new List<string> { SystemDefaultChoice };
            _deviceIds.Add(string.Empty);

            bool savedFound = string.IsNullOrEmpty(savedDeviceId);
            foreach (ConvaiMicrophoneDevice device in _microphoneService.GetAvailableDevices())
            {
                // Use the id as display text: it equals the name for unique devices and
                // carries a #n suffix for duplicates, keeping dropdown entries unambiguous.
                choices.Add(device.Id);
                _deviceIds.Add(device.Id);
                if (device.Id == savedDeviceId) savedFound = true;
            }

            if (!savedFound)
            {
                choices.Add($"{savedDeviceId} (not connected)");
                _deviceIds.Add(savedDeviceId);
            }

            _choices = choices.ConvertAll(choice => new GUIContent(choice)).ToArray();
        }
    }
}
