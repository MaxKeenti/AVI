using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Events;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiCharacterEventRelay" />, framed as "Character Events":
    ///     which Convai Character the relay listens to, and the callbacks a designer wires from that
    ///     character to animation, VFX or UI without writing code.
    /// </summary>
    [CustomEditor(typeof(ConvaiCharacterEventRelay))]
    internal sealed class ConvaiCharacterEventRelayEditor : ConvaiInspectorEditor
    {
        private const string TitleText = "Character Events";
        private const string SubtitleText = "Character-driven scene reactions";

        private const string PurposeText =
            "Lets one Convai Character drive animation, VFX, UI, or other local scene reactions. " +
            "For room-wide orchestration or typed domain events, prefer ConvaiManager.Events.";

        private const string SectionTargetId = "Target";
        private const string SectionEventsId = "Events";

        private static readonly GUIContent TargetSection = new("Target");
        private static readonly GUIContent EventsSection = new("Events");

        private static readonly GUIContent EventsNote = new(
            "These callbacks come from the Convai Character on this component. They are the right fit " +
            "for character-local reactions, not transcript history or room-wide event routing.");

        private SerializedProperty _autoResolveCharacterProp;
        private SerializedProperty _characterProp;
        private SerializedProperty _onCharacterReadyProp;
        private SerializedProperty _onSpeechStartedProp;
        private SerializedProperty _onSpeechStoppedProp;
        private SerializedProperty _onSpokenLineProp;
        private SerializedProperty _onTurnCompletedProp;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        private string _warning;

        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(_warning == null, ConvaiModuleFindingSeverity.Ok);

        protected override void OnEnable()
        {
            base.OnEnable();

            _characterProp = serializedObject.FindProperty("_character");
            _autoResolveCharacterProp = serializedObject.FindProperty("_autoResolveCharacter");
            _onSpokenLineProp = serializedObject.FindProperty("_onSpokenLine");
            _onSpeechStartedProp = serializedObject.FindProperty("_onSpeechStarted");
            _onSpeechStoppedProp = serializedObject.FindProperty("_onSpeechStopped");
            _onTurnCompletedProp = serializedObject.FindProperty("_onTurnCompleted");
            _onCharacterReadyProp = serializedObject.FindProperty("_onCharacterReady");
        }

        protected override void DrawBody()
        {
            DrawSection(SectionTargetId, TargetSection, Glyphs.Routing, DrawTarget);
            DrawSection(SectionEventsId, EventsSection, Glyphs.Events, DrawEvents);
        }

        private void DrawTarget()
        {
            EditorGUILayout.PropertyField(_characterProp);
            EditorGUILayout.PropertyField(_autoResolveCharacterProp);
            DrawConfigurationWarning();
        }

        private void DrawEvents()
        {
            EditorGUILayout.PropertyField(_onSpokenLineProp);
            EditorGUILayout.PropertyField(_onSpeechStartedProp);
            EditorGUILayout.PropertyField(_onSpeechStoppedProp);
            EditorGUILayout.PropertyField(_onTurnCompletedProp);
            EditorGUILayout.PropertyField(_onCharacterReadyProp);
            GUILayout.Space(Theme.SpaceXS);
            Theme.WrappedLabel(EventsNote, Theme.MutedWrapped);
        }

        protected override void OnRefresh()
        {
            string warning = ((ConvaiCharacterEventRelay)target).GetConfigurationWarning();
            _warning = string.IsNullOrWhiteSpace(warning) ? null : warning;
        }

        private void DrawConfigurationWarning()
        {
            if (_warning != null)
                Theme.WarningBox("Not Wired Up Yet", _warning);
        }
    }
}
