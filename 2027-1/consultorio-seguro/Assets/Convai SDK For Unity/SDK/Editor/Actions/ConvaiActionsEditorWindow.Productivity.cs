using static Convai.Editor.Actions.ConvaiActionsAuthoring;
using System;
using System.Collections.Generic;
using System.IO;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Logging;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using Convai.Domain.Types;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Productivity pack of the Actions Editor window : row operations
    ///     (duplicate/copy/paste/delete via right-click and the detail pane's overflow menu),
    ///     Ctrl/Shift multi-select with bulk operations, JSON import/export, and the scope filter next to the search field. All pure decisions
    ///     live in <see cref="ConvaiActionsProductivityModel" /> and
    ///     <see cref="ConvaiActionsTransferModel" /> and <see cref="ConvaiActionsListSelection" />; this partial only wires them to IMGUI, Undo,
    ///     and the file panels.
    /// </summary>
    internal sealed partial class ConvaiActionsEditorWindow
    {
        private const string ListFilterKey = "ListFilter";
        private const string MultiSelectionKey = "MultiSelection";

        private ConvaiActionsListFilter _listFilter;

        // Ordered by click sequence; authoritative order for bulk operations comes from the
        // visible row order in _lastGroups, not from this list.
        private readonly ConvaiActionsListSelection _selection = new();
        private readonly List<ConvaiActionDefinition> _visibleScratch = new();
        private bool _multiSelectionRestorePending;
        private List<ConvaiActionGroup> _lastGroups;

        // Cached so the multi-selection pane allocates nothing per repaint.
        private GUIContent _multiTitleContent;
        private int _multiTitleCount = -1;

        private static readonly string[] s_emptyParameterTexts = Array.Empty<string>();

        /// <summary>Two or more actions selected — the detail pane shows the bulk card instead.</summary>
        private bool HasMultiSelection => _selection.HasMany;

        /// <summary>Search text and/or scope filter currently narrowing the action list.</summary>
        private bool HasActiveListNarrowing =>
            !string.IsNullOrWhiteSpace(_searchFilter) || _listFilter != ConvaiActionsListFilter.All;

        private void LoadProductivitySessionState()
        {
            _listFilter = (ConvaiActionsListFilter)UI.ConvaiEditorUiState.GetInt(
                StateOwner, ListFilterKey, (int)ConvaiActionsListFilter.All, UI.ConvaiEditorUiScope.Session);
            if (!Enum.IsDefined(typeof(ConvaiActionsListFilter), _listFilter))
                _listFilter = ConvaiActionsListFilter.All;
            _multiSelectionRestorePending = true;
        }

        #region Scope filter

        private static GUIContent FilterChoiceContent(ConvaiActionsListFilter filter) => filter switch
        {
            ConvaiActionsListFilter.NeedsAttention => ConvaiActionsEditorStrings.FilterChoiceNeedsAttention,
            ConvaiActionsListFilter.NotOffered => ConvaiActionsEditorStrings.FilterChoiceNotOffered,
            _ => ConvaiActionsEditorStrings.FilterChoiceAll
        };

        private void ShowListFilterMenu()
        {
            var menu = new GenericMenu();
            AddFilterMenuItem(menu, ConvaiActionsEditorStrings.FilterMenuAll, ConvaiActionsListFilter.All);
            AddFilterMenuItem(menu, ConvaiActionsEditorStrings.FilterMenuNeedsAttention, ConvaiActionsListFilter.NeedsAttention);
            AddFilterMenuItem(menu, ConvaiActionsEditorStrings.FilterMenuNotOffered, ConvaiActionsListFilter.NotOffered);
            menu.ShowAsContext();
        }

        private void AddFilterMenuItem(GenericMenu menu, GUIContent label, ConvaiActionsListFilter filter) =>
            menu.AddItem(new GUIContent(label.text), _listFilter == filter, () => SetListFilter(filter));

        private void SetListFilter(ConvaiActionsListFilter filter)
        {
            _listFilter = filter;
            UI.ConvaiEditorUiState.SetInt(StateOwner, ListFilterKey, (int)filter, UI.ConvaiEditorUiScope.Session);
            Repaint();
        }

        #endregion

        #region Multi-select state

        /// <summary>
        ///     Once per window enable, resolves the SessionState-persisted context keys back to live
        ///     definitions; afterwards, drops selected definitions that are no longer authored
        ///     anywhere on the character (removed rows, undone additions, switched characters).
        /// </summary>
        private void RestoreOrPruneMultiSelection(ConvaiActionConfigSource source)
        {
            if (_multiSelectionRestorePending)
            {
                _multiSelectionRestorePending = false;
                string stored = UI.ConvaiEditorUiState.GetString(
                    StateOwner, MultiSelectionKey, string.Empty, UI.ConvaiEditorUiScope.Session);
                var byKey = new Dictionary<string, ConvaiActionDefinition>(StringComparer.Ordinal);
                if (!string.IsNullOrEmpty(stored)) ConvaiActionsProductivityModel.CollectDefinitionsByContextKey(source, byKey);
                _selection.Restore(stored, byKey);
                return;
            }
            _selection.Prune(source != null ? source.Definitions : null);
        }

        private bool MultiSelectionContains(ConvaiActionDefinition definition)
        {
            for (int i = 0; i < _selection.Many.Count; i++)
                if (ReferenceEquals(_selection.Many[i], definition)) return true;
            return false;
        }

        /// <summary>Row highlight test: the multi-selection when active, the single selection otherwise.</summary>
        private bool IsRowSelected(ConvaiActionDefinition definition) =>
            _selection.Contains(definition);

        private void ClearMultiSelection()
        {
            if (_selection.Many.Count == 0) return;
            _selection.ClearMany();
            SaveMultiSelectionState();
        }

        /// <summary>
        ///     Persists the current multi-selection as its rows' validator context keys — the same
        ///     positional keys <see cref="ConvaiActionsEditorModel.BuildRowContextKey" /> produces —
        ///     so it survives domain reloads. Click-time only, never per repaint.
        /// </summary>
        private void SaveMultiSelectionState()
        {
            if (_selection.Many.Count == 0)
            {
                UI.ConvaiEditorUiState.SetString(StateOwner, MultiSelectionKey, string.Empty, UI.ConvaiEditorUiScope.Session);
                return;
            }
            ConvaiActionConfigSource source = Target != null ? Target.GetActionConfigSource() : null;
            if (source == null) return;
            var byKey = new Dictionary<string, ConvaiActionDefinition>(StringComparer.Ordinal);
            ConvaiActionsProductivityModel.CollectDefinitionsByContextKey(source, byKey);
            UI.ConvaiEditorUiState.SetString(StateOwner, MultiSelectionKey, _selection.ToStored(byKey), UI.ConvaiEditorUiScope.Session);
        }

        /// <summary>
        ///     Click dispatch for a row's name button: plain click selects that one action,
        ///     Ctrl/Cmd-click toggles it in the multi-selection, Shift-click selects the visible
        ///     range from the current selection anchor.
        /// </summary>
        private void HandleRowClick(ConvaiActionRow row)
        {
            Event current = Event.current;
            bool toggle = current != null && (current.control || current.command);
            bool range = current != null && current.shift;

            if (range && _selection.Single != null && !ReferenceEquals(_selection.Single, row.Definition))
                SelectVisibleRange(row.Definition);
            else if (toggle)
                ToggleMultiSelection(row.Definition);
            else
            {
                ClearMultiSelection();
                _selection.Select(row.Definition);
            }

            GUIUtility.keyboardControl = 0;
            Repaint();
        }

        private void ToggleMultiSelection(ConvaiActionDefinition definition)
        {
            if (definition == null) return;
            _selection.Toggle(definition);
            SaveMultiSelectionState();
        }

        private void SelectVisibleRange(ConvaiActionDefinition target)
        {
            _visibleScratch.Clear();
            if (_lastGroups != null)
                for (int g = 0; g < _lastGroups.Count; g++)
                {
                    var group = _lastGroups[g];
                    if (IsGroupCollapsed(group.Key)) continue;
                    for (int r = 0; r < group.Rows.Count; r++) _visibleScratch.Add(group.Rows[r].Definition);
                }
            _selection.SelectRange(target, _visibleScratch);
            SaveMultiSelectionState();
        }

        /// <summary>Visible rows in display order (skipping collapsed groups), from the last built groups.</summary>
        private void CollectVisibleRows(List<ConvaiActionRow> rows)
        {
            if (_lastGroups == null)
                return;

            for (int g = 0; g < _lastGroups.Count; g++)
            {
                ConvaiActionGroup group = _lastGroups[g];
                if (IsGroupCollapsed(group.Key))
                    continue;

                rows.AddRange(group.Rows);
            }
        }

        /// <summary>Selected rows in visible display order — the authoritative order for bulk operations.</summary>
        private void CollectSelectedRowsInOrder(List<ConvaiActionRow> rows)
        {
            if (_lastGroups == null)
                return;

            for (int g = 0; g < _lastGroups.Count; g++)
            {
                List<ConvaiActionRow> groupRows = _lastGroups[g].Rows;
                for (int r = 0; r < groupRows.Count; r++)
                {
                    if (MultiSelectionContains(groupRows[r].Definition))
                        rows.Add(groupRows[r]);
                }
            }
        }

        #endregion

        #region Multi-selection pane

        private GUIContent MultiSelectionTitle(int count)
        {
            if (_multiTitleCount != count || _multiTitleContent == null)
            {
                _multiTitleCount = count;
                _multiTitleContent = ConvaiActionsEditorStrings.BuildMultiSelectionTitle(count);
            }

            return _multiTitleContent;
        }

        /// <summary>Replaces the single-action detail pane while two or more actions are selected.</summary>
        private void DrawMultiSelectionPane(ConvaiActionConfigSource source)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                _rightScroll = EditorGUILayout.BeginScrollView(_rightScroll, GUILayout.ExpandHeight(true));
                using (new EditorGUILayout.VerticalScope(Theme.PaneContent))
                {
                    GUILayout.Label(MultiSelectionTitle(_selection.Many.Count), Theme.SelectedTitle);
                    GUILayout.Space(Theme.SpaceXS);
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.MultiSelectionExplainer, Theme.MutedWrapped);
                    GUILayout.Space(Theme.SpaceL);

                    using (Theme.CardScope())
                    {
                        int offerClicked = Theme.GhostButtonRow(
                            ConvaiActionsEditorStrings.MultiOfferButton,
                            ConvaiActionsEditorStrings.MultiStopOfferButton);
                        if (offerClicked == 0)
                            BulkSetOffered(source, true);
                        else if (offerClicked == 1)
                            BulkSetOffered(source, false);

                        GUILayout.Space(Theme.SpaceS);
                        int editClicked = Theme.GhostButtonRow(
                            ConvaiActionsEditorStrings.MultiDuplicateButton,
                            ConvaiActionsEditorStrings.MultiDeleteButton);
                        if (editClicked == 0)
                            BulkDuplicate(source);
                        else if (editClicked == 1)
                            BulkDelete(source);

                        GUILayout.Space(Theme.SpaceS);
                        if (Theme.GhostButtonRow(ConvaiActionsEditorStrings.RowMenuCategoryRoot) == 0)
                            ShowCategoryMenuForSelection(source);

                        GUILayout.Space(Theme.SpaceL);
                        DrawMultiRunSection();
                    }
                }

                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawMultiRunSection()
        {
            if (!EditorApplication.isPlaying)
            {
                Theme.WrappedLabel(ConvaiActionsEditorStrings.MultiRunNeedsPlayMode, Theme.MutedWrapped);
                return;
            }

            EnsureSettingsBindings();
            if (_settingsDispatcher == null)
            {
                Theme.WarningBox(ConvaiActionsEditorStrings.NoActionRunnerTitle,
                    ConvaiActionsEditorStrings.TestRunNeedsDispatcher.text);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                Rect runRect = GUILayoutUtility.GetRect(200f, 26f, GUILayout.Width(200f), GUILayout.Height(26f));
                if (Theme.PrimaryButton(runRect, ConvaiActionsEditorStrings.MultiRunInOrderButton))
                    RunSelectionInOrder();

                GUILayout.FlexibleSpace();
            }

            DrawTestRunResult();
        }

        /// <summary>
        ///     Runs the selected actions as one sequential injected batch — the same dispatcher seam
        ///     the "Run All In Order" list uses — with no target and no parameter values (rehearse
        ///     a targeted step from its own Try It card instead).
        /// </summary>
        private void RunSelectionInOrder()
        {
            var rows = new List<ConvaiActionRow>();
            CollectSelectedRowsInOrder(rows);
            if (rows.Count == 0)
                return;

            var commands = new List<ConvaiActionCommand>(rows.Count);
            string firstActionName = null;
            for (int i = 0; i < rows.Count; i++)
            {
                ConvaiActionCommand command = ConvaiActionTestRunModel.BuildCommand(
                    rows[i].Definition, string.Empty, s_emptyParameterTexts);
                if (command == null)
                    continue;

                firstActionName ??= rows[i].Definition.ActionName;
                commands.Add(command);
            }

            if (commands.Count == 0)
                return;

            BeginTrackedRun(firstActionName);
            ConvaiActionTestRunService.Run(_settingsDispatcher, commands, bypassSpeechGate: true);
        }

        #endregion

        #region Bulk operations

        private void BulkSetOffered(ConvaiActionConfigSource source, bool offered)
        {
            var rows = new List<ConvaiActionRow>();
            CollectSelectedRowsInOrder(rows);
            if (rows.Count == 0)
                return;

            SetActionsOffered(source, rows, offered);
            Repaint();
        }

        /// <summary>
        ///     Adds a copy of every selected action to the character's inline list, in visible order.
        ///     Each copy keeps its original's bound behavior component.
        /// </summary>
        private void BulkDuplicate(ConvaiActionConfigSource source)
        {
            var rows = new List<ConvaiActionRow>();
            CollectSelectedRowsInOrder(rows);
            if (rows.Count == 0)
                return;

            ConvaiActionDefinition lastCopy = DuplicateActions(source, rows);
            if (lastCopy != null)
            {
                ClearMultiSelection();
                _selection.Single = lastCopy;
            }

            Repaint();
        }

        private void BulkDelete(ConvaiActionConfigSource source)
        {
            var rows = new List<ConvaiActionRow>();
            CollectSelectedRowsInOrder(rows);
            if (rows.Count == 0)
                return;

            string body = $"{rows.Count} selected action{(rows.Count == 1 ? string.Empty : "s")} will be removed from " +
                          "this Convai Character.\n\nThis can be undone.";

            // Asked after the pass: the button sits inside the multi-selection pane's layout.
            ConvaiEditorFeedback.ConfirmThen("Delete Selected Actions?", body, "Delete", () =>
            {
                if (this == null || source == null)
                    return;

                DeleteActions(source, rows);
                ClearMultiSelection();
                _selection.Single = null;
                Repaint();
            });
        }

        #endregion

        #region Row operations menu

        /// <summary>
        ///     The per-row operations menu, reachable by right-clicking a list row and from the "⋯"
        ///     button in the detail pane's header.
        /// </summary>
        private void ShowRowOperationsMenu(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            var menu = new GenericMenu();
            ConvaiActionDefinition definition = row.Definition;

            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuDuplicate.text), false,
                () => DuplicateRow(source, row));

            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuCopy.text), false, () =>
            {
                ConvaiActionsClipboard.Copy(definition);
                Repaint();
            });

            if (ConvaiActionsClipboard.HasContent)
                menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuPaste.text), false,
                    () => PasteAction(source));
            else
                menu.AddDisabledItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuPaste.text));

            menu.AddSeparator(string.Empty);
            AddCategoryMenuItems(menu, source, new List<ConvaiActionRow> { row });

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuDelete.text), false, () =>
            {
                RemoveAction(source, row);
                Repaint();
            });

            menu.ShowAsContext();
        }

        private void DuplicateRow(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            ConvaiActionDefinition copy = DuplicateAction(source, row);

            ClearMultiSelection();
            _selection.Single = copy;
            Repaint();
        }

        private void PasteAction(ConvaiActionConfigSource source)
        {
            ConvaiActionDefinition pasted = ConvaiActionsClipboard.CreatePasteClone();
            if (pasted == null || source == null)
                return;

            ConvaiActionsAuthoring.PasteAction(source, pasted, ConvaiActionsClipboard.BehaviorType);

            ClearMultiSelection();
            _selection.Single = pasted;
            Repaint();
        }

        #endregion

        #region Toolbar overflow — import/export

        private void ShowToolbarOverflowMenu(ConvaiActionConfigSource source)
        {
            var menu = new GenericMenu();
            if (ConvaiActionsClipboard.HasContent)
                menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuPaste.text), false,
                    () => PasteAction(source));
            else
                menu.AddDisabledItem(new GUIContent(ConvaiActionsEditorStrings.RowMenuPaste.text));

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.ExportActionsMenuItem.text), false,
                () => ExportActions(source, includeSceneKnowledge: false));
            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.ExportWithKnowledgeMenuItem.text), false,
                () => ExportActions(source, includeSceneKnowledge: true));
            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.ImportActionsMenuItem.text), false,
                () => ImportActions(source));
            menu.ShowAsContext();
        }

        private void ExportActions(ConvaiActionConfigSource source, bool includeSceneKnowledge)
        {
            if (source == null)
                return;

            string path = EditorUtility.SaveFilePanel(
                "Export Actions", string.Empty, source.name + "-actions", "json");
            if (string.IsNullOrWhiteSpace(path))
                return;

            ConvaiActionsTransferModel.ExportDocument document = ConvaiActionsTransferModel.BuildDocument(
                source.Definitions,
                includeSceneKnowledge,
                source.Objects,
                source.Characters,
                source.InitialAttentionObject);

            try
            {
                File.WriteAllText(path, ConvaiActionsTransferModel.ToJson(document));
            }
            catch (SystemException exception)
            {
                ConvaiEditorFeedback.Report("Export Failed", "The file could not be written.\n\n" + exception.Message);
                return;
            }

            ConvaiLogger.Info(
                $"[ConvaiActionsEditorWindow] Exported {document.Actions.Count} action(s) from '{source.name}' to '{path}'.",
                LogCategory.Editor);
            EditorUtility.RevealInFinder(path);
        }

        private void ImportActions(ConvaiActionConfigSource source)
        {
            if (source == null)
                return;

            string path = EditorUtility.OpenFilePanel("Import Actions", string.Empty, "json");
            if (string.IsNullOrWhiteSpace(path))
                return;

            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (SystemException exception)
            {
                ConvaiEditorFeedback.Report("Import Failed", "The file could not be read.\n\n" + exception.Message);
                return;
            }

            if (!ConvaiActionsTransferModel.TryParse(json, out ConvaiActionsTransferModel.ExportDocument document,
                    out string error))
            {
                ConvaiEditorFeedback.Report("Import Failed", "The file could not be imported.\n\n" + error);
                return;
            }

            var collisionMode = ConvaiActionsImportCollisionMode.Skip;
            int collisions = CountImportCollisions(source.Definitions, document);
            if (collisions > 0)
            {
                // Skip These takes the cancel slot: it is what closing the dialog has always meant,
                // and the import has no outcome that changes nothing at all.
                int choice = ConvaiEditorFeedback.Choose(
                    "Import Matching Actions?",
                    $"{collisions} imported action{(collisions == 1 ? " has" : "s have")} the same name as an " +
                    $"action already on '{source.name}'.\n\nKeep Both adds them under a 'Copy' name, Skip These " +
                    "leaves the existing actions untouched, Overwrite replaces them with the imported versions.",
                    "Keep Both",
                    "Overwrite",
                    "Skip These");
                collisionMode = choice switch
                {
                    0 => ConvaiActionsImportCollisionMode.Rename,
                    1 => ConvaiActionsImportCollisionMode.Overwrite,
                    _ => ConvaiActionsImportCollisionMode.Skip
                };
            }

            var (result, objectsAdded, charactersAdded) = ConvaiActionsAuthoring.ImportActions(
                source, document, collisionMode, () =>
                {
                    MarkSceneKnowledgeCachesStale();
                    Repaint();
                });
            MarkSceneKnowledgeCachesStale();

            string knowledgeSummary = objectsAdded > 0 || charactersAdded > 0
                ? $"\nScene knowledge: {objectsAdded} object(s) and {charactersAdded} character(s) added."
                : string.Empty;
            ConvaiEditorFeedback.Report(
                "Import Finished",
                $"{result.AddedCount} added, {result.RenamedCount} kept under a new name, " +
                $"{result.OverwrittenCount} overwritten, {result.SkippedCount} skipped.{knowledgeSummary}");
            Repaint();
        }

        private static int CountImportCollisions(
            IReadOnlyList<ConvaiActionDefinition> existingInline,
            ConvaiActionsTransferModel.ExportDocument document)
        {
            if (existingInline == null || document?.Actions == null)
                return 0;

            int collisions = 0;
            for (int i = 0; i < document.Actions.Count; i++)
            {
                string incoming = document.Actions[i]?.Name?.Trim();
                if (string.IsNullOrEmpty(incoming))
                    continue;

                for (int e = 0; e < existingInline.Count; e++)
                {
                    string existing = existingInline[e]?.ActionName;
                    if (!string.IsNullOrWhiteSpace(existing) &&
                        string.Equals(existing.Trim(), incoming, StringComparison.OrdinalIgnoreCase))
                    {
                        collisions++;
                        break;
                    }
                }
            }

            return collisions;
        }

        #endregion
    }
}
