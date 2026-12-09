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
    ///     Convai editor for <see cref="ConvaiTranscriptEventRelay" />, framed as "Transcript Events":
    ///     the relay's target, the filters that decide which transcript entries reach it, and the
    ///     callbacks a designer wires without code.
    /// </summary>
    [CustomEditor(typeof(ConvaiTranscriptEventRelay))]
    internal sealed class ConvaiTranscriptEventRelayEditor : ConvaiInspectorEditor
    {
        private const string TitleText = "Transcript Events";
        private const string SubtitleText = "Transcript entry hooks";

        private const string PurposeText =
            "Reacts to transcript entries — keyword triggers or lightweight gameplay hooks. Every event carries the " +
            "entry's complete current text. For chat history in code use ConvaiManager.Transcripts.Subscribe; for " +
            "live subtitles use SubscribeCaptions.";

        private const string SectionTargetId = "Target";
        private const string SectionFiltersId = "Filters";
        private const string SectionEventsId = "Events";

        private static readonly GUIContent TargetSection = new("Target");
        private static readonly GUIContent FiltersSection = new("Filters");
        private static readonly GUIContent EventsSection = new("Events");

        private static readonly GUIContent FiltersNote = new(
            "Speaker Filter passes on only the player's or only the characters' entries. Character ID Filter " +
            "takes one character's ID — the same 36-character value shown on the Convai Character " +
            "component — and passes on only that character's entries; leave it empty to pass on every " +
            "character in the scene. Wire gameplay reactions to Entry Finalized, which fires once per entry; " +
            "Entry Updated fires on every streaming change.");

        private SerializedProperty _autoResolveManagerProp;
        private SerializedProperty _characterIdFilterProp;
        private GUIContent _characterIdFilterLabel;
        private SerializedProperty _entryCorrectedProp;
        private SerializedProperty _entryFinalizedProp;
        private SerializedProperty _entryRemovedProp;
        private SerializedProperty _entryUpdatedProp;
        private SerializedProperty _managerProp;
        private SerializedProperty _resetProp;
        private SerializedProperty _speakerFilterProp;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        private string _warning;
        private bool _foundAutomatically;
        private bool _noManagerToFind;

        protected override double RefreshIntervalSeconds => 0.5d;

        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(_warning == null && !_noManagerToFind, ConvaiModuleFindingSeverity.Ok);

        protected override void OnEnable()
        {
            base.OnEnable();

            _managerProp = serializedObject.FindProperty("_manager");
            _autoResolveManagerProp = serializedObject.FindProperty("_autoResolveManager");
            _speakerFilterProp = serializedObject.FindProperty("_speakerFilter");
            _characterIdFilterProp = serializedObject.FindProperty("_characterIdFilter");
            _characterIdFilterLabel = new GUIContent("Character ID Filter", _characterIdFilterProp.tooltip);
            _entryUpdatedProp = serializedObject.FindProperty("_entryUpdated");
            _entryFinalizedProp = serializedObject.FindProperty("_entryFinalized");
            _entryCorrectedProp = serializedObject.FindProperty("_entryCorrected");
            _entryRemovedProp = serializedObject.FindProperty("_entryRemoved");
            _resetProp = serializedObject.FindProperty("_reset");
        }

        protected override void DrawBody()
        {
            DrawSection(SectionTargetId, TargetSection, Glyphs.Routing, DrawTarget);
            DrawSection(SectionFiltersId, FiltersSection, Glyphs.Discovery, DrawFilters);
            DrawSection(SectionEventsId, EventsSection, Glyphs.Events, DrawEvents);
        }

        private void DrawTarget()
        {
            EditorGUILayout.PropertyField(_managerProp);
            EditorGUILayout.PropertyField(_autoResolveManagerProp);
            DrawConfigurationWarning();
        }

        private void DrawFilters()
        {
            EditorGUILayout.PropertyField(_speakerFilterProp);
            EditorGUILayout.PropertyField(_characterIdFilterProp, _characterIdFilterLabel);
            GUILayout.Space(Theme.SpaceXS);
            Theme.WrappedLabel(FiltersNote, Theme.MutedWrapped);
        }

        private void DrawEvents()
        {
            EditorGUILayout.PropertyField(_entryUpdatedProp);
            EditorGUILayout.PropertyField(_entryFinalizedProp);
            EditorGUILayout.PropertyField(_entryCorrectedProp);
            EditorGUILayout.PropertyField(_entryRemovedProp);
            EditorGUILayout.PropertyField(_resetProp);
        }

        protected override void OnRefresh()
        {
            string warning = ((ConvaiTranscriptEventRelay)target).GetConfigurationWarning();
            _warning = string.IsNullOrWhiteSpace(warning) ? null : warning;
            _foundAutomatically = _warning == null && _managerProp.objectReferenceValue == null && _autoResolveManagerProp.boolValue;
            _noManagerToFind = _foundAutomatically && !ConvaiSceneReadiness.HasActiveManager();
        }

        private void DrawConfigurationWarning()
        {
            if (_warning != null)
                Theme.WarningBox("Not Wired Up Yet", _warning);
            else if (_noManagerToFind)
                Theme.WarningBox("Not Wired Up Yet", "There is no active, enabled Convai Manager in the loaded scenes for Transcript Events to find. " +
                    "Enable one, add one with GameObject > Convai > Add Required Components, or assign one above.");
            else if (_foundAutomatically)
                ConvaiSetupStatus.FoundAutomatically("No Convai Manager is assigned, so Transcript Events uses the scene's Convai Manager when it starts.");
        }
    }
}
