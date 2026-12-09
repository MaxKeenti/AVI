using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Taxonomy;
using Convai.Editor.Embodiment.Setup;
using Convai.Editor.Inspectors;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Embodiment.Components;
using Convai.Modules.Embodiment.Presets;
using Convai.Modules.ConversationFlow.Components;
using Convai.Modules.ConversationFlow.Core;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Emotion.Taxonomy;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Convai.Editor.UI;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Embodiment.Inspectors
{
    [CustomEditor(typeof(ConvaiEmbodimentPresetBinding))]
    internal sealed class ConvaiEmbodimentPresetBindingEditor : ConvaiInspectorEditor
    {
        private const string SectionPreset = "Preset";
        private const string SectionAdvanced = "Advanced";

        private SerializedProperty _preset;
        private SerializedProperty _library;
        private SerializedProperty _preserveMissingSlots;
        private int _selectedPresetIndex;

        private static readonly GUIContent RuntimePresetSwapCaption = new("Runtime Preset Swap");

        /// <summary>
        ///     Short enough for the label column: "Keep Unmatched Module Profiles" was cut off beside
        ///     its tick box.
        /// </summary>
        private static readonly GUIContent PreserveMissingSlotsLabel = new(
            "Keep Unmatched Profiles",
            "A feature with no slot in the preset keeps the profile assigned on its own component.");
        private static readonly GUIContent ApplyPresetButton = new(
            "Apply", "Apply the selected preset to this character now.");
        private static readonly GUIContent PresetLabel = new("Embodiment Preset");
        private static readonly GUIContent LibraryLabel = new("Preset Library");

        /// <summary>The worst preset finding, gathered in <see cref="OnRefresh" />.</summary>
        private ConvaiModuleFindingSeverity _presetWorst;

        /// <summary>Whether the binding sits on a Convai Character, resolved in <see cref="OnRefresh" />.</summary>
        private bool _onCharacter = true;

        protected override void OnEnable()
        {
            base.OnEnable();
            _preset = serializedObject.FindProperty("preset");
            _library = serializedObject.FindProperty("library");
            _preserveMissingSlots = serializedObject.FindProperty("preserveMissingSlots");
        }

        // "Embodiment Preset" titles the preset asset's own inspector; this is the component that
        // hands that asset to a character, so it says Binding. The header once read "Character
        // Embodiment Binding", which led with the implementation word the menu grammar guard bans
        // from the menu leaf.
        protected override string Title => "Embodiment Preset Binding";

        protected override string Subtitle => "Preset for this character";

        protected override ConvaiSetupTone Tone => EmbodimentSetupReport.Tone;
        protected override string TroubleshooterModuleId => EmbodimentModuleCatalog.LayerModuleId;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(
            _preset.objectReferenceValue != null, _onCharacter ? _presetWorst : ConvaiModuleFindingSeverity.Error);

        protected override string Purpose => DescribeReach();

        /// <summary>
        ///     Action Needed off a Convai Character, where the body shows a blocking error; otherwise
        ///     not set up without a preset, and with one the preset's own check against this
        ///     character, the same one the preset asset's inspector and the Troubleshooter report.
        /// </summary>
        protected override void OnRefresh()
        {
            var binding = (ConvaiEmbodimentPresetBinding)target;
            _onCharacter = ConvaiCharacterScopeNotice.IsPlaced(binding);
            _presetWorst = binding.Preset == null
                ? ConvaiModuleFindingSeverity.Ok
                : EmbodimentPresetTroubleshooter.Evaluate(binding.Preset, binding.gameObject).WorstSeverity;
        }

        protected override void DrawBody()
        {
            ConvaiCharacterScopeNotice.DrawIfMisplaced((Component)target, Title, _onCharacter);

            DrawPresetSection();
            DrawAdvancedSection();
        }

        /// <summary>
        ///     Names the features this preset reaches, read from the catalog.
        /// </summary>
        /// <remarks>
        ///     This sentence used to list the five features by hand — the exact duplication the module
        ///     catalog exists to remove, and one that would have gone quietly stale the first time a
        ///     feature was added or renamed.
        /// </remarks>
        private static string DescribeReach()
        {
            IReadOnlyList<EmbodimentModuleDescriptor> modules = EmbodimentModuleCatalog.Modules;
            if (modules.Count == 0)
                return "Hands one set of settings to each of this character's features in a single step.";

            var names = new string[modules.Count];
            for (int i = 0; i < modules.Count; i++) names[i] = modules[i].DisplayName;

            string list = names.Length == 1
                ? names[0]
                : string.Join(", ", names, 0, names.Length - 1) + " and " + names[names.Length - 1];

            return $"Hands one set of settings to each of this character's features — {list} — in a " +
                   "single step. A feature with no slot in the preset keeps whatever is on its own " +
                   "component.";
        }

        private void DrawPresetSection()
        {
            DrawSection(SectionPreset, "Preset", ConvaiEditorGlyphs.Profile,
                () => EditorGUILayout.PropertyField(_preset, PresetLabel));
        }

        private void DrawAdvancedSection()
        {
            DrawSection(SectionAdvanced, "Runtime Preset Swap", ConvaiEditorGlyphs.Routing, () =>
            {
                EditorGUILayout.PropertyField(_library, LibraryLabel);
                EditorGUILayout.PropertyField(_preserveMissingSlots, PreserveMissingSlotsLabel);
                DrawRuntimePresetSwap();
            }, defaultExpanded: false);
        }

        private void DrawRuntimePresetSwap()
        {
            var binding = (ConvaiEmbodimentPresetBinding)target;
            ConvaiEmbodimentPresetLibrary library = binding.Library;
            if (library == null)
            {
                Theme.InfoBox("Runtime Preset Swap", "Assign a preset library here only if this character needs to switch embodiment presets during Play Mode.");
                return;
            }

            IReadOnlyList<ConvaiEmbodimentPreset> presets = library.Presets;
            if (presets == null || presets.Count == 0)
            {
                Theme.WarningBox("Runtime Preset Swap", "The assigned preset library has no presets to apply.");
                return;
            }

            Theme.GroupCaption(RuntimePresetSwapCaption);
            if (!EditorApplication.isPlaying)
            {
                Theme.OfflinePlaceholder("Enter Play Mode to switch presets at runtime.");
                return;
            }

            string[] presetIds = BuildPresetIdLabels(presets);
            _selectedPresetIndex = UnityEngine.Mathf.Clamp(_selectedPresetIndex, 0, presets.Count - 1);

            Rect field = Theme.FieldWithActions(ApplyPresetButton, true, null, false, out int clicked);
            _selectedPresetIndex = EditorGUI.Popup(field, "Preset", _selectedPresetIndex, presetIds);

            if (clicked == 0)
            {
                ConvaiEmbodimentPreset selected = presets[_selectedPresetIndex];
                if (selected != null)
                {
                    binding.ApplyPresetById(selected.PresetId);
                }
            }
        }

        private static string[] BuildPresetIdLabels(IReadOnlyList<ConvaiEmbodimentPreset> presets)
        {
            string[] labels = new string[presets.Count];
            for (int i = 0; i < presets.Count; i++)
            {
                ConvaiEmbodimentPreset p = presets[i];
                labels[i] = p != null && !string.IsNullOrWhiteSpace(p.PresetId)
                    ? p.PresetId
                    : $"<null slot {i}>";
            }
            return labels;
        }
    }

    [CustomEditor(typeof(ConvaiConversationFlowController))]
    internal sealed class ConvaiConversationFlowControllerEditor : ConvaiInspectorEditor
    {
        private const string SectionProfile = "Profile";

        private const string ModuleId = Convai.Domain.Embodiment.Modules.ModuleIds.ConversationFlow;

        private SerializedProperty _profile;
        private bool _onCharacter;

        protected override void OnEnable()
        {
            base.OnEnable();
            _profile = serializedObject.FindProperty("profile");
        }

        protected override string Title => EmbodimentModuleCatalog.DescribeModule(ModuleId);

        protected override string Subtitle => "Realtime dialogue state";

        protected override ConvaiSetupTone Tone => EmbodimentSetupReport.Tone;
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, _onCharacter ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Error);

        /// <summary>Resolves placement, which the chip reads, on the template's refresh.</summary>
        protected override void OnRefresh() =>
            _onCharacter = ConvaiCharacterScopeNotice.IsPlaced((Component)target);

        protected override string Purpose => DescribeModule();

        protected override void DrawBody()
        {
            // Once, at the top. This notice used to be drawn here *and* again inside a Validation
            // section, so a misplaced component reported the same problem to the user twice.
            ConvaiCharacterScopeNotice.DrawIfMisplaced((Component)target, Title, _onCharacter);

            DrawProfileSection();
        }

        /// <summary>
        ///     The module's own one-line description, so this inspector cannot drift from the label
        ///     the preset editor and the character map show. It previously carried its own copy,
        ///     which named three of the eight dialogue states.
        /// </summary>
        private static string DescribeModule() =>
            EmbodimentModuleCatalog.TryGet(ModuleId, out EmbodimentModuleDescriptor module)
            && !string.IsNullOrEmpty(module.Description)
                ? module.Description +
                  " Every other feature reads this state to decide how to behave."
                : "Tracks the character's dialogue state so the other features can respond to it.";

        /// <summary>The profile slot, drawn as the first row whether or not one is assigned.</summary>
        private static readonly GUIContent FlowProfileField = new(
            "Flow Profile",
            "The asset holding this character's dialogue-state timing. Can be shared with other " +
            "characters.");

        /// <summary>
        ///     Which flow profile this character runs on, and the field that changes it.
        /// </summary>
        /// <remarks>
        ///     No ownership notice, deliberately: nothing on this inspector writes into the profile,
        ///     so a shared-asset warning here would be an alarm about a write that cannot happen.
        /// </remarks>
        private void DrawProfileSection()
        {
            DrawSection(
                SectionProfile, "Profile", ConvaiEditorGlyphs.Profile,
                () =>
                {
                    ConvaiEditorProfileField.Draw(_profile, FlowProfileField);
                    if (_profile.objectReferenceValue == null)
                        ConvaiSetupStatus.Row(ConvaiModuleFindingSeverity.Warning, "Flow Profile",
                            "none assigned — uses the SDK defaults, which work", Tone);
                },
                summary: ConvaiEditorProfileField.Summarize(_profile.objectReferenceValue));
        }

        private static string SpeechEvidenceLabel(SpeechEvidenceRung rung) => rung switch
        {
            SpeechEvidenceRung.LipSyncPlayback => "Lip Sync",
            SpeechEvidenceRung.AudiblePlayback => "Voice",
            _ => "Service Only"
        };

        private static string SpeechEndedByLabel(SpeechBoundarySource source) => source switch
        {
            SpeechBoundarySource.Voice => "Voice",
            SpeechBoundarySource.Playback => "Lip Sync",
            SpeechBoundarySource.Service => "Service",
            _ => "-"
        };

        private static readonly GUIContent TimeInStateLabel = new("Time In State");
        private static readonly GUIContent EnergyLevelLabel = new("Energy Level");

        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            var driver = (ConvaiConversationFlowController)target;
            DialogueStateReading reading = driver.Current;
            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("State", reading.Primary.ToString(), Theme.AccentBright, 110f);
            Theme.LiveCell("Blend To", reading.BlendTo.ToString(), Theme.TextPrimary, 110f);
            Theme.LiveCell("Blend", reading.BlendWeight.ToString("0.00"), Theme.StatusInfo, 110f);
            EditorGUILayout.EndHorizontal();
            Theme.KeyValueRow(TimeInStateLabel, $"{reading.TimeInState:F1}s");
            Theme.KeyValueRow(EnergyLevelLabel, reading.EnergyLevel.ToString("0.00"));

            // What decided the last turn was over, and by how much the service trailed it. A
            // corrected ending and an ending that was never late look identical on stage; this
            // is the row that tells them apart during a retest.
            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("Heard By", SpeechEvidenceLabel(driver.SpeechEvidence), Theme.TextPrimary, 110f);
            Theme.LiveCell("Ended By", SpeechEndedByLabel(driver.SpeechEndedBy), Theme.TextPrimary, 110f);
            Theme.LiveCell(
                "Service Late",
                driver.LastServiceLagSeconds > 0f
                    ? $"{driver.LastServiceLagSeconds * 1000f:F0} ms"
                    : "-",
                driver.LastServiceLagSeconds > 0f ? Theme.StatusWarn : Theme.StatusInfo,
                110f);
            EditorGUILayout.EndHorizontal();
        }
    }
}
