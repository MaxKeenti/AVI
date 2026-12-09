using System;
using System.Collections.Generic;
using UnityEditor;
using Convai.Editor.UI;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory
{
    /// <summary>
    ///     Long-Term Memory page of Convai Home. Draws <see cref="LongTermMemoryLogic" />.
    ///     End-user deactivation and character-memory deletion are separate tools with separate confirmations.
    /// </summary>
    internal sealed class ConvaiLongTermMemorySection : ConvaiWindowSection
    {
        /// <summary>Navigation id of this section.</summary>
        internal const string SECTION_NAME = "ltm";

        private const float EndUserListMaxHeight = 320f;
        private const float RowLineHeight = 18f;
        private const float RowPadding = 6f;
        private const float ToggleWidth = 18f;

        private const string Intro =
            "A character remembers each end user separately. Choose a character, then click an end user to see " +
            "and manage what the character remembers about them.";

        private const string DeactivateLine =
            "Removes them from this list. Their memories are not deleted: they stay stored, and a later " +
            "connect with the same end-user ID starts with none.";

        private const string ForgetLine =
            "Asks every character you own to delete their memories. They stay active so you can check the " +
            "result under Memory Deletion Requests.";

        private static readonly GUIContent Title = new("Long-Term Memory");
        private static readonly GUIContent CharacterTitle = new("Character");
        private static readonly GUIContent EndUsersTitle = new("End Users");
        private static readonly GUIContent MemoriesTitle = new("Memories");
        private static readonly GUIContent PendingTitle = new("Memory Deletion Requests");
        private static readonly GUIContent ThisEndUserCaption = new("This End User");

        private static readonly GUIContent RefreshButton = new(
            "Refresh", "Reload the character's memory settings, the end users and the memories shown.");
        private static readonly GUIContent EditInInspectorButton = new(
            "Select Character", "Select this character to change its memory settings in the Inspector.");
        private static readonly GUIContent FindExactButton = new(
            "Find Exact ID", "Look up this text as an end-user ID, including end users not loaded yet.");
        private static readonly GUIContent DeactivateSelectedButton = new(
            "Deactivate Selected", "Deactivate the ticked end users. Their memories are not deleted.");
        private static readonly GUIContent LoadMoreButton = new("Load More");
        private static readonly GUIContent ListMemoriesButton = new(
            "Refresh", "Reload these memories. New ones can take a few seconds to appear after a conversation.");
        private static readonly GUIContent AddMemoryButton = new("Add");
        private static readonly GUIContent DeleteSelectedButton = new("Delete Selected");
        private static readonly GUIContent DeleteAllButton = new("Delete All Memories");
        private static readonly GUIContent PreviousPageButton = new("Previous");
        private static readonly GUIContent NextPageButton = new("Next");
        private static readonly GUIContent DeactivateEndUserButton = new("Deactivate End User");
        private static readonly GUIContent ForgetEndUserButton = new("Forget End User…");
        private static readonly GUIContent CancelButton = new("Cancel");
        private static readonly GUIContent CheckButton = new("Check", "List what the API still has for this request.");

        private static readonly GUIContent CharacterIdPlaceholder = new("Paste a character ID from the Convai dashboard");
        private static readonly GUIContent SearchPlaceholder = new("Filter by name or ID");
        private static readonly GUIContent AddMemoryPlaceholder = new("Add a memory, for example: Prefers to be called Sam");

        private static readonly GUIContent ScratchSelectAll = new();
        private static readonly GUIContent ScratchChip = new();
        private static readonly GUIContent ScratchTitle = new();
        private static readonly GUIContent ScratchBadge = new();

        private readonly ConfigurationWindowContext _context;
        private LongTermMemoryLogic _logic;
        private Action _pendingEdit;
        private Vector2 _endUserScroll;

        internal ConvaiLongTermMemorySection(ConfigurationWindowContext context) => _context = context;

        /// <summary>A character and end user another editor asked this section to open on, not yet applied.</summary>
        internal static LongTermMemoryScope? PendingScope { get; private set; }

        /// <summary>Raised when <see cref="RequestScope" /> is called, so a section already on screen applies it.</summary>
        internal static event Action ScopeRequested;

        /// <summary>Asks the section to open on one character and, optionally, one end user.</summary>
        internal static void RequestScope(string characterId, string endUserId)
        {
            PendingScope = new LongTermMemoryScope(characterId?.Trim(), endUserId?.Trim());
            ScopeRequested?.Invoke();
        }

        /// <summary>Takes the pending scope, if any, so it is applied once.</summary>
        internal static bool TryTakePendingScope(out LongTermMemoryScope scope)
        {
            scope = PendingScope ?? default;
            bool hasScope = PendingScope.HasValue;
            PendingScope = null;
            return hasScope;
        }

        internal override void OnShown()
        {
            if (_logic == null)
            {
                _logic = new LongTermMemoryLogic(_context);
                _logic.Changed += Repaint;
            }

            _logic.SetSectionVisible(true);
            _logic.ApplyPendingScope();
        }

        internal override void OnHidden() => _logic?.SetSectionVisible(false);

        internal override void OnClosed()
        {
            if (_logic == null) return;

            _logic.Changed -= Repaint;
            _logic.Dispose();
            _logic = null;
        }

        internal override void Draw()
        {
            LongTermMemoryLogic logic = _logic;
            if (logic == null) return;

            using (ConvaiEditorSections.Fixed(Glyphs.Content, Title))
            {
                Theme.Paragraph(Intro, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceS);
                if (Theme.GhostButtonRow(RefreshButton, logic.IsIdle) == 0) Defer(logic.OnRefreshClicked);
            }

            DrawCharacter(logic);
            DrawEndUsers(logic);
            DrawMemories(logic);
            DrawPendingDeletions(logic);

            // Edits that change what is laid out apply after the whole pass, so it stays balanced.
            Action edit = _pendingEdit;
            _pendingEdit = null;
            edit?.Invoke();
        }

        private void DrawCharacter(LongTermMemoryLogic logic)
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Identity, CharacterTitle))
            {

                Rect field = Theme.FieldWithActions(EditInInspectorButton, logic.CanEditInInspector, null, false,
                    out int clicked);
                int choice = EditorGUI.Popup(field, logic.CharacterChoiceIndex, logic.CharacterChoices);
                if (choice != logic.CharacterChoiceIndex) _pendingEdit = () => logic.ChooseCharacter(choice);
                if (clicked == 0) Defer(logic.EditChosenCharacterInInspector);

                if (logic.ShowsCharacterIdField)
                {
                    string typed = Theme.PlaceholderTextField(
                        EditorGUILayout.GetControlRect(), logic.CharacterIdText, CharacterIdPlaceholder, "ltm-character-id");
                    if (typed != logic.CharacterIdText) _pendingEdit = () => logic.SetCharacterIdText(typed);
                }

                ScratchChip.text = logic.CharacterSettingsText;
                ScratchChip.tooltip = logic.CharacterSettingsDetail;
                Rect chipRow = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
                float chipX = chipRow.x + Theme.ContentInset;
                Theme.Pill(
                    new Rect(chipX, chipRow.y, Mathf.Min(Theme.PillWidth(ScratchChip), chipRow.xMax - chipX), chipRow.height),
                    ScratchChip,
                    ToneTint(logic.CharacterSettingsTone));
            }
        }

        private void DrawEndUsers(LongTermMemoryLogic logic)
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Section, EndUsersTitle))
            {
                if (logic.TableTitle.Length > 0) Theme.Paragraph(logic.TableTitle, Theme.MutedWrapped);

                Rect search = Theme.FieldWithActions(
                    logic.ShowsFindExact ? FindExactButton : null, logic.IsIdle, null, false, out int clicked);
                string typed = Theme.PlaceholderTextField(search, logic.SearchFieldText, SearchPlaceholder, "ltm-end-user-search");
                if (typed != logic.SearchFieldText) _pendingEdit = () => logic.SetSearchText(typed);
                if (clicked == 0) Defer(logic.OnFindExactClicked);

                DrawStatus(logic.EndUserStatus, "End Users", logic.ShowsRetry ? () => Defer(logic.OnRefreshClicked) : null);
                if (logic.EndUsersEmptyText != null) Theme.Paragraph(logic.EndUsersEmptyText, Theme.MutedWrapped);

                IReadOnlyList<LongTermMemoryRow> rows = logic.EndUserRows;
                float listHeight = 0f;
                foreach (LongTermMemoryRow row in rows) listHeight += RowHeight(row);
                _endUserScroll = Theme.BeginScrollRegion(_endUserScroll, listHeight, EndUserListMaxHeight);
                foreach (LongTermMemoryRow row in rows)
                {
                    string id = row.Id;
                    switch (DrawRow(row, true))
                    {
                        case RowAction.Toggle:
                            bool selected = !row.IsSelected;
                            _pendingEdit = () => logic.SetEndUserSelected(id, selected);
                            break;
                        case RowAction.Focus:
                            _pendingEdit = () => logic.FocusEndUser(id);
                            break;
                    }
                }

                Theme.EndScrollRegion(4f);

                ScratchSelectAll.text = logic.SelectAllEndUsersText;
                switch (Theme.GhostButtonRow(ScratchSelectAll, logic.CanSelectAllEndUsers,
                            DeactivateSelectedButton, logic.CanDeactivateSelected,
                            logic.HasMoreEndUsers ? LoadMoreButton : null, logic.CanLoadMoreEndUsers))
                {
                    case 0:
                        _pendingEdit = logic.ToggleSelectAllEndUsers;
                        break;
                    case 1:
                        Defer(logic.OnDeactivateClicked);
                        break;
                    case 2:
                        Defer(logic.OnLoadMoreClicked);
                        break;
                }
            }
        }

        private void DrawMemories(LongTermMemoryLogic logic)
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Content, MemoriesTitle))
            {
                Theme.Paragraph(logic.MemoryScopeText, Theme.MutedWrapped);

                if (logic.HasMemoryScope) DrawMemoryBody(logic);
                if (logic.ShowsEndUserActions) DrawEndUserActions(logic);
            }
        }

        private void DrawMemoryBody(LongTermMemoryLogic logic)
        {
            if (Theme.GhostButtonRow(ListMemoriesButton, logic.CanListMemories) == 0) Defer(logic.OnListMemoriesClicked);

            Rect add = Theme.FieldWithActions(AddMemoryButton, logic.CanAddMemory, null, false, out int clicked);
            using (new EditorGUI.DisabledScope(!logic.CanTypeMemory))
                logic.AddMemoryText = Theme.PlaceholderTextField(add, logic.AddMemoryText, AddMemoryPlaceholder, "ltm-add-memory");
            if (clicked == 0) Defer(logic.OnAddMemoryClicked);

            DrawStatus(logic.MemoryStatus, "Memories");

            foreach (LongTermMemoryRow row in logic.MemoryRows)
            {
                if (DrawRow(row, false) != RowAction.Toggle) continue;

                string id = row.Id;
                bool selected = !row.IsSelected;
                _pendingEdit = () => logic.SetMemorySelected(id, selected);
            }

            if (logic.MemoryRows.Count > 0)
            {
                ScratchSelectAll.text = logic.SelectAllMemoriesText;
                switch (Theme.GhostButtonRow(ScratchSelectAll, logic.CanSelectAllMemories,
                            DeleteSelectedButton, logic.CanDeleteSelectedMemories,
                            DeleteAllButton, logic.CanListMemories))
                {
                    case 0:
                        _pendingEdit = logic.ToggleSelectAllMemories;
                        break;
                    case 1:
                        Defer(logic.OnDeleteMemoriesClicked);
                        break;
                    case 2:
                        Defer(logic.OnDeleteAllMemoriesClicked);
                        break;
                }
            }

            if (!logic.ShowsMemoryPager) return;

            Theme.Paragraph(logic.MemoryPageText, Theme.MutedWrapped);
            switch (Theme.GhostButtonRow(PreviousPageButton, logic.CanShowPreviousMemoryPage, NextPageButton, logic.CanShowNextMemoryPage))
            {
                case 0:
                    Defer(logic.OnPreviousMemoryPageClicked);
                    break;
                case 1:
                    Defer(logic.OnNextMemoryPageClicked);
                    break;
            }
        }

        private static void DrawEndUserActions(LongTermMemoryLogic logic)
        {
            GUILayout.Space(Theme.SpaceS);
            Theme.GroupCaption(ThisEndUserCaption);

            Theme.Paragraph(DeactivateLine, Theme.MutedWrapped);
            if (Theme.GhostButtonRow(DeactivateEndUserButton, logic.CanActOnFocusedEndUser) == 0)
                Defer(logic.OnDeactivateFocusedClicked);

            Theme.Paragraph(ForgetLine, Theme.MutedWrapped);
            switch (Theme.GhostButtonRow(ForgetEndUserButton, logic.CanActOnFocusedEndUser,
                        logic.IsForgetting ? CancelButton : null, logic.IsForgetting))
            {
                case 0:
                    Defer(logic.OnForgetClicked);
                    break;
                case 1:
                    logic.CancelForget();
                    break;
            }

            DrawStatus(logic.ForgetStatus, "Forget End User");
        }

        private static void DrawPendingDeletions(LongTermMemoryLogic logic)
        {
            if (logic.PendingDeletions.Count == 0) return;

            using (ConvaiEditorSections.Fixed(Glyphs.Validation, PendingTitle))
            {
                foreach (PendingMemoryDeletion pending in logic.PendingDeletions)
                {
                    using (Theme.PanelScope())
                    {
                        Theme.Paragraph(
                            pending.IsForget
                                ? $"Forget end user {pending.EndUserId} · every character you own"
                                : $"Character {pending.CharacterId} · end user {pending.EndUserId}",
                            Theme.BodyWrapped);
                        Theme.Paragraph($"Requested at {pending.RequestedAt:HH:mm:ss}. {pending.RequestResult}",
                            Theme.MutedWrapped);
                        if (!string.IsNullOrEmpty(pending.LastCheck)) Theme.Paragraph(pending.LastCheck, Theme.MutedWrapped);

                        PendingMemoryDeletion target = pending;
                        switch (Theme.GhostButtonRow(CheckButton, pending.CanDeactivate ? DeactivateEndUserButton : null))
                        {
                            case 0:
                                Defer(() => logic.OnCheckClicked(target));
                                break;
                            case 1:
                                Defer(() => logic.OnDeactivateAfterForgetClicked(target));
                                break;
                        }
                    }
                }
            }
        }

        /// <summary>A status line: muted copy, or an error box with an optional Refresh.</summary>
        private static void DrawStatus(LongTermMemoryStatusLine status, string title, Action refresh = null)
        {
            if (string.IsNullOrEmpty(status.Text)) return;

            if (status.IsError)
                Theme.ErrorBox(title, status.Text, refresh != null ? "Refresh" : null, refresh);
            else
                Theme.Paragraph(status.Text, Theme.MutedWrapped);
        }

        private enum RowAction
        {
            None,
            Toggle,
            Focus
        }

        private static float RowHeight(LongTermMemoryRow row) =>
            RowLineHeight * (1 + (string.IsNullOrEmpty(row.Detail) ? 0 : 1) + (row.FailureText.Length > 0 ? 1 : 0)) +
            RowPadding;

        /// <summary>
        ///     One row: checkbox, title with badges, detail and failure. A focusable row's text is a click target, so
        ///     ticking stays a separate action; a right-click copies the ID.
        /// </summary>
        private RowAction DrawRow(LongTermMemoryRow row, bool focusable)
        {
            Rect rect = GUILayoutUtility.GetRect(0f, RowHeight(row), GUILayout.ExpandWidth(true));
            if (row.IsFocused) Theme.FillRounded(rect, Theme.CardBgSelected, 4f);

            float x = rect.x + Theme.ContentInset;
            float y = rect.y + (RowPadding * 0.5f);
            RowAction action = RowAction.None;
            if (EditorGUI.Toggle(new Rect(x, y, ToggleWidth, RowLineHeight), row.IsSelected) != row.IsSelected)
                action = RowAction.Toggle;

            Rect text = new(x + ToggleWidth + 4f, y, Mathf.Max(0f, rect.xMax - x - ToggleWidth - 4f), RowLineHeight);
            float badgeRight = text.xMax;
            foreach (string badge in row.Badges)
            {
                ScratchBadge.text = badge;
                float width = Theme.PillWidth(ScratchBadge);
                badgeRight -= width;
                Theme.Pill(new Rect(badgeRight, y + 1f, width, RowLineHeight - 2f), ScratchBadge,
                    badge == LongTermMemoryLogic.CurrentPlayerBadge ? Theme.StatusReady : Theme.StatusInfo);
                badgeRight -= 4f;
            }

            ScratchTitle.text = row.Title;
            ScratchTitle.tooltip = row.IdTooltip;
            GUI.Label(new Rect(text.x, y, Mathf.Max(0f, badgeRight - text.x), RowLineHeight), ScratchTitle,
                row.IsFocused ? Theme.SelectedTitle : Theme.ReadingValue);

            float line = y + RowLineHeight;
            if (!string.IsNullOrEmpty(row.Detail))
            {
                GUI.Label(new Rect(text.x, line, text.width, RowLineHeight), row.Detail, Theme.CardSubtitle);
                line += RowLineHeight;
            }

            if (row.FailureText.Length > 0)
                GUI.Label(new Rect(text.x, line, text.width, RowLineHeight), "Failed: " + row.FailureText,
                    Theme.ReadingValueTinted(Theme.StatusError));

            Rect target = new(text.x, rect.y, text.width, rect.height);
            if (focusable)
            {
                EditorGUIUtility.AddCursorRect(target, MouseCursor.Link);
                if (GUI.Button(target, GUIContent.none, Theme.InvisibleButton)) action = RowAction.Focus;
            }

            Event current = Event.current;
            if (current.type == EventType.ContextClick && rect.Contains(current.mousePosition))
            {
                var menu = new GenericMenu();
                string id = row.Id;
                string copied = $"{row.IdLabel} copied";
                menu.AddItem(new GUIContent($"Copy {row.IdLabel}"), false, () =>
                {
                    EditorGUIUtility.systemCopyBuffer = id;
                    Toast(copied);
                });
                menu.ShowAsContext();
                current.Use();
            }

            return action;
        }

        private static Color ToneTint(LongTermMemorySettingsTone tone) => tone switch
        {
            LongTermMemorySettingsTone.On => Theme.StatusReady,
            LongTermMemorySettingsTone.Off => Theme.StatusWarn,
            LongTermMemorySettingsTone.Error => Theme.StatusError,
            _ => Theme.StatusIdle
        };

        /// <summary>Runs a click after the layout pass: it may open a confirmation or change what is laid out.</summary>
        private static void Defer(Action action) => EditorApplication.delayCall += () => action();
    }

    /// <summary>A character and, optionally, an end user the Long-Term Memory section opens on.</summary>
    internal readonly struct LongTermMemoryScope
    {
        internal LongTermMemoryScope(string characterId, string endUserId)
        {
            CharacterId = string.IsNullOrEmpty(characterId) ? null : characterId;
            EndUserId = string.IsNullOrEmpty(endUserId) ? null : endUserId;
        }

        internal string CharacterId { get; }
        internal string EndUserId { get; }
    }
}
