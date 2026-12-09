using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.Embodiment.Presets;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Embodiment.Inspectors
{
    /// <summary>
    ///     Inspector for <see cref="ConvaiEmbodimentPresetLibrary" />: the presets it holds, the id
    ///     each one answers to, and whether any two answer to the same id.
    /// </summary>
    /// <remarks>
    ///     The preset asset has a full inspector; its library had none, so the one asset in the pair
    ///     whose whole purpose is lookup-by-id showed a bare list that never displayed a single id.
    ///     A duplicate id — where the first entry silently wins and the second is unreachable — was
    ///     reported only as an <c>OnValidate</c> line in the console.
    /// </remarks>
    [CustomEditor(typeof(ConvaiEmbodimentPresetLibrary))]
    internal sealed class ConvaiEmbodimentPresetLibraryInspector : ConvaiInspectorEditor
    {
        internal const string SectionPresets = "Presets";

        private static readonly GUIContent PresetsLabel = new("Presets");
        private static readonly GUIContent IdsCaption = new("IDs In This Library");

        /// <summary>Reused id-table label; its text is each preset's name or slot index.</summary>
        private static readonly GUIContent RowLabel = new();

        private SerializedProperty _presets;

        /// <summary>The duplicate-id check, run in <see cref="OnRefresh" />. Null when there are none.</summary>
        private string _duplicateMessage;

        protected override void OnEnable()
        {
            base.OnEnable();
            _presets = serializedObject.FindProperty("presets");
        }

        protected override string Title => "Embodiment Preset Library";

        protected override string Subtitle => "Presets swapped by ID";

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true,
            _duplicateMessage != null ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok);

        protected override string Purpose =>
            "Presets a character can switch between by ID at runtime. Assign it to the character's " +
            "Embodiment Preset Binding component and call Apply Preset By Id; it applies nothing on its own.";

        protected override void OnRefresh()
        {
            var library = (ConvaiEmbodimentPresetLibrary)target;
            _duplicateMessage = library.HasDuplicatePresetIds(out string message) ? message : null;
        }

        protected override void DrawBody()
        {
            DrawSection(SectionPresets, "Presets", ConvaiEditorGlyphs.Content, () =>
            {
                if (_presets != null) EditorGUILayout.PropertyField(_presets, PresetsLabel, true);

                DrawIdTable();

                if (_duplicateMessage != null)
                    ConvaiEditorTheme.WarningBox("Duplicate IDs", _duplicateMessage);
            });
        }

        /// <summary>
        ///     The id each entry answers to — the thing the list itself never shows, and the only
        ///     value a runtime swap actually uses.
        /// </summary>
        private void DrawIdTable()
        {
            var library = (ConvaiEmbodimentPresetLibrary)target;
            IReadOnlyList<ConvaiEmbodimentPreset> presets = library.Presets;
            if (presets == null || presets.Count == 0)
            {
                ConvaiEditorTheme.WrappedLabel(
                    "No presets yet. Add one above to make it reachable by ID.", ConvaiEditorTheme.CaptionWrapped);
                return;
            }

            ConvaiEditorTheme.GroupCaption(IdsCaption);

            for (int i = 0; i < presets.Count; i++)
            {
                ConvaiEmbodimentPreset preset = presets[i];
                if (preset == null)
                {
                    RowLabel.text = $"{i}";
                    ConvaiEditorTheme.KeyValueRow(RowLabel, "— empty slot —", ConvaiEditorTheme.TextMuted);
                    continue;
                }

                RowLabel.text = preset.name;
                ConvaiEditorTheme.KeyValueRow(
                    RowLabel,
                    string.IsNullOrWhiteSpace(preset.PresetId)
                        ? "— no id, so it cannot be applied —"
                        : preset.PresetId);
            }
        }
    }
}
