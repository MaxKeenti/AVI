using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Data;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     The Gaze editor window's top-level modes. Setup mirrors the component inspector's
    ///     checklist and links to the Embodiment rig report; Feel is the complete personality surface behind the
    ///     inspector's three dials; Targets is scene-wide authoring plus the advanced targeting
    ///     fields; Live is a deeper Play-Mode monitor.
    /// </summary>
    internal enum GazeEditorMode
    {
        Setup = 0,
        Feel = 1,
        Targets = 2,
        Live = 3
    }

    /// <summary>
    ///     Depth-only workshop for Gaze, opened from the component inspector's footer link — never
    ///     a required step. The inspector carries the common path (is it ready → who it watches →
    ///     how it feels → what it is doing); this window carries everything that cannot fit there.
    /// </summary>
    /// <remarks>
    ///     The character list, the selection rule and the no-character and offline states come from
    ///     <see cref="ConvaiFeatureEditorWindow{TMode,TTarget}" />. Every field write follows the
    ///     same <c>SerializedObject</c> → mutate → <c>SetDirty</c> idiom. A card whose rig cannot
    ///     drive gaze carries no "Add" button — the fix is a rig decision, made on the Setup tab.
    /// </remarks>
    internal sealed partial class ConvaiGazeEditorWindow
        : ConvaiFeatureEditorWindow<GazeEditorMode, ConvaiGazeController>
    {
        private ConvaiGazeReport _report;
        private readonly List<GazeCapabilityInfoRow> _capabilityRows = new(8);
        private readonly List<GazeCapabilityInfo> _capabilityScratch = new(GazeCapabilities.Count);
        private SerializedObject _controllerSerialized;

        /// <summary>
        ///     The target's <see cref="SerializedObject" />, rebuilt only when the target changes.
        ///     Several mode bodies read and write controller fields; each used to construct its own
        ///     instance inside its draw call, which is an allocation and a full serialized-property
        ///     rebuild per repaint per mode.
        /// </summary>
        private SerializedObject ControllerSerialized
        {
            get
            {
                if (Target == null) return null;
                if (_controllerSerialized == null || _controllerSerialized.targetObject != Target)
                    _controllerSerialized = new SerializedObject(Target);

                _controllerSerialized.Update();
                return _controllerSerialized;
            }
        }

        protected override string WindowTitle => GazeEditorStrings.WindowTitle;
        protected override GUIContent HeroSubtitle => GazeEditorStrings.HeroSubtitle;
        protected override ConvaiSetupTone Tone => ConvaiGazeReport.Tone;
        protected override string StateOwner => "GazeEditor";
        protected override GazeEditorMode DefaultMode => GazeEditorMode.Feel;

        /// <summary>Live is a Play-mode view, so the editing set stops short of it.</summary>
        protected override GUIContent[] ModeTabs =>
            ModeTabsPlaying;

        protected override string NoTargetsTitle => GazeEditorStrings.NoControllersTitle;
        protected override string NoTargetsBody => GazeEditorStrings.NoControllersBody;
        protected override string OfflineMessage => GazeEditorStrings.LiveOfflineBody;

        // A card whose rig cannot drive gaze never grows a fix button: the fix is a rig decision,
        // and the hint says where to make it.
        protected override string CardHint(ConvaiEditorChip status) =>
            status.Content == ConvaiEditorChips.ActionNeeded.Content ? GazeEditorStrings.BlockedCardHint
            : null;

        /// <summary>
        ///     The Targets mode adds the selected object as a look target, so selecting one there
        ///     must not switch the window to another character.
        /// </summary>
        protected override bool FollowsSelection => Mode != GazeEditorMode.Targets;

        [MenuItem(ConvaiEditorMenu.GazeEditor, false, ConvaiEditorMenu.GazeEditorPriority)]
        internal static void Open() => GetConvaiWindow<ConvaiGazeEditorWindow>().Show();

        /// <summary>
        ///     Opens the window already targeting <paramref name="controller" /> — the entry point
        ///     the component inspector's footer link uses. The menu item above exists only for
        ///     people who already know the window; no documented flow starts there.
        /// </summary>
        internal static void ShowFor(ConvaiGazeController controller, GazeEditorMode mode = GazeEditorMode.Feel) =>
            OpenFor<ConvaiGazeEditorWindow>(controller, mode);

        protected override void OnDisable()
        {
            base.OnDisable();
            ReleaseFeelSerialized();
        }

        protected override void OnPlayModeStateChanged(PlayModeStateChange change) => InvalidateTargets();

        /// <summary>
        ///     Selection feeds the Targets tab's "mark the selected object" button, so a new
        ///     selection repaints the window even when it does not change the character.
        /// </summary>
        protected override void OnSelectionChanged() => Repaint();

        protected override bool IsLiveMode(GazeEditorMode mode) => mode == GazeEditorMode.Live;

        protected override void DrawModeBody()
        {
            switch (Mode)
            {
                case GazeEditorMode.Setup:
                    DrawSetupMode();
                    break;
                case GazeEditorMode.Targets:
                    DrawTargetsMode();
                    break;
                case GazeEditorMode.Live:
                    DrawLiveMode();
                    break;
                default:
                    DrawFeelMode();
                    break;
            }
        }

        // ------------------------------------------------------------------ status

        /// <summary>
        ///     Re-evaluates every model the window draws from — the target's preflight, findings and
        ///     capabilities and the scene's look targets — on the base's
        ///     refresh, so the list card, the hero chip and the mode bodies are all fed from one
        ///     source and can never disagree.
        /// </summary>
        protected override void RefreshTarget()
        {
            RefreshTargetRows();

            _capabilityRows.Clear();
            _report = ConvaiGazeReport.For(Target);
            if (Target == null) return;

            RefreshCapabilityRows();
        }

        /// <summary>
        ///     Status for a character. The current one reuses the preflight
        ///     <see cref="RefreshTarget" /> just built; the others are preflighted on the spot, once
        ///     per refresh.
        /// </summary>
        protected override ConvaiEditorChip StatusOf(ConvaiGazeController controller) =>
            (controller == Target ? _report : ConvaiGazeReport.For(controller)).ChipFacts.Chip;

        // ------------------------------------------------------------------ mode switcher

        /// <summary>
        ///     Tab labels in <see cref="GazeEditorMode" /> order, so the index the mode bar returns is
        ///     the mode itself.
        /// </summary>
        private static readonly GUIContent[] ModeTabsPlaying =
        {
            GazeEditorStrings.ModeSetup,
            GazeEditorStrings.ModeFeel,
            GazeEditorStrings.ModeTargets,
            GazeEditorStrings.ModeLive
        };

        // ------------------------------------------------------------------ shared drawing helpers

        private static void DrawText(string text) => ConvaiEditorTheme.WrappedLabel(text, ConvaiEditorTheme.CaptionWrapped);
    }
}
