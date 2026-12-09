using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     The Body Animation Editor window's top-level modes: Setup
    ///     mirrors the component inspector's checklist; Content is the window's actual reason to
    ///     exist (pools, locomotion, actions, pointing); Feel exposes the complete behavior config
    ///     behind the inspector's three sliders; Live is a deeper Play-Mode monitor.
    /// </summary>
    internal enum BodyAnimationEditorMode
    {
        Setup = 0,
        Content = 1,
        Feel = 2,
        Live = 3
    }

    /// <summary>
    ///     Depth-only workshop for Body Animation, opened from the component inspector's footer
    ///     link, and never a required step. The
    ///     inspector carries the common path (state → setup → personality → live summary); this
    ///     window carries everything that cannot fit there: full content authoring, the complete
    ///     ~100-field config surface, and a deeper live monitor.
    /// </summary>
    /// <remarks>
    ///     The character list, the selection rule and the no-character and offline states come from
    ///     <see cref="ConvaiFeatureEditorWindow{TMode,TTarget}" />. Every field write in the partial
    ///     mode files follows the same
    ///     <c>Undo.RecordObject</c>/<c>SerializedObject</c> → mutate → <c>EditorUtility.SetDirty</c>
    ///     idiom. Grey (unconfigured) cards deliberately carry no "Add" button — adding the
    ///     component is Unity's own Add Component gesture; the card only explains that and pings
    ///     the GameObject.
    /// </remarks>
    internal sealed partial class ConvaiBodyAnimationEditorWindow
        : ConvaiFeatureEditorWindow<BodyAnimationEditorMode, ConvaiBodyAnimationController>
    {
        private static readonly GUIContent HeroSubtitleContent = new(BodyAnimationEditorStrings.HeroSubtitle);

        // Findings and preflight for the current character, rebuilt on the base's refresh — shared
        // by its list card, the hero chip and the Setup mode's mirror, so the three can never disagree.
        private ConvaiBodyAnimationReport _report;

        protected override ConvaiSetupTone Tone => ConvaiBodyAnimationReport.Tone;

        protected override string WindowTitle => BodyAnimationEditorStrings.WindowTitle;
        protected override GUIContent HeroSubtitle => HeroSubtitleContent;
        protected override string StateOwner => "BodyAnimationEditor";
        protected override BodyAnimationEditorMode DefaultMode => BodyAnimationEditorMode.Content;
        protected override GUIContent[] ModeTabs => ModeTabsPlaying;
        protected override string NoTargetsTitle => BodyAnimationEditorStrings.NoControllersTitle;
        protected override string NoTargetsBody => BodyAnimationEditorStrings.NoControllersBody;
        protected override string CardHint(ConvaiEditorChip status) =>
            status.Content == ConvaiEditorChips.ActionNeeded.Content ? BodyAnimationEditorStrings.BlockedCardHint
            : status.Content == ConvaiEditorChips.NotSetUp.Content ? BodyAnimationEditorStrings.NotSetUpCardHint
            : null;
        protected override string OfflineMessage => BodyAnimationEditorStrings.LiveNotPlayingMessage;

        /// <summary>An Edit-Mode clip preview moves the "Previewing" strip's subject, so it repaints like live data.</summary>
        protected override bool IsLiveContent => base.IsLiveContent || _isPreviewing;

        [MenuItem(ConvaiEditorMenu.BodyAnimationEditor, false, ConvaiEditorMenu.BodyAnimationEditorPriority)]
        internal static void Open() => GetConvaiWindow<ConvaiBodyAnimationEditorWindow>().Show();

        /// <summary>
        ///     Opens the window already targeting <paramref name="controller" /> in
        ///     <paramref name="mode" /> — the entry point the component inspector's footer link
        ///     uses. The menu item above exists only for people who already know the window; no
        ///     documented flow starts there (entry-point rule §0.1.3).
        /// </summary>
        internal static void ShowFor(
            ConvaiBodyAnimationController controller, BodyAnimationEditorMode mode = BodyAnimationEditorMode.Content) =>
            OpenFor<ConvaiBodyAnimationEditorWindow>(controller, mode);

        protected override void OnDisable()
        {
            base.OnDisable();
            StopPreview();
        }

        protected override void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode)
                StopPreview();
        }

        protected override void OnTargetChanged() => StopPreview();

        protected override bool IsLiveMode(BodyAnimationEditorMode mode) => mode == BodyAnimationEditorMode.Live;

        protected override void DrawModeBody()
        {
            switch (Mode)
            {
                case BodyAnimationEditorMode.Setup:
                    DrawSetupMode();
                    break;
                case BodyAnimationEditorMode.Feel:
                    DrawFeelMode();
                    break;
                case BodyAnimationEditorMode.Live:
                    DrawLiveMode();
                    break;
                default:
                    DrawContentMode();
                    break;
            }
        }

        /// <summary>Width of a mode's readable column: capped, and never wider than the room beside the list.</summary>
        protected override ConvaiModeBodyLayout LayoutOf(BodyAnimationEditorMode mode) =>
            mode == BodyAnimationEditorMode.Content ? ConvaiModeBodyLayout.FullWidth : ConvaiModeBodyLayout.Readable;

        // ------------------------------------------------------------------ status

        protected override void RefreshTarget() => _report = ConvaiBodyAnimationReport.For(Target);

        /// <summary>
        ///     Status for a character. The current one reuses what <see cref="RefreshTarget" /> just
        ///     built; the others are evaluated on the spot, which is cheap for a handful of cards at
        ///     the refresh rate.
        /// </summary>
        protected override ConvaiEditorChip StatusOf(ConvaiBodyAnimationController controller) =>
            (controller == Target ? _report : ConvaiBodyAnimationReport.For(controller)).ChipFacts.Chip;

        // ------------------------------------------------------------------ mode switcher

        /// <summary>
        ///     Tab labels in <see cref="BodyAnimationEditorMode" /> order, so the index the mode bar
        ///     returns is the mode itself. Live is a Play-mode view, so the editing set stops short of it.
        /// </summary>
        private static readonly GUIContent[] ModeTabsPlaying =
        {
            BodyAnimationEditorStrings.ModeSetup,
            BodyAnimationEditorStrings.ModeContent,
            BodyAnimationEditorStrings.ModeFeel,
            BodyAnimationEditorStrings.ModeLive
        };

    }
}
