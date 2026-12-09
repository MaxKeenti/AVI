using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Settings
{
    /// <summary>
    ///     One card on the Project Settings &gt; Convai SDK page, drawn in IMGUI through
    ///     <see cref="Theme" />, with an optional Reset action that restores its fields to SDK defaults.
    /// </summary>
    internal abstract class ConvaiSettingsSection
    {
        private readonly string _glyph;
        private readonly GUIContent _title;
        private readonly GUIContent _resetButton;

        protected ConvaiSettingsSection(ConvaiSettingsViewContext context, string title, string glyph,
            bool supportsReset = true)
        {
            Context = context;
            _glyph = glyph;
            _title = new GUIContent(title);
            if (supportsReset)
                _resetButton = new GUIContent("Reset", $"Reset the {title} section to SDK defaults.");
        }

        /// <summary>Shared host context (serialized settings, validation, save throttling).</summary>
        protected ConvaiSettingsViewContext Context { get; }

        /// <summary>True while the serialized settings target is alive and usable.</summary>
        protected bool HasValidSettings =>
            !Context.IsDisposed && Context.Settings.targetObject != null;

        /// <summary>Called by the host when the page opens. Use for re-reads of external state.</summary>
        public virtual void Activate() => OnShown();

        /// <summary>Runs when the section becomes the one on screen.</summary>
        internal virtual void OnShown()
        {
        }

        /// <summary>Called by the host when the page closes.</summary>
        public virtual void Deactivate() => OnClosed();

        /// <summary>Runs when the page closes or is torn down; release subscriptions here.</summary>
        internal virtual void OnClosed()
        {
        }

        /// <summary>Draws the section card: header, body and the Reset action.</summary>
        public void Draw()
        {
            using (ConvaiEditorSections.Fixed(_glyph, _title))
            {
                DrawBody();

                if (_resetButton != null && Theme.GhostButtonRow(_resetButton) == 0)
                    // A reset may open a dialog, which must not run inside the layout pass.
                    EditorApplication.delayCall += OnResetClicked;
            }
        }

        /// <summary>Draws the section content inside its card.</summary>
        protected abstract void DrawBody();

        /// <summary>Restores this section's fields to SDK defaults. No-op by default.</summary>
        protected virtual void ResetToDefaults()
        {
        }

        /// <summary>Lets sections confirm destructive or compile-triggering resets.</summary>
        protected virtual bool ConfirmReset() => true;

        /// <summary>Runs after reset values have been applied to the settings asset.</summary>
        protected virtual void OnResetApplied()
        {
        }

        /// <summary>Applies pending serialized changes and schedules a debounced asset save.</summary>
        protected void ApplyAndSave()
        {
            if (!HasValidSettings) return;

            if (Context.Settings.ApplyModifiedProperties())
            {
                EditorUtility.SetDirty(Context.Settings.targetObject);
                Context.RequestSave();
            }
        }

        /// <summary>Repaints the settings page after a change made outside its draw pass.</summary>
        protected static void Repaint() => SettingsService.RepaintAllSettingsWindow();

        private void OnResetClicked()
        {
            if (!HasValidSettings || !ConfirmReset()) return;

            Context.Settings.Update();
            ResetToDefaults();
            ApplyAndSave();
            OnResetApplied();
            Repaint();
        }
    }
}
