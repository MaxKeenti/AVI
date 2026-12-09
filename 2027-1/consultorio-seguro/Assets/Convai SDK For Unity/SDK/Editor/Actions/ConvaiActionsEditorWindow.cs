using static Convai.Editor.Actions.ConvaiActionsAuthoring;
using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Convai.Editor.UI;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     The Actions Editor window's top-level modes : the action list stays
    ///     the default spine; Scene Knowledge and Character Settings are sibling views over the same
    ///     picked character.
    /// </summary>
    internal enum ConvaiActionsEditorMode
    {
        /// <summary>The original action list + detail panes.</summary>
        Actions = 0,

        /// <summary>Known objects/characters, initial attention, scene scan, and the sent-to-Convai preview.</summary>
        SceneKnowledge = 1,

        /// <summary>Dispatcher and feedback relay settings for the picked character.</summary>
        CharacterSettings = 2,

        /// <summary>Play-mode-only live monitor: current activity, timeline, live registry, feedback log.</summary>
        Live = 3
    }

    /// <summary>
    ///     Two-pane, beginner-first authoring window for a Convai Character's actions.
    ///     The left pane lists every action as hoverable status cards; the right pane edits the
    ///     selected action's Command, Scene Behavior, and (collapsed by default) Advanced settings.
    ///     Every user-facing string lives in <see cref="ConvaiActionsEditorStrings" />; every visual
    ///     primitive lives in <see cref="ConvaiEditorTheme" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Authored data changes go through ConvaiActionsAuthoring. The window owns drawing,
    ///         selection and view invalidation; the authoring module retains each operation's Undo,
    ///         dirty marking and serialized-property behavior.
    ///     </para>
    ///     <para>
    ///         The scene's characters, the selection rule, the hero chip and the mode bar come from
    ///         <see cref="ConvaiFeatureEditorWindow{TMode,TTarget}" />. The window has no character
    ///         list: it picks its character from the hero, and its modes lay out their own panes.
    ///     </para>
    /// </remarks>
    internal sealed partial class ConvaiActionsEditorWindow
        : ConvaiFeatureEditorWindow<ConvaiActionsEditorMode, ConvaiCharacter>
    {
        /// <summary>
        ///     Height of a group heading in the action list. Close to the 34px action card on purpose:
        ///     a heading has to hold its own against the rows it heads, and a list of folded groups is
        ///     the whole window until one is opened.
        /// </summary>
        private const float GroupHeaderHeight = 30f;

        /// <summary>
        ///     Left and right inset of the action list's hand-placed group headings and separators.
        ///     Notes drawn between the groups (no matches, the category suggestion) use it too, so
        ///     their text starts on the headings' edge.
        /// </summary>
        private const float ListInset = 12f;

        /// <summary>
        ///     Parameter column headers: the panel's left padding before the Name header, and the
        ///     width of the move and remove buttons (plus the panel's right padding) after the
        ///     Connector header, so each header sits over its column.
        /// </summary>
        private const float ParameterHeaderLead = 12f;
        private const float ParameterHeaderTrail = 76f;

        /// <summary>
        ///     How many ready-made starters the empty state offers. Four teach the core journey —
        ///     move, follow, direct attention, and express — without turning onboarding into a catalog.
        /// </summary>
        private const int MaximumStarterCards = 4;

        private const float LeftPaneWidth = 286f;
        private const string SectionStateHostId = "ActionsEditorWindow";

        /// <summary>The Troubleshooter section this window opens on.</summary>
        private const string ActionsModuleId = "convai.actions";
        private const string AdvancedSectionId = "Advanced";

        /// <summary>
        ///     Focus-tracking name for this window's search field. Must be unique per field so the
        ///     placeholder hides only when this field actually holds focus.
        /// </summary>
        private const string SearchControlName = "ConvaiActionsEditor.Search";

        private const string CommandGlyph = ConvaiEditorGlyphs.Command;
        private const string SceneBehaviorGlyph = ConvaiEditorGlyphs.Run;
        private const string AdvancedGlyph = ConvaiEditorGlyphs.Contract;

        /// <summary>
        ///     Deliberately labelless wrapper for the row's enable checkbox (the action name sits
        ///     right next to it); the tooltip text stays owned by the string table.
        /// </summary>
        private static readonly GUIContent RowEnabledToggle =
            new(string.Empty, ConvaiActionsEditorStrings.ActionEnabledField.tooltip);

        // The picked character's action store and its validator diagnostics, rebuilt on refresh
        // so the blocking state, the mode bodies and the footer agree within a pass.
        private ConvaiActionConfigSource _source;
        private IReadOnlyList<ConvaiActionConfigDiagnostic> _diagnostics;

        /// <summary>The store's dirty count when it was last validated.</summary>
        private int _validatedDirtyCount;

        private string _searchFilter = string.Empty;

        private Vector2 _leftScroll;
        private Vector2 _rightScroll;

        protected override string WindowTitle => ConvaiActionsEditorStrings.WindowTabTitle.text;
        protected override GUIContent HeroSubtitle => ConvaiActionsEditorStrings.HeroSubtitle;
        protected override Vector2 WindowMinSize => new(860f, 540f);
        protected override bool HasFooter => _source != null;
        protected override string StateOwner => "ActionsEditor";
        protected override ConvaiActionsEditorMode DefaultMode => ConvaiActionsEditorMode.Actions;
        protected override string NoTargetsTitle => ConvaiActionsEditorStrings.NoCharacterStateTitle.text;
        protected override string NoTargetsBody => ConvaiActionsEditorStrings.NoCharacterStateBody.text;
        protected override ConvaiCharacterChooserKind ChooserKind => ConvaiCharacterChooserKind.HeaderPicker;
        protected override ConvaiModeBodyLayout LayoutOf(ConvaiActionsEditorMode mode) => mode switch
        {
            ConvaiActionsEditorMode.Actions => ConvaiModeBodyLayout.Panes,
            ConvaiActionsEditorMode.Live => ConvaiModeBodyLayout.FullWidth,
            _ => ConvaiModeBodyLayout.Readable
        };

        /// <summary>
        ///     Live repaints while its telemetry moves, and any mode repaints while a test run's
        ///     elapsed line is ticking.
        /// </summary>
        protected override bool IsLiveContent =>
            EditorApplication.isPlaying && Target != null &&
            (Mode == ConvaiActionsEditorMode.Live || HasActiveTestRun);

        /// <summary>
        ///     Opens the window from the Convai menu, on whichever character the window last showed.
        /// </summary>
        [MenuItem(ConvaiEditorMenu.ActionsEditor, false, ConvaiEditorMenu.ActionsEditorPriority)]
        internal static void Open() => GetConvaiWindow<ConvaiActionsEditorWindow>().Show();

        /// <summary>
        ///     Opens the window focused on the character owning <paramref name="source" /> (the shrunk
        ///     inspector's entry point). Pass <paramref name="definition" /> to deep-link straight to
        ///     one action's editing pane.
        /// </summary>
        internal static void ShowFor(ConvaiActionConfigSource source, ConvaiActionDefinition definition = null)
        {
            ConvaiCharacter character = source != null ? source.GetComponent<ConvaiCharacter>() : null;
            if (definition != null)
            {
                // A deep link targets one action's detail pane, which only the Actions mode shows.
                ConvaiActionsEditorWindow linked =
                    OpenFor<ConvaiActionsEditorWindow>(character, ConvaiActionsEditorMode.Actions);
                linked._selection.Single = definition;
                return;
            }

            ConvaiActionsEditorWindow window = GetConvaiWindow<ConvaiActionsEditorWindow>();
            if (character != null)
                window.SetTarget(character);
            window.Show();
            window.Focus();
        }

        protected override void OnEnable()
        {
            base.OnEnable();

            // Also the after-assembly-reload hook, which is the only chance the Scene Knowledge pane
            // gets to throw away caches that did not survive the reload intact.
            ResetSceneKnowledgeDerivedState();

            LoadProductivitySessionState();
            LoadGroupingState();

            Undo.undoRedoPerformed += HandleUndoRedoPerformed;
            EditorApplication.hierarchyChanged += MarkSettingsBindingsStale;
            EditorApplication.hierarchyChanged += MarkSceneScanStale;
            ConvaiActionsSessionCollector.AddConsumer(this);
            ConvaiActionsSessionCollector.Changed += HandleCollectorChanged;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Undo.undoRedoPerformed -= HandleUndoRedoPerformed;
            EditorApplication.hierarchyChanged -= MarkSettingsBindingsStale;
            EditorApplication.hierarchyChanged -= MarkSceneScanStale;
            ConvaiActionsSessionCollector.Changed -= HandleCollectorChanged;
            ConvaiActionsSessionCollector.RemoveConsumer(this);
            DisposeCharacterSettingsBindings();
            UnsubscribeLiveRuntimeDiagnostics();
        }

        /// <summary>
        ///     Live shows Not Running outside Play Mode unless a recording is available for Session Review.
        /// </summary>
        protected override bool IsLiveMode(ConvaiActionsEditorMode mode) =>
            mode == ConvaiActionsEditorMode.Live && ConvaiActionsSessionCollector.Log.Batches.Count == 0;
        protected override string OfflineMessage =>
            "Enter Play Mode to watch this character perform its actions. The session stays here for review after Play Mode ends.";

        /// <summary>
        ///     Undo/redo can rewrite the scene-knowledge lists behind the caches this window keeps
        ///     (the sent-to-Convai preview and scan-row classifications), so both are refreshed.
        /// </summary>
        private void HandleUndoRedoPerformed()
        {
            MarkSceneKnowledgeCachesStale();
            Repaint();
        }

        /// <summary>An action picked on one character means nothing on another.</summary>
        protected override void OnTargetChanged()
        {
            _selection.Single = null;
            GUIUtility.keyboardControl = 0;
        }

        /// <summary>
        ///     The hero chip. It counts the same things the Troubleshooter it points to counts — it
        ///     used to summarize the validator alone, so a chip that said "1 to fix" opened a window
        ///     headed "5 To Fix", which reads as one of them being broken. Only the picked character's
        ///     chip is ever shown (there is no character list), so no other character's scene is swept.
        /// </summary>
        protected override ConvaiEditorChip StatusOf(ConvaiCharacter character)
        {
            bool configured = character.GetActionConfigSource() != null;
            if (!configured || character != Target)
                return ConvaiSetupStatus.Chip(configured, ConvaiModuleFindingSeverity.Ok);

            ConvaiActionSetupReport report = ConvaiActionSetupReport.Cached(character);
            ConvaiModuleFindingSeverity worst = report.ErrorCount > 0 ? ConvaiModuleFindingSeverity.Error
                : report.WarningCount > 0 ? ConvaiModuleFindingSeverity.Warning
                : ConvaiModuleFindingSeverity.Ok;
            return ConvaiSetupStatus.Chip(true, worst);
        }

        /// <summary>
        ///     The action store and its diagnostics refresh with the base's targets: on its interval,
        ///     and on the next pass after an edit in the mode area, an undo or a hierarchy change.
        /// </summary>
        protected override void RefreshTarget()
        {
            _source = Target != null ? Target.GetActionConfigSource() : null;
            _diagnostics = _source != null ? ConvaiActionSetupReport.ValidateCached(_source) : null;
            _validatedDirtyCount = _source != null ? EditorUtility.GetDirtyCount(_source) : 0;
        }

        protected override void RefreshIfDue()
        {
            // An edit the mode area did not see (a confirmed dialog, the footer, a deferred add)
            // still moves the store's dirty count, and must show in its row on the next pass.
            if (_source != null && EditorUtility.GetDirtyCount(_source) != _validatedDirtyCount)
                InvalidateTargets();

            base.RefreshIfDue();

            if (EditorApplication.isPlaying && Mode == ConvaiActionsEditorMode.Live &&
                _registryTimer.ShouldRefresh(_liveRegistryPrimed, RegistrySnapshotIntervalSeconds))
                RebuildLiveRegistry();
        }

        /// <summary>
        ///     Without a character, or before the character has a place to keep actions, there is
        ///     nothing for any mode to show: the state replaces the mode bar and the body.
        /// </summary>
        protected override bool DrawBlockingState()
        {
            if (Target == null)
            {
                DrawNoTargetState();
                return true;
            }

            if (_source != null)
                return false;

            Theme.WindowEmptyState(
                ConvaiActionsEditorStrings.EnableActionsTitle.text,
                ConvaiActionsEditorStrings.EnableActionsBody.text,
                ConvaiActionsEditorStrings.EnableActionsButton,
                EnableActions);
            return true;
        }

        private bool _addDispatcherRequested;
        private System.Action _requestAddDispatcher;

        protected override void AfterPass()
        {
            base.AfterPass();
            if (!_addDispatcherRequested) return;
            _addDispatcherRequested = false;
            if (!EditorApplication.isPlaying && Target != null &&
                Target.GetComponent<ConvaiActionDispatcher>() == null)
                AddDispatcherComponent();
        }

        protected override void DrawModeBody()
        {
            if (EditorApplication.isPlaying)
                EnsureCollectorSubject();

            if (EditorApplication.isPlaying &&
                Mode is ConvaiActionsEditorMode.SceneKnowledge or ConvaiActionsEditorMode.CharacterSettings)
                Theme.WarningBox(ConvaiActionsEditorStrings.PlayModeEditingTitle,
                    ConvaiActionsEditorStrings.PlayModeEditingHint.text);

            switch (Mode)
            {
                case ConvaiActionsEditorMode.SceneKnowledge:
                    DrawSceneKnowledgeMode(_source);
                    break;

                case ConvaiActionsEditorMode.CharacterSettings:
                    DrawCharacterSettingsMode(_source);
                    break;

                case ConvaiActionsEditorMode.Live:
                    DrawLiveMode();
                    break;

                default:
                    DrawActionsMode(_source, _diagnostics);
                    break;
            }
        }

        /// <summary>The original action-list mode, unchanged: toolbar, empty-state hero, or the two panes.</summary>
        private void DrawActionsMode(ConvaiActionConfigSource source, IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics)
        {
            DrawToolbarRow(source);

            if (!ConvaiActionsEditorModel.HasAuthoredContent(source))
            {
                DrawEmptyState(source);
            }
            else
            {
                ApplyAutomaticGroupAxis(source);

                // Built once along the Source axis — row status, filtering and authored indices are
                // decided there — then rearranged for display. Everything downstream (selection,
                // bulk operations, category commands) reads the arranged list, so what the user sees
                // and what an edit acts on are the same order.
                List<ConvaiActionGroup> groups = BuildDisplayGroups(
                    ConvaiActionsEditorModel.BuildGroups(source, diagnostics, _searchFilter, _listFilter));
                _lastGroups = groups;
                RestoreOrPruneMultiSelection(source);
                HandleListKeyboard(groups);
                ConvaiActionRow? selectedRow = ResolveSelectedRow(groups);

                using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                {
                    DrawLeftPane(source, groups);
                    DrawVerticalDivider();
                    if (HasMultiSelection)
                        DrawMultiSelectionPane(source);
                    else
                        DrawRightPane(source, selectedRow, groups, diagnostics);
                }
            }
        }

        #region Mode switcher

        /// <summary>
        ///     Tab labels in <see cref="ConvaiActionsEditorMode" /> order, so the index the mode bar
        ///     returns is the mode itself. Two sets because the fourth tab
        ///     changes its label after a session — see <see cref="ModeTabs" />.
        /// </summary>

        private static readonly GUIContent[] ModeTabsPlaying =
        {
            ConvaiActionsEditorStrings.ModeActions,
            ConvaiActionsEditorStrings.ModeSceneKnowledge,
            ConvaiActionsEditorStrings.ModeCharacterSettings,
            ConvaiActionsEditorStrings.ModeLive
        };

        private static readonly GUIContent[] ModeTabsSessionReview =
        {
            ConvaiActionsEditorStrings.ModeActions,
            ConvaiActionsEditorStrings.ModeSceneKnowledge,
            ConvaiActionsEditorStrings.ModeCharacterSettings,
            ConvaiActionsEditorStrings.ModeSessionReview
        };

        /// <summary>
        ///     Live is always visible. A retained recording changes its label to Session Review outside Play Mode.
        /// </summary>
        protected override GUIContent[] ModeTabs =>
            EditorApplication.isPlaying ? ModeTabsPlaying
            : ConvaiActionsSessionCollector.Log.Batches.Count > 0 ? ModeTabsSessionReview
            : ModeTabsPlaying;

        protected override void OnModeChanged(ConvaiActionsEditorMode mode)
        {
            // Definitions edited in Actions mode change what the connect-time preview shows,
            // so entering Scene Knowledge always re-renders it from current data.
            if (mode == ConvaiActionsEditorMode.SceneKnowledge)
                MarkSceneKnowledgeCachesStale();
        }

        #endregion

        #region Hero header

        /// <summary>
        ///     This window's band carries a character picker on a second row, which the shared hero
        ///     does not draw itself: the frame asks for the extra row and the picker is placed into
        ///     the band rect it gets back. The chip on the opening line is the frame's.
        /// </summary>
        /// <summary>
        ///     Opens the Convai Troubleshooter on Actions, for the character this window shows. The
        ///     Hierarchy selection is the fallback only when the window has no character.
        /// </summary>
        private void OpenTroubleshooter() =>
            ConvaiTroubleshooterWindow.ShowFor(
                ResolveOpeningSubject(Target, Selection.activeGameObject), ActionsModuleId);

        /// <summary>
        ///     Which object the Troubleshooter opens on: the character this window picked wins over
        ///     an unrelated Hierarchy selection. Pure, so the precedence is tested without a window.
        /// </summary>
        internal static GameObject ResolveOpeningSubject(
            ConvaiCharacter explicitCharacter, GameObject hierarchySelection) =>
            explicitCharacter != null ? explicitCharacter.gameObject : hierarchySelection;

        #endregion

        #region Toolbar row

        private void DrawToolbarRow(ConvaiActionConfigSource source)
        {
            Rect row = GUILayoutUtility.GetRect(0f, 44f, GUILayout.ExpandWidth(true));
            row.xMin += 16f;
            row.xMax -= 16f;
            float y = Theme.CenteredSlice(row, 26f).y;

            const float addWidth = 132f;
            const float overflowWidth = 28f;
            GUIContent filterChoice = FilterChoiceContent(_listFilter);
            float filterWidth = Theme.MenuButtonWidth(filterChoice);
            GUIContent groupChoice = GroupChoiceContent(_groupAxis);
            float groupWidth = Theme.MenuButtonWidth(groupChoice);
            var searchRect = new Rect(row.x, y,
                Mathf.Min(280f, row.width - addWidth - overflowWidth - filterWidth - groupWidth - 40f), 26f);
            _searchFilter = Theme.SearchField(
                searchRect,
                _searchFilter,
                ConvaiActionsEditorStrings.SearchPlaceholder,
                ConvaiActionsEditorStrings.SearchFieldHelp,
                ConvaiActionsEditorStrings.ClearSearchButton,
                SearchControlName);

            var filterRect = new Rect(searchRect.xMax + 8f, y, filterWidth, 26f);
            if (Theme.MenuButton(filterRect, filterChoice))
                ShowListFilterMenu();

            // Next to the scope filter, because the two answer the neighbouring questions "what is
            // shown?" and "how is it arranged?" — and both are the same kind of control.
            var groupRect = new Rect(filterRect.xMax + 8f, y, groupWidth, 26f);
            if (Theme.MenuButton(groupRect, groupChoice))
                ShowGroupByMenu();

            var addRect = new Rect(row.xMax - addWidth, y, addWidth, 26f);
            if (Theme.PrimaryMenuButton(addRect, ConvaiActionsEditorStrings.AddActionButton))
                ShowAddActionMenu(source);

            var overflowRect = new Rect(addRect.x - overflowWidth - 8f, y, overflowWidth, 26f);
            if (Theme.IconButton(overflowRect, ConvaiActionsEditorStrings.ToolbarOverflowButton))
                ShowToolbarOverflowMenu(source);
        }

        #endregion

        #region Left pane

        private void DrawLeftPane(ConvaiActionConfigSource source, List<ConvaiActionGroup> groups)
        {
            Rect paneRect = EditorGUILayout.BeginVertical(GUILayout.Width(LeftPaneWidth), GUILayout.ExpandHeight(true));
            Theme.Fill(paneRect, Theme.PaneBg);

            _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll, GUILayout.ExpandHeight(true));
            GUILayout.Space(Theme.SpaceS);

            if (ShouldOfferCategorySuggestion(source, groups))
            {
                DrawCategorySuggestionBanner(source, groups);
                GUILayout.Space(Theme.SpaceXS);
            }

            int visibleRows = 0;
            bool drewGroup = false;
            for (int g = 0; g < groups.Count; g++)
            {
                ConvaiActionGroup group = groups[g];

                // While narrowing (search text or scope filter), a group with no surviving rows is
                // noise — hide its header too. Unnarrowed, an empty group still draws: "This
                // Character 0" tells you where inline actions go, and an empty set's header is the
                // only way to reach or remove it.
                if (group.Rows.Count == 0 && HasActiveListNarrowing)
                    continue;

                // A rule between groups, never above the first one: with every group folded the pane
                // is nothing but headings, and headings with no separation read as one list of rows.
                if (drewGroup)
                    DrawGroupSeparator();

                drewGroup = true;
                DrawGroupHeader(source, group);

                if (IsGroupCollapsed(group.Key))
                    continue;

                for (int r = 0; r < group.Rows.Count; r++)
                {
                    DrawActionCard(source, group.Rows[r]);
                    visibleRows++;
                }

                GUILayout.Space(Theme.SpaceM);
            }

            if (visibleRows == 0 && HasActiveListNarrowing)
            {
                Theme.EmptyState(ConvaiEditorGlyphs.Discovery, ConvaiActionsEditorStrings.NoMatchingActionsTitle,
                    (!string.IsNullOrWhiteSpace(_searchFilter)
                        ? ConvaiActionsEditorStrings.NoSearchResults
                        : ConvaiActionsEditorStrings.NoFilterResults).text);
            }

            DrawListDeselectZone();

            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        /// <summary>
        ///     The empty space under the last card, claimed so a click there means what it looks like
        ///     it means: nothing selected, back to the overview. Without it the blank area silently
        ///     swallowed clicks and the pane kept showing whichever action was last opened.
        /// </summary>
        private void DrawListDeselectZone()
        {
            Rect empty = GUILayoutUtility.GetRect(
                0f, 0f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

            Event current = Event.current;
            if (current.type != EventType.MouseDown || current.button != 0 || !empty.Contains(current.mousePosition))
                return;

            ClearMultiSelection();
            _selection.Select(null);
            GUIUtility.keyboardControl = 0;
            current.Use();
            Repaint();
        }

        private void DrawGroupHeader(ConvaiActionConfigSource source, ConvaiActionGroup group)
        {
            Rect row = GUILayoutUtility.GetRect(0f, GroupHeaderHeight, GUILayout.ExpandWidth(true));
            row.xMin += ListInset;
            row.xMax -= ListInset;

            GUIContent countPill = ConvaiActionsEditorStrings.BuildCountPill(group.Rows.Count);
            float pillWidth = Theme.PillWidth(countPill);

            // Category/status/behavior groups are computed: their header collapses, reports health,
            // and (for a category) offers the commands that act on the whole group.
            if (group.Kind != ConvaiActionGroupKind.ThisCharacter)
            {
                DrawComputedGroupHeader(source, group, row, countPill, pillWidth);
                return;
            }

            GUI.Label(new Rect(row.x, row.y, row.width - pillWidth - 4f, row.height),
                ConvaiActionsEditorStrings.ThisCharacterGroup, Theme.ListGroupHeader);
            Theme.Pill(
                PillSlot(
                    row,
                    row.x + ConvaiEditorTextMetrics.Width(
                        Theme.ListGroupHeader, ConvaiActionsEditorStrings.ThisCharacterGroup) + 8f,
                    pillWidth),
                countPill, Theme.TextMuted);
        }

        /// <summary>The hairline that separates one group of the action list from the previous one.</summary>
        private static void DrawGroupSeparator()
        {
            Rect rule = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            rule.xMin += ListInset;
            rule.xMax -= ListInset;
            Theme.DividerLine(rule, Theme.Divider);
        }

        /// <summary>A fixed-size affordance inside a header row, centred on the row's own height.</summary>
        private static Rect CenteredSlot(Rect row, float x, float width, float height) =>
            new(x, row.y + ((row.height - height) * 0.5f), width, height);

        /// <summary>The 16px pill slot inside a header row, centred the same way.</summary>
        private static Rect PillSlot(Rect row, float x, float width) =>
            CenteredSlot(row, x, width, 16f);

        /// <summary>
        ///     Header for a computed group — one category, one status bucket, one behavior family.
        ///     Collapses, reports the group's worst status so a folded group still
        ///     admits what is wrong inside it, and (categories only) opens the commands that act on
        ///     every action in it.
        /// </summary>
        private void DrawComputedGroupHeader(
            ConvaiActionConfigSource source, ConvaiActionGroup group, Rect row, GUIContent countPill, float pillWidth)
        {
            bool expanded = !IsGroupCollapsed(group.Key);
            bool isCategory = group.Kind == ConvaiActionGroupKind.Category;

            HandleHeaderDropTarget(source, group, row);

            Rect chevronRect = CenteredSlot(row, row.x, 16f, 16f);
            GUI.Label(
                chevronRect,
                expanded ? Glyphs.Affordance.DisclosureOpen : Glyphs.Affordance.DisclosureClosed,
                Theme.MicroLabel);

            // Reserve: the count pill, the attention pill when there is one, and the category menu.
            GUIContent attentionPill = group.UnhealthyCount > 0
                ? ConvaiActionsEditorStrings.BuildGroupAttentionPill(group.UnhealthyCount)
                : null;
            float attentionWidth = attentionPill == null ? 0f : Theme.PillWidth(attentionPill) + 6f;
            float menuReserve = isCategory ? 22f : 0f;

            GUIContent title = isCategory && group.CategoryName.Length > 0
                ? ConvaiActionsEditorStrings.BuildCategoryGroupLabel(group.Title)
                : GroupTitleContent(group);

            // A category header used to carry a colour derived from its own name. It meant nothing —
            // and it said it in the list's one loaded dialect, the coloured dot, which on every row
            // below means ready/needs attention/broken. Two meanings for one mark leaves neither
            // trustworthy, so the heading is typographic and colour in this pane stays status only.
            float titleX = chevronRect.xMax;

            float titleWidth = Mathf.Max(24f, Mathf.Min(
                ConvaiEditorTextMetrics.Width(Theme.ListGroupHeader, title) + 4f,
                row.xMax - titleX - pillWidth - attentionWidth - menuReserve - 8f));
            var titleRect = new Rect(titleX, row.y, titleWidth, row.height);

            var hitRect = new Rect(row.x, row.y, titleRect.xMax - row.x, row.height);
            EditorGUIUtility.AddCursorRect(hitRect, MouseCursor.Link);

            // Both buttons are drawn every pass — short-circuiting the second one on the frame the
            // first is clicked would change the control count mid-pass.
            bool titleClicked = GUI.Button(titleRect, title, Theme.ListGroupHeader);
            bool chevronClicked = GUI.Button(chevronRect, GUIContent.none, Theme.InvisibleButton);
            if (titleClicked || chevronClicked)
                SetGroupCollapsed(group.Key, expanded);

            Theme.Pill(PillSlot(row, titleRect.xMax + 4f, pillWidth), countPill, Theme.TextMuted);

            if (attentionPill != null)
            {
                Color tint = group.WorstStatus == ConvaiActionRowStatus.Broken ? Theme.StatusError : Theme.StatusWarn;
                Rect attentionRect = PillSlot(row, titleRect.xMax + 8f + pillWidth, attentionWidth - 6f);
                Theme.Pill(attentionRect, attentionPill, tint, true);
            }

            if (!isCategory)
                return;

            Rect menuRect = CenteredSlot(row, row.xMax - 20f, 18f, 18f);
            if (Theme.IconButton(menuRect, ConvaiActionsEditorStrings.ToolbarOverflowButton))
                ShowCategoryHeaderMenu(source, group);

            if (Event.current.type == EventType.ContextClick && row.Contains(Event.current.mousePosition))
            {
                ShowCategoryHeaderMenu(source, group);
                Event.current.Use();
            }
        }

        /// <summary>
        ///     Cached header content for computed groups whose titles come from the model rather than
        ///     the string table (status buckets, behavior families, the uncategorized pile).
        /// </summary>
        private GUIContent GroupTitleContent(ConvaiActionGroup group)
        {
            if (group.Kind == ConvaiActionGroupKind.Category && group.CategoryName.Length == 0)
                return ConvaiActionsEditorStrings.CategoryUncategorizedHeader;

            // Keyed by the group's identity, not by its title: a header is drawn on every repaint, and
            // a one-slot cache would allocate a fresh GUIContent per group per pass.
            if (!_groupTitleContents.TryGetValue(group.Key, out GUIContent content))
            {
                content = new GUIContent(group.Title, GroupTitleTooltip(group.Kind));
                _groupTitleContents[group.Key] = content;
            }

            return content;
        }

        private static string GroupTitleTooltip(ConvaiActionGroupKind kind) =>
            kind == ConvaiActionGroupKind.Behavior
                ? ConvaiActionsEditorStrings.GroupMenuBehavior.tooltip
                : ConvaiActionsEditorStrings.GroupMenuStatus.tooltip;

        private void DrawActionCard(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            Rect slot = GUILayoutUtility.GetRect(0f, 38f, GUILayout.ExpandWidth(true));
            var card = new Rect(slot.x + 10f, slot.y, slot.width - 20f, 34f);

            // Right-click anywhere on the card opens the row operations menu
            // (duplicate/copy/paste/delete).
            if (Event.current.type == EventType.ContextClick && card.Contains(Event.current.mousePosition))
            {
                ShowRowOperationsMenu(source, row);
                Event.current.Use();
            }

            HandleRowDragSource(row, card);
            HandleRowDropTarget(source, row, card);

            bool selected = IsRowSelected(row.Definition);
            bool hover = card.Contains(Event.current.mousePosition);

            Theme.FillRounded(card, selected ? Theme.CardBgSelected : hover ? Theme.CardBgHover : Theme.CardBg, 6f);
            Theme.StrokeRounded(card,
                selected ? Theme.Fade(Theme.Accent, 0.85f) : Theme.CardBorder, 6f);

            // Availability checkbox first: unticked actions are withheld from the Convai
            // Character entirely, so the state deserves row-level visibility and a one-click flip.
            bool rowEnabled = row.Definition == null || row.Definition.Enabled;
            var enabledRect = new Rect(card.x + 7f, card.y + ((card.height - 16f) * 0.5f), 16f, 16f);
            bool newRowEnabled = GUI.Toggle(enabledRect, rowEnabled, RowEnabledToggle);
            if (newRowEnabled != rowEnabled && row.Definition != null)
            {
                SetActionEnabled(source, row.Definition, newRowEnabled);
                rowEnabled = newRowEnabled;
            }

            Color previousGuiColor = GUI.color;
            if (!rowEnabled)
                GUI.color = Theme.Fade(previousGuiColor, previousGuiColor.a * 0.45f);

            Color statusColor = StatusColor(row.Status);
            Theme.StatusDot(new Vector2(card.x + 36f, card.y + (card.height * 0.5f)), statusColor, selected || hover);
            GUI.Label(new Rect(card.x + 26f, card.y + 7f, 20f, 20f), StatusDotContent(row.Status), Theme.InvisibleButton);

            bool showRowButtons = hover || selected;
            float buttonsWidth = showRowButtons ? 66f : 0f;
            var nameRect = new Rect(card.x + 50f, card.y, card.width - 54f - buttonsWidth, card.height);
            EditorGUIUtility.AddCursorRect(card, MouseCursor.Link);
            if (GUI.Button(nameRect, ConvaiActionsEditorStrings.BuildActionRowLabel(row.DisplayName),
                    selected ? Theme.CardNameSelected : Theme.CardName))
                HandleRowClick(row);

            GUI.color = previousGuiColor;

            if (!showRowButtons)
                return;

            int ownerCount = source.Definitions.Count;
            float buttonY = card.y + ((card.height - 18f) * 0.5f);

            using (new EditorGUI.DisabledScope(row.OwnerIndex <= 0))
            {
                if (Theme.IconButton(new Rect(card.xMax - 66f, buttonY, 18f, 18f), ConvaiActionsEditorStrings.MoveActionUpButton))
                    MoveAction(source, row, -1);
            }

            using (new EditorGUI.DisabledScope(row.OwnerIndex >= ownerCount - 1))
            {
                if (Theme.IconButton(new Rect(card.xMax - 46f, buttonY, 18f, 18f), ConvaiActionsEditorStrings.MoveActionDownButton))
                    MoveAction(source, row, 1);
            }

            if (Theme.IconButton(new Rect(card.xMax - 24f, buttonY, 18f, 18f), ConvaiActionsEditorStrings.RemoveActionButton))
                RemoveAction(source, row);
        }

        private static void DrawVerticalDivider()
        {
            Rect divider = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
            Theme.Fill(divider, Theme.Divider);
        }

        private static Color StatusColor(ConvaiActionRowStatus status) => status switch
        {
            ConvaiActionRowStatus.Ready => Theme.StatusReady,
            ConvaiActionRowStatus.NeedsAttention => Theme.StatusWarn,
            _ => Theme.StatusError
        };

        private static GUIContent StatusDotContent(ConvaiActionRowStatus status) => status switch
        {
            ConvaiActionRowStatus.Ready => ConvaiActionsEditorStrings.StatusDotReady,
            ConvaiActionRowStatus.NeedsAttention => ConvaiActionsEditorStrings.StatusDotNeedsAttention,
            _ => ConvaiActionsEditorStrings.StatusDotBroken
        };

        private ConvaiActionRow? ResolveSelectedRow(List<ConvaiActionGroup> groups)
        {
            if (_selection.Single != null)
            {
                for (int g = 0; g < groups.Count; g++)
                {
                    List<ConvaiActionRow> rows = groups[g].Rows;
                    for (int r = 0; r < rows.Count; r++)
                    {
                        if (ReferenceEquals(rows[r].Definition, _selection.Single))
                            return rows[r];
                    }
                }
            }

            // No fallback to "the first row": opening the window, or clicking the empty space under
            // the list, means nothing is selected, and the right pane says so with the overview.
            // Auto-selecting made every fresh open look like the author had picked that action.
            _selection.Single = null;
            return null;
        }

        /// <summary>Up/Down arrow selection across the visible (non-collapsed, filtered) rows when no field has focus.</summary>
        private void HandleListKeyboard(List<ConvaiActionGroup> groups)
        {
            Event current = Event.current;
            if (current.type != EventType.KeyDown || GUIUtility.keyboardControl != 0)
                return;

            int direction = current.keyCode switch
            {
                KeyCode.DownArrow => 1,
                KeyCode.UpArrow => -1,
                _ => 0
            };
            if (direction == 0)
                return;

            var visible = new List<ConvaiActionRow>();
            for (int g = 0; g < groups.Count; g++)
            {
                if (IsGroupCollapsed(groups[g].Key))
                    continue;

                visible.AddRange(groups[g].Rows);
            }

            if (visible.Count == 0)
                return;

            int index = -1;
            for (int i = 0; i < visible.Count; i++)
            {
                if (ReferenceEquals(visible[i].Definition, _selection.Single))
                {
                    index = i;
                    break;
                }
            }

            int next = Mathf.Clamp(index + direction, 0, visible.Count - 1);
            ClearMultiSelection();
            _selection.Select(visible[next].Definition);
            current.Use();
            Repaint();
        }

        #endregion

        #region Right pane

        /// <summary>
        ///     Every static field label the right pane lines up in its label column, so the column can
        ///     be sized to the widest of them.
        /// </summary>
        private static readonly GUIContent[] RightPaneFieldLabels =
        {
            ConvaiActionsEditorStrings.NameField,
            ConvaiActionsEditorStrings.DescriptionField,
            ConvaiActionsEditorStrings.ValidTargetsField,
            ConvaiActionsEditorStrings.AnswerDeliveryField,
            ConvaiActionsEditorStrings.ActionEnabledField,
            ConvaiActionsEditorStrings.BehaviorObjectFieldFallback,
            ConvaiActionsEditorStrings.DryRunPhraseField,
            ConvaiActionsEditorStrings.TestRunTargetField,
            ConvaiActionsEditorStrings.ParameterDescriptionField,
            ConvaiActionsEditorStrings.TimeoutField,
            ConvaiActionsEditorStrings.FailurePolicyField,
            ConvaiActionsEditorStrings.SpeechGateField,
            ConvaiActionsEditorStrings.SpeechGateDelayField
        };

        /// <summary>
        ///     The right pane's label column: its longest field label plus the label's own padding and
        ///     a gap, never narrower than the compact 120 the pane was laid out for. A fixed 120 cut
        ///     "Behavior Component" and the speech-wait labels off mid-word.
        /// </summary>
        private static float RightPaneLabelWidth()
        {
            float widest = 0f;
            for (int i = 0; i < RightPaneFieldLabels.Length; i++)
                widest = Mathf.Max(widest, ConvaiEditorTextMetrics.Width(EditorStyles.label, RightPaneFieldLabels[i]));
            return Mathf.Max(120f, Mathf.Ceil(widest) + 8f);
        }

        private void DrawRightPane(
            ConvaiActionConfigSource source,
            ConvaiActionRow? selectedRowNullable,
            List<ConvaiActionGroup> groups,
            IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                _rightScroll = EditorGUILayout.BeginScrollView(_rightScroll, GUILayout.ExpandHeight(true));
                using (new EditorGUILayout.VerticalScope(Theme.PaneContent))
                {
                    float previousLabelWidth = EditorGUIUtility.labelWidth;
                    EditorGUIUtility.labelWidth = RightPaneLabelWidth();

                    if (selectedRowNullable == null)
                    {
                        DrawOverviewPane(source, groups);
                    }
                    else
                    {
                        ConvaiActionRow row = selectedRowNullable.Value;
                        DrawSelectedHeader(source, row);
                        DrawDetailHistoryStrip(row);
                        DrawCommandCard(source, row);
                        DrawSceneBehaviorCard(source, row);
                        DrawTestRunCard(source, row);
                        DrawAdvancedCard(source, row);
                    }

                    EditorGUIUtility.labelWidth = previousLabelWidth;
                }

                EditorGUILayout.EndScrollView();
            }
        }

        /// <summary>
        ///     What the right pane shows when no action is selected — which is now the state the
        ///     window opens in. Rather than an instruction to go click something, it answers the
        ///     question an author actually has on arrival: what can this character already do, how
        ///     much of it works, and where do I go from here.
        /// </summary>
        private void DrawOverviewPane(ConvaiActionConfigSource source, List<ConvaiActionGroup> groups)
        {
            int total = 0;
            int ready = 0;
            for (int g = 0; g < groups.Count; g++)
            {
                List<ConvaiActionRow> rows = groups[g].Rows;
                total += rows.Count;
                for (int r = 0; r < rows.Count; r++)
                {
                    if (rows[r].Status == ConvaiActionRowStatus.Ready)
                        ready++;
                }
            }

            int needsWork = total - ready;

            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Identity,
                    ConvaiActionsEditorStrings.BuildOverviewTitle(Target != null ? Target.name : string.Empty)))
            {
                // First in the pane, so it is read without scrolling: below the cards it fell under
                // the footer at the default window height.
                Theme.WrappedLabel(ConvaiActionsEditorStrings.RightPaneNoSelection, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceS);

                using (new EditorGUILayout.HorizontalScope())
                {
                    Theme.StatTile(ConvaiActionsEditorStrings.OverviewTileActions, total.ToString());
                    GUILayout.Space(Theme.SpaceS);
                    Theme.StatTile(ConvaiActionsEditorStrings.OverviewTileReady, ready.ToString(),
                        ready > 0 ? Theme.StatusReady : (Color?)null);
                    GUILayout.Space(Theme.SpaceS);
                    Theme.StatTile(ConvaiActionsEditorStrings.OverviewTileNeedsWork, needsWork.ToString(),
                        needsWork > 0 ? Theme.StatusWarn : (Color?)null);
                }
            }

            // The breakdown mirrors whatever axis the list is grouped by, so the summary and the
            // list on the left never tell two different stories about the same actions.
            if (total > 0)
            {
                using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Section, ConvaiActionsEditorStrings.OverviewBreakdownTitle))
                {
                    for (int g = 0; g < groups.Count; g++)
                    {
                        ConvaiActionGroup group = groups[g];
                        if (group.Rows.Count == 0)
                            continue;

                        Theme.KeyValueRow(
                            ConvaiActionsEditorStrings.BuildOverviewGroupLabel(group.Title),
                            ConvaiActionsEditorStrings.BuildOverviewGroupCount(group.Rows.Count),
                            group.UnhealthyCount > 0 ? StatusColor(group.WorstStatus) : (Color?)null);
                    }
                }
            }

            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Blink, ConvaiActionsEditorStrings.OverviewNextStepsTitle))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (Theme.GhostButtonLayout(ConvaiActionsEditorStrings.OverviewAddActionButton, 24f))
                        ShowAddActionMenu(source);

                    GUILayout.Space(Theme.SpaceS);
                    if (Theme.GhostButtonLayout(ConvaiActionsEditorStrings.OverviewSceneKnowledgeButton, 24f))
                        RequestMode(ConvaiActionsEditorMode.SceneKnowledge);

                    GUILayout.Space(Theme.SpaceS);
                    if (Theme.GhostButtonLayout(ConvaiActionsEditorStrings.OverviewTroubleshooterButton, 24f))
                        OpenTroubleshooter();
                }
            }
        }

        private void DrawSelectedHeader(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(row.DisplayName, Theme.SelectedTitle, GUILayout.Height(24f));
                GUILayout.FlexibleSpace();

                // Same operations menu the list row's right-click opens, surfaced as a visible
                // affordance so the feature is discoverable without knowing about context clicks.
                Rect overflowRect = GUILayoutUtility.GetRect(26f, 22f, GUILayout.Width(26f), GUILayout.Height(22f));
                if (Theme.IconButton(overflowRect, ConvaiActionsEditorStrings.RowOverflowButton))
                    ShowRowOperationsMenu(source, row);
            }

            GUILayout.Space(Theme.SpaceXS);
            using (new EditorGUILayout.HorizontalScope())
            {
                ConvaiEditorChip chip = ConvaiActionsEditorStrings.RowStatusChip(row.Status);
                float chipWidth = Theme.PillWidth(chip.Content);
                Rect chipRect = GUILayoutUtility.GetRect(chipWidth, 18f, GUILayout.Width(chipWidth), GUILayout.Height(18f));
                Theme.Pill(chipRect, chip.Content, chip.Tint);

                GUILayout.FlexibleSpace();
            }

            GUILayout.Space(Theme.SpaceL);
        }

        private void DrawCommandCard(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            ConvaiActionDefinition definition = row.Definition;
            using (ConvaiEditorSections.Fixed(CommandGlyph, ConvaiActionsEditorStrings.CommandBoxTitle))
            {
                UnityEngine.Object owner = source;

                EditorGUI.BeginChangeCheck();
                string newName = EditorGUILayout.TextField(ConvaiActionsEditorStrings.NameField, definition.ActionName);
                if (EditorGUI.EndChangeCheck())
                {
                    RenameAction(owner, definition, newName);
                }

                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUI.BeginChangeCheck();
                // Prose, not a name: a description worth writing runs past one line, and a single-line
                // field hides everything but the fragment under the caret. Grows to fit what is written.
                string newDescription = Theme.ProseField(
                    ConvaiActionsEditorStrings.DescriptionField,
                    definition.Description,
                    "Action.Description:inline:" + row.OwnerIndex,
                    ConvaiActionsEditorStrings.DescriptionPlaceholder);
                if (EditorGUI.EndChangeCheck())
                {
                    SetActionDescription(owner, definition, newDescription);
                }

                EditorGUILayout.Space(Theme.SpaceXXS);
                DrawTargetRequirementRow(source, definition, owner);

                EditorGUILayout.Space(Theme.SpaceXXS);
                DrawAnswerDeliveryRow(source, definition, owner);

                EditorGUILayout.Space(Theme.SpaceXXS);
                EditorGUI.BeginChangeCheck();
                bool newEnabled = EditorGUILayout.Toggle(ConvaiActionsEditorStrings.ActionEnabledField, definition.Enabled);
                if (EditorGUI.EndChangeCheck())
                {
                    SetActionEnabled(owner, definition, newEnabled);
                }

                EditorGUILayout.Space(Theme.SpaceL);
                GUILayout.Label(ConvaiActionsEditorStrings.CommandPreviewLabel, Theme.MicroLabel);
                GUILayout.Space(Theme.SpaceXXS);
                using (Theme.PanelScope(null, bottomSpace: 0f, accentBarWidth: 3f))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(Theme.SpaceS);
                        string rendered = definition.ToActionConfigString();
                        GUILayout.Label(ConvaiActionsEditorStrings.BuildCommandPreviewValue(rendered), Theme.PreviewQuote);
                    }
                }
            }
        }

        /// <summary>
        ///     The target is part of the spoken command contract, so it lives beside Name and
        ///     Description rather than behind Advanced. When the character has nothing of the
        ///     accepted kind, the same row explains the impact and starts the exact setup task.
        /// </summary>
        private void DrawTargetRequirementRow(
            ConvaiActionConfigSource source,
            ConvaiActionDefinition definition,
            UnityEngine.Object owner)
        {
            EditorGUI.BeginChangeCheck();
            int selected = EditorGUILayout.Popup(
                ConvaiActionsEditorStrings.ValidTargetsField,
                (int)definition.TargetRequirement,
                ConvaiActionsEditorStrings.ValidTargetOptions);
            if (EditorGUI.EndChangeCheck())
            {
                SetActionTargetRequirement(owner, definition, (ConvaiActionTargetRequirement)selected);
                ConvaiActionSetupReport.Invalidate();
            }

            ConvaiActionTargetRequirement requirement = definition.TargetRequirement;
            if (requirement == ConvaiActionTargetRequirement.None ||
                ConvaiActionConfigValidator.HasTargetForRequirement(
                    source, requirement, ConvaiActionSetupReport.CachedSceneTargets()))
                return;

            string actionName = definition.ActionName;
            string characterName = Target != null ? Target.name : source != null ? source.name : null;
            bool canEdit = !EditorApplication.isPlaying;
            Theme.WarningBox(
                ConvaiActionsEditorStrings.BuildMissingTargetTitle(actionName),
                ConvaiActionsEditorStrings.BuildMissingTargetMessage(actionName, characterName, requirement),
                canEdit ? ConvaiActionsEditorStrings.BuildAddTargetButton(requirement) : null,
                canEdit ? () => BeginTargetSetup(source, requirement) : null);
        }

        /// <summary>
        ///     "When it finishes" — whether the Convai Character says what this action found.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         It lives on the Command card rather than under Advanced on purpose. Whether an
        ///         action answers a question is part of what the action <em>is</em>, decided in the
        ///         same breath as its name and description — and it sits directly under Description
        ///         because that is where the author has just written the sentence this control is
        ///         asking about. Buried under Advanced it would reproduce the very defect it exists
        ///         to remove: a capability that is present and that a first-time user never finds.
        ///     </para>
        ///     <para>
        ///         The resolved line underneath is the point. Two settings decide this between them,
        ///         and asking anybody to hold that precedence in their head is how a Convai Character
        ///         ends up silent for a reason nobody can see.
        ///     </para>
        /// </remarks>
        private void DrawAnswerDeliveryRow(
            ConvaiActionConfigSource source,
            ConvaiActionDefinition definition,
            UnityEngine.Object owner)
        {
            EditorGUI.BeginChangeCheck();
            var newDelivery = (ConvaiActionAnswerDelivery)EditorGUILayout.EnumPopup(
                ConvaiActionsEditorStrings.AnswerDeliveryField, definition.AnswerDelivery);
            if (EditorGUI.EndChangeCheck())
            {
                SetActionAnswerDelivery(owner, definition, newDelivery);
            }

            DrawSettingsFieldHint(ConvaiActionAnswerDeliveryExplanations.Explain(definition.AnswerDelivery));

            if (definition.AnswerDelivery == ConvaiActionAnswerDelivery.TellThePlayer)
                DrawSettingsFieldHint(ConvaiActionAnswerDeliveryExplanations.TellThePlayerFootnote);

            ConvaiActionFeedbackMode? characterMode = ResolveCharacterSuccessMode(source, out string characterName);

            DrawSettingsFieldHint(ConvaiActionAnswerDeliveryExplanations.DescribeEffect(
                definition.AnswerDelivery, characterMode, characterName));

            ConvaiActionAnswerAdvisory advisory = ConvaiActionAnswerDeliveryExplanations.FindAdvisory(
                definition.AnswerDelivery, characterMode, characterName);
            if (!advisory.Exists) return;

            // A missing relay is an optional enhancement, not a broken action. Say so in the
            // neutral information treatment and put the safe mechanical next step beside the
            // explanation. Scene components are authored only outside Play Mode.
            if (characterMode == null)
            {
                bool canAdd = !EditorApplication.isPlaying;
                string message = canAdd
                    ? advisory.Message
                    : advisory.Message + " Exit Play Mode to add it.";
                Theme.InfoBox(
                    advisory.Title,
                    message,
                    canAdd ? ConvaiActionsEditorStrings.SettingsAddRelayButton.text : null,
                    canAdd ? AddRelayComponent : null);
                return;
            }

            if (advisory.IsWarning)
                Theme.WarningBox(advisory.Title, advisory.Message);
            else
                Theme.InfoBox(advisory.Title, advisory.Message);
        }

        /// <summary>
        ///     The success feedback mode of the character this action belongs to, or <c>null</c> when
        ///     there is no relay to deliver anything at all.
        /// </summary>
        private static ConvaiActionFeedbackMode? ResolveCharacterSuccessMode(
            ConvaiActionConfigSource source,
            out string characterName)
        {
            characterName = null;
            if (source == null) return null;

            ConvaiCharacter character = source.GetComponentInParent<ConvaiCharacter>(true);
            characterName = character != null ? character.name : source.gameObject.name;

            ConvaiActionFeedbackRelay relay = source.GetComponentInParent<ConvaiActionFeedbackRelay>(true);
            return relay == null ? null : relay.SuccessFeedbackMode;
        }

        private void DrawSceneBehaviorCard(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            ConvaiActionDefinition definition = row.Definition;
            using (ConvaiEditorSections.Fixed(SceneBehaviorGlyph, ConvaiActionsEditorStrings.SceneBehaviorBoxTitle))
            {
                if (definition.Executor is IConvaiActionExecutor)
                {
                    DrawBoundBehaviorStatus(definition.Executor.GetType(), definition.Executor.gameObject.name);
                    DrawBehaviorEditRow(source, definition);
                    return;
                }

                Theme.ErrorBox(ConvaiActionsEditorStrings.NoActionBehaviorTitle,
                    ConvaiActionsEditorStrings.ActionBehaviorMissing.text);
                DrawBehaviorEditRow(source, definition);
            }
        }

        /// <summary>
        ///     Reserves a left-aligned row for a button sized to its label, narrowed to the width
        ///     available so a long generated label (a behavior name) stays inside the pane.
        /// </summary>
        private static Rect LabelSizedButtonRect(GUIContent content, float height)
        {
            Rect row = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true), GUILayout.Height(height));
            row.width = Mathf.Min(row.width, Theme.GhostButtonWidth(content));
            return row;
        }

        /// <summary>The Ready row's text, kept until the behavior or the object holding it changes.</summary>
        private GUIContent _boundStatusContent;
        private Type _boundStatusType;
        private string _boundStatusObjectName;

        private void DrawBoundBehaviorStatus(Type executorType, string gameObjectName)
        {
            if (_boundStatusContent == null || executorType != _boundStatusType ||
                !string.Equals(gameObjectName, _boundStatusObjectName, StringComparison.Ordinal))
            {
                _boundStatusType = executorType;
                _boundStatusObjectName = gameObjectName;
                _boundStatusContent = ConvaiActionsEditorStrings.BuildBehaviorBoundStatus(
                    ResolveArchetypeDisplayName(executorType), executorType.Name, gameObjectName);
            }

            using (Theme.PanelScope(Theme.StatusReady))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Rect dotRect = GUILayoutUtility.GetRect(14f, 16f, GUILayout.Width(14f));
                    Theme.StatusDot(dotRect, Theme.StatusReady, true);
                    GUILayout.Space(Theme.SpaceXXS);
                    Theme.WrappedLabel(_boundStatusContent, Theme.BodyWrapped);
                }
            }
        }

        private static string ResolveArchetypeDisplayName(Type executorType)
        {
            ConvaiActionArchetypeCatalogEntry entry = ConvaiActionArchetypeCatalog.FindByExecutorType(executorType);
            // A behavior the catalog does not know reads the way Unity names its component.
            return string.IsNullOrEmpty(entry?.DisplayName)
                ? ObjectNames.NicifyVariableName(executorType.Name)
                : entry.DisplayName;
        }

        private void DrawBehaviorEditRow(ConvaiActionConfigSource source, ConvaiActionDefinition definition)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var picked = (MonoBehaviour)EditorGUILayout.ObjectField(
                    ConvaiActionsEditorStrings.BehaviorObjectFieldFallback, definition.Executor, typeof(MonoBehaviour), true);
                if (EditorGUI.EndChangeCheck())
                {
                    if (picked == null || picked is IConvaiActionExecutor)
                    {
                        AssignActionBehavior(source, definition, picked);
                    }
                    else
                    {
                        ConvaiLogger.Warning(
                            $"[ConvaiActionsEditorWindow] '{picked.GetType().Name}' does not implement the Action Behavior contract (IConvaiActionExecutor).",
                            LogCategory.Editor);
                    }
                }

                GUILayout.Space(Theme.SpaceXS);
                Rect chooseRect = GUILayoutUtility.GetRect(22f, 19f, GUILayout.Width(22f));
                if (Theme.IconButton(chooseRect, ConvaiActionsEditorStrings.ChooseBehaviorButton))
                    ShowBehaviorDropdown(source, definition);
            }
        }

        private static void ShowBehaviorDropdown(ConvaiActionConfigSource source, ConvaiActionDefinition definition)
        {
            List<MonoBehaviour> candidates = FindExecutorsInHierarchy(source.gameObject);
            var menu = new GenericMenu();
            if (candidates.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent(ConvaiActionsEditorStrings.NoBehaviorCandidates.text));
            }
            else
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    MonoBehaviour candidate = candidates[i];
                    string label = $"{ResolveArchetypeDisplayName(candidate.GetType())} ({candidate.gameObject.name})";
                    bool isCurrent = definition.Executor == candidate;
                    menu.AddItem(new GUIContent(label), isCurrent, () =>
                    {
                        AssignActionBehavior(source, definition, candidate);
                    });
                }
            }

            menu.ShowAsContext();
        }

        private static List<MonoBehaviour> FindExecutorsInHierarchy(GameObject root)
        {
            var results = new List<MonoBehaviour>();
            if (root == null)
                return results;

            MonoBehaviour[] behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
                if (behaviours[i] is IConvaiActionExecutor)
                    results.Add(behaviours[i]);

            return results;
        }

        #endregion

        #region Advanced

        /// <summary>The value each <see cref="ConvaiActionsEditorStrings.FailurePolicyOptions" /> segment stands for.</summary>
        private static readonly ConvaiActionFailurePolicyOverride[] FailurePolicyValues =
        {
            ConvaiActionFailurePolicyOverride.UseDispatcherDefault,
            ConvaiActionFailurePolicyOverride.StopBatch,
            ConvaiActionFailurePolicyOverride.ContinueBatch
        };

        private void DrawAdvancedCard(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            ConvaiActionDefinition definition = row.Definition;

            // A card of its own like the cards above it, with a flat section inside, so its fields
            // sit on the same left edge and label column as theirs.
            using (Theme.CardScope())
            {
                ConvaiEditorSections.Draw(
                    SectionStateHostId, AdvancedSectionId, ConvaiActionsEditorStrings.AdvancedFoldout.text,
                    AdvancedGlyph,
                    () =>
                    {
                        GUILayout.Space(Theme.SpaceM);
                        DrawAdvancedBody(source, definition);
                    },
                    defaultExpanded: false,
                    tooltip: ConvaiActionsEditorStrings.AdvancedFoldout.tooltip,
                    flat: true);
            }
        }

        private void DrawAdvancedBody(ConvaiActionConfigSource source, ConvaiActionDefinition definition)
        {
            UnityEngine.Object owner = source;

            DrawParameters(owner, definition);
            EditorGUILayout.Space(Theme.SpaceM);

            EditorGUI.BeginChangeCheck();
            float newTimeout = EditorGUILayout.FloatField(ConvaiActionsEditorStrings.TimeoutField, definition.TimeoutSeconds);
            if (EditorGUI.EndChangeCheck())
            {
                SetActionTimeout(owner, definition, newTimeout);
            }

            int currentPolicy = Array.IndexOf(FailurePolicyValues, definition.FailurePolicyOverride);
            int nextPolicy = Theme.LabeledSegments(
                ConvaiActionsEditorStrings.FailurePolicyField,
                ConvaiActionsEditorStrings.FailurePolicyOptions,
                currentPolicy);
            if (nextPolicy != currentPolicy)
            {
                SetActionFailurePolicy(owner, definition, FailurePolicyValues[nextPolicy]);
            }

            EditorGUI.BeginChangeCheck();
            bool newWait = EditorGUILayout.Toggle(ConvaiActionsEditorStrings.SpeechGateField, definition.WaitForBotSpeech);
            if (EditorGUI.EndChangeCheck())
            {
                SetActionSpeechGate(owner, definition, newWait);
            }

            EditorGUI.BeginChangeCheck();
            float newDelay = EditorGUILayout.FloatField(
                ConvaiActionsEditorStrings.SpeechGateDelayField, definition.DelayAfterBotSpeechSeconds);
            if (EditorGUI.EndChangeCheck())
            {
                SetActionSpeechDelay(owner, definition, newDelay);
            }
        }

        /// <summary>Stand-in drawn when a definition has no parameter list yet, so drawing never creates one.</summary>
        private static readonly List<ConvaiActionParameterDefinition> NoParameters = new();

        private void DrawParameters(UnityEngine.Object owner, ConvaiActionDefinition definition)
        {
            GUILayout.Label(ConvaiActionsEditorStrings.ParametersLabel, Theme.MicroLabel);
            GUILayout.Space(Theme.SpaceXS);

            // Read only: a missing list is drawn as empty and is created below, inside the
            // Undo-recorded add, so a repaint never writes to the serialized owner.
            List<ConvaiActionParameterDefinition> parameters = definition.Parameters ?? NoParameters;

            if (parameters.Count > 0)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(ParameterHeaderLead);
                    GUILayout.Label(ConvaiActionsEditorStrings.ParameterNameField, Theme.MicroLabel, GUILayout.MinWidth(60f));
                    GUILayout.Label(ConvaiActionsEditorStrings.ParameterTypeField, Theme.MicroLabel, GUILayout.Width(90f));
                    GUILayout.Label(ConvaiActionsEditorStrings.ParameterConnectorField, Theme.MicroLabel, GUILayout.Width(80f));
                    GUILayout.Space(ParameterHeaderTrail);
                }
            }

            for (int p = 0; p < parameters.Count; p++)
            {
                ConvaiActionParameterDefinition parameter = parameters[p];
                using (Theme.PanelScope(null))
                {
                    if (DrawParameterRow(owner, parameters, p))
                    {
                        break; // The list shape changed (removed); redraw next frame.
                    }

                    EditorGUI.BeginChangeCheck();
                    string newDescription = Theme.ProseField(
                        ConvaiActionsEditorStrings.ParameterDescriptionField,
                        parameter.Description,
                        "Action.Parameter.Description:" + p,
                        ConvaiActionsEditorStrings.ParameterDescriptionPlaceholder);
                    if (EditorGUI.EndChangeCheck())
                    {
                        SetParameterDescription(owner, parameter, newDescription);
                    }

                    if (parameter.Type == ConvaiActionParameterType.Choice)
                        DrawChoicesEditor(owner, parameter);
                }
            }

            if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.AddParameterButton))
            {
                AddParameter(owner, definition);
            }
        }

        /// <summary>Draws one parameter's name/type/connector/reorder/remove row. Returns true when the parameter was just removed.</summary>
        private bool DrawParameterRow(UnityEngine.Object owner, List<ConvaiActionParameterDefinition> parameters, int p)
        {
            ConvaiActionParameterDefinition parameter = parameters[p];
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                string newName = EditorGUILayout.TextField(parameter.Name, GUILayout.MinWidth(60f));
                if (EditorGUI.EndChangeCheck())
                {
                    SetParameterName(owner, parameter, newName);
                }

                EditorGUI.BeginChangeCheck();
                var newType = (ConvaiActionParameterType)EditorGUILayout.EnumPopup(parameter.Type, GUILayout.Width(90f));
                if (EditorGUI.EndChangeCheck())
                {
                    SetParameterType(owner, parameter, newType);
                }

                using (new EditorGUI.DisabledScope(p == 0))
                {
                    EditorGUI.BeginChangeCheck();
                    string newConnector = EditorGUILayout.TextField(parameter.Connector, GUILayout.Width(80f));
                    if (EditorGUI.EndChangeCheck())
                    {
                        SetParameterConnector(owner, parameter, newConnector);
                    }
                }

                using (new EditorGUI.DisabledScope(p == 0))
                {
                    Rect upRect = GUILayoutUtility.GetRect(20f, 18f, GUILayout.Width(20f));
                    if (Theme.IconButton(upRect, ConvaiActionsEditorStrings.MoveActionUpButton))
                    {
                        MoveParameter(owner, parameters, p, -1);
                    }
                }

                using (new EditorGUI.DisabledScope(p == parameters.Count - 1))
                {
                    Rect downRect = GUILayoutUtility.GetRect(20f, 18f, GUILayout.Width(20f));
                    if (Theme.IconButton(downRect, ConvaiActionsEditorStrings.MoveActionDownButton))
                    {
                        MoveParameter(owner, parameters, p, 1);
                    }
                }

                Rect removeRect = GUILayoutUtility.GetRect(20f, 18f, GUILayout.Width(20f));
                if (Theme.IconButton(removeRect, ConvaiActionsEditorStrings.RemoveParameterButton))
                {
                    RemoveParameter(owner, parameters, p);
                    return true;
                }
            }

            return false;
        }

        private static void DrawChoicesEditor(UnityEngine.Object owner, ConvaiActionParameterDefinition parameter)
        {
            List<string> choices = EnsureChoices(parameter);
            GUILayout.Space(Theme.SpaceXS);
            GUILayout.Label(ConvaiActionsEditorStrings.ParameterChoicesField, Theme.MicroLabel);

            for (int c = 0; c < choices.Count; c++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    string newChoice = EditorGUILayout.TextField(choices[c]);
                    if (EditorGUI.EndChangeCheck())
                    {
                        SetChoice(owner, choices, c, newChoice);
                    }

                    Rect removeRect = GUILayoutUtility.GetRect(20f, 18f, GUILayout.Width(20f));
                    if (Theme.IconButton(removeRect, ConvaiActionsEditorStrings.RemoveParameterButton))
                    {
                        RemoveChoice(owner, choices, c);
                        break;
                    }
                }
            }

            if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.AddChoiceButton))
            {
                AddChoice(owner, choices);
            }
        }

        #endregion

        #region Footer

        private float _troubleshooterButtonWidth;

        /// <summary>
        ///     The validator's summary for the picked character, tinted by its worst state, and the
        ///     way into the Troubleshooter. Drawn only while the character has a place to keep actions.
        /// </summary>
        protected override void DrawFooter(Rect bar)
        {
            (int errors, int warnings) = ConvaiActionsEditorModel.Summarize(_diagnostics);
            bool healthy = errors == 0 && warnings == 0;
            Color statusColor = ConvaiSetupStatus.Tint(
                errors > 0 ? ConvaiModuleFindingSeverity.Error
                : warnings > 0 ? ConvaiModuleFindingSeverity.Warning
                : ConvaiModuleFindingSeverity.Ok);

            Theme.Fill(new Rect(bar.x, bar.y + 1f, bar.width, bar.height - 1f), Theme.Fade(statusColor, 0.05f));

            if (_troubleshooterButtonWidth <= 0f)
                _troubleshooterButtonWidth = Theme.GhostButtonWidth(ConvaiActionsEditorStrings.OpenTroubleshooterButton);
            float centerY = bar.y + (bar.height * 0.5f);
            Theme.StatusDot(new Vector2(20f, centerY), statusColor, !healthy);

            GUIContent summary = healthy
                ? ConvaiActionsEditorStrings.StatusStripAllReady
                : ConvaiActionsEditorStrings.BuildFooterIssueSummary(warnings, errors);
            GUI.Label(new Rect(32f, bar.y, bar.width - 56f - _troubleshooterButtonWidth, bar.height), summary, Theme.FooterLabel);

            var troubleshooterRect = new Rect(bar.width - 14f - _troubleshooterButtonWidth, centerY - 10f, _troubleshooterButtonWidth, 20f);
            if (Theme.GhostButton(troubleshooterRect, ConvaiActionsEditorStrings.OpenTroubleshooterButton))
                OpenTroubleshooter();
        }

        #endregion

        #region Empty / onboarding states

        /// <summary>
        ///     Adds the action store to the picked character after the pass: the button is drawn
        ///     inside the empty state's layout, which a scene write must not change mid-pass.
        /// </summary>
        private void EnableActions()
        {
            ConvaiCharacter character = Target;
            EditorApplication.delayCall += () =>
            {
                if (character != null)
                    ConvaiActionsAuthoring.EnableActions(character);
            };
        }

        private void DrawEmptyState(ConvaiActionConfigSource source)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(true)))
            {
                GUILayout.FlexibleSpace();
                Theme.EmptyState(
                    CommandGlyph,
                    ConvaiActionsEditorStrings.EmptyStateTitle.text,
                    ConvaiActionsEditorStrings.EmptyStateSubtitle.text);

                // Which behaviors appear here is declared by the behaviors themselves
                // (ConvaiActionArchetypeAttribute.FeaturedOrder), not decided in this window — see
                // DrawStarterCard. A library with no declared starters simply shows none, and the
                // "browse the full catalog" link below still gets the author where they are going.
                List<ConvaiActionArchetypeCatalogEntry> starters =
                    ConvaiActionArchetypeCatalog.FeaturedEntries(MaximumStarterCards);
                if (starters.Count > 0)
                {
                    // The empty state already leaves 14 below itself; together they keep the 24 the
                    // starters always had under the subtitle.
                    GUILayout.Space(Theme.SpaceL);
                    for (int rowStart = 0; rowStart < starters.Count; rowStart += 2)
                    {
                        if (rowStart > 0)
                            GUILayout.Space(Theme.SpaceXL);

                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.FlexibleSpace();
                            int rowEnd = Mathf.Min(rowStart + 2, starters.Count);
                            for (int i = rowStart; i < rowEnd; i++)
                            {
                                if (i > rowStart)
                                    GUILayout.Space(Theme.SpaceXL);

                                // The same decorative mark on every card: colour and status glyphs in this
                                // window mean ready/needs attention/broken, and none of these is added yet.
                                DrawStarterCard(source, starters[i], Glyphs.Blink);
                            }

                            GUILayout.FlexibleSpace();
                        }
                    }
                }

                GUILayout.Space(Theme.SpaceXXL);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(ConvaiActionsEditorStrings.BrowseAllActionsLink, Theme.Link))
                        ShowAddActionMenu(source);
                    GUILayout.Space(Theme.SpaceXXL);
                    if (GUILayout.Button(ConvaiActionsEditorStrings.EmptyStateTutorialLink, Theme.Link))
                        OpenTutorialDoc();
                    GUILayout.FlexibleSpace();
                }

                GUILayout.FlexibleSpace();
                GUILayout.FlexibleSpace();
            }
        }

        /// <summary>
        ///     Draws one ready-made starter, described entirely by the archetype itself: its display
        ///     name, its compact featured description, and the fact that it wanted to be a starter at all.
        ///     This window names no behavior — reshaping the shipped library never edits this file.
        /// </summary>
        private void DrawStarterCard(ConvaiActionConfigSource source, ConvaiActionArchetypeCatalogEntry entry, string glyph)
        {
            Rect card = GUILayoutUtility.GetRect(168f, 132f, GUILayout.Width(168f), GUILayout.Height(132f));
            bool hover = card.Contains(Event.current.mousePosition);

            Theme.FillRounded(card, hover ? Theme.CardBgHover : Theme.CardBg, 8f);
            Theme.StrokeRounded(card,
                hover ? Theme.Fade(Theme.Accent, 0.85f) : Theme.CardBorder, 8f);

            var name = new GUIContent(entry.DisplayName, entry.Description);
            GUI.Label(new Rect(card.x, card.y + 12f, card.width, 26f), glyph, Theme.StarterGlyph);
            GUI.Label(new Rect(card.x + 8f, card.y + 44f, card.width - 16f, 18f), entry.DisplayName, Theme.StarterName);
            GUI.Label(new Rect(card.x + 12f, card.y + 66f, card.width - 24f, 58f),
                entry.FeaturedDescription, Theme.StarterDesc);

            EditorGUIUtility.AddCursorRect(card, MouseCursor.Link);
            if (GUI.Button(card, name, Theme.InvisibleButton))
                _selection.Single = AddArchetypeActionOrReport(source, entry);
        }

        /// <summary>
        ///     Opens the published tutorial in the browser, like every other documentation link in
        ///     the SDK's editor surfaces. Deliberately not the packaged Markdown file: revealing a
        ///     <c>.md</c> in the OS file browser hands someone who has never opened this SDK before a
        ///     file to figure out how to read, which is the opposite of what "open the tutorial"
        ///     promises.
        /// </summary>
        private static void OpenTutorialDoc() =>
            UnityEngine.Application.OpenURL(Utilities.ConvaiEditorLinks.DocsUnitySdkUrl);

        #endregion

        #region Add Action / mutation helpers

        private static void ShowAddActionMenu(ConvaiActionConfigSource source)
        {
            var menu = new GenericMenu();
            PopulateArchetypeMenu(menu, entry => AddArchetypeActionOrReport(source, entry));

            menu.AddItem(ConvaiActionsEditorStrings.CustomActionMenuItem, false, () => AddCustomAction(source));
            menu.ShowAsContext();
        }

        /// <summary>
        ///     Adds a ready-made action. A failure is logged with its reason by the authoring call;
        ///     this also tells the user, who clicked a button and would otherwise see nothing happen.
        /// </summary>
        private static ConvaiActionDefinition AddArchetypeActionOrReport(
            ConvaiActionConfigSource source, ConvaiActionArchetypeCatalogEntry entry)
        {
            ConvaiActionDefinition added = AddArchetypeAction(source, entry);
            if (added == null)
                ConvaiEditorFeedback.ReportLater(
                    ConvaiActionsEditorStrings.ActionNotAddedTitle,
                    ConvaiActionsEditorStrings.BuildActionNotAddedMessage(entry.DisplayName));
            return added;
        }

        private static void PopulateArchetypeMenu(
            GenericMenu menu,
            Action<ConvaiActionArchetypeCatalogEntry> onSelected)
        {
            List<ConvaiActionArchetypeMenuItem> items = ConvaiActionArchetypeCatalog.BuildMenuItems();
            bool hasPreviousSection = false;
            for (int i = 0; i < items.Count; i++)
            {
                ConvaiActionArchetypeMenuItem item = items[i];
                if (item.StartsSection)
                {
                    if (hasPreviousSection)
                        menu.AddSeparator(string.Empty);
                    if (!string.IsNullOrWhiteSpace(item.SectionHeader))
                        menu.AddDisabledItem(new GUIContent(item.SectionHeader));
                    hasPreviousSection = true;
                }

                ConvaiActionArchetypeCatalogEntry entry = item.Entry;
                menu.AddItem(new GUIContent(item.MenuPath), false, () => onSelected(entry));
            }

            if (items.Count > 0)
                menu.AddSeparator(string.Empty);
        }

        /// <summary>Removes a row's definition from the character's inline list.</summary>
        private void RemoveAction(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            ConvaiActionDefinition removed = ConvaiActionsAuthoring.RemoveAction(source, row);
            if (ReferenceEquals(_selection.Single, removed)) _selection.Single = null;
        }

        /// <summary>Reference-identity index lookup (<see cref="IReadOnlyList{T}" /> carries no <c>IndexOf</c>).</summary>
        private static int IndexOfDefinition(IReadOnlyList<ConvaiActionDefinition> definitions, ConvaiActionDefinition definition)
        {
            if (definitions == null || definition == null)
                return -1;

            for (int i = 0; i < definitions.Count; i++)
            {
                if (ReferenceEquals(definitions[i], definition))
                    return i;
            }

            return -1;
        }

        #endregion
    }
}
