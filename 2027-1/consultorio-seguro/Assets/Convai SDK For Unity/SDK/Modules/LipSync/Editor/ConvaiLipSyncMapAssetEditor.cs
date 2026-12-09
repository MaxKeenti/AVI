using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors;
using Convai.Editor.Ownership;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.LipSync.Profiles;
using Convai.Runtime.Logging;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>
    ///     Production inspector for <see cref="ConvaiLipSyncMapAsset" />.
    ///     Provides mapping authoring, validation signals, and bulk editing workflows.
    /// </summary>
    [CustomEditor(typeof(ConvaiLipSyncMapAsset))]
    internal sealed class ConvaiLipSyncMapAssetEditor : ConvaiInspectorEditor
    {
        private MappingStats BuildMappingStats()
        {
            int totalMappings = _mappingsProp != null ? _mappingsProp.arraySize : 0;
            int enabledCount = 0;
            int mappedEnabledCount = 0;

            for (int i = 0; i < totalMappings; i++)
            {
                SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(i);
                SerializedProperty enabledProp = entry.FindPropertyRelative("enabled");
                SerializedProperty targetNamesProp = entry.FindPropertyRelative("targetNames");

                if (enabledProp == null || !enabledProp.boolValue) continue;

                enabledCount++;
                if (targetNamesProp != null && targetNamesProp.arraySize > 0) mappedEnabledCount++;
            }

            float coverage = enabledCount > 0
                ? mappedEnabledCount / (float)enabledCount * 100f
                : 0f;
            return new MappingStats(
                totalMappings,
                enabledCount,
                mappedEnabledCount,
                enabledCount - mappedEnabledCount,
                coverage);
        }

        #region Configuration Section

        private void DrawConfigurationSection()
        {
            DrawSection(SectionConfigurationId, ConfigurationTitle, Glyphs.Profile, () =>
            {
                DrawTargetProfileSelector();

                GUILayout.Space(Theme.SpaceXS);

                EditorGUILayout.PropertyField(_descriptionProp, DescriptionLabel);

                GUILayout.Space(Theme.SpaceM);

                Theme.GroupCaption("Global Modifiers");

                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(_globalMultiplierProp, GlobalMultiplierLabel);
                EditorGUILayout.PropertyField(_globalOffsetProp, GlobalOffsetLabel);
                EditorGUILayout.PropertyField(_allowUnmappedPassthroughProp, AllowUnmappedLabel);
                EditorGUI.indentLevel--;
            });
        }

        #endregion

        #region Tools Section

        private void DrawToolsSection()
        {
            DrawSection(SectionToolsId, ToolsTitle, Glyphs.Discovery, () =>
            {
                bool hasPreviewMesh = HasPreviewMeshForDropdown();

                using (Theme.PanelScope())
                {
                    Theme.GroupCaption("Add Blendshapes");
                    Theme.WrappedLabel(AddBlendshapesHint, Theme.CaptionWrapped);

                    Theme.GroupCaption("From Mesh (Auto-Detect)");
                    DrawPreviewMeshListEditor();

                    int totalBlendshapes = GetPreviewMeshBlendshapeCount();
                    if (totalBlendshapes >= 0)
                        ConvaiSetupStatus.Row(totalBlendshapes == 0 ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok,
                            "Detected Blendshapes", totalBlendshapes == 0 ? "none on the preview meshes" : $"{totalBlendshapes} on the preview meshes", Tone);

                    EditorGUI.BeginDisabledGroup(!hasPreviewMesh);
                    if (Theme.PrimaryButtonLayout(AutoDetectButton, 24f)) ShowAutoDetectMenu();
                    EditorGUI.EndDisabledGroup();

                    Theme.GroupCaption("From Mapping Text");
                    switch (Theme.GhostButtonRow(ImportMappingFileButton, PasteMappingTextButton))
                    {
                        case 0:
                            ImportMappingFromFile();
                            break;
                        case 1:
                            ImportMappingFromClipboard();
                            break;
                    }
                }

                GUILayout.Space(Theme.SpaceXS);

                using (Theme.PanelScope())
                {
                    Theme.GroupCaption("Mapping Actions");

                    switch (Theme.GhostButtonRow(InitializeDefaultsButton, ClearAllButton))
                    {
                        case 0:
                        {
                            ConvaiLipSyncMapAsset mapping = _mapping;
                            ConvaiEditorFeedback.ConfirmThen(
                                "Initialize Defaults?",
                                "This will clear all existing mappings and create default entries for the current profile. Continue?",
                                "Initialize", () =>
                                {
                                    if (mapping == null) return;
                                    Undo.RecordObject(mapping, "Initialize Lip Sync Defaults");
                                    mapping.InitializeWithDefaults();
                                    EditorUtility.SetDirty(mapping);
                                });

                            break;
                        }
                        case 1:
                        {
                            ConvaiLipSyncMapAsset mapping = _mapping;
                            ConvaiEditorFeedback.ConfirmThen(
                                "Clear All Mappings?",
                                "This will remove all mapping entries. Continue?",
                                "Clear", () =>
                                {
                                    if (mapping == null) return;
                                    Undo.RecordObject(mapping, "Clear Lip Sync Mappings");
                                    mapping.ClearMappings();
                                    EditorUtility.SetDirty(mapping);
                                });

                            break;
                        }
                    }

                    GUILayout.Space(Theme.SpaceXS);

                    switch (Theme.GhostButtonRow(SortButton, CopyMappingJsonButton))
                    {
                        case 0:
                            SortMappings();
                            break;
                        case 1:
                            CopyMappingAsJsonToClipboard();
                            break;
                    }
                }
            });
        }

        private static readonly GUIContent AddBlendshapesHint =
            new("Choose one input method for creating mapping entries.");

        private static readonly GUIContent ImportMappingFileButton = new("Import Mapping File...");
        private static readonly GUIContent PasteMappingTextButton = new("Paste Mapping Text");
        private static readonly GUIContent InitializeDefaultsButton = new("Initialize Defaults");
        private static readonly GUIContent ClearAllButton = new("Clear All");
        private static readonly GUIContent SortButton = new("Sort A-Z");
        private static readonly GUIContent CopyMappingJsonButton = new("Copy Mapping JSON");

        #endregion

        private void DrawPreviewMeshListEditor()
        {
            _previewMeshes ??= new List<SkinnedMeshRenderer>();

            for (int i = 0; i < _previewMeshes.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                float labelWidth = GetDynamicLabelWidth($"Preview Mesh {i + 1}");
                Rect rowRect = EditorGUILayout.GetControlRect();
                var labelRect = new Rect(rowRect.x, rowRect.y, labelWidth, rowRect.height);
                var fieldRect = new Rect(labelRect.xMax + 4f, rowRect.y, rowRect.width - labelWidth - 32f,
                    rowRect.height);
                var removeRect = new Rect(fieldRect.xMax + 4f, rowRect.y, 28f, rowRect.height);

                EditorGUI.LabelField(labelRect, $"Preview Mesh {i + 1}");
                EditorGUI.BeginChangeCheck();
                _previewMeshes[i] = (SkinnedMeshRenderer)EditorGUI.ObjectField(fieldRect, _previewMeshes[i],
                    typeof(SkinnedMeshRenderer), true);
                if (EditorGUI.EndChangeCheck()) _meshNamesNeedRefresh = true;

                if (Theme.IconButton(removeRect, RemovePreviewMeshButton))
                {
                    _previewMeshes.RemoveAt(i);
                    _meshNamesNeedRefresh = true;
                    EditorGUILayout.EndHorizontal();
                    break;
                }

                EditorGUILayout.EndHorizontal();
            }

            if (Theme.GhostButtonRow(AddPreviewMeshButton) == 0)
            {
                _previewMeshes.Add(null);
                _meshNamesNeedRefresh = true;
            }

            GUILayout.Space(Theme.SpaceXS);
        }

        private static readonly GUIContent RemovePreviewMeshButton =
            new(Glyphs.Affordance.Remove, "Remove this preview mesh.");

        private static readonly GUIContent AddPreviewMeshButton = new("Add Preview Mesh");

        private static float GetDynamicLabelWidth(string label)
        {
            float textWidth = ConvaiEditorTextMetrics.Width(EditorStyles.label, label) + 48f;
            return Mathf.Clamp(textWidth, PreviewMeshLabelMinWidth, PreviewMeshLabelMaxWidth);
        }

        #region Bulk Operations Section

        private void DrawBulkOperationsSection()
        {
            DrawSection(SectionBulkOperationsId, BulkOperationsTitle, Glyphs.Command, () =>
            {
                switch (Theme.GhostButtonRow(EnableAllButton, DisableAllButton, EnableEyesOnlyButton))
                {
                    case 0:
                        SetAllEnabled(true);
                        break;
                    case 1:
                        SetAllEnabled(false);
                        break;
                    case 2:
                        EnableCategory(new[] { "Eye", "Blink", "Look", "Squint", "Wide" });
                        break;
                }

                GUILayout.Space(Theme.SpaceXS);

                switch (Theme.GhostButtonRow(EnableMouthOnlyButton, EnableBrowsOnlyButton))
                {
                    case 0:
                        EnableCategory(new[] { "Mouth", "Jaw", "Lip", "Smile", "Frown" });
                        break;
                    case 1:
                        EnableCategory(new[] { "Brow" });
                        break;
                }

                GUILayout.Space(Theme.SpaceXS);

                switch (Theme.GhostButtonRow(ResetMultipliersButton, ResetOffsetsButton, ResetCurvesButton))
                {
                    case 0:
                        ResetAllMultipliers();
                        break;
                    case 1:
                        ResetAllOffsets();
                        break;
                    case 2:
                        ResetAllCurveExponents();
                        break;
                }
            }, defaultExpanded: false);
        }

        private static readonly GUIContent EnableAllButton = new("Enable All");
        private static readonly GUIContent DisableAllButton = new("Disable All");
        private static readonly GUIContent EnableEyesOnlyButton = new("Enable Eyes Only");
        private static readonly GUIContent EnableMouthOnlyButton = new("Enable Mouth Only");
        private static readonly GUIContent EnableBrowsOnlyButton = new("Enable Brows Only");
        private static readonly GUIContent ResetMultipliersButton = new("Reset Multipliers");
        private static readonly GUIContent ResetOffsetsButton = new("Reset Offsets");
        private static readonly GUIContent ResetCurvesButton = new("Reset Curves");

        #endregion

        private readonly struct MappingStats
        {
            public MappingStats(
                int totalCount,
                int enabledCount,
                int mappedEnabledCount,
                int unmappedEnabledCount,
                float coveragePercent)
            {
                TotalCount = totalCount;
                EnabledCount = enabledCount;
                MappedEnabledCount = mappedEnabledCount;
                UnmappedEnabledCount = Mathf.Max(0, unmappedEnabledCount);
                CoveragePercent = coveragePercent;
            }

            public int TotalCount { get; }
            public int EnabledCount { get; }
            public int MappedEnabledCount { get; }
            public int UnmappedEnabledCount { get; }
            public float CoveragePercent { get; }
        }

        #region Constants

        private const float PreviewMeshLabelMinWidth = 220f;
        private const float PreviewMeshLabelMaxWidth = 360f;
        private const float SourceBlendshapeColumnWidth = 230f;
        private const float MappingTableLeadingPadding = 4f;
        private const float MappingTableToggleColumnWidth = 20f;
        private const float MappingTableArrowColumnWidth = 20f;
        // Sized to their headers ("Multiplier", "Offset"), so together they take about what the two
        // 45 px columns did and the blendshape names keep their room.
        private const float MappingTableNumericColumnWidth = 54f;
        private const float MappingTableOffsetColumnWidth = 38f;
        private const float MappingTableExpandButtonWidth = 24f;
        private const float MappingTableDeleteButtonWidth = 22f;
        private const float MappingTableHeaderHeight = 24f;
        private const float MappingTableRowHeight = 22f;
        private const int SourceBlendshapeTruncateLength = 32;
        private const string SectionConfigurationId = "Configuration";
        private const string SectionToolsId = "Tools";
        private const string SectionMappingsId = "Mappings";
        private const string SectionBulkOperationsId = "BulkOperations";
        private const float MappingsScrollMinHeight = 460f;
        private const float MappingsScrollEmptyHeight = 120f;
        private const float MappingsScrollMaxHeight = 560f;

        #endregion

        #region Private Fields

        private static readonly GUIContent ConfigurationTitle = new("Configuration");
        private static readonly GUIContent ToolsTitle = new("Tools");
        private static readonly GUIContent BulkOperationsTitle = new("Bulk Operations");
        private static readonly GUIContent MappingsTitle = new("Mappings");

        private static readonly GUIContent TotalLabel = new("Total");
        private static readonly GUIContent EnabledLabel = new("Enabled");
        private static readonly GUIContent MappedLabel = new("Mapped");
        private static readonly GUIContent CoverageLabel = new("Coverage");

        private static readonly GUIContent AutoDetectButton = new("Auto-Detect From Mesh");
        private static readonly GUIContent DescriptionLabel = new("Description");
        private static readonly GUIContent GlobalMultiplierLabel = new("Multiplier", "Applied to all values");
        private static readonly GUIContent GlobalOffsetLabel = new("Offset", "Added to all values");

        private static readonly GUIContent AllowUnmappedLabel =
            new("Allow Unmapped", "Pass through Source Blendshapes not in this list");

        private static readonly GUIContent ExpandEntryButton =
            new(Glyphs.Affordance.DisclosureClosed, "Show this entry's per-blendshape overrides.");

        private static readonly GUIContent CollapseEntryButton =
            new(Glyphs.Affordance.DisclosureOpen, "Hide this entry's per-blendshape overrides.");

        private static readonly GUIContent RemoveEntryButton = new(Glyphs.Affordance.Remove, "Remove this entry.");

        private ConvaiLipSyncMapAsset _mapping;

        private Vector2 _scrollPosition;
        private string _searchFilter = "";
        private bool _showOnlyUnmapped;
        private bool _showOnlyEnabled = true;
        private List<SkinnedMeshRenderer> _previewMeshes = new();

        private SerializedProperty _targetProfileProp;
        private SerializedProperty _descriptionProp;
        private SerializedProperty _mappingsProp;
        private SerializedProperty _globalMultiplierProp;
        private SerializedProperty _globalOffsetProp;
        private SerializedProperty _allowUnmappedPassthroughProp;

        private List<string> _meshBlendshapeNames;
        private bool _meshNamesNeedRefresh = true;

        /// <summary>Array index of the mapping entry whose advanced options are expanded. -1 when none.</summary>
        private int _expandedMappingIndex = -1;

        #endregion

        #region Header

        protected override string Title => "Lip Sync Map";

        /// <summary>
        ///     The header subtitle: the target profile and what the asset maps it to. The profile is
        ///     a name, not a status, so it is said here rather than in a chip.
        /// </summary>
        protected override string Subtitle => _subtitle;
        protected override string Purpose =>
            "Names the blendshapes each mouth shape drives, so a lip sync profile works on a rig with its own naming.";
        protected override ConvaiSetupTone Tone => LipSyncSetupTroubleshooter.Tone;

        private string _subtitle = "Profile-to-mesh blendshape map";

        /// <summary>
        ///     Rebuilds the subtitle from the target profile. The template caches the header, so a
        ///     changed profile (an edit or an undo) is pushed rather than merely returned.
        /// </summary>
        protected override void OnRefresh()
        {
            if (_targetProfileProp == null) return;

            string subtitle =
                $"{GetProfileDisplayName(new LipSyncProfileId(_targetProfileProp.stringValue))} profile to mesh blendshapes";
            if (string.Equals(subtitle, _subtitle, StringComparison.Ordinal)) return;

            _subtitle = subtitle;
            RebuildInspectorModel();
        }

        private static string GetProfileDisplayName(LipSyncProfileId profile)
        {
            if (LipSyncProfileCatalog.TryGetProfile(profile, out ConvaiLipSyncProfile profileAsset))
                return profileAsset.DisplayName;

            return profile.IsValid ? profile.Value : "(none)";
        }

        protected override string EditorStateHostId => "MapAssetEditor";

        #endregion

        #region Unity Editor Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();

            _mapping = (ConvaiLipSyncMapAsset)target;
            CacheSerializedProperties();
        }

        private void CacheSerializedProperties()
        {
            _targetProfileProp = serializedObject.FindProperty("_targetProfileId");
            _descriptionProp = serializedObject.FindProperty("_description");
            _mappingsProp = serializedObject.FindProperty("_mappings");
            _globalMultiplierProp = serializedObject.FindProperty("_globalMultiplier");
            _globalOffsetProp = serializedObject.FindProperty("_globalOffset");
            _allowUnmappedPassthroughProp = serializedObject.FindProperty("_allowUnmappedPassthrough");
        }

        protected override void DrawBody()
        {
            DrawConfigurationSection();
            DrawToolsSection();
            DrawBulkOperationsSection();
            DrawMappingsSection();
        }

        #endregion

        #region Header

        protected override void DrawHeaderExtras()
        {
            MappingStats stats = BuildMappingStats();

            EditorGUILayout.BeginHorizontal();
            Theme.StatTile(TotalLabel, stats.TotalCount.ToString(), Theme.AccentBright);
            Theme.StatTile(EnabledLabel, stats.EnabledCount.ToString(), Theme.AccentBright);
            Theme.StatTile(MappedLabel, $"{stats.MappedEnabledCount}/{stats.EnabledCount}", Theme.AccentBright);
            Theme.StatTile(CoverageLabel, $"{stats.CoveragePercent:0.#}%", Theme.AccentBright);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(Theme.SpaceS);
        }

        #endregion

        #region Mappings Section

        private bool _mapEmpty;
        private float _mappingsMinHeight = MappingsScrollMinHeight;
        private static readonly GUIContent SourceColumnLabel = new("Source", "Source blendshape. Hover a mapping to read its full name.");
        private static readonly GUIContent TargetColumnLabel = new("Targets", "Target blendshape names. Hover a mapping to read its full name.");
        private readonly GUIContent _mappingValueTooltip = new();

        private void DrawMappingsSection()
        {
            DrawSection(SectionMappingsId, MappingsTitle, Glyphs.Routing, () =>
            {
                // Tools can change the array on a click; keep the layout branch stable for this pass.
                if (Event.current.type == EventType.Layout)
                {
                    _mapEmpty = _mappingsProp.arraySize == 0;

                    // A scroll view with only a maximum collapses to a few rows. It is as tall as its
                    // rows need, up to the height a long map has always had, and never shorter than
                    // the "nothing matches" message.
                    _mappingsMinHeight = Mathf.Clamp(
                        _mappingsProp.arraySize * MappingTableRowHeight + Theme.SpaceS,
                        MappingsScrollEmptyHeight, MappingsScrollMinHeight);
                }

                if (_mapEmpty)
                {
                    Theme.EmptyState(Glyphs.Routing, "No Mappings Yet",
                        "Add an entry below, or add a mesh's blendshapes from Tools.");
                    if (Theme.GhostButtonRow(AddEntryButton) == 0) RequestAddEntry();
                    return;
                }

                using (Theme.PanelScope())
                {
                    int savedIndent = EditorGUI.indentLevel;
                    EditorGUI.indentLevel = 0;

                    EditorGUILayout.BeginHorizontal();

                    Rect searchRect = GUILayoutUtility.GetRect(0f, FilterRowHeight, GUILayout.ExpandWidth(true));
                    _searchFilter = Theme.SearchField(
                        searchRect, _searchFilter, SearchPlaceholder, SearchHelp, ClearSearchButton,
                        SearchControlName);

                    GUILayout.Space(Theme.SpaceL);

                    if (FilterChip(UnmappedChip, _showOnlyUnmapped)) _showOnlyUnmapped = !_showOnlyUnmapped;
                    GUILayout.Space(Theme.SpaceS);
                    if (FilterChip(EnabledChip, _showOnlyEnabled)) _showOnlyEnabled = !_showOnlyEnabled;

                    EditorGUILayout.EndHorizontal();

                    GUILayout.Space(Theme.SpaceXS);

                    DrawAlignedMappingHeader();

                    _scrollPosition = EditorGUILayout.BeginScrollView(
                        _scrollPosition,
                        GUILayout.MinHeight(_mappingsMinHeight),
                        GUILayout.MaxHeight(MappingsScrollMaxHeight));

                    int visibleCount = 0;
                    for (int i = 0; i < _mappingsProp.arraySize; i++)
                    {
                        SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(i);

                        if (ShouldShowEntry(entry))
                        {
                            DrawAlignedMappingEntry(entry, i, visibleCount % 2 == 1);
                            visibleCount++;
                        }
                    }

                    if (visibleCount == 0)
                    {
                        Theme.EmptyState(Glyphs.Discovery, "No Mappings Match This Filter",
                            "Clear the search or the filter chips to see every mapping.");
                    }
                    else
                    {
                        // Add bottom padding so the final row remains fully visible.
                        GUILayout.Space(Theme.SpaceS);
                    }

                    EditorGUILayout.EndScrollView();

                    GUILayout.Space(Theme.SpaceXS);

                    if (Theme.GhostButtonRow(AddEntryButton) == 0) RequestAddEntry();

                    GUILayout.Space(Theme.SpaceXXS);
                    EditorGUI.indentLevel = savedIndent;
                }
            });
        }

        private const float FilterRowHeight = 22f;
        private const string SearchControlName = "Convai.LipSync.MappingSearch";
        private static readonly GUIContent SearchPlaceholder = new("Search source or target blendshapes");
        private const string SearchHelp = "Filters the entries by source blendshape or target name.";
        private static readonly GUIContent ClearSearchButton = new(Glyphs.Affordance.Remove, "Clear search");

        private static readonly GUIContent UnmappedChip = new("Unmapped", "Show only entries with no target name.");
        private static readonly GUIContent EnabledChip = new("Enabled", "Show only enabled entries.");
        private static readonly GUIContent AddEntryButton = new("Add Entry");

        /// <summary>An on/off filter chip sized to its label; returns true on the pass it was clicked.</summary>
        private static bool FilterChip(GUIContent content, bool on)
        {
            float width = Theme.PillWidth(content);
            Rect cell = GUILayoutUtility.GetRect(width, FilterRowHeight, GUILayout.Width(width));
            return Theme.PillButton(
                Theme.CenteredSlice(cell, Theme.PillHeight), content,
                on ? Theme.StatusInfo : Theme.TextMuted);
        }

        /// <summary>Draws per-entry advanced options: clamp, override value, ignore global modifiers.</summary>
        private void DrawMappingEntryAdvanced(SerializedProperty entry, bool altRow)
        {
            SerializedProperty useOverrideValueProp = entry.FindPropertyRelative("useOverrideValue");
            SerializedProperty overrideValueProp = entry.FindPropertyRelative("overrideValue");
            SerializedProperty ignoreGlobalModifiersProp = entry.FindPropertyRelative("ignoreGlobalModifiers");
            SerializedProperty curveExponentProp = entry.FindPropertyRelative("curveExponent");
            SerializedProperty clampMinValueProp = entry.FindPropertyRelative("clampMinValue");
            SerializedProperty clampMaxValueProp = entry.FindPropertyRelative("clampMaxValue");

            EditorGUILayout.BeginHorizontal();
            // Puts the panel's edge on the row's source column.
            GUILayout.Space(MappingTableLeadingPadding + MappingTableToggleColumnWidth);

            using (Theme.PanelScope())
            {
                Theme.GroupCaption("Per-Blendshape Overrides");

                EditorGUI.indentLevel++;

                if (curveExponentProp != null)
                {
                    EditorGUILayout.PropertyField(curveExponentProp,
                        new GUIContent("Response Curve",
                            "Exponent applied to the source value before gain. 1 = linear. " +
                            "Below 1 lifts the mid-range for clearer, more intentional articulation; " +
                            "above 1 suppresses low-level noise."));
                }

                if (clampMinValueProp != null)
                {
                    EditorGUILayout.PropertyField(clampMinValueProp,
                        new GUIContent("Clamp Min", "Minimum output value for this blendshape."));
                }

                if (clampMaxValueProp != null)
                {
                    EditorGUILayout.PropertyField(clampMaxValueProp,
                        new GUIContent("Clamp Max", "Maximum output value for this blendshape."));
                }

                if (ignoreGlobalModifiersProp != null)
                {
                    EditorGUILayout.PropertyField(ignoreGlobalModifiersProp,
                        new GUIContent("Ignore Global Modifiers",
                            "Use only this entry's multiplier/offset, not the asset's global multiplier/offset."));
                }

                if (useOverrideValueProp != null)
                {
                    EditorGUILayout.PropertyField(useOverrideValueProp,
                        new GUIContent("Use Override Value",
                            "When enabled, output a fixed value instead of the animated value."));
                }

                if (overrideValueProp != null && useOverrideValueProp != null && useOverrideValueProp.boolValue)
                {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(overrideValueProp, new GUIContent("Override Value"));
                    EditorGUI.indentLevel--;
                }

                EditorGUI.indentLevel--;
            }

            EditorGUILayout.EndHorizontal();

            GUILayout.Space(Theme.SpaceXS);
        }

        private void DrawAlignedMappingHeader()
        {
            using (Theme.TableHeaderScope(MappingTableHeaderHeight))
            {
                // The recessed strip and hairline come from the scope; the column layout itself stays
                // rect-based so the header stays pixel-aligned with the editable fields in each row.
                Rect headerRect = Theme.ReserveScopeRect(MappingTableHeaderHeight);

                Rect alignedHeaderRect = headerRect;
                alignedHeaderRect.width = Mathf.Max(0f, alignedHeaderRect.width - GetMappingScrollbarWidth());

                GUIStyle headerLeftStyle = Theme.TableHeaderCell;
                GUIStyle headerCenteredStyle = Theme.TableHeaderCellCentered;
                float textInset = GetInputContentLeftInset();

                GetMappingColumnRects(
                    alignedHeaderRect,
                    out Rect toggleRect,
                    out Rect sourceRect,
                    out Rect arrowRect,
                    out Rect targetRect,
                    out Rect multiplierRect,
                    out Rect offsetRect,
                    out Rect expandRect,
                    out Rect deleteRect);

                GUI.Label(toggleRect, ConvaiEditorGlyphs.Status.Ok, headerCenteredStyle);
                GUI.Label(InsetRect(sourceRect, textInset), SourceColumnLabel, headerLeftStyle);
                GUI.Label(arrowRect, ConvaiEditorGlyphs.Motion, headerCenteredStyle);
                GUI.Label(InsetRect(targetRect, textInset), TargetColumnLabel, headerLeftStyle);
                GUI.Label(multiplierRect, "Multiplier", headerCenteredStyle);
                GUI.Label(offsetRect, "Offset", headerCenteredStyle);
                GUI.Label(expandRect, string.Empty, headerCenteredStyle);
                GUI.Label(deleteRect, string.Empty, headerCenteredStyle);
            }
        }

        private void DrawAlignedMappingEntry(SerializedProperty entry, int index, bool altRow)
        {
            SerializedProperty sourceBlendshapeProp = entry.FindPropertyRelative("sourceBlendshape");
            SerializedProperty targetNamesProp = entry.FindPropertyRelative("targetNames");
            SerializedProperty multiplierProp = entry.FindPropertyRelative("multiplier");
            SerializedProperty offsetProp = entry.FindPropertyRelative("offset");
            SerializedProperty enabledProp = entry.FindPropertyRelative("enabled");

            string sourceBlendshape = sourceBlendshapeProp?.stringValue ?? string.Empty;
            bool isEnabled = enabledProp?.boolValue ?? true;
            bool hasTarget = targetNamesProp != null && targetNamesProp.arraySize > 0;

            Rect rowRect;
            bool isExpanded = _expandedMappingIndex == index;

            // The zebra fill comes from the scope; the column layout itself stays rect-based so each
            // field lines up with the header and with the other rows. The scope closes before the
            // expanded advanced panel below, which needs its own full-width layout row.
            using (Theme.TableRowScope(altRow ? 1 : 0, MappingTableRowHeight))
            {
                rowRect = Theme.ReserveScopeRect(MappingTableRowHeight);

                Color statusColor = !isEnabled
                    ? Theme.TextMuted
                    : hasTarget
                        ? Theme.Accent
                        : Theme.StatusWarn;
                Theme.StatusDot(new Rect(rowRect.x, rowRect.y, 12f, rowRect.height), statusColor);

                GetMappingColumnRects(
                    rowRect,
                    out Rect toggleRect,
                    out Rect sourceRect,
                    out Rect arrowRect,
                    out Rect targetRect,
                    out Rect multiplierRect,
                    out Rect offsetRect,
                    out Rect expandRect,
                    out Rect deleteRect);

                EditorGUI.BeginChangeCheck();
                bool newEnabled = EditorGUI.Toggle(toggleRect, isEnabled);
                if (EditorGUI.EndChangeCheck() && enabledProp != null) enabledProp.boolValue = newEnabled;

                string displayName = sourceBlendshape.Length > SourceBlendshapeTruncateLength
                    ? sourceBlendshape.Substring(0, SourceBlendshapeTruncateLength - 3) + "..."
                    : sourceBlendshape;
                GUI.Label(sourceRect, new GUIContent(displayName, sourceBlendshape), EditorStyles.textField);
                GUI.Label(arrowRect, ConvaiEditorGlyphs.Motion, Theme.TableHeaderCellCentered);

                if (HasPreviewMeshForDropdown())
                    DrawTargetDropdown(targetRect, targetNamesProp);
                else
                {
                    string currentTarget = targetNamesProp != null && targetNamesProp.arraySize > 0
                        ? targetNamesProp.GetArrayElementAtIndex(0).stringValue
                        : string.Empty;

                    EditorGUI.BeginChangeCheck();
                    string newTarget = EditorGUI.TextField(targetRect, currentTarget);
                    _mappingValueTooltip.tooltip = currentTarget;
                    GUI.Label(targetRect, _mappingValueTooltip, GUIStyle.none);
                    if (EditorGUI.EndChangeCheck() && targetNamesProp != null)
                    {
                        if (targetNamesProp.arraySize == 0) targetNamesProp.InsertArrayElementAtIndex(0);

                        targetNamesProp.GetArrayElementAtIndex(0).stringValue = newTarget;
                    }
                }

                if (multiplierProp != null)
                {
                    EditorGUI.BeginChangeCheck();
                    float newMult = EditorGUI.FloatField(multiplierRect, multiplierProp.floatValue);
                    if (EditorGUI.EndChangeCheck()) multiplierProp.floatValue = Mathf.Clamp(newMult, 0f, 5f);
                }

                if (offsetProp != null)
                {
                    EditorGUI.BeginChangeCheck();
                    float newOffset = EditorGUI.FloatField(offsetRect, offsetProp.floatValue);
                    if (EditorGUI.EndChangeCheck()) offsetProp.floatValue = Mathf.Clamp(newOffset, -1f, 1f);
                }

                if (Theme.IconButton(expandRect, isExpanded ? CollapseEntryButton : ExpandEntryButton))
                    _expandedMappingIndex = isExpanded ? -1 : index;

                if (Theme.IconButton(deleteRect, RemoveEntryButton))
                {
                    if (_expandedMappingIndex == index)
                        _expandedMappingIndex = -1;
                    else if (_expandedMappingIndex > index) _expandedMappingIndex--;

                    _mappingsProp.DeleteArrayElementAtIndex(index);
                }
            }

            if (_expandedMappingIndex == index) DrawMappingEntryAdvanced(entry, altRow);
        }

        private void DrawTargetDropdown(Rect rect, SerializedProperty targetNamesProp)
        {
            EnsureMeshNamesCache();

            var options = new List<string> { "(None)" };
            options.AddRange(_meshBlendshapeNames ?? new List<string>());

            string currentValue = targetNamesProp != null && targetNamesProp.arraySize > 0
                ? targetNamesProp.GetArrayElementAtIndex(0).stringValue
                : string.Empty;

            int currentIndex = string.IsNullOrEmpty(currentValue) ? 0 : options.IndexOf(currentValue);
            if (currentIndex < 0) currentIndex = 0;

            EditorGUI.BeginChangeCheck();
            int newIndex = EditorGUI.Popup(rect, currentIndex, options.ToArray());
            _mappingValueTooltip.tooltip = currentValue;
            GUI.Label(rect, _mappingValueTooltip, GUIStyle.none);
            if (EditorGUI.EndChangeCheck() && targetNamesProp != null)
            {
                string newValue = newIndex == 0 ? string.Empty : options[newIndex];
                if (string.IsNullOrEmpty(newValue))
                    targetNamesProp.ClearArray();
                else
                {
                    if (targetNamesProp.arraySize == 0) targetNamesProp.InsertArrayElementAtIndex(0);

                    targetNamesProp.GetArrayElementAtIndex(0).stringValue = newValue;
                }
            }
        }

        private static void GetMappingColumnRects(
            Rect rowRect,
            out Rect toggleRect,
            out Rect sourceRect,
            out Rect arrowRect,
            out Rect targetRect,
            out Rect multiplierRect,
            out Rect offsetRect,
            out Rect expandRect,
            out Rect deleteRect)
        {
            float x = rowRect.x + MappingTableLeadingPadding;
            float y = rowRect.y;
            float height = rowRect.height;

            toggleRect = new Rect(x, y, MappingTableToggleColumnWidth, height);
            x += MappingTableToggleColumnWidth;

            float trailingWidth =
                MappingTableNumericColumnWidth + MappingTableOffsetColumnWidth +
                MappingTableExpandButtonWidth +
                MappingTableDeleteButtonWidth;

            // Source and target share what the fixed columns leave. The source used to take a fixed
            // 230px, which at a normal Inspector width left the target column no room at all; it now
            // takes up to that, but never more than half.
            float flexible = Mathf.Max(0f, rowRect.xMax - trailingWidth - MappingTableArrowColumnWidth - x);
            float sourceWidth = Mathf.Min(SourceBlendshapeColumnWidth, flexible * 0.5f);

            sourceRect = new Rect(x, y, sourceWidth, height);
            x += sourceWidth;

            arrowRect = new Rect(x, y, MappingTableArrowColumnWidth, height);
            x += MappingTableArrowColumnWidth;

            float targetWidth = Mathf.Max(0f, rowRect.xMax - trailingWidth - x);
            targetRect = new Rect(x, y, targetWidth, height);
            x += targetWidth;

            multiplierRect = new Rect(x, y, MappingTableNumericColumnWidth, height);
            x += MappingTableNumericColumnWidth;

            offsetRect = new Rect(x, y, MappingTableOffsetColumnWidth, height);
            x += MappingTableOffsetColumnWidth;

            expandRect = new Rect(x, y + 2f, MappingTableExpandButtonWidth, Mathf.Max(0f, height - 4f));
            x += MappingTableExpandButtonWidth;

            deleteRect = new Rect(x, y + 2f, MappingTableDeleteButtonWidth, Mathf.Max(0f, height - 4f));
        }

        private static Rect InsetRect(Rect rect, float leftInset)
        {
            return new Rect(
                rect.x + leftInset,
                rect.y,
                Mathf.Max(0f, rect.width - leftInset),
                rect.height);
        }

        private static float GetInputContentLeftInset()
        {
            RectOffset padding = EditorStyles.textField?.padding;
            return Mathf.Max(4f, padding?.left ?? 0);
        }

        private static float GetMappingScrollbarWidth()
        {
            GUIStyle scrollbarStyle = GUI.skin?.verticalScrollbar;
            if (scrollbarStyle == null) return 13f;

            float width = scrollbarStyle.fixedWidth;
            if (width <= 0f) width = 13f;

            return width;
        }

        private bool ShouldShowEntry(SerializedProperty entry)
        {
            SerializedProperty sourceBlendshapeProp = entry.FindPropertyRelative("sourceBlendshape");
            SerializedProperty targetNamesProp = entry.FindPropertyRelative("targetNames");
            SerializedProperty enabledProp = entry.FindPropertyRelative("enabled");

            string sourceBlendshape = sourceBlendshapeProp?.stringValue ?? "";
            bool isEnabled = enabledProp?.boolValue ?? true;
            bool hasTarget = targetNamesProp != null && targetNamesProp.arraySize > 0 &&
                             !string.IsNullOrEmpty(targetNamesProp.GetArrayElementAtIndex(0).stringValue);

            if (_showOnlyEnabled && !isEnabled) return false;

            if (_showOnlyUnmapped && hasTarget) return false;

            if (!string.IsNullOrEmpty(_searchFilter))
            {
                string searchLower = _searchFilter.ToLowerInvariant();
                bool matchesSource = sourceBlendshape.ToLowerInvariant().Contains(searchLower);

                bool matchesTarget = false;
                if (targetNamesProp != null)
                {
                    for (int i = 0; i < targetNamesProp.arraySize; i++)
                    {
                        string targetName = targetNamesProp.GetArrayElementAtIndex(i).stringValue;
                        if (!string.IsNullOrEmpty(targetName) && targetName.ToLowerInvariant().Contains(searchLower))
                        {
                            matchesTarget = true;
                            break;
                        }
                    }
                }

                if (!matchesSource && !matchesTarget) return false;
            }

            return true;
        }

        #endregion

        #region Helper Methods

        private bool HasPreviewMeshForDropdown()
        {
            if (_previewMeshes == null || _previewMeshes.Count == 0) return false;

            for (int i = 0; i < _previewMeshes.Count; i++)
            {
                SkinnedMeshRenderer mesh = _previewMeshes[i];
                if (mesh != null && mesh.sharedMesh != null) return true;
            }

            return false;
        }

        private void EnsureMeshNamesCache()
        {
            if (!_meshNamesNeedRefresh && _meshBlendshapeNames != null) return;

            _meshBlendshapeNames = new List<string>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddMeshBlendshapes(SkinnedMeshRenderer meshRenderer)
            {
                if (meshRenderer == null || meshRenderer.sharedMesh == null) return;

                Mesh mesh = meshRenderer.sharedMesh;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    if (unique.Add(name)) _meshBlendshapeNames.Add(name);
                }
            }

            if (_previewMeshes != null)
            {
                for (int i = 0; i < _previewMeshes.Count; i++)
                    AddMeshBlendshapes(_previewMeshes[i]);
            }

            _meshNamesNeedRefresh = false;
        }

        private int GetPreviewMeshBlendshapeCount()
        {
            int count = 0;
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_previewMeshes != null)
            {
                for (int meshIndex = 0; meshIndex < _previewMeshes.Count; meshIndex++)
                {
                    SkinnedMeshRenderer meshRenderer = _previewMeshes[meshIndex];
                    if (meshRenderer == null || meshRenderer.sharedMesh == null) continue;

                    Mesh m = meshRenderer.sharedMesh;
                    for (int i = 0; i < m.blendShapeCount; i++)
                    {
                        if (unique.Add(m.GetBlendShapeName(i)))
                            count++;
                    }
                }
            }

            return HasPreviewMeshForDropdown()
                ? count
                : -1;
        }

        private void ShowAutoDetectMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Exact Match"), false, () => RunAutoDetect(BlendshapeMatchMode.Exact));
            menu.AddItem(new GUIContent("Contains Match (Recommended)"), false,
                () => RunAutoDetect(BlendshapeMatchMode.Contains));
            menu.AddItem(new GUIContent("Fuzzy Match"), false, () => RunAutoDetect(BlendshapeMatchMode.Fuzzy));
            menu.ShowAsContext();
        }

        private void RunAutoDetect(BlendshapeMatchMode mode)
        {
            Undo.RecordObject(_mapping, "Auto-Detect Lip Sync Map");
            SkinnedMeshRenderer[] previewMeshes = GetPreviewMeshes();
            if (previewMeshes.Length == 0) return;

            _mapping.AutoDetectFromMeshes(previewMeshes, mode);
            EditorUtility.SetDirty(_mapping);
            serializedObject.Update();

            ConvaiLogger.Info($"[Convai LipSync] Auto-detect complete using {mode} matching.", LogCategory.Editor);
        }

        private SkinnedMeshRenderer[] GetPreviewMeshes()
        {
            var meshes = new List<SkinnedMeshRenderer>();
            if (_previewMeshes == null || _previewMeshes.Count == 0) return meshes.ToArray();

            var unique = new HashSet<long>();
            for (int i = 0; i < _previewMeshes.Count; i++)
            {
                SkinnedMeshRenderer mesh = _previewMeshes[i];
                if (mesh == null || mesh.sharedMesh == null) continue;

                if (!unique.Add(ConvaiObjectId.Of(mesh))) continue;

                meshes.Add(mesh);
            }

            return meshes.ToArray();
        }

        private void ImportMappingFromFile()
        {
            string path = EditorUtility.OpenFilePanelWithFilters(
                "Import Lip Sync Map",
                UnityEngine.Application.dataPath,
                new[] { "Mapping files", "json,txt,map", "All files", "*" });

            if (string.IsNullOrWhiteSpace(path)) return;

            try
            {
                string text = File.ReadAllText(path);
                TryImportMappingText(text, Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                ConvaiEditorFeedback.ReportLater(
                    "Import Failed",
                    $"Could not read file:\n{path}\n\n{ex.Message}");
            }
        }

        private void ImportMappingFromClipboard()
        {
            string clipboard = GUIUtility.systemCopyBuffer;
            if (string.IsNullOrWhiteSpace(clipboard))
            {
                ConvaiEditorFeedback.ReportLater(
                    "Clipboard Empty",
                    "Clipboard does not contain mapping text.");
                return;
            }

            TryImportMappingText(clipboard, "clipboard");
        }

        private void TryImportMappingText(string rawText, string sourceLabel)
        {
            if (!ConvaiLipSyncMapImportParser.TryParse(rawText,
                    out ConvaiLipSyncMapImportParser.MappingImportData imported, out string error))
            {
                ConvaiEditorFeedback.ReportLater(
                    "Import Failed",
                    error ?? "Unsupported mapping format.");
                return;
            }

            ApplyImportedMappings(imported, $"Import Lip Sync Map ({sourceLabel})");

            string summary = $"Imported {imported.Entries.Count} mapping entries from {sourceLabel}.";
            if (imported.Warnings.Count == 0)
            {
                ConvaiEditorFeedback.Toast(summary);
                return;
            }

            summary += $"\nSkipped {imported.Warnings.Count} malformed entries. The Console lists them.";
            ConvaiLogger.Warning(
                $"[Convai LipSync] Import warnings:\n- {string.Join("\n- ", imported.Warnings)}",
                LogCategory.Editor);
            ConvaiEditorFeedback.ReportLater("Import Finished With Warnings", summary);
        }

        private void ApplyImportedMappings(ConvaiLipSyncMapImportParser.MappingImportData imported, string undoLabel)
        {
            if (imported == null) return;

            Undo.RecordObject(_mapping, undoLabel);
            serializedObject.Update();

            if (!string.IsNullOrWhiteSpace(imported.TargetProfileId) && _targetProfileProp != null)
                _targetProfileProp.stringValue = LipSyncProfileId.Normalize(imported.TargetProfileId);

            if (imported.HasDescription && _descriptionProp != null)
                _descriptionProp.stringValue = imported.Description ?? string.Empty;

            if (imported.GlobalMultiplier.HasValue && _globalMultiplierProp != null)
                _globalMultiplierProp.floatValue = Mathf.Clamp(imported.GlobalMultiplier.Value, 0f, 3f);

            if (imported.GlobalOffset.HasValue && _globalOffsetProp != null)
                _globalOffsetProp.floatValue = Mathf.Clamp(imported.GlobalOffset.Value, -1f, 1f);

            if (imported.AllowUnmappedPassthrough.HasValue && _allowUnmappedPassthroughProp != null)
                _allowUnmappedPassthroughProp.boolValue = imported.AllowUnmappedPassthrough.Value;

            _mappingsProp.ClearArray();
            for (int i = 0; i < imported.Entries.Count; i++)
            {
                ConvaiLipSyncMapImportParser.ImportedEntry sourceEntry = imported.Entries[i];

                int entryIndex = _mappingsProp.arraySize;
                _mappingsProp.InsertArrayElementAtIndex(entryIndex);
                SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(entryIndex);

                SerializedProperty sourceBlendshapeProp = entry.FindPropertyRelative("sourceBlendshape");
                if (sourceBlendshapeProp != null)
                    sourceBlendshapeProp.stringValue = sourceEntry.SourceBlendshape ?? string.Empty;

                SerializedProperty targetNamesProp = entry.FindPropertyRelative("targetNames");
                if (targetNamesProp != null)
                {
                    List<string> targets = sourceEntry.TargetNames == null
                        ? new List<string>()
                        : sourceEntry.TargetNames
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .Select(name => name.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                    SetStringArray(targetNamesProp, targets);
                }

                SerializedProperty enabledProp = entry.FindPropertyRelative("enabled");
                if (enabledProp != null) enabledProp.boolValue = sourceEntry.Enabled;

                SerializedProperty multiplierProp = entry.FindPropertyRelative("multiplier");
                if (multiplierProp != null) multiplierProp.floatValue = Mathf.Clamp(sourceEntry.Multiplier, 0f, 5f);

                SerializedProperty offsetProp = entry.FindPropertyRelative("offset");
                if (offsetProp != null) offsetProp.floatValue = Mathf.Clamp(sourceEntry.Offset, -1f, 1f);

                SerializedProperty curveExponentProp = entry.FindPropertyRelative("curveExponent");
                if (curveExponentProp != null)
                {
                    curveExponentProp.floatValue = Mathf.Clamp(sourceEntry.CurveExponent,
                        ConvaiLipSyncMapAsset.MinCurveExponent, ConvaiLipSyncMapAsset.MaxCurveExponent);
                }

                SerializedProperty useOverrideValueProp = entry.FindPropertyRelative("useOverrideValue");
                if (useOverrideValueProp != null) useOverrideValueProp.boolValue = sourceEntry.UseOverrideValue;

                SerializedProperty overrideValueProp = entry.FindPropertyRelative("overrideValue");
                if (overrideValueProp != null) overrideValueProp.floatValue = Mathf.Clamp01(sourceEntry.OverrideValue);

                SerializedProperty ignoreGlobalModifiersProp = entry.FindPropertyRelative("ignoreGlobalModifiers");
                if (ignoreGlobalModifiersProp != null)
                    ignoreGlobalModifiersProp.boolValue = sourceEntry.IgnoreGlobalModifiers;

                float clampMin = Mathf.Clamp01(sourceEntry.ClampMinValue);
                float clampMax = Mathf.Clamp01(sourceEntry.ClampMaxValue);
                if (clampMax < clampMin) clampMax = clampMin;

                SerializedProperty clampMinValueProp = entry.FindPropertyRelative("clampMinValue");
                if (clampMinValueProp != null) clampMinValueProp.floatValue = clampMin;

                SerializedProperty clampMaxValueProp = entry.FindPropertyRelative("clampMaxValue");
                if (clampMaxValueProp != null) clampMaxValueProp.floatValue = clampMax;
            }

            _expandedMappingIndex = -1;
            _meshNamesNeedRefresh = true;

            serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(_mapping);
            serializedObject.Update();
        }

        private static void SetStringArray(SerializedProperty arrayProp, List<string> values)
        {
            if (arrayProp == null) return;

            arrayProp.ClearArray();
            if (values == null || values.Count == 0) return;

            for (int i = 0; i < values.Count; i++)
            {
                arrayProp.InsertArrayElementAtIndex(i);
                arrayProp.GetArrayElementAtIndex(i).stringValue = values[i];
            }
        }

        private void CopyMappingAsJsonToClipboard()
        {
            string json = BuildMappingJson(true);
            GUIUtility.systemCopyBuffer = json;

            ConvaiLogger.Info(
                $"[Convai LipSync] Mapping JSON copied to clipboard ({_mappingsProp.arraySize} entries).",
                LogCategory.Editor);
            ConvaiEditorFeedback.Toast("Mapping JSON copied");
        }

        private string BuildMappingJson(bool prettyPrint)
        {
            serializedObject.Update();

            var payload = new MappingExportPayload
            {
                version = ConvaiLipSyncMapImportParser.CurrentVersion,
                targetProfileId =
                    _targetProfileProp != null ? _targetProfileProp.stringValue : LipSyncProfileId.ARKitValue,
                description = _descriptionProp != null ? _descriptionProp.stringValue : string.Empty,
                globalMultiplier = _globalMultiplierProp != null ? _globalMultiplierProp.floatValue : 1f,
                globalOffset = _globalOffsetProp != null ? _globalOffsetProp.floatValue : 0f,
                allowUnmappedPassthrough =
                    _allowUnmappedPassthroughProp != null && _allowUnmappedPassthroughProp.boolValue,
                mappings = new List<MappingExportEntry>()
            };

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(i);
                if (entry == null) continue;

                var exportEntry = new MappingExportEntry
                {
                    sourceBlendshape = entry.FindPropertyRelative("sourceBlendshape")?.stringValue ?? string.Empty,
                    targetNames = GetStringArray(entry.FindPropertyRelative("targetNames")),
                    multiplier = entry.FindPropertyRelative("multiplier")?.floatValue ?? 1f,
                    offset = entry.FindPropertyRelative("offset")?.floatValue ?? 0f,
                    curveExponent = entry.FindPropertyRelative("curveExponent")?.floatValue ?? 1f,
                    enabled = entry.FindPropertyRelative("enabled")?.boolValue ?? true,
                    useOverrideValue = entry.FindPropertyRelative("useOverrideValue")?.boolValue ?? false,
                    overrideValue = entry.FindPropertyRelative("overrideValue")?.floatValue ?? 0f,
                    ignoreGlobalModifiers = entry.FindPropertyRelative("ignoreGlobalModifiers")?.boolValue ?? false,
                    clampMinValue = entry.FindPropertyRelative("clampMinValue")?.floatValue ?? 0f,
                    clampMaxValue = entry.FindPropertyRelative("clampMaxValue")?.floatValue ?? 1f
                };

                payload.mappings.Add(exportEntry);
            }

            return JsonUtility.ToJson(payload, prettyPrint);
        }

        private static string[] GetStringArray(SerializedProperty arrayProp)
        {
            if (arrayProp == null || !arrayProp.isArray || arrayProp.arraySize == 0) return Array.Empty<string>();

            string[] values = new string[arrayProp.arraySize];
            for (int i = 0; i < arrayProp.arraySize; i++) values[i] = arrayProp.GetArrayElementAtIndex(i).stringValue;

            return values;
        }

        [Serializable]
        private sealed class MappingExportPayload
        {
            public int version = ConvaiLipSyncMapImportParser.CurrentVersion;
            public string targetProfileId;
            public string description;
            public float globalMultiplier = 1f;
            public float globalOffset;
            public bool allowUnmappedPassthrough = true;
            public List<MappingExportEntry> mappings = new();
        }

        [Serializable]
        private sealed class MappingExportEntry
        {
            public string sourceBlendshape;
            public string[] targetNames;
            public float multiplier = 1f;
            public float offset;
            public float curveExponent = 1f;
            public bool enabled = true;
            public bool useOverrideValue;
            public float overrideValue;
            public bool ignoreGlobalModifiers;
            public float clampMinValue;
            public float clampMaxValue = 1f;
        }

        private void DrawTargetProfileSelector()
        {
            IReadOnlyList<ConvaiLipSyncProfile> profiles = LipSyncProfileCatalog.GetProfiles();
            string currentId = LipSyncProfileId.Normalize(_targetProfileProp.stringValue);

            if (profiles == null || profiles.Count == 0)
            {
                EditorGUILayout.PropertyField(_targetProfileProp, new GUIContent("Target Profile ID"));
                return;
            }

            string[] profileOptions = new string[profiles.Count];
            int selectedIndex = -1;
            for (int i = 0; i < profiles.Count; i++)
            {
                ConvaiLipSyncProfile profile = profiles[i];
                profileOptions[i] = profile.DisplayName;
                if (string.Equals(profile.ProfileId.Value, currentId, StringComparison.Ordinal)) selectedIndex = i;
            }

            int popupIndex = selectedIndex >= 0 ? selectedIndex : 0;
            EditorGUI.BeginChangeCheck();
            int newSelection = EditorGUILayout.Popup("Target Profile", popupIndex, profileOptions);
            if (EditorGUI.EndChangeCheck())
            {
                string nextProfileId = profiles[Mathf.Clamp(newSelection, 0, profiles.Count - 1)].ProfileId.Value;
                ConvaiLipSyncMapAsset mapping = _mapping;
                string propertyPath = _targetProfileProp.propertyPath;

                // Three outcomes, so three buttons: switch and rebuild the mappings, switch and keep
                // them, or leave the profile as it was.
                ConvaiEditorFeedback.ChooseThen(
                    "Change Target Profile?",
                    "Reinitialize the mappings for the new profile? Reinitializing clears the existing mappings.",
                    "Reinitialize", "Keep Mappings", choice =>
                    {
                        if (choice < 0 || mapping == null) return;
                        using var editedMapping = new SerializedObject(mapping);
                        editedMapping.FindProperty(propertyPath).stringValue = nextProfileId;
                        editedMapping.ApplyModifiedProperties();
                        if (choice == 0)
                            mapping.InitializeWithDefaults();
                    });
            }

            if (selectedIndex < 0)
            {
                Theme.WarningBox(
                    "Unregistered Profile",
                    $"Profile ID '{currentId}' is not registered. Select a valid profile.");
            }
        }

        private void SetAllEnabled(bool enabled)
        {
            Undo.RecordObject(_mapping, enabled ? "Enable All Lip Sync" : "Disable All Lip Sync");

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty enabledProp =
                    _mappingsProp.GetArrayElementAtIndex(i).FindPropertyRelative("enabled");
                if (enabledProp != null) enabledProp.boolValue = enabled;
            }

            EditorUtility.SetDirty(_mapping);
        }

        private void ResetAllMultipliers()
        {
            Undo.RecordObject(_mapping, "Reset Lip Sync Multipliers");

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty multiplierProp =
                    _mappingsProp.GetArrayElementAtIndex(i).FindPropertyRelative("multiplier");
                if (multiplierProp != null) multiplierProp.floatValue = 1f;
            }

            EditorUtility.SetDirty(_mapping);
        }

        private void ResetAllCurveExponents()
        {
            Undo.RecordObject(_mapping, "Reset Lip Sync Response Curves");

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty curveExponentProp =
                    _mappingsProp.GetArrayElementAtIndex(i).FindPropertyRelative("curveExponent");
                if (curveExponentProp != null) curveExponentProp.floatValue = 1f;
            }

            EditorUtility.SetDirty(_mapping);
        }

        private void ResetAllOffsets()
        {
            Undo.RecordObject(_mapping, "Reset Lip Sync Offsets");

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty offsetProp = _mappingsProp.GetArrayElementAtIndex(i).FindPropertyRelative("offset");
                if (offsetProp != null) offsetProp.floatValue = 0f;
            }

            EditorUtility.SetDirty(_mapping);
        }

        private void EnableCategory(string[] keywords)
        {
            Undo.RecordObject(_mapping, "Enable Category");

            for (int i = 0; i < _mappingsProp.arraySize; i++)
            {
                SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(i);
                SerializedProperty sourceBlendshapeProp = entry.FindPropertyRelative("sourceBlendshape");
                SerializedProperty enabledProp = entry.FindPropertyRelative("enabled");

                if (sourceBlendshapeProp == null || enabledProp == null) continue;

                string name = sourceBlendshapeProp.stringValue;
                bool matchesCategory = keywords.Any(kw => name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);

                enabledProp.boolValue = matchesCategory;
            }

            EditorUtility.SetDirty(_mapping);
        }

        private void SortMappings()
        {
            Undo.RecordObject(_mapping, "Sort Mappings");

            IReadOnlyList<ConvaiLipSyncMapAsset.BlendshapeMappingEntry> mappings = _mapping.Mappings;
            if (mappings == null) return;

            List<ConvaiLipSyncMapImportParser.ImportedEntry> sortedList = mappings
                .OrderBy(m => m.sourceBlendshape)
                .Select(m => new ConvaiLipSyncMapImportParser.ImportedEntry
                {
                    SourceBlendshape = m.sourceBlendshape,
                    TargetNames = m.targetNames != null ? new List<string>(m.targetNames) : new List<string>(),
                    Multiplier = m.multiplier,
                    Offset = m.offset,
                    CurveExponent = m.curveExponent,
                    Enabled = m.enabled,
                    UseOverrideValue = m.useOverrideValue,
                    OverrideValue = m.overrideValue,
                    IgnoreGlobalModifiers = m.ignoreGlobalModifiers,
                    ClampMinValue = m.clampMinValue,
                    ClampMaxValue = m.clampMaxValue
                })
                .ToList();

            serializedObject.Update();
            _mappingsProp.ClearArray();
            for (int i = 0; i < sortedList.Count; i++)
            {
                ConvaiLipSyncMapImportParser.ImportedEntry sourceEntry = sortedList[i];
                int entryIndex = _mappingsProp.arraySize;
                _mappingsProp.InsertArrayElementAtIndex(entryIndex);
                SerializedProperty entry = _mappingsProp.GetArrayElementAtIndex(entryIndex);

                entry.FindPropertyRelative("sourceBlendshape").stringValue =
                    sourceEntry.SourceBlendshape ?? string.Empty;
                SetStringArray(entry.FindPropertyRelative("targetNames"), sourceEntry.TargetNames);
                entry.FindPropertyRelative("multiplier").floatValue = Mathf.Clamp(sourceEntry.Multiplier, 0f, 5f);
                entry.FindPropertyRelative("offset").floatValue = Mathf.Clamp(sourceEntry.Offset, -1f, 1f);
                entry.FindPropertyRelative("curveExponent").floatValue = Mathf.Clamp(sourceEntry.CurveExponent,
                    ConvaiLipSyncMapAsset.MinCurveExponent, ConvaiLipSyncMapAsset.MaxCurveExponent);
                entry.FindPropertyRelative("enabled").boolValue = sourceEntry.Enabled;
                entry.FindPropertyRelative("useOverrideValue").boolValue = sourceEntry.UseOverrideValue;
                entry.FindPropertyRelative("overrideValue").floatValue = Mathf.Clamp01(sourceEntry.OverrideValue);
                entry.FindPropertyRelative("ignoreGlobalModifiers").boolValue = sourceEntry.IgnoreGlobalModifiers;

                float clampMin = Mathf.Clamp01(sourceEntry.ClampMinValue);
                float clampMax = Mathf.Clamp01(sourceEntry.ClampMaxValue);
                if (clampMax < clampMin) clampMax = clampMin;

                entry.FindPropertyRelative("clampMinValue").floatValue = clampMin;
                entry.FindPropertyRelative("clampMaxValue").floatValue = clampMax;
            }

            serializedObject.ApplyModifiedProperties();

            EditorUtility.SetDirty(_mapping);
            serializedObject.Update();

            ConvaiLogger.Info("[Convai LipSync] Mappings sorted alphabetically.", LogCategory.Editor);
        }

        private void RequestAddEntry()
        {
            var expected = target;
            EditorApplication.delayCall += () =>
            {
                if (this == null || expected == null || target != expected || ConvaiAssetOwnership.IsSdkAsset(expected)) return;
                serializedObject.Update();
                AddNewEntry();
                serializedObject.ApplyModifiedProperties();
                InvalidateRefresh();
                Repaint();
            };
        }

        private void AddNewEntry()
        {
            int newIndex = _mappingsProp.arraySize;
            _mappingsProp.InsertArrayElementAtIndex(newIndex);

            SerializedProperty newEntry = _mappingsProp.GetArrayElementAtIndex(newIndex);
            newEntry.FindPropertyRelative("sourceBlendshape").stringValue = "NewBlendshape";
            newEntry.FindPropertyRelative("targetNames").ClearArray();
            newEntry.FindPropertyRelative("multiplier").floatValue = 1f;
            newEntry.FindPropertyRelative("offset").floatValue = 0f;
            newEntry.FindPropertyRelative("enabled").boolValue = true;
            SerializedProperty useOverride = newEntry.FindPropertyRelative("useOverrideValue");
            if (useOverride != null) useOverride.boolValue = false;
            SerializedProperty overrideVal = newEntry.FindPropertyRelative("overrideValue");
            if (overrideVal != null) overrideVal.floatValue = 0f;
            SerializedProperty ignoreGlobal = newEntry.FindPropertyRelative("ignoreGlobalModifiers");
            if (ignoreGlobal != null) ignoreGlobal.boolValue = false;
            SerializedProperty clampMin = newEntry.FindPropertyRelative("clampMinValue");
            if (clampMin != null) clampMin.floatValue = 0f;
            SerializedProperty clampMax = newEntry.FindPropertyRelative("clampMaxValue");
            if (clampMax != null) clampMax.floatValue = 1f;

            _scrollPosition = new Vector2(0, float.MaxValue);
        }

        #endregion
    }
}
