using Convai.Editor.UI;
using System.Collections.Generic;
using Convai.Editor.Settings;
using Convai.Editor.Settings.Views;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor
{
    /// <summary>
    ///     Provides Convai SDK settings in the Project Settings window
    ///     (Edit &gt; Project Settings &gt; Convai SDK), the one place they are edited. Thin IMGUI
    ///     host that draws the settings sections.
    /// </summary>
    /// <remarks>
    ///     The page holds what the settings asset stores and nothing else: Credentials, Runtime
    ///     Defaults, Diagnostics and Connection &amp; Scripting Defines. Setup health, versions and help links live in Convai
    ///     Home, which links here; nothing on this page links back.
    /// </remarks>
    public static class ConvaiSettingsProvider
    {
        /// <summary>The page's path in the Project Settings window.</summary>
        internal const string SettingsPath = "Project/Convai SDK";

        private static ConvaiSettingsViewContext _context;
        private static List<ConvaiSettingsSection> _sections;
        private static bool _activated;

        /// <summary>Creates the Project Settings provider for Convai SDK settings.</summary>
        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider(SettingsPath, SettingsScope.Project)
            {
                label = "Convai SDK",
                deactivateHandler = OnDeactivate,
                guiHandler = OnGUI,
                keywords = BuildKeywords()
            };
        }

        // Runs on the page's first draw after it opens; OnDeactivate clears it when the page closes.
        private static void Activate()
        {
            _activated = true;

            ConvaiSettings.EnsureSettingsAssetExists();
            ConvaiSettings settings = ConvaiSettings.Instance;
            if (settings == null) return;

            _context = new ConvaiSettingsViewContext(new SerializedObject(settings));
            _sections = new List<ConvaiSettingsSection>
            {
                new CredentialsSectionView(_context),
                new RuntimeDefaultsSectionView(_context),
                new DiagnosticsSectionView(_context),
                new AdvancedSectionView(_context)
            };

            foreach (ConvaiSettingsSection section in _sections) section.OnShown();
        }

        private static void OnDeactivate()
        {
            _activated = false;
            if (_sections != null)
            {
                foreach (ConvaiSettingsSection section in _sections) section.OnClosed();
                _sections = null;
            }

            _context?.Dispose();
            _context = null;
        }

        private static readonly System.Action RepaintSettings = SettingsService.RepaintAllSettingsWindow;

        private static void OnGUI(string searchContext)
        {
            using var pass = ConvaiEditorDrawPass.Begin(RepaintSettings);
            if (!_activated) Activate();

            if (_context == null || _context.Settings.targetObject == null)
            {
                Theme.ErrorBox(
                    "Settings Unavailable",
                    "ConvaiSettings asset could not be loaded or created. Reimport the SDK package.");
                return;
            }

            _context.Settings.Update();
            EditorGUI.BeginChangeCheck();

            foreach (ConvaiSettingsSection section in _sections) section.Draw();

            if (EditorGUI.EndChangeCheck() && _context.Settings.ApplyModifiedProperties())
            {
                EditorUtility.SetDirty(_context.Settings.targetObject);
                _context.RequestSave();
            }

        }

        private static HashSet<string> BuildKeywords()
        {
            var keywords = new HashSet<string>
            {
                "Convai", "API", "Key", "Server", "Environment", "Microphone", "Logging", "Transcript",
                "Notification", "Settings", "Diagnostics", "Feature", "Flags", "Define", "Scripting", "Timeout", "Volume",
                "Background", "Pause", "Resume", "Idle"
            };

            ConvaiSettings settings = ConvaiSettings.Instance;
            if (settings != null)
            {
                using var serialized = new SerializedObject(settings);
                keywords.UnionWith(SettingsProvider.GetSearchKeywordsFromSerializedObject(serialized));
            }

            return keywords;
        }
    }
}
