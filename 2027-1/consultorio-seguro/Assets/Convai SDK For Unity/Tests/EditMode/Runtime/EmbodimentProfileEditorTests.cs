using System.Collections.Generic;
using Convai.Editor.Embodiment.Inspectors;
using Convai.Modules.Embodiment.Presets;
using Convai.Modules.ConversationFlow.Profiles;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor.Inspectors;
using Convai.Modules.Emotion.Editor;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Emotion.Taxonomy;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Convai.Editor.Embodiment.Setup;
using Convai.Domain.Embodiment.Modules;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class EmbodimentProfileEditorTests
    {
        [Test]
        public void EmbodimentProfileAssets_CreateConvaiEmbodimentEditors()
        {
            AssertUsesEditor<ConvaiEmbodimentPresetLibraryInspector>(ScriptableObject.CreateInstance<ConvaiEmbodimentPresetLibrary>());
            AssertUsesEditor<ConvaiEmbodimentPresetInspector>(ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>());
            AssertUsesEditor<ConversationFlowProfileInspector>(ScriptableObject.CreateInstance<ConvaiConversationFlowProfile>());
            AssertUsesEditor<EmotionProfileInspector>(ScriptableObject.CreateInstance<ConvaiEmotionProfile>());
            AssertUsesEditor<EmotionTaxonomyAssetInspector>(ScriptableObject.CreateInstance<EmotionTaxonomyAsset>());
            AssertUsesEditor<ConvaiGazeProfileInspector>(ScriptableObject.CreateInstance<ConvaiGazeProfile>());
            AssertUsesEditor<BodyAnimationProfileInspector>(ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>());
        }

        [Test]
        public void EmbodimentProfileEditors_ExposeStableSectionIds()
        {
            Assert.AreEqual("Presets", ConvaiEmbodimentPresetLibraryInspector.SectionPresets);
            Assert.AreEqual("Identity", ConvaiEmbodimentPresetInspector.SectionIdentity);
            // The emotion profile's thirteen engineering-named sections became nine named after
            // what the user is trying to do, and they now live on the shared section table both
            // the inspector and the Emotion editor window render.
            Assert.AreEqual("Personality", EmotionConfigSections.Sections[0].Id);
            Assert.AreEqual("RestingMood", EmotionConfigSections.Sections[1].Id);
            // The gaze profile's eleven engineering-named sections became six named after what the
            // user is trying to do; "StatePolicies" folded into "Personality".
            Assert.AreEqual("Personality", ConvaiGazeProfileInspector.SectionPersonality);
            Assert.AreEqual("Content", BodyAnimationProfileInspector.SectionContent);
        }

        [Test]
        public void PresetTroubleshooter_DetectsDuplicateEmptyNullAndWrongType()
        {
            // Rewritten for the catalog-backed troubleshooter that replaced the hand-written
            // module map. That map was missing two entries, which is why the shipped sample preset
            // reported its own correct body-language slot as an unrecognized module.
            var flow = ScriptableObject.CreateInstance<ConvaiConversationFlowProfile>();
            var emotion = ScriptableObject.CreateInstance<ConvaiEmotionProfile>();
            var preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();
            try
            {
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new("convai.conversation-flow", flow),
                    new("convai.conversation-flow", flow),
                    new(string.Empty, flow),
                    new("convai.emotion", null),
                    new("convai.body-animation", emotion),
                });

                EmbodimentSetupReport report = EmbodimentPresetTroubleshooter.Evaluate(preset);

                Assert.IsTrue(HasFinding(report, "preset.slot-duplicate"), "duplicate feature not reported");
                Assert.IsTrue(HasFinding(report, "preset.slot-no-module"), "empty feature not reported");
                Assert.IsTrue(HasFinding(report, "preset.slot-no-profile"), "missing settings not reported");
                Assert.IsTrue(HasFinding(report, "preset.slot-wrong-type"), "wrong settings type not reported");
                Assert.IsTrue(report.HasBlocker, "these problems must block, not merely warn");
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(flow);
                Object.DestroyImmediate(emotion);
            }
        }

        [Test]
        public void PresetTroubleshooter_ReportsDuplicateModuleIdsIgnoringCase()
        {
            // The binding resolves slots case-insensitively, so a differently cased repeat is
            // still ignored at runtime and must be flagged here.
            var preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();
            try
            {
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(ModuleIds.Emotion, null),
                    new(ModuleIds.Emotion.ToUpperInvariant(), null),
                });

                EmbodimentSetupReport report = EmbodimentPresetTroubleshooter.Evaluate(preset);

                Assert.IsTrue(HasFinding(report, "preset.slot-duplicate"), "differently cased duplicate not reported");
            }
            finally
            {
                Object.DestroyImmediate(preset);
            }
        }

        [Test]
        public void PresetTroubleshooter_AcceptsEveryShippedModuleId()
        {
            // The regression guard for the drift that shipped: every id in ModuleIds must be a
            // feature the catalog knows, or a preset using it renders a false warning.
            var preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();
            try
            {
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(ModuleIds.ConversationFlow, null),
                    new(ModuleIds.Emotion, null),
                    new(ModuleIds.Gaze, null),
                    new(ModuleIds.BodyAnimation, null),
                    new(ModuleIds.BodyLanguage, null),
                });

                EmbodimentSetupReport report = EmbodimentPresetTroubleshooter.Evaluate(preset);

                Assert.IsFalse(HasFinding(report, "preset.slot-unknown-module"),
                    "a shipped ModuleIds constant was not recognized by the catalog");
                Assert.IsFalse(report.HasBlocker);
            }
            finally
            {
                Object.DestroyImmediate(preset);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PresetFixAll_PreservesUnknownModuleSuggestions(bool withError)
        {
            var preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();
            try
            {
                var unknown = new EmbodimentProfileSlot("customer.uninstalled-feature", null);
                var slots = new List<EmbodimentProfileSlot> { unknown };
                if (withError) slots.Insert(0, new EmbodimentProfileSlot(string.Empty, null));
                preset.SetProfileSlots(slots);

                EmbodimentSetupReport report = EmbodimentPresetTroubleshooter.Evaluate(preset);
                Assert.That(report.Findings.Count, Is.EqualTo(withError ? 2 : 1));
                Assert.That(report.HasFixes, Is.EqualTo(withError));
                Assert.That(report.FixableCount, Is.EqualTo(withError ? 1 : 0));
                var suggestion = report.Findings[report.Findings.Count - 1];
                Assert.That(suggestion.Id, Is.EqualTo("preset.slot-unknown-module"));
                Assert.That(suggestion.FixLabel, Is.EqualTo("Remove Entry"));
                Assert.That(suggestion.IsFixable, Is.True);

                Assert.That(EmbodimentPresetTroubleshooter.ApplyAllFixes(report), Is.EqualTo(withError ? 1 : 0));
                Assert.That(preset.ProfileSlots, Has.Count.EqualTo(1));
                Assert.That(preset.ProfileSlots[0], Is.SameAs(unknown));

                // The explicit row action still removes the suggestion after a fresh inspection.
                EmbodimentPresetTroubleshooter.Evaluate(preset).Findings[0].Fix();
                Assert.That(preset.ProfileSlots, Is.Empty);
            }
            finally { Object.DestroyImmediate(preset); }
        }

        private static bool HasFinding(EmbodimentSetupReport report, string id)
        {
            for (int i = 0; i < report.Findings.Count; i++)
                if (report.Findings[i].Id == id) return true;
            return false;
        }

        private static void AssertUsesEditor<TEditor>(ScriptableObject target) where TEditor : UnityEditor.Editor
        {
            UnityEditor.Editor editor = null;
            try
            {
                editor = UnityEditor.Editor.CreateEditor(target);
                Assert.IsNotNull(editor, $"No editor created for {target.GetType().Name}");
                Assert.AreEqual(
                    typeof(TEditor), editor.GetType(),
                    $"{target.GetType().Name} used {editor.GetType().FullName}");
            }
            finally
            {
                if (editor != null)
                    Object.DestroyImmediate(editor);
                if (target != null)
                    Object.DestroyImmediate(target);
            }
        }
    }
}
