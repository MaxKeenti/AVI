using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections
{
    /// <summary>
    ///     One page of the Convai Home window, drawn in IMGUI through <see cref="UI.ConvaiEditorTheme" />.
    /// </summary>
    /// <remarks>
    ///     A click that changes what the page lays out, or that may open a dialog, runs on
    ///     <see cref="UnityEditor.EditorApplication.delayCall" /> so the current layout pass stays balanced.
    /// </remarks>
    internal abstract class ConvaiWindowSection
    {
        /// <summary>Set by the hosting window: the window this section draws in.</summary>
        internal EditorWindow Host { get; set; }

        /// <summary>Draws the section.</summary>
        internal abstract void Draw();

        /// <summary>Runs when the section becomes the one on screen.</summary>
        internal virtual void OnShown()
        {
        }

        /// <summary>Runs when another section replaces it on screen.</summary>
        internal virtual void OnHidden()
        {
        }

        /// <summary>
        ///     Runs when the window closes or is torn down; release subscriptions here. If the window is
        ///     rebuilt, <see cref="OnShown" /> runs again.
        /// </summary>
        internal virtual void OnClosed()
        {
        }

        /// <summary>Draws the section again on the host window's next pass.</summary>
        protected void Repaint()
        {
            if (Host != null) Host.Repaint();
        }

        /// <summary>A short note on the host window, such as a "copied" outcome.</summary>
        protected void Toast(string message) => ConvaiEditorFeedback.Toast(Host, message);

        /// <summary>
        ///     Up to three ghost buttons in a row, each sized to its label and with its own enabled
        ///     state, the first starting on the left edge of the text and check rows above it.
        ///     Returns the index clicked this pass, or -1. A null slot is skipped and keeps its index.
        /// </summary>
        /// <remarks>
        ///     Only ConvaiAICodingSection calls this: its cards are still plain CardScope cards, where
        ///     text starts at the label's padding. Pages drawn in fixed sections use
        ///     ConvaiEditorTheme.GhostButtonRow. Delete this when that page moves to fixed sections.
        /// </remarks>
        protected static int ButtonRow(
            GUIContent first, bool firstEnabled,
            GUIContent second = null, bool secondEnabled = false,
            GUIContent third = null, bool thirdEnabled = false)
        {
            Rect row = GUILayoutUtility.GetRect(0f, Theme.GhostButtonHeight, GUILayout.ExpandWidth(true));
            float x = row.x + Theme.MutedWrapped.padding.left;
            int clicked = -1;
            if (RowButton(ref x, row, first, firstEnabled)) clicked = 0;
            if (RowButton(ref x, row, second, secondEnabled)) clicked = 1;
            if (RowButton(ref x, row, third, thirdEnabled)) clicked = 2;
            return clicked;
        }

        private static bool RowButton(ref float x, Rect row, GUIContent content, bool enabled)
        {
            if (content == null) return false;

            float width = Theme.GhostButtonWidth(content);
            bool pressed;
            using (new EditorGUI.DisabledScope(!enabled))
                pressed = Theme.GhostButton(new Rect(x, row.y, width, row.height), content);
            x += width + Theme.SpaceS;
            return pressed;
        }
    }
}
