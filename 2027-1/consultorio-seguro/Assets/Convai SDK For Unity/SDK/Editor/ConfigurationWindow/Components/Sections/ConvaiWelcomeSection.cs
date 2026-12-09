using System;
using System.Collections.Generic;
using Convai.Editor.ConfigurationWindow.Content;
using Convai.Editor.Diagnostics;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using Convai.Runtime;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections
{
    /// <summary>
    ///     Welcome page of Convai Home.
    ///     Shows the SDK version, quick start, setup health and guided actions.
    /// </summary>
    internal sealed class ConvaiWelcomeSection : ConvaiWindowSection
    {
        /// <summary>Navigation id of this section.</summary>
        internal const string SECTION_NAME = "welcome";

        private static readonly string QuickStart =
            "1. Set your API key in " + ConvaiEditorMenu.SettingsPage + ".\n" +
            "2. Run " + ConvaiEditorMenu.InText(ConvaiEditorMenu.AddRequiredComponents) + ".\n" +
            "3. Validate scene setup and fix any blockers shown below.";

        private static readonly GUIContent QuickStartTitle = new("Quick Start");
        private static readonly GUIContent HealthTitle = new("Setup Health");
        private static readonly GUIContent ActionsTitle = new("Scene Setup");
        private static readonly GUIContent RecheckButton = new("Recheck", "Run the project and scene checks again.");
        private static readonly GUIContent OpenSettingsButton = new("Open Settings");
        private static readonly GUIContent SetupSceneButton = new("Add Required Components");
        private static readonly GUIContent ValidateButton = new("Validate Scene Setup");


        private static readonly Action[] Actions =
        {
            ConvaiConfigurationWindowEditor.OpenSettingsWindow,
            ConvaiSetupWizard.SetupRequiredComponents,
            ConvaiSetupWizard.ValidateSceneSetup
        };

        private readonly ConfigurationWindowContext _context;
        private readonly GUIContent _header;
        private readonly string _subheader;
        private readonly string _version = $"Current SDK Version: {ConvaiSDK.Version}";

        private List<ConvaiSetupFinding> _rows = new();
        private string _summary = string.Empty;
        private bool _shown;
        private bool _refreshQueued;

        internal ConvaiWelcomeSection(ConfigurationWindowContext context)
        {
            _context = context;
            ConvaiConfigurationContent content = ConvaiConfigurationContent.Instance;
            _header = new GUIContent(content.WelcomeHeader);
            _subheader = content.WelcomeSubheader;
        }

        internal override void OnShown()
        {
            if (_context != null) _context.ApiKeyAvailabilityChanged += OnApiKeyAvailabilityChanged;
            ApiKeyValidationService.SavedKeyChecked += RefreshHealthReport;
            Undo.undoRedoPerformed += RefreshHealthReport;
            EditorApplication.hierarchyChanged += QueueHealthRefresh;
            _shown = true;
            RefreshHealthReport();
        }

        internal override void OnHidden()
        {
            if (_context != null) _context.ApiKeyAvailabilityChanged -= OnApiKeyAvailabilityChanged;
            ApiKeyValidationService.SavedKeyChecked -= RefreshHealthReport;
            Undo.undoRedoPerformed -= RefreshHealthReport;
            EditorApplication.hierarchyChanged -= QueueHealthRefresh;
            _shown = false;
        }

        internal override void Draw()
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Section, _header))
            {
                Theme.Paragraph(_subheader, Theme.MutedWrapped);
                Theme.Paragraph(_version, Theme.BodyWrapped);
            }

            using (ConvaiEditorSections.Fixed(Glyphs.Run, QuickStartTitle))
            {
                Theme.Paragraph(QuickStart, Theme.BodyWrapped);
            }

            using (ConvaiEditorSections.Fixed(Glyphs.Validation, HealthTitle))
            {
                Theme.Paragraph(_summary, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceS);
                ConvaiFindingCommand press = ConvaiSetupChecklist.DrawRows(_rows, ConvaiSetupTone.Required);
                if (press.HasCommand) ConvaiSetupChecklist.RunLater(press, RefreshHealthReport);

                // Apart from the last row, so Recheck reads as the card's action, not that row's.
                GUILayout.Space(Theme.SpaceM);
                if (Theme.GhostButtonRow(RecheckButton) == 0)
                    EditorApplication.delayCall += RefreshHealthReport;
            }

            using (ConvaiEditorSections.Fixed(Glyphs.Command, ActionsTitle))
            {
                int clicked = Theme.GhostButtonRow(OpenSettingsButton, SetupSceneButton, ValidateButton);
                if (clicked < 0) return;

                // These open windows and dialogs, which must not run inside the layout pass.
                Action action = Actions[clicked];
                EditorApplication.delayCall += () =>
                {
                    action();
                    RefreshHealthReport();
                };
            }
        }

        private void OnApiKeyAvailabilityChanged(bool _) => RefreshHealthReport();

        /// <summary>
        ///     The scene rows describe the open scene, so they follow it: opening another scene, or
        ///     adding or removing a Convai Manager, refreshes them. One refresh per editor tick however
        ///     many objects changed, and none in Play Mode, where the hierarchy changes all the time.
        /// </summary>
        private void QueueHealthRefresh()
        {
            if (_refreshQueued || EditorApplication.isPlayingOrWillChangePlaymode) return;
            _refreshQueued = true;
            EditorApplication.delayCall += () =>
            {
                _refreshQueued = false;
                if (_shown) RefreshHealthReport();
            };
        }

        /// <summary>
        ///     The project checks (settings asset, credentials, platform microphone settings, define
        ///     drift), then the scene's findings.
        /// </summary>
        private void RefreshHealthReport()
        {
            _rows = ConvaiProjectSetupReport.Everything();
            _summary = ConvaiProjectSetupReport.Verdict(_rows);
            Repaint();
        }
    }
}
