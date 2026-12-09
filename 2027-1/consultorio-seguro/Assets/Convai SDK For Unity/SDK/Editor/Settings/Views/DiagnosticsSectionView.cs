using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Logging;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Settings.Views
{
    /// <summary>
    ///     Diagnostics section: global log level, presets, output flags and
    ///     per-category level overrides.
    /// </summary>
    internal sealed class DiagnosticsSectionView : ConvaiSettingsSection
    {
        private const string StateHostId = "ConvaiSettingsProvider";
        private const string OverridesSectionId = "CategoryOverrides";

        private static readonly GUIContent PresetsCaption = new("Presets", "One-click logging configurations.");

        private static readonly (GUIContent Label, Action<SerializedObject> Apply)[] Presets =
        {
            (new GUIContent("Verbose", "Trace level with stack traces; clears overrides."),
                settings => LogOverrideEditing.ApplyPreset(settings, LogLevel.Trace,
                    LogStackTraceLevels.Warning | LogStackTraceLevels.Error, true)),
            (new GUIContent("Default", "Info level, SDK defaults; clears overrides."),
                LogOverrideEditing.ResetToDefaults),
            (new GUIContent("Errors Only", "Error level only; clears overrides."),
                settings => LogOverrideEditing.ApplyPreset(settings, LogLevel.Error,
                    LogStackTraceLevels.Warning | LogStackTraceLevels.Error, true))
        };

        private static readonly GUIContent GlobalLevelLabel =
            new("Global Log Level", "Global minimum log level. Logs below this level are filtered.");

        private static readonly GUIContent StackTraceLabel =
            new("Stack Trace Levels", "Severities that include stack traces. Exceptions are emitted once.");

        private static readonly GUIContent ColoredOutputLabel =
            new("Colored Console Output", "Enable colored output in the Unity Console.");

        private readonly (LogCategory Category, GUIContent Label)[] _categories;
        private readonly GUIContent[] _levelChoices;
        private readonly LogLevel[] _levels;
        private readonly Action _drawOverrides;

        public DiagnosticsSectionView(ConvaiSettingsViewContext context)
            : base(context, "Diagnostics", Glyphs.Events)
        {
            _categories = ((LogCategory[])Enum.GetValues(typeof(LogCategory)))
                .Select(category => (category, new GUIContent(ObjectNames.NicifyVariableName(category.ToString()))))
                .OrderBy(entry => entry.Item2.text, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _levels = (LogLevel[])Enum.GetValues(typeof(LogLevel));
            _levelChoices = new[] { new GUIContent("Inherit") }
                .Concat(_levels.Select(level => new GUIContent(level.ToString())))
                .ToArray();
            _drawOverrides = () => DrawOverrides(Context.Settings);
        }

        protected override void ResetToDefaults() => LogOverrideEditing.ResetToDefaults(Context.Settings);

        protected override void DrawBody()
        {
            SerializedObject settings = Context.Settings;

            Theme.GroupCaption(PresetsCaption);
            int preset = Theme.GhostButtonRow(Presets[0].Label, Presets[1].Label, Presets[2].Label);
            if (preset >= 0)
            {
                Presets[preset].Apply(settings);
                GUI.changed = true;
            }

            GUILayout.Space(Theme.SpaceXS);
            EditorGUILayout.PropertyField(settings.FindProperty("_globalLogLevel"), GlobalLevelLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("_stackTraceLevels"), StackTraceLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("_coloredOutput"), ColoredOutputLabel);

            GUILayout.Space(Theme.SpaceXS);
            ConvaiEditorSections.Draw(
                StateHostId, OverridesSectionId,
                $"Category Overrides ({LogOverrideEditing.GetOverrideCount(settings)})", Glyphs.Range,
                _drawOverrides, defaultExpanded: false, sessionScoped: true);
        }

        private void DrawOverrides(SerializedObject settings)
        {
            Dictionary<LogCategory, LogLevel> overrides = LogOverrideEditing.GetOverridesSnapshot(settings);
            foreach ((LogCategory category, GUIContent label) in _categories)
            {
                int selected = overrides.TryGetValue(category, out LogLevel level)
                    ? Array.IndexOf(_levels, level) + 1
                    : 0;
                int picked = EditorGUILayout.Popup(label, selected, _levelChoices);
                if (picked != selected)
                    LogOverrideEditing.SetOverride(settings, category, picked == 0 ? (LogLevel?)null : _levels[picked - 1]);
            }
        }
    }
}
