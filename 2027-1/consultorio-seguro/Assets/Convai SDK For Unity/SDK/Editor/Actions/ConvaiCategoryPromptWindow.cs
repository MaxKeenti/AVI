using System;
using System.Collections.Generic;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     The small window that names a category — used both to create one and to rename an existing
    ///     one. It offers the names already in use, warns when a new name is a hair away from one of
    ///     them, and says out loud when the change reaches beyond this character.
    /// </summary>
    /// <remarks>
    ///     A plain text prompt would have been half the code and most of the reason category lists rot:
    ///     with nothing offering "Tour" back to you, "Tours" gets typed, and from then on the user's own
    ///     grouping means less than it did. Everything extra in here exists to make picking an existing
    ///     name easier than inventing a new one.
    /// </remarks>
    internal sealed class ConvaiCategoryPromptWindow : ConvaiEditorWindow
    {
        private const string NameControlName = "ConvaiCategoryPrompt.Name";
        private const float Width = 420f;

        // Kept across a domain reload, so the tab keeps its title and size.
        [SerializeField] private string _title;
        [SerializeField] private Vector2 _minSize;

        private string _name = string.Empty;
        private List<string> _existing = new();
        private string _summary;
        private bool _isRename;
        private bool _focusRequested;
        private Action<string> _onAccept;
        private Vector2 _existingScroll;

        /// <summary>Opens the prompt for a brand new category.</summary>
        internal static void ShowNew(List<string> existing, Action<string> onAccept) =>
            Open(string.Empty, existing, null, false, onAccept);

        /// <summary>Opens the prompt pre-filled with the category being renamed.</summary>
        internal static void ShowRename(
            string category, List<string> existing, string summary, Action<string> onAccept) =>
            Open(category, existing, summary, true, onAccept);

        private static void Open(
            string name, List<string> existing, string summary, bool isRename, Action<string> onAccept)
        {
            var window = CreateInstance<ConvaiCategoryPromptWindow>();
            window._title = isRename
                ? ConvaiActionsEditorStrings.CategoryHeaderMenuRename.text
                : ConvaiActionsEditorStrings.RowMenuNewCategory.text;
            window._name = name ?? string.Empty;
            window._existing = existing ?? new List<string>();
            window._summary = summary;
            window._isRename = isRename;
            window._onAccept = onAccept;
            window._focusRequested = true;

            float height = 150f + (window._existing.Count > 0 ? 78f : 0f) + (summary != null ? 26f : 0f);
            window._minSize = new Vector2(Width, height);
            window.ApplyIdentity();
            window.maxSize = new Vector2(Width, height + 120f);
            window.ShowUtility();
        }

        protected override string WindowTitle => _title;
        protected override Vector2 WindowMinSize => _minSize;
        protected override bool HasHero => false;

        // The buttons sit at the bottom of the dialog, under a flexible space a scroll view would not stretch.
        protected override bool UsesPaddedScrollBody => false;

        protected override void DrawBody()
        {
            using (new EditorGUILayout.VerticalScope(Theme.PaneContent))
            {
                HandleKeyboard();

                // In a card, so the text field stands out from the frame's backdrop as fields do
                // everywhere else.
                using (Theme.CardScope(Theme.SpaceM))
                {
                    if (!string.IsNullOrEmpty(_summary))
                    {
                        Theme.WrappedLabel(_summary, Theme.MutedWrapped);
                        GUILayout.Space(Theme.SpaceS);
                    }

                    GUI.SetNextControlName(NameControlName);
                    _name = EditorGUILayout.TextField(ConvaiActionsEditorStrings.CategoryPromptNameField, _name);
                    if (_focusRequested && Event.current.type == EventType.Repaint)
                    {
                        EditorGUI.FocusTextInControl(NameControlName);
                        _focusRequested = false;
                    }

                    string nearDuplicate = _isRename ? null : ConvaiActionsGrouping.FindNearDuplicate(_existing, _name);
                    if (nearDuplicate != null)
                    {
                        GUILayout.Space(Theme.SpaceXS);
                        Theme.WarningBox(ConvaiActionsEditorStrings.CategoryNearDuplicateTitle,
                            ConvaiActionsEditorStrings.BuildCategoryNearDuplicateWarning(nearDuplicate).text);
                    }

                    if (_existing.Count > 0)
                        DrawExistingNames();
                }

                GUILayout.FlexibleSpace();
                DrawButtons();
            }
        }

        /// <summary>
        ///     The names already in use, one click away. This is the part that keeps a category list
        ///     short: the cheapest thing to do is reuse a name, not type a new one.
        /// </summary>
        private void DrawExistingNames()
        {
            GUILayout.Space(Theme.SpaceM);
            GUILayout.Label(ConvaiActionsEditorStrings.CategoryPromptExistingLabel, Theme.MicroLabel);
            GUILayout.Space(Theme.SpaceXXS);

            _existingScroll = EditorGUILayout.BeginScrollView(_existingScroll, GUILayout.Height(56f));
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int i = 0; i < _existing.Count; i++)
                {
                    GUIContent label = ConvaiActionsEditorStrings.BuildCategoryMenuItem(_existing[i]);
                    float width = Theme.PillWidth(label);
                    Rect pill = GUILayoutUtility.GetRect(width, 20f, GUILayout.Width(width), GUILayout.Height(20f));
                    if (Theme.PillButton(pill, label, Theme.Accent))
                        _name = _existing[i];

                    GUILayout.Space(Theme.SpaceXS);
                }

                GUILayout.FlexibleSpace();
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawButtons()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();

                if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.CategoryPromptCancelButton))
                    Close();

                GUILayout.Space(Theme.SpaceM);

                using (new EditorGUI.DisabledScope(!CanAccept))
                {
                    GUIContent accept = _isRename
                        ? ConvaiActionsEditorStrings.CategoryPromptRenameButton
                        : ConvaiActionsEditorStrings.CategoryPromptCreateButton;
                    float acceptWidth = Theme.GhostButtonWidth(accept);
                    Rect acceptRect = GUILayoutUtility.GetRect(
                        acceptWidth, 22f, GUILayout.Width(acceptWidth), GUILayout.Height(22f));
                    if (Theme.PrimaryButton(acceptRect, accept))
                        Accept();
                }
            }
        }

        private bool CanAccept => !string.IsNullOrWhiteSpace(_name);

        private void HandleKeyboard()
        {
            Event current = Event.current;
            if (current.type != EventType.KeyDown)
                return;

            if (current.keyCode == KeyCode.Escape)
            {
                current.Use();
                Close();
                return;
            }

            if ((current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter) && CanAccept)
            {
                current.Use();
                Accept();
            }
        }

        private void Accept()
        {
            Action<string> callback = _onAccept;
            string chosen = _name;

            // Closed first, so the callback's own dialogs and repaints do not run underneath a window
            // that is about to disappear.
            Close();
            callback?.Invoke(chosen);
        }
    }
}
