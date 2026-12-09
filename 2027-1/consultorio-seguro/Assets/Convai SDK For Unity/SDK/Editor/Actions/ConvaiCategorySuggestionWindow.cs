using System;
using System.Collections.Generic;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Shows the proposed starting categories for a character whose actions are all unfiled, with
    ///     every proposed name editable before anything is written.
    /// </summary>
    /// <remarks>
    ///     The proposal is shown, never applied silently. An organization feature that files a user's
    ///     work for them without asking is not organizing, it is rearranging — and the names it picks
    ///     are the SDK's words, not theirs. Clearing a name here leaves those actions where they were.
    /// </remarks>
    internal sealed class ConvaiCategorySuggestionWindow : ConvaiEditorWindow
    {
        private const float Width = 440f;

        // Kept across a domain reload, so the tab keeps its size.
        [SerializeField] private Vector2 _minSize;

        private List<ConvaiActionsGrouping.CategorySuggestion> _suggestions = new();
        private Action<List<ConvaiActionsGrouping.CategorySuggestion>> _onAccept;
        private Vector2 _scroll;

        internal static void Show(
            List<ConvaiActionsGrouping.CategorySuggestion> suggestions,
            Action<List<ConvaiActionsGrouping.CategorySuggestion>> onAccept)
        {
            if (suggestions == null || suggestions.Count == 0)
                return;

            var window = CreateInstance<ConvaiCategorySuggestionWindow>();
            window._suggestions = suggestions;
            window._onAccept = onAccept;

            float height = Mathf.Min(420f, 150f + (suggestions.Count * 30f));
            window._minSize = new Vector2(Width, height);
            window.ApplyIdentity();
            window.maxSize = new Vector2(Width, 520f);
            window.ShowUtility();
        }

        protected override string WindowTitle => ConvaiActionsEditorStrings.SuggestCategoriesButton.text;
        protected override Vector2 WindowMinSize => _minSize;
        protected override bool HasHero => false;

        // The suggestion list scrolls on its own, between the explainer and the buttons.
        protected override bool UsesPaddedScrollBody => false;

        protected override void DrawBody()
        {
            using (new EditorGUILayout.VerticalScope(Theme.PaneContent))
            {
                // In a card, so the name fields stand out from the frame's backdrop as fields do
                // everywhere else.
                using (Theme.CardScope(Theme.SpaceM))
                {
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.SuggestPromptExplainer, Theme.MutedWrapped);
                    GUILayout.Space(Theme.SpaceM);

                    _scroll = EditorGUILayout.BeginScrollView(_scroll);
                    for (int i = 0; i < _suggestions.Count; i++)
                        DrawSuggestionRow(_suggestions[i]);
                    EditorGUILayout.EndScrollView();
                }

                DrawButtons();
            }
        }

        private static void DrawSuggestionRow(ConvaiActionsGrouping.CategorySuggestion suggestion)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                suggestion.Category = EditorGUILayout.TextField(suggestion.Category);

                GUIContent count = ConvaiActionsEditorStrings.BuildCountPill(suggestion.Rows.Count);
                float width = Theme.PillWidth(count);
                Rect pill = GUILayoutUtility.GetRect(width, 18f, GUILayout.Width(width), GUILayout.Height(18f));
                Theme.Pill(Theme.CenteredSlice(pill, 16f), count, Theme.TextMuted);
            }

            GUILayout.Space(Theme.SpaceXS);
        }

        private void DrawButtons()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();

                if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.CategoryPromptCancelButton))
                    Close();

                GUILayout.Space(Theme.SpaceM);

                float applyWidth = Theme.GhostButtonWidth(ConvaiActionsEditorStrings.SuggestPromptApplyButton);
                Rect applyRect = GUILayoutUtility.GetRect(
                    applyWidth, 22f, GUILayout.Width(applyWidth), GUILayout.Height(22f));
                if (Theme.PrimaryButton(applyRect, ConvaiActionsEditorStrings.SuggestPromptApplyButton))
                    Accept();
            }
        }

        private void Accept()
        {
            Action<List<ConvaiActionsGrouping.CategorySuggestion>> callback = _onAccept;
            List<ConvaiActionsGrouping.CategorySuggestion> accepted = _suggestions;

            Close();
            callback?.Invoke(accepted);
        }
    }
}
