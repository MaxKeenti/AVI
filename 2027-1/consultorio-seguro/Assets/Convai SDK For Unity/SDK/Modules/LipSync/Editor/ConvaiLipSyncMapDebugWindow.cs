using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Editor.Inspectors;
using Convai.Editor.UI;
using Convai.Modules.LipSync.Profiles;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>
    ///     Validation window for verifying lip sync mapping between source blendshapes and target meshes.
    ///     Displays mapping health, missing targets, and optional runtime value previews.
    /// </summary>
    internal sealed class ConvaiLipSyncMapDebugWindow : ConvaiEditorWindow
    {
        #region Filter Section

        private void DrawFilterSection()
        {
            if (_validationEntries.Count == 0) return;

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(ConvaiEditorTheme.ContentInset);
            Rect searchRect = GUILayoutUtility.GetRect(180f, 280f, FilterRowHeight, FilterRowHeight);
            _searchFilter = ConvaiEditorTheme.SearchField(
                searchRect, _searchFilter, SearchPlaceholder, SearchHelp, ClearSearchButton, SearchControlName);

            GUILayout.Space(ConvaiEditorTheme.SpaceL);
            _showOnlyProblems = EditorGUILayout.ToggleLeft(ShowOnlyProblemsChip, _showOnlyProblems);
            GUILayout.Space(ConvaiEditorTheme.SpaceM);
            EditorGUI.BeginDisabledGroup(!UnityEngine.Application.isPlaying);
            _showLiveValues = EditorGUILayout.ToggleLeft(LiveValuesChip, _showLiveValues);
            EditorGUI.EndDisabledGroup();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(ConvaiEditorTheme.SpaceXS);
        }

        private const float FilterRowHeight = 22f;
        private const string SearchControlName = "Convai.LipSync.ValidatorSearch";
        private const string SearchHelp = "Filters the results by source or target blendshape name.";
        private static readonly GUIContent SearchPlaceholder = new("Search blendshapes");
        private static readonly GUIContent ClearSearchButton = new(ConvaiEditorGlyphs.Affordance.Remove, "Clear search");

        private static readonly GUIContent ShowOnlyProblemsChip = new(
            "Show Only Problems", "Hide valid entries; show only No Mapping, Target Missing, or Disabled.");

        private static readonly GUIContent LiveValuesChip = new(
            "Live Values", "Show real-time blendshape values when in Play Mode (requires Lip Sync Component).");

        /// <summary>An on/off filter chip sized to its label; returns true on the pass it was clicked.</summary>

        #endregion

        #region Export

        private void ExportValidationReport()
        {
            string path = EditorUtility.SaveFilePanel(
                "Save Validation Report",
                "",
                $"LipSyncValidation_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
                "txt");

            if (string.IsNullOrEmpty(path)) return;

            var sb = new StringBuilder();
            sb.AppendLine("=== LIP SYNC MAPPING VALIDATION REPORT ===");
            sb.AppendLine($"Generated: {DateTime.Now}");
            sb.AppendLine($"Profile: {_selectedProfile}");
            if (_targetMeshes == null || _targetMeshes.Count == 0)
                sb.AppendLine("Target Meshes: None");
            else
            {
                for (int i = 0; i < _targetMeshes.Count; i++)
                {
                    SkinnedMeshRenderer mesh = _targetMeshes[i];
                    sb.AppendLine($"Target Mesh {i + 1}: {(mesh != null ? mesh.name : "None")}");
                }
            }

            sb.AppendLine($"Mapping: {(_mapping != null ? _mapping.name : "None")}");
            sb.AppendLine();

            int valid = _validationEntries.Count(e => e.Status == ValidationStatus.Valid);
            int problems = _validationEntries.Count(e =>
                e.Status == ValidationStatus.TargetBlendshapeMissing || e.Status == ValidationStatus.NoMapping);
            sb.AppendLine($"SUMMARY: {valid} valid, {problems} problems out of {_validationEntries.Count} total");
            sb.AppendLine();

            sb.AppendLine("=== PROBLEMS ===");
            foreach (MappingValidationEntry entry in _validationEntries.Where(e =>
                         e.Status == ValidationStatus.TargetBlendshapeMissing ||
                         e.Status == ValidationStatus.NoMapping))
            {
                sb.AppendLine($"[{entry.Index:D3}] {entry.SourceBlendshape}");
                sb.AppendLine($"      Status: {entry.Status}");
                sb.AppendLine($"      Message: {entry.StatusMessage}");
                if (entry.MappedTargetNames.Count > 0)
                    sb.AppendLine($"      Targets: {string.Join(", ", entry.MappedTargetNames)}");
                sb.AppendLine();
            }

            sb.AppendLine("=== ALL ENTRIES ===");
            sb.AppendLine("Index\tSource Blendshape\tTarget(s)\tStatus");
            foreach (MappingValidationEntry entry in _validationEntries)
            {
                string targets = entry.MappedTargetNames.Count > 0
                    ? string.Join("; ", entry.MappedTargetNames)
                    : "(none)";
                sb.AppendLine($"{entry.Index}\t{entry.SourceBlendshape}\t{targets}\t{entry.Status}");
            }

            sb.AppendLine();
            sb.AppendLine("=== MESH BLENDSHAPES ===");
            for (int i = 0; i < _meshBlendshapeNames.Count; i++) sb.AppendLine($"[{i:D3}] {_meshBlendshapeNames[i]}");

            File.WriteAllText(path, sb.ToString());
            EditorUtility.RevealInFinder(path);
            ConvaiLogger.Info("[Convai LipSync] Validation report exported to: " + path, LogCategory.Editor);
        }

        #endregion

        #region Constants & Colors

        private const string EditorStateHostId = "MapDebugWindow";
        private static readonly GUIContent SectionConfigurationId = new("Configuration");
        private static readonly GUIContent SectionValidationResultsId = new("Validation Results");
        private const float StatCellWidth = 52f;
        private const float StatCellGap = ConvaiEditorTheme.SpaceXXL;
        private const float StatBarHeight = 40f;
        private const float StatusColumnWidth = 100f;
        private const float TableRowHeight = 20f;

        /// <summary>
        ///     The fewest rows the results table shows. A taller window gives the table the rest of
        ///     its height; a shorter one scrolls the body instead of squeezing the table.
        /// </summary>
        private const int MinVisibleTableRows = 5;

        private const float MinTableHeight = MinVisibleTableRows * TableRowHeight;

        #endregion

        #region Private Fields

        private ConvaiLipSyncComponent _component;
        private List<SkinnedMeshRenderer> _targetMeshes = new();
        private ConvaiLipSyncMapAsset _mapping;
        private LipSyncProfileId _selectedProfile = LipSyncProfileId.MetaHuman;

        private Vector2 _bodyScroll;
        private Vector2 _scrollPosition;

        /// <summary>The results table's height: what the body had left for it on the last repaint.</summary>
        private float _tableHeight;

        /// <summary>The height the table took in this pass; zero while it is not drawn.</summary>
        private float _tableDrawnHeight;
        private string _searchFilter = "";
        private bool _showOnlyProblems;
        private bool _showLiveValues;
        private bool _exportRequested;
        private ConvaiEditorRefreshTimer _autoBindTimer;

        private readonly List<string> _meshBlendshapeNames = new();
        private readonly HashSet<string> _meshNameSet = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<MappingValidationEntry> _validationEntries = new();

        #endregion

        #region Data Structures

        private class MappingValidationEntry
        {
            public int Index;
            public bool IsEnabled = true;
            public List<string> MappedTargetNames = new();
            public float Multiplier = 1f;
            public float Offset;
            public string SourceBlendshape;
            public ValidationStatus Status;
            public string StatusMessage;
        }

        private enum ValidationStatus
        {
            Valid,
            NoMapping,
            TargetBlendshapeMissing,
            Disabled,
            MultipleTargets
        }

        #endregion

        #region Window Setup

        private static readonly GUIContent WindowSubtitleContent = new(
            "Checks a profile's blendshapes against the character's meshes and Lip Sync Map");

        protected override string WindowTitle => "Lip Sync Validator";
        protected override string WindowTooltip =>
            "Validate a Lip Sync Map between the Convai profile and the character meshes.";
        protected override GUIContent HeroSubtitle => WindowSubtitleContent;
        protected override Vector2 WindowMinSize => new(960f, 620f);

        // The results table scrolls its own rows under a fixed column header, so the window lays
        // out its sections itself, in a scroll view without the frame's padding.
        protected override bool UsesPaddedScrollBody => false;

        protected override bool IsLiveContent =>
            UnityEngine.Application.isPlaying && _showLiveValues && _component != null;

        /// <summary>Opens the validator window.</summary>
        public static void Open() => GetConvaiWindow<ConvaiLipSyncMapDebugWindow>();

        /// <summary>
        ///     Opens the validator window with a specific Lip Sync component pre-selected.
        /// </summary>
        public static void ShowFor(ConvaiLipSyncComponent component)
        {
            ConvaiLipSyncMapDebugWindow window = GetConvaiWindow<ConvaiLipSyncMapDebugWindow>();
            window._component = component;
            window.SyncFromComponent();
        }

        #endregion

        #region Frame Hooks

        protected override void RefreshIfDue()
        {
            // Binds the first Lip Sync component in the scene while none is assigned. A scene
            // lookup, so it runs on the refresh clock rather than on every pass.
            if (_component == null && _autoBindTimer.ShouldRefresh(true))
                TryAutoBindComponent();
        }

        protected override void DrawBody()
        {
            // The table takes the height the body has left, so at a normal size its scroll bar is
            // the only one. The body scrolls as a whole only once the table is down to its fewest rows.
            Rect viewport = EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            _bodyScroll = EditorGUILayout.BeginScrollView(_bodyScroll);
            _tableDrawnHeight = 0f;
            using (new EditorGUILayout.VerticalScope(ConvaiEditorTheme.PaneContent))
            {
                DrawSetupSection();
                DrawFilterSection();
                DrawValidationResults();
            }
            Rect contentEnd = GUILayoutUtility.GetRect(0f, 0f);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            if (Event.current.type == EventType.Repaint) FitTableToViewport(viewport.height, contentEnd.y);
        }

        /// <summary>
        ///     Gives the table what the visible body has left after everything else, never fewer
        ///     than <see cref="MinVisibleTableRows" /> rows. Reads the rects of a repaint, so the next
        ///     pass lays out with the new height.
        /// </summary>
        private void FitTableToViewport(float viewportHeight, float contentHeight)
        {
            if (_tableDrawnHeight <= 0f) return;

            float everythingElse = contentHeight - _tableDrawnHeight;
            float fitted = Mathf.Max(MinTableHeight, Mathf.Floor(viewportHeight - everythingElse));
            if (Mathf.Abs(fitted - _tableHeight) < 1f) return;

            _tableHeight = fitted;
            Repaint();
        }

        protected override void AfterPass()
        {
            base.AfterPass();

            // The save panel is modal; opened from the button inside the section's layout groups it
            // would corrupt the group stack, so the click is applied once the pass has closed them.
            if (!_exportRequested) return;
            _exportRequested = false;
            ExportValidationReport();
        }

        #endregion

        #region Stat Bar

        private void DrawStatCell(string label, string value, Color valueColor)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(StatCellWidth), GUILayout.Height(StatBarHeight));
            GUILayout.FlexibleSpace();
            GUILayout.Label(label, ConvaiEditorTheme.TileLabel);
            GUILayout.Space(ConvaiEditorTheme.SpaceXXS);
            GUILayout.Label(value, ConvaiEditorTheme.TileNumberTinted(valueColor));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndVertical();
        }

        private void DrawStatBarRightLabel(string text, Color color)
        {
            EditorGUILayout.BeginVertical(GUILayout.Height(StatBarHeight), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            GUILayout.Label(text, ConvaiEditorTheme.MicroLabelRightTinted(color));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndVertical();
        }

        #endregion

        #region Setup Section

        private void DrawSetupSection()
        {
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Profile, SectionConfigurationId))
            {
                if (_component != null)
                {
                    LipSyncProfileId syncedProfile = GetComponentSelectedProfile();
                    if (_selectedProfile != syncedProfile)
                    {
                        _selectedProfile = syncedProfile;
                        RefreshMeshBlendshapes();
                        RefreshValidation();
                    }
                }

                EditorGUI.BeginChangeCheck();
                EditorGUI.BeginDisabledGroup(_component != null);
                _selectedProfile = DrawProfilePopup(
                    new GUIContent("Profile",
                        "Blendshape set (e.g. ARKit, CC4) used for validation. Synced from Lip Sync Component when assigned."),
                    _selectedProfile);
                EditorGUI.EndDisabledGroup();
                if (EditorGUI.EndChangeCheck())
                {
                    RefreshMeshBlendshapes();
                    RefreshValidation();
                }

                if (_component != null)
                    ConvaiEditorTheme.FieldCaption(ProfileSyncedCaption);

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);

                EditorGUI.BeginChangeCheck();
                _component = (ConvaiLipSyncComponent)EditorGUILayout.ObjectField(
                    new GUIContent("Lip Sync Component",
                        "Assign to auto-fill target meshes and mapping from the component."),
                    _component, typeof(ConvaiLipSyncComponent), true);
                if (EditorGUI.EndChangeCheck() && _component != null) SyncFromComponent();

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);

                EditorGUI.BeginChangeCheck();
                _mapping = (ConvaiLipSyncMapAsset)EditorGUILayout.ObjectField(
                    new GUIContent("Lip Sync Map",
                        "The Lip Sync Map that maps source blendshapes to target blendshapes."),
                    _mapping, typeof(ConvaiLipSyncMapAsset), false);
                if (EditorGUI.EndChangeCheck()) RefreshValidation();

                ConvaiEditorTheme.GroupCaption("Target Meshes");
                ConvaiEditorTheme.WrappedLabel(TargetMeshesHint, ConvaiEditorTheme.CaptionWrapped);
                GUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawTargetMeshListEditor();

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceM);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(ConvaiEditorTheme.ContentInset);
                if (ConvaiEditorTheme.GhostButtonLayout(RecheckButton, 24f)) PerformFullRefresh();

                GUILayout.Space(ConvaiEditorTheme.SpaceS);
                float exportWidth = ConvaiEditorTheme.GhostButtonWidth(ExportReportButton);
                Rect exportRect = GUILayoutUtility.GetRect(exportWidth, 24f, GUILayout.Width(exportWidth));
                EditorGUI.BeginDisabledGroup(!HasAnyMesh());
                if (ConvaiEditorTheme.GhostButton(exportRect, ExportReportButton)) _exportRequested = true;
                EditorGUI.EndDisabledGroup();
                EditorGUILayout.EndHorizontal();
            }
        }

        private static readonly GUIContent ProfileSyncedCaption =
            new("Profile synced from selected Lip Sync Component.");

        private static readonly GUIContent TargetMeshesHint = new(
            "SkinnedMeshRenderers that contain the target blendshapes. Add at least one to run validation.");

        private static readonly GUIContent RecheckButton = new(
            "Recheck",
            "Re-sync from Lip Sync Component (if assigned), re-scan meshes and mapping, then re-validate all entries.");

        private static readonly GUIContent ExportReportButton =
            new("Export Report", "Save validation results to a text file.");

        private static readonly GUIContent RemoveMeshButton =
            new(ConvaiEditorGlyphs.Affordance.Remove, "Remove this mesh from the list");

        private static readonly GUIContent AddMeshSlotButton = new("Add Mesh Slot", "Add another target mesh slot");

        private void DrawTargetMeshListEditor()
        {
            if (_targetMeshes == null) _targetMeshes = new List<SkinnedMeshRenderer>();

            bool changed = false;
            for (int i = 0; i < _targetMeshes.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                _targetMeshes[i] = (SkinnedMeshRenderer)EditorGUILayout.ObjectField(
                    $"Target Mesh {i + 1}", _targetMeshes[i], typeof(SkinnedMeshRenderer), true);
                changed |= EditorGUI.EndChangeCheck();

                // Reserved like the object field beside it, so the two share a baseline.
                Rect removeRect = EditorGUILayout.GetControlRect(false, GUILayout.Width(24f));
                if (ConvaiEditorTheme.IconButton(removeRect, RemoveMeshButton))
                {
                    _targetMeshes.RemoveAt(i);
                    changed = true;
                    EditorGUILayout.EndHorizontal();
                    break;
                }

                EditorGUILayout.EndHorizontal();
            }

            if (ConvaiEditorTheme.GhostButtonRow(AddMeshSlotButton) == 0)
            {
                _targetMeshes.Add(null);
                changed = true;
            }

            if (changed)
            {
                RefreshMeshBlendshapes();
                RefreshValidation();
            }
        }

        /// <summary>
        ///     Re-syncs target meshes, mapping asset, and profile from the assigned Lip Sync Component, then refreshes blendshape
        ///     cache and validation.
        /// </summary>
        private void SyncFromComponent()
        {
            if (_component == null) return;

            _targetMeshes = _component.TargetMeshes != null
                ? _component.TargetMeshes.Where(m => m != null).Distinct().ToList()
                : new List<SkinnedMeshRenderer>();
            _mapping = _component.Mapping != null ? _component.Mapping : _component.EffectiveMapping;
            _selectedProfile = GetComponentSelectedProfile();

            RefreshMeshBlendshapes();
            RefreshValidation();
        }

        /// <summary>
        ///     Performs a full refresh: if a Lip Sync Component is assigned, re-syncs meshes/mapping/profile from it; then
        ///     re-scans mesh blendshapes and re-runs validation.
        ///     Ensures all displayed data is up to date when the user clicks Recheck.
        /// </summary>
        private void PerformFullRefresh()
        {
            if (_component != null)
                SyncFromComponent();
            else
            {
                RefreshMeshBlendshapes();
                RefreshValidation();
            }
        }

        private bool HasAnyMesh() => _targetMeshes != null && _targetMeshes.Any(mesh => mesh != null);

        private static LipSyncProfileId DrawProfilePopup(GUIContent label, LipSyncProfileId selectedProfileId)
        {
            IReadOnlyList<ConvaiLipSyncProfile> profiles = LipSyncProfileCatalog.GetProfiles();
            if (profiles == null || profiles.Count == 0)
            {
                EditorGUILayout.LabelField(label, selectedProfileId.ToString());
                return selectedProfileId;
            }

            string normalized = LipSyncProfileId.Normalize(selectedProfileId.Value);
            string[] options = new string[profiles.Count];
            int selectedIndex = -1;
            for (int i = 0; i < profiles.Count; i++)
            {
                ConvaiLipSyncProfile profile = profiles[i];
                options[i] = $"{profile.DisplayName} ({profile.ProfileId})";
                if (string.Equals(profile.ProfileId.Value, normalized, StringComparison.Ordinal)) selectedIndex = i;
            }

            int popupIndex = selectedIndex >= 0 ? selectedIndex : 0;
            int newIndex = EditorGUILayout.Popup(label, popupIndex, options);
            return profiles[Mathf.Clamp(newIndex, 0, profiles.Count - 1)].ProfileId;
        }

        #endregion

        #region Validation Results

        private void DrawValidationResults()
        {
            const float tableHorizontalPadding = ConvaiEditorTheme.SpaceM;

            if (!HasAnyMesh())
            {
                ConvaiEditorTheme.InfoBox(
                    "No Meshes Assigned",
                    "Assign at least one target mesh in Configuration to see validation results.");
                return;
            }

            if (_validationEntries.Count == 0)
            {
                ConvaiEditorTheme.InfoBox(
                    "Nothing Analyzed Yet",
                    "Press Recheck in Configuration to analyze the mappings.");
                return;
            }

            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Validation, SectionValidationResultsId))
            {
                DrawValidationSummary();

                using (ConvaiEditorTheme.TableHeaderScope(22f))
                {
                    GUILayout.Space(tableHorizontalPadding);
                    ConvaiEditorTheme.TableColumn(IndexColumnLabel, 50);
                    ConvaiEditorTheme.TableColumn(SourceBlendshapeColumnLabel, 250);
                    ConvaiEditorTheme.TableColumn(ArrowColumnLabel, 20);
                    ConvaiEditorTheme.TableColumn(TargetBlendshapeColumnLabel, 250);
                    ConvaiEditorTheme.TableColumn(MultColumnLabel, 64);
                    if (_showLiveValues) ConvaiEditorTheme.TableColumn(LiveValueColumnLabel, 80);
                    ConvaiEditorTheme.TableColumn(StatusColumnLabel, StatusColumnWidth);
                    GUILayout.Space(tableHorizontalPadding);
                }

                // The height the window has left, never below its fewest rows; see FitTableToViewport.
                float tableHeight = Mathf.Max(MinTableHeight, _tableHeight);
                _tableDrawnHeight = tableHeight;
                _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition, GUILayout.Height(tableHeight));

                BlendshapeSnapshot liveSnapshot = default;
                if (_showLiveValues && UnityEngine.Application.isPlaying && _component != null)
                    liveSnapshot = _component.GetBlendshapeSnapshot();

                int rowIndex = 0;
                for (int i = 0; i < _validationEntries.Count; i++)
                {
                    MappingValidationEntry entry = _validationEntries[i];

                    if (_showOnlyProblems && entry.Status == ValidationStatus.Valid) continue;

                    if (!string.IsNullOrEmpty(_searchFilter))
                    {
                        bool matchesSearch =
                            entry.SourceBlendshape.IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!matchesSearch && entry.MappedTargetNames.Count > 0)
                        {
                            matchesSearch = entry.MappedTargetNames.Any(n =>
                                n.IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0);
                        }

                        if (!matchesSearch) continue;
                    }

                    DrawValidationRow(entry, liveSnapshot, tableHorizontalPadding, rowIndex);
                    rowIndex++;
                }

                EditorGUILayout.EndScrollView();
            }
        }

        private static readonly GUIContent IndexColumnLabel = new("Index");
        private static readonly GUIContent SourceBlendshapeColumnLabel = new("Source Blendshape");
        private static readonly GUIContent ArrowColumnLabel = new(ConvaiEditorGlyphs.Motion);
        private static readonly GUIContent TargetBlendshapeColumnLabel = new("Target Blendshape Names");
        private static readonly GUIContent MultColumnLabel = new("Multiplier");
        private static readonly GUIContent LiveValueColumnLabel = new("Live Value");
        private static readonly GUIContent StatusColumnLabel = new("Status");

        private void DrawValidationRow(MappingValidationEntry entry, BlendshapeSnapshot liveSnapshot,
            float horizontalPadding, int rowIndex)
        {
            using var rowScope = ConvaiEditorTheme.TableRowScope(rowIndex, TableRowHeight);
            GUILayout.Space(horizontalPadding);

            ConvaiEditorTheme.TableCell(entry.Index.ToString(), 50);
            ConvaiEditorTheme.TableCell(entry.SourceBlendshape, 250);

            Color arrowTint = entry.Status == ValidationStatus.Valid ? ConvaiEditorTheme.Accent :
                entry.Status == ValidationStatus.TargetBlendshapeMissing ? ConvaiEditorTheme.StatusError : ConvaiEditorTheme.StatusWarn;
            ConvaiEditorTheme.TableCell(ConvaiEditorGlyphs.Motion, 20, arrowTint);

            string targetDisplay = entry.MappedTargetNames.Count > 0
                ? string.Join(", ", entry.MappedTargetNames)
                : "(none)";

            Color? targetTint = entry.Status == ValidationStatus.TargetBlendshapeMissing ? ConvaiEditorTheme.StatusError
                : entry.Status == ValidationStatus.NoMapping ? ConvaiEditorTheme.StatusWarn
                : (Color?)null;
            ConvaiEditorTheme.TableCell(targetDisplay, 250, targetTint);

            string multStr = Math.Abs(entry.Multiplier - 1f) > 0.001f ? $"×{entry.Multiplier:F1}" : "1.0";
            ConvaiEditorTheme.TableCell(multStr, 64);

            if (_showLiveValues)
            {
                if (liveSnapshot.IsValid && liveSnapshot.TryGetValue(entry.SourceBlendshape, out float liveValue))
                {
                    Rect barRect = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none,
                        GUILayout.Width(80), GUILayout.Height(14));
                    EditorGUI.DrawRect(barRect, ConvaiEditorTheme.InnerBg);
                    if (liveValue > 0.001f)
                    {
                        var fillRect = new Rect(barRect.x, barRect.y, barRect.width * Mathf.Clamp01(liveValue),
                            barRect.height);
                        Color barColor = Color.Lerp(ConvaiEditorTheme.Accent, ConvaiEditorTheme.StatusWarn, liveValue);
                        EditorGUI.DrawRect(fillRect, barColor);
                        GUI.Label(barRect, $"{liveValue:F2}", ConvaiEditorTheme.MicroLabel);
                    }
                }
                else
                    ConvaiEditorTheme.TableCell("-", 80);
            }

            DrawStatusBadge(entry.Status, entry.StatusMessage);
            GUILayout.Space(horizontalPadding);
        }

        /// <summary>Reused for every row's status pill, so a repaint of the table allocates none.</summary>
        private readonly GUIContent _statusBadge = new(string.Empty);

        private void DrawStatusBadge(ValidationStatus status, string message)
        {
            Color color;

            switch (status)
            {
                case ValidationStatus.Valid:
                    _statusBadge.text = ConvaiEditorChips.Ready.Content.text;
                    color = ConvaiEditorTheme.Accent;
                    break;
                case ValidationStatus.NoMapping:
                    _statusBadge.text = "No Mapping";
                    color = ConvaiEditorTheme.StatusWarn;
                    break;
                case ValidationStatus.TargetBlendshapeMissing:
                    _statusBadge.text = "Target Missing";
                    color = ConvaiEditorTheme.StatusError;
                    break;
                case ValidationStatus.Disabled:
                    _statusBadge.text = ConvaiEditorChips.Off.Content.text;
                    color = ConvaiEditorTheme.StatusIdle;
                    break;
                case ValidationStatus.MultipleTargets:
                    _statusBadge.text = "Multiple Targets";
                    color = ConvaiEditorTheme.StatusInfo;
                    break;
                default:
                    _statusBadge.text = "Unknown";
                    color = ConvaiEditorTheme.TextMuted;
                    break;
            }

            _statusBadge.tooltip = message;
            Rect cell = GUILayoutUtility.GetRect(StatusColumnWidth, 20f, GUILayout.Width(StatusColumnWidth));
            Rect pill = ConvaiEditorTheme.CenteredSlice(cell, 16f);
            pill.width = Mathf.Min(ConvaiEditorTheme.PillWidth(_statusBadge, true), cell.width);
            ConvaiEditorTheme.Pill(pill, _statusBadge, color, true);
        }

        private void DrawValidationSummary()
        {
            int total = _validationEntries.Count;
            int valid = _validationEntries.Count(e => e.Status == ValidationStatus.Valid);
            int noMapping = _validationEntries.Count(e => e.Status == ValidationStatus.NoMapping);
            int missingTarget = _validationEntries.Count(e => e.Status == ValidationStatus.TargetBlendshapeMissing);
            int disabled = _validationEntries.Count(e => e.Status == ValidationStatus.Disabled);
            int issues = noMapping + missingTarget;

            using (ConvaiEditorTheme.PanelScope(bottomSpace: ConvaiEditorTheme.SpaceM))
            {
                EditorGUILayout.BeginHorizontal(GUILayout.Height(StatBarHeight));

                GUILayout.Space(ConvaiEditorTheme.SpaceL);
                DrawStatCell("Total", total.ToString(), ConvaiEditorTheme.TextPrimary);
                GUILayout.Space(StatCellGap);
                DrawStatCell(ConvaiEditorChips.Ready.Content.text, valid.ToString(), ConvaiEditorTheme.Accent);
                GUILayout.Space(StatCellGap);
                DrawStatCell(ConvaiEditorChips.ToFixLabel, issues.ToString(), issues > 0 ? ConvaiEditorTheme.StatusError : ConvaiEditorTheme.Accent);
                GUILayout.Space(StatCellGap);
                DrawStatCell(ConvaiEditorChips.Off.Content.text, disabled.ToString(),
                    disabled > 0 ? ConvaiEditorTheme.TextMuted : ConvaiEditorTheme.TextSecondary);
                GUILayout.FlexibleSpace();

                int meshCount = GetTotalMeshBlendshapeCount();
                if (meshCount >= 0) DrawStatBarRightLabel($"{meshCount} blendshapes", ConvaiEditorTheme.AccentBright);
                GUILayout.Space(ConvaiEditorTheme.SpaceL);

                EditorGUILayout.EndHorizontal();
            }
        }

        private int GetTotalMeshBlendshapeCount()
        {
            int count = 0;
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_targetMeshes != null)
            {
                for (int meshIndex = 0; meshIndex < _targetMeshes.Count; meshIndex++)
                {
                    SkinnedMeshRenderer mesh = _targetMeshes[meshIndex];
                    if (mesh == null || mesh.sharedMesh == null) continue;

                    for (int i = 0; i < mesh.sharedMesh.blendShapeCount; i++)
                    {
                        if (unique.Add(mesh.sharedMesh.GetBlendShapeName(i)))
                            count++;
                    }
                }
            }

            return HasAnyMesh() ? count : -1;
        }

        #endregion

        #region Validation Logic

        private void RefreshMeshBlendshapes()
        {
            _meshBlendshapeNames.Clear();
            _meshNameSet.Clear();

            void AddMesh(SkinnedMeshRenderer mesh)
            {
                if (mesh == null || mesh.sharedMesh == null) return;
                Mesh m = mesh.sharedMesh;
                for (int i = 0; i < m.blendShapeCount; i++)
                {
                    string name = m.GetBlendShapeName(i);
                    if (_meshNameSet.Add(name)) _meshBlendshapeNames.Add(name);
                    string withoutPrefix = name.Contains(".") ? name.Substring(name.LastIndexOf('.') + 1) : null;
                    if (withoutPrefix != null && !_meshNameSet.Contains(withoutPrefix)) _meshNameSet.Add(withoutPrefix);
                }
            }

            if (_targetMeshes != null)
            {
                for (int i = 0; i < _targetMeshes.Count; i++)
                    AddMesh(_targetMeshes[i]);
            }
        }

        private void TryAutoBindComponent()
        {
            if (_component != null) return;

            var found = FindAnyObjectByType<ConvaiLipSyncComponent>();
            if (found == null) return;

            _component = found;
            SyncFromComponent();
        }

        private LipSyncProfileId GetComponentSelectedProfile()
        {
            if (_component == null) return _selectedProfile;
            return _component.LockedProfile;
        }

        private void RefreshValidation()
        {
            _validationEntries.Clear();

            IReadOnlyList<string> sourceBlendshapes = ResolveSourceBlendshapesForValidation();

            for (int i = 0; i < sourceBlendshapes.Count; i++)
            {
                string sourceBlendshape = sourceBlendshapes[i];
                var entry = new MappingValidationEntry { Index = i, SourceBlendshape = sourceBlendshape };

                if (_mapping != null)
                {
                    IReadOnlyList<string> targetNames = _mapping.GetTargetNames(sourceBlendshape);
                    bool isEnabled = _mapping.IsEnabled(sourceBlendshape);

                    entry.MappedTargetNames = targetNames?.ToList() ?? new List<string>();
                    entry.IsEnabled = isEnabled;

                    if (_mapping.TryGetEntry(sourceBlendshape,
                            out ConvaiLipSyncMapAsset.BlendshapeMappingSnapshot mapEntry))
                    {
                        entry.Multiplier = mapEntry.Multiplier;
                        entry.Offset = mapEntry.Offset;
                    }

                    if (!isEnabled)
                    {
                        entry.Status = ValidationStatus.Disabled;
                        entry.StatusMessage = "Mapping is disabled";
                    }
                    else if (entry.MappedTargetNames.Count == 0)
                    {
                        entry.Status = ValidationStatus.NoMapping;
                        entry.StatusMessage = "No target names defined in mapping";
                    }
                    else
                    {
                        bool allFound = true;
                        var missingNames = new List<string>();

                        foreach (string targetName in entry.MappedTargetNames)
                        {
                            if (!_meshNameSet.Contains(targetName))
                            {
                                allFound = false;
                                missingNames.Add(targetName);
                            }
                        }

                        if (allFound)
                        {
                            entry.Status = entry.MappedTargetNames.Count > 1
                                ? ValidationStatus.MultipleTargets
                                : ValidationStatus.Valid;
                            entry.StatusMessage = entry.MappedTargetNames.Count > 1
                                ? $"Maps to {entry.MappedTargetNames.Count} targets"
                                : "Mapping is valid";
                        }
                        else
                        {
                            entry.Status = ValidationStatus.TargetBlendshapeMissing;
                            entry.StatusMessage = $"Missing target blendshape(s): {string.Join(", ", missingNames)}";
                        }
                    }
                }
                else
                {
                    if (_meshNameSet.Contains(sourceBlendshape))
                    {
                        entry.Status = ValidationStatus.Valid;
                        entry.MappedTargetNames.Add(sourceBlendshape);
                        entry.StatusMessage = "Direct name match (no mapping)";
                    }
                    else
                    {
                        entry.Status = ValidationStatus.NoMapping;
                        entry.StatusMessage = "No mapping and no direct blendshape match on target meshes";
                    }
                }

                _validationEntries.Add(entry);
            }
        }

        private IReadOnlyList<string> ResolveSourceBlendshapesForValidation()
        {
            if (_mapping != null)
            {
                IReadOnlyList<string> mappedNames = _mapping.GetSourceBlendshapeNames();
                if (mappedNames != null && mappedNames.Count > 0) return mappedNames;
            }

            return LipSyncProfileCatalog.GetSourceBlendshapeNamesOrEmpty(_selectedProfile);
        }

        #endregion
    }
}
