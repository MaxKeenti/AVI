using Convai.Editor.Ownership;
using Convai.Domain.Embodiment.Semantics;
using System;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.Emotion.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     The Emotion editor window's top-level modes. Setup mirrors the component inspector's
    ///     checklist; Feel is the complete settings surface behind the inspector's handful of
    ///     controls; Expressions is the content surface plus the resolved face mapping; Live is a
    ///     deeper Play-Mode monitor.
    /// </summary>
    internal enum EmotionEditorMode
    {
        Setup = 0,
        Feel = 1,
        Expressions = 2,
        Live = 3
    }

    /// <summary>
    ///     Depth-only workshop for Emotions, opened from the component inspector's footer link —
    ///     never a required step. The inspector carries the common path (is it ready → what kind of
    ///     person is it → what is it feeling); this window carries everything that cannot fit
    ///     there.
    /// </summary>
    /// <remarks>
    ///     The character list, the selection rule and the no-character and offline states come from
    ///     <see cref="ConvaiFeatureEditorWindow{TMode,TTarget}" />. Every field write follows the
    ///     same <c>SerializedObject</c> → mutate → <c>SetDirty</c> idiom.
    /// </remarks>
    internal sealed partial class ConvaiEmotionEditorWindow
        : ConvaiFeatureEditorWindow<EmotionEditorMode, ConvaiEmotionController>
    {
        // Findings for the current character, rebuilt on the base's refresh — shared by its list
        // card, the hero chip and the Setup mode's mirror, so the three can never disagree.
        private ConvaiEmotionReport _report;

        protected override ConvaiSetupTone Tone => ConvaiEmotionReport.Tone;

        private static readonly GUIContent SetupCharacterTypeLabel = new(
            ConvaiPersonalityText.CharacterType.text, "A starting temperament. You can change it, or tune anything, afterwards.");

        internal static CharacterDemeanor DrawCharacterTypePicker(CharacterDemeanor current)
        {
            int selected = EmotionPersonality.IndexOf(current);
            int clicked = ConvaiEditorTheme.PresetPicker(SetupCharacterTypeLabel, EmotionPersonality.ArchetypeLabels,
                selected, selected >= 0 ? EmotionPersonality.Archetypes[selected].Description : string.Empty);
            return clicked >= 0 ? EmotionPersonality.Archetypes[clicked].Type : current;
        }

        /// <summary>
        ///     Runs setup after the current IMGUI pass, never inside it: a modal dialog raised from
        ///     inside a layout group corrupts the group stack for every later repaint. A clean setup
        ///     is a toast; one that failed, or left expressions limited by an unrecognised face rig,
        ///     is a report the user must read.
        /// </summary>
        internal static void RunSetup(ConvaiEmotionController controller, CharacterDemeanor characterType, Action onApplied = null)
        {
            EditorApplication.delayCall += () =>
            {
                if (controller == null)
                    return;

                bool rigRecognised = EmotionSetupService.Inspect(controller).Convention != RigConvention.Unknown;
                EmotionSetupResult result = EmotionSetupService.Apply(
                    controller, new EmotionSetupOptions { CharacterType = characterType });

                if (result.Changed && rigRecognised)
                {
                    ConvaiEditorFeedback.Toast(result.Summary);
                }
                else
                {
                    var message = new System.Text.StringBuilder(result.Summary);
                    for (int i = 0; i < result.Notes.Count; i++)
                        message.Append("\n\n• ").Append(result.Notes[i]);

                    ConvaiEditorFeedback.Report(
                        result.Changed ? "Emotions Set Up With Limited Expressions" : "Emotion Setup Failed",
                        message.ToString());
                }
                onApplied?.Invoke();
            };
        }

        protected override string WindowTitle => EmotionEditorStrings.WindowTitle;
        protected override GUIContent HeroSubtitle => EmotionEditorStrings.HeroSubtitle;
        protected override string StateOwner => "EmotionEditor";
        protected override EmotionEditorMode DefaultMode => EmotionEditorMode.Feel;
        protected override GUIContent[] ModeTabs => Tabs;
        protected override string NoTargetsTitle => EmotionEditorStrings.NoControllersTitle;
        protected override string NoTargetsBody => EmotionEditorStrings.NoControllersBody;
        protected override string CardHint(ConvaiEditorChip status) =>
            status.Content == ConvaiEditorChips.ActionNeeded.Content ? EmotionEditorStrings.BlockedCardHint
            : status.Content == ConvaiEditorChips.NotSetUp.Content ? EmotionEditorStrings.NotSetUpCardHint
            : null;
        protected override string OfflineMessage => EmotionEditorStrings.LiveIntro;

        [MenuItem(ConvaiEditorMenu.EmotionEditor, false, ConvaiEditorMenu.EmotionEditorPriority)]
        internal static void Open() => GetConvaiWindow<ConvaiEmotionEditorWindow>().Show();

        /// <summary>
        ///     Opens the window already targeting <paramref name="controller" /> — the entry point
        ///     the component inspector's footer link uses. The menu item above exists only for
        ///     people who already know the window; no documented flow starts there.
        /// </summary>
        internal static void ShowFor(
            ConvaiEmotionController controller, EmotionEditorMode mode = EmotionEditorMode.Feel) =>
            OpenFor<ConvaiEmotionEditorWindow>(controller, mode);

        protected override bool IsLiveMode(EmotionEditorMode mode) => mode == EmotionEditorMode.Live;

        /// <summary>The timeline link stays under Live mode's offline note: it opens outside Play Mode too.</summary>
        protected override void DrawOfflineActions()
        {
            GUILayout.Space(ConvaiEditorTheme.SpaceM);
            if (ConvaiEditorTheme.GhostButtonInline(TimelineLinkContent))
                ConvaiEmotionTimelineWindow.Open(Target);
        }

        protected override void DrawModeBody()
        {
            switch (Mode)
            {
                case EmotionEditorMode.Setup:
                    DrawSetupMode();
                    break;
                case EmotionEditorMode.Expressions:
                    DrawExpressionsMode();
                    break;
                case EmotionEditorMode.Live:
                    DrawLiveMode();
                    break;
                default:
                    DrawFeelMode();
                    break;
            }
        }

        // ------------------------------------------------------------------ status

        protected override void RefreshTarget() => _report = ConvaiEmotionReport.For(Target);

        /// <summary>
        ///     Status for a character. The current one reuses the findings
        ///     <see cref="RefreshTarget" /> just built; the others are evaluated on the spot, which is
        ///     cheap for a handful of cards at the refresh rate.
        /// </summary>
        protected override ConvaiEditorChip StatusOf(ConvaiEmotionController controller) =>
            (controller == Target ? _report : ConvaiEmotionReport.For(controller)).ChipFacts.Chip;

        // ------------------------------------------------------------------ mode switcher

        /// <summary>Tab labels in <see cref="EmotionEditorMode" /> order, so the mode bar's index is the mode.</summary>
        private static readonly GUIContent[] Tabs =
        {
            EmotionEditorStrings.ModeSetup,
            EmotionEditorStrings.ModeFeel,
            EmotionEditorStrings.ModeExpressions,
            EmotionEditorStrings.ModeLive
        };
    }
}
