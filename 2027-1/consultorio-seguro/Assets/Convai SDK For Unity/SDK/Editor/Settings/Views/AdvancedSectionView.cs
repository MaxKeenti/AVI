using System.Collections.Generic;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Settings.Views
{
    /// <summary>
    ///     Advanced section: connection tuning and the Convai feature scripting-define toggles.
    /// </summary>
    internal sealed class AdvancedSectionView : ConvaiSettingsSection
    {
        private static readonly GUIContent TimeoutLabel = new("Connection Timeout (s)");
        private static readonly GUIContent FeatureFlagsCaption = new("Scripting Define Symbols");

        private readonly Dictionary<string, bool> _defineStates = new();
        private readonly Dictionary<string, GUIContent> _defineLabels = new();

        public AdvancedSectionView(ConvaiSettingsViewContext context)
            : base(context, "Connection & Scripting Defines", Glyphs.Contract)
        {
            foreach ((string symbol, string label, string description) in ScriptingDefineToggleService.FeatureDefines)
                _defineLabels[symbol] = new GUIContent(label, $"{description}\n\nScripting define: {symbol}");

            RefreshDefineStates();
        }

        public override void Activate() => OnShown();

        internal override void OnShown() => RefreshDefineStates();

        protected override void DrawBody()
        {
            EditorGUILayout.Slider(Context.Settings.FindProperty("_connectionTimeout"), 5f, 120f, TimeoutLabel);
            Theme.Paragraph(
                "Adjust the timeout only for support-directed or custom transport scenarios.", Theme.MutedWrapped);

            GUILayout.Space(Theme.SpaceS);
            Theme.GroupCaption(FeatureFlagsCaption);
            Theme.Paragraph(
                $"Applied to the active build target group ({ScriptingDefineToggleService.ActiveGroup}). " +
                "Changing a scripting define triggers a script recompile.",
                Theme.MutedWrapped);

            foreach ((string symbol, _, string description) in ScriptingDefineToggleService.FeatureDefines)
            {
                bool defined = _defineStates[symbol];
                if (EditorGUILayout.Toggle(_defineLabels[symbol], defined) != defined)
                {
                    // The confirmation dialog must not open inside the layout pass.
                    string captured = symbol;
                    EditorApplication.delayCall += () => OnDefineToggled(captured, !defined);
                }

                Theme.Paragraph(description, Theme.MutedWrapped);
            }
        }

        protected override bool ConfirmReset() => ConvaiEditorFeedback.Confirm(
            "Reset Connection & Scripting Defines?",
            $"Restore the connection timeout and remove all Convai scripting define symbols for " +
            $"the {ScriptingDefineToggleService.ActiveGroup} build target group?\n\n" +
            "Changing scripting define symbols triggers a script recompile.",
            "Reset");

        protected override void ResetToDefaults()
        {
            Context.Settings.FindProperty("_connectionTimeout").floatValue = 30f;
            ScriptingDefineToggleService.ClearFeatureDefines();
        }

        protected override void OnResetApplied() => RefreshDefineStates();

        private void RefreshDefineStates()
        {
            foreach ((string symbol, _, _) in ScriptingDefineToggleService.FeatureDefines)
                _defineStates[symbol] = ScriptingDefineToggleService.IsDefined(symbol);
        }

        private void OnDefineToggled(string symbol, bool enable)
        {
            bool confirmed = ConvaiEditorFeedback.Confirm(
                enable ? "Add Scripting Define?" : "Remove Scripting Define?",
                $"{(enable ? "Add" : "Remove")} {symbol} for the {ScriptingDefineToggleService.ActiveGroup} build target group?\n\n" +
                "This edits the project's scripting define symbols and triggers a script recompile.",
                enable ? "Add" : "Remove");

            if (confirmed)
                ScriptingDefineToggleService.SetDefined(symbol, enable);

            RefreshDefineStates();
            Repaint();
        }
    }
}
