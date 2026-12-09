using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.ConfigurationWindow.Components;
using Convai.Editor.ConfigurationWindow.Components.Sections;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Editor.Settings;
using Convai.Editor.UI;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow
{
    /// <summary>
    ///     The Convai Home window: a sidebar of pages (Welcome, Account, AI Coding, Long-Term Memory,
    ///     Help) and the selected page beside it.
    /// </summary>
    /// <remarks>
    ///     Open it from Convai &gt; Home, or at a given page through the openers below.
    /// </remarks>
    internal class ConvaiConfigurationWindowEditor : ConvaiEditorWindow
    {
        private const float SidebarWidth = 220f;
        private static readonly GUIContent Subtitle = new("Setup, account, AI coding, memory and help");

        private readonly Dictionary<string, ConvaiWindowSection> _sections = new(StringComparer.Ordinal);
        private readonly GUIContent _navTitle = new();
        private ConfigurationWindowContext _context;
        private string _selectedSection;
        private static string RememberedSection
        {
            get => ConvaiEditorUiState.GetString("ConfigurationWindow", "SelectedSection",
                ConvaiWelcomeSection.SECTION_NAME, ConvaiEditorUiScope.Session);
            set => ConvaiEditorUiState.SetString("ConfigurationWindow", "SelectedSection", value, ConvaiEditorUiScope.Session);
        }

        [NonSerialized] private string _shownSection;
        [NonSerialized] private string _clickedSection;
        private Vector2 _contentScroll;

        protected override string WindowTitle => "Convai Home";
        protected override GUIContent HeroSubtitle => Subtitle;
        protected override Vector2 WindowMinSize => new(980f, 620f);
        protected override bool UsesPaddedScrollBody => false;

        protected override void OnEnable()
        {
            base.OnEnable();
            _context = new ConfigurationWindowContext();
            ConvaiSettingsViewContext.CredentialsChangedAnywhere += _context.NotifyApiKeyUpdated;

            if (EnsureSection(ConvaiAccountSection.SECTION_NAME) is ConvaiAccountSection account)
                account.PreWarmData();
            Select(RememberedSection);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            ConvaiSettingsViewContext.CredentialsChangedAnywhere -= _context.NotifyApiKeyUpdated;
            foreach (ConvaiWindowSection section in _sections.Values)
            {
                section.OnHidden();
                section.OnClosed();
            }

            _sections.Clear();
            _shownSection = null;
            _context.ClearSubscribers();
            _context = null;
        }

        protected override void DrawBody()
        {
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                DrawSidebar();

                Rect divider = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
                Theme.Fill(divider, Theme.Divider);

                _contentScroll = EditorGUILayout.BeginScrollView(_contentScroll, GUILayout.ExpandHeight(true));
                using (new EditorGUILayout.VerticalScope(Theme.PaneContent))
                    if (_sections.TryGetValue(_selectedSection, out ConvaiWindowSection section))
                        section.Draw();
                EditorGUILayout.EndScrollView();
            }
        }

        protected override void AfterPass()
        {
            base.AfterPass();

            // Switching pages changes the layout, so a sidebar click applies once the pass is drawn.
            if (_clickedSection == null) return;
            string sectionId = _clickedSection;
            _clickedSection = null;
            Select(sectionId);
        }

        private void DrawSidebar()
        {
            Rect pane = EditorGUILayout.BeginVertical(GUILayout.Width(SidebarWidth), GUILayout.ExpandHeight(true));
            Theme.Fill(pane, Theme.PaneBg);

            GUILayout.Space(Theme.SpaceS);
            foreach (ConfigurationSectionRegistry.Entry entry in ConfigurationSectionRegistry.Sections)
            {
                bool selected = entry.SectionId == _selectedSection;
                _navTitle.text = entry.DisplayName;
                if (Theme.SelectableCard(_navTitle, entry.Summary, selected ? Theme.Accent : Theme.StatusIdle,
                        selected, out _) && !selected)
                    _clickedSection = entry.SectionId;
            }

            EditorGUILayout.EndVertical();
        }

        private ConvaiWindowSection EnsureSection(string sectionId)
        {
            if (_sections.TryGetValue(sectionId, out ConvaiWindowSection existing)) return existing;

            ConfigurationSectionRegistry.Entry entry = ConfigurationSectionRegistry.Sections.FirstOrDefault(
                candidate => string.Equals(candidate.SectionId, sectionId, StringComparison.Ordinal));
            ConvaiWindowSection section = entry?.Factory(_context);
            if (section == null) return null;

            section.Host = this;
            _sections[sectionId] = section;
            return section;
        }

        private void Select(string sectionId)
        {
            // An opener can run after the window closed.
            if (this == null || _context == null) return;

            ConvaiWindowSection next = EnsureSection(sectionId);
            if (next == null)
            {
                sectionId = ConfigurationSectionRegistry.Sections[0].SectionId;
                next = EnsureSection(sectionId);
            }

            _selectedSection = sectionId;
            RememberedSection = sectionId;
            if (sectionId != _shownSection)
            {
                if (_shownSection != null && _sections.TryGetValue(_shownSection, out ConvaiWindowSection shown))
                    shown.OnHidden();

                _shownSection = sectionId;
                _contentScroll = Vector2.zero;
                GUIUtility.keyboardControl = 0;
                next.OnShown();
            }

            Repaint();
        }

        // Only Home and Settings carry a menu row; the other pages are one click further in, from
        // this window's own sidebar. A menu that mirrors a sidebar makes the menu as long as the
        // window and teaches the user nothing about where the pages live. The openers below are how
        // other editor code opens the window at a given page.

        [MenuItem(ConvaiEditorMenu.Home, false, ConvaiEditorMenu.HomePriority)]
        private static void Open() => OpenSection(RememberedSection);

        /// <summary>Opens Convai Home on the Welcome page, the window's front door.</summary>
        public static void OpenWelcomeWindow() => OpenSection(ConvaiWelcomeSection.SECTION_NAME);

        /// <summary>Opens Convai Home on the Account page.</summary>
        public static void OpenAccountWindow() => OpenSection(ConvaiAccountSection.SECTION_NAME);

        /// <summary>Opens Edit &gt; Project Settings &gt; Convai SDK, where the Convai settings are edited.</summary>
        [MenuItem(ConvaiEditorMenu.Settings, false, ConvaiEditorMenu.SettingsPriority)]
        public static void OpenSettingsWindow() => SettingsService.OpenProjectSettings(ConvaiSettingsProvider.SettingsPath);

        /// <summary>Opens Convai Home on the AI Coding page.</summary>
        public static void OpenAICodingWindow() => OpenSection(ConvaiAICodingSection.SECTION_NAME);

        /// <summary>Opens Convai Home on the Long-Term Memory page.</summary>
        public static void OpenLongTermMemoryWindow() => OpenSection(ConvaiLongTermMemorySection.SECTION_NAME);

        /// <summary>
        ///     Opens the Long-Term Memory page scoped to one character and, optionally, one end user.
        /// </summary>
        internal static void OpenLongTermMemoryWindow(string characterId, string endUserId = null)
        {
            // Without an API key the window falls back to Welcome; a scope kept then would apply days later.
            if (ConvaiSettings.Instance != null && ConvaiSettings.Instance.HasApiKey)
                ConvaiLongTermMemorySection.RequestScope(characterId, endUserId);
            OpenSection(ConvaiLongTermMemorySection.SECTION_NAME);
        }

        /// <summary>Opens Convai Home on the Help page.</summary>
        public static void OpenContactUsWindow() => OpenSection(ConvaiContactSection.SECTION_NAME);

        private static void OpenSection(string sectionName)
        {
            IReadOnlyList<ConfigurationSectionRegistry.Entry> sections = ConfigurationSectionRegistry.Sections;
            ConfigurationSectionRegistry.Entry descriptor = sections.FirstOrDefault(section =>
                string.Equals(section.SectionId, sectionName, StringComparison.Ordinal));

            if (descriptor == null && sections.Count > 0) descriptor = sections[0];

            if (descriptor == null) return;

            bool hasApiKey = ConvaiSettings.Instance != null && ConvaiSettings.Instance.HasApiKey;
            if (descriptor.RequiresApiKey && !hasApiKey)
            {
                // Openers are also called from inspector buttons, so the report waits for the pass.
                ConvaiEditorFeedback.ReportLater(
                    "API Key Required",
                    $"Set up your API key in {ConvaiEditorMenu.SettingsPage} to open {descriptor.DisplayName}.");
                descriptor = sections.FirstOrDefault(section =>
                                 string.Equals(section.SectionId, ConvaiWelcomeSection.SECTION_NAME,
                                     StringComparison.Ordinal)) ??
                             descriptor;
            }

            // GetWindow can call OnEnable immediately. Restore the requested page on that first selection.
            RememberedSection = descriptor.SectionId;
            var window = GetConvaiWindow<ConvaiConfigurationWindowEditor>();
            window.Show();
            window.Focus();
            window.Select(descriptor.SectionId);
        }
    }
}
