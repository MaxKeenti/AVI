using System.Collections.Generic;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Feel mode: the archetype cards and personality sliders the inspector shows, plus the
    ///     complete ~100-field behavior config in its ten named sections
    ///     (<see cref="BodyAnimationConfigSections" />). The inspector shows three sliders; this
    ///     shows what those sliders actually move, and everything they do not (
    ///     drawing on the §A3 sectioning table).
    /// </summary>
    internal sealed partial class ConvaiBodyAnimationEditorWindow
    {
        private const string FeelSectionHost = "ConvaiBodyAnimationEditorWindow.Feel";

        private readonly List<ConvaiBodyAnimationFeature> _settingFeatures = new(4);

        private void DrawFeelMode()
        {
            ConvaiBodyAnimationConfig config = BodyAnimationPersonality.ResolveConfig(Target);
            GUILayout.Space(ConvaiEditorTheme.SpaceS);
            if (config == null)
            {
                BodyAnimationPersonality.DrawNoConfig(Target);
                return;
            }

            ConvaiEditorTheme.WrappedLabel(BodyAnimationEditorStrings.FeelIntro, ConvaiEditorTheme.MutedWrapped);
            GUILayout.Space(ConvaiEditorTheme.SpaceS);
            // Use the same availability computation as Edit Mode and the built runtime.
            BodyAnimationFeatureAvailability availability = BodyAnimationFeatureAvailability.Compute(Target.AnimationSet, config);
            _settingFeatures.Clear();
            ConvaiBodyAnimationFeatures.DescribeSettings(in availability, _settingFeatures);
            DrawFullConfigSurface(config, Target, _settingFeatures);
        }

        /// <summary>
        ///     Every serialized field, grouped by <see cref="BodyAnimationConfigSections.Sections" />.
        ///     A setting whose behaviour needs attention on this set
        ///     gets its <see cref="ConvaiBodyAnimationFeatures" /> note under it.
        /// </summary>
        private static void DrawFullConfigSurface(
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationController owner,
            List<ConvaiBodyAnimationFeature> settingFeatures)
        {
            // The window edits the same config the inspector does, so it has to make the same
            // promise: a character still on the SDK's shipped settings gets its own copy the moment
            // anything here changes. A surface that forgot would write to the package instead.
            using var edit = ConvaiOwnedEdit.Begin(config, owner, BodyAnimationPersonality.Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);

            SerializedObject serialized = edit.Serialized;

            BodyAnimationPersonality.DrawSharingNotice(config, owner);
            BodyAnimationConfigSection[] sections = BodyAnimationConfigSections.Sections;
            for (int s = 0; s < sections.Length; s++)
            {
                BodyAnimationConfigSection section = sections[s];
                ConvaiEditorSections.Draw(
                    FeelSectionHost, section.Id, section.Title, ConvaiEditorGlyphs.Profile,
                    () =>
                    {
                        ConvaiEditorTheme.WrappedLabel(section.Summary, ConvaiEditorTheme.SectionSummary);
                        GUILayout.Space(ConvaiEditorTheme.SpaceXS);
                        DrawSectionFields(serialized, section, settingFeatures, config, owner);
                    },
                    section.ExpandedByDefault);
            }
        }

        private static void DrawSectionFields(
            SerializedObject serialized, BodyAnimationConfigSection section, List<ConvaiBodyAnimationFeature> settingFeatures,
            ConvaiBodyAnimationConfig config, ConvaiBodyAnimationController owner)
        {
            using var block = section.Id == BodyAnimationConfigSections.Personality
                ? BodyAnimationPersonality.BeginBlock(config, owner, drawNotice: false) : default;
            string[] fields = section.Fields;
            for (int i = 0; i < fields.Length; i++)
            {
                string fieldName = fields[i];
                SerializedProperty property = serialized.FindProperty(fieldName);
                if (property == null) continue;

                EditorGUILayout.PropertyField(property, BodyAnimationConfigLabels.For(property), true);
                DrawFeatureStatusNote(fieldName, settingFeatures);
            }
        }

        /// <summary>
        ///     States the effect a content-gated setting will actually have on THIS set, right
        ///     under the setting itself: on with nothing to play, content behind a switch that is
        ///     off, or a fallback running. Silent for a working feature, one that is off by choice,
        ///     and every field no feature row names.
        /// </summary>
        private static void DrawFeatureStatusNote(string fieldName, List<ConvaiBodyAnimationFeature> settingFeatures)
        {
            for (int i = 0; i < settingFeatures.Count; i++)
            {
                ConvaiBodyAnimationFeature feature = settingFeatures[i];
                if (feature.SettingField != fieldName) continue;

                if (feature.State == BodyAnimationFeatureStateKind.NeedsContent ||
                    feature.State == BodyAnimationFeatureStateKind.ContentIdle ||
                    feature.State == BodyAnimationFeatureStateKind.FallbackTier)
                    ConvaiEditorTheme.FieldCaption(feature.Message);
                return;
            }
        }
    }
}
