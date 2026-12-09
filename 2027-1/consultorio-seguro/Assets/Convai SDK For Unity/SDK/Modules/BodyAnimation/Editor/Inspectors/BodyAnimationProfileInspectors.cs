using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Data;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor.Inspectors
{
    [CustomEditor(typeof(ConvaiBodyAnimationProfile))]
    internal sealed class BodyAnimationProfileInspector : ConvaiEmbodimentProfileEditorBase<ConvaiBodyAnimationProfile>
    {
        internal const string SectionContent = "Content";
        internal const string SectionRuntime = "Runtime";
        private readonly ConvaiSetupFinding[] _checks = new ConvaiSetupFinding[2];

        /// <summary>The field's own name, "Auto Create Conversation Flow", ran past the label column.</summary>
        private static readonly GUIContent AutoCreateConversationFlowLabel = new(
            "Auto-Add Conversation Flow",
            "When this character has nothing tracking the conversation, Body Animation adds a " +
            "Conversation Flow component at runtime so Speaking drives the talk layer. Turning it off " +
            "only stops Body Animation from asking — another feature that needs the conversation " +
            "state, such as Gaze, still adds one. An IConversationFlowSource you register yourself " +
            "is always used as-is.");

        protected override string HeaderTitle => "Body Animation Profile";
        protected override string HeaderSubtitle => "Animation content routing";
        protected override ConvaiSetupTone Tone => ConvaiBodyAnimationReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(Profile.AnimationSet != null,
            Profile.Config == null ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok);
        protected override string Purpose =>
            "Pairs an Animation Set with a Body Animation Config, so a character or an Embodiment Preset gets both in one slot.";

        protected override void DrawProfileInspector()
        {
            DrawSection(SectionContent, "Content", ConvaiEditorGlyphs.Content,
                () => DrawProperties(Find("_animationSet")));

            DrawSection(SectionRuntime, "Runtime", ConvaiEditorGlyphs.Animator, () =>
            {
                DrawProperties(Find("_config"));
                SerializedProperty autoCreateFlow = Find("_autoCreateConversationFlow");
                if (autoCreateFlow != null)
                    EditorGUILayout.PropertyField(autoCreateFlow, AutoCreateConversationFlowLabel);
            });

            DrawSetupCheck(_checks);
        }

        protected override void OnRefresh()
        {
            var set = Profile.AnimationSet;
            var config = Profile.Config;
            _checks[0] = new ConvaiSetupFinding("set", set != null ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning,
                "Animation Set", set != null ? set.name : "none — a character on this profile stays still; assign a Body Animation Set");
            _checks[1] = new ConvaiSetupFinding("config", config != null ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning,
                "Config", config != null ? config.name : "none — uses the SDK defaults, which work");
        }
    }

    /// <summary>
    ///     Inspector for <see cref="ConvaiBodyAnimationConfig" />. Renders the shared section table
    ///     from <see cref="BodyAnimationConfigSections" />, so every one of the asset's ~90 settings
    ///     has a named, plain-worded home — and so this inspector and the Body Animation editor
    ///     window can never drift apart.
    /// </summary>
    /// <remarks>
    ///     What this replaces: five hand-curated sections covering about a third of the fields, with
    ///     the remainder behind an "All Runtime Fields" raw property iterator. Everything that makes
    ///     a character feel like a person lived in that dump.
    /// </remarks>
    [CustomEditor(typeof(ConvaiBodyAnimationConfig))]
    internal sealed class BodyAnimationConfigInspector : ConvaiEmbodimentProfileEditorBase<ConvaiBodyAnimationConfig>
    {
        protected override string HeaderTitle => "Body Animation Config";
        protected override string HeaderSubtitle => "How this character behaves";

        protected override string Purpose =>
            "Shapes behavior only: timings, gait choices and feature toggles. Animation content " +
            "lives in the Body Animation Set, so one config can be shared by characters that should " +
            "act alike.";

        private static GUIStyle SummaryStyle => ConvaiEditorTheme.CaptionWrapped;

        protected override void DrawProfileInspector()
        {
            for (int i = 0; i < BodyAnimationConfigSections.Sections.Length; i++)
                DrawConfigSection(BodyAnimationConfigSections.Sections[i]);
        }

        private void DrawConfigSection(BodyAnimationConfigSection section)
        {
            DrawSection(section.Id, section.Title, IconFor(section.Id), () =>
            {
                if (!string.IsNullOrEmpty(section.Summary))
                    ConvaiEditorTheme.WrappedLabel(section.Summary, SummaryStyle);

                using var block = section.Id == BodyAnimationConfigSections.Personality
                    ? BodyAnimationPersonality.BeginBlock((ConvaiBodyAnimationConfig)target, null) : default;

                for (int i = 0; i < section.Fields.Length; i++)
                {
                    SerializedProperty property = Find(section.Fields[i]);
                    if (property == null) continue;

                    EditorGUILayout.PropertyField(property, BodyAnimationConfigLabels.For(property), true);
                }
            }, section.ExpandedByDefault);
        }

        private static string IconFor(string sectionId) => sectionId switch
        {
            BodyAnimationConfigSections.Personality => ConvaiEditorGlyphs.Profile,
            BodyAnimationConfigSections.Talking => ConvaiEditorGlyphs.Content,
            BodyAnimationConfigSections.TalkingWhileWalking => ConvaiEditorGlyphs.Motion,
            BodyAnimationConfigSections.ListeningThinking => ConvaiEditorGlyphs.Discovery,
            BodyAnimationConfigSections.Reacting => ConvaiEditorGlyphs.Reaction,
            BodyAnimationConfigSections.Presence => ConvaiEditorGlyphs.Range,
            BodyAnimationConfigSections.Walking => ConvaiEditorGlyphs.Motion,
            BodyAnimationConfigSections.Transitions => ConvaiEditorGlyphs.Routing,
            BodyAnimationConfigSections.CoSpeechGestures => ConvaiEditorGlyphs.Contract,
            BodyAnimationConfigSections.Integration => ConvaiEditorGlyphs.Contract,
            _ => ConvaiEditorGlyphs.Validation
        };
    }
}
