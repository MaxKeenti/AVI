using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.Emotion.Profiles;
using NUnit.Framework;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.Editor
{
    internal sealed class ConvaiChipFactsTests
    {
        [Test]
        public void Off_BeatsRuntimeAndSetup()
        {
            var facts = new ConvaiChipFacts(true, true, true, true, false, Severity.Error, ConvaiSetupTone.Required);
            AssertChip(facts, ConvaiEditorChips.Off, false);
        }

        [Test]
        public void PlayMode_ReportsRuntimeState()
        {
            void Check(bool started, bool busy, ConvaiEditorChip expected)
            {
                var facts = new ConvaiChipFacts(false, true, started, busy, false, Severity.Error, ConvaiSetupTone.Required);
                AssertChip(facts, expected, false);
            }

            Check(true, true, ConvaiEditorChips.Live);
            Check(true, false, ConvaiEditorChips.Idle);
            Check(false, true, ConvaiEditorChips.Inactive);
        }

        [Test]
        public void Blocked_BeatsNotSetUp()
        {
            AssertChip(Setup(false, Severity.Error), ConvaiEditorChips.ActionNeeded, true);
        }

        [Test]
        public void NotSetUp_BeatsAWarning()
        {
            AssertChip(Setup(false, Severity.Warning), ConvaiEditorChips.NotSetUp, true);
        }

        [Test]
        public void Warning_DependsOnTone()
        {
            AssertChip(Setup(true, Severity.Warning), ConvaiEditorChips.NeedsAttention, true);
            AssertChip(Setup(true, Severity.Warning, ConvaiSetupTone.Optional), ConvaiEditorChips.Ready, false);
        }

        private static ConvaiChipFacts Setup(bool configured, Severity worst, ConvaiSetupTone tone = ConvaiSetupTone.Required) =>
            new(false, false, false, false, configured, worst, tone);

        private static void AssertChip(ConvaiChipFacts facts, ConvaiEditorChip chip, bool reportsSetupWork)
        {
            Assert.That(facts.Chip, Is.EqualTo(chip));
            Assert.That(facts.ReportsSetupWork, Is.EqualTo(reportsSetupWork), chip.Content.text);
        }

        [Test]
        public void For_DisabledBehaviour_IsOff()
        {
            var root = new GameObject("Chip Test");
            try
            {
                var light = root.AddComponent<Light>();
                light.enabled = false;
                ConvaiChipFacts Read() => ConvaiChipFacts.For(light, true, true, Severity.Ok, ConvaiSetupTone.Required);
                AssertChip(Read(), ConvaiEditorChips.Off, false);
                light.enabled = true;
                AssertChip(Read(), ConvaiEditorChips.Ready, false);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void For_DisabledBehaviourWithABlocker_ReportsTheBlocker()
        {
            var root = new GameObject("Chip Test");
            try
            {
                var light = root.AddComponent<Light>();
                light.enabled = false;
                AssertChip(ConvaiChipFacts.For(light, true, false, Severity.Error, ConvaiSetupTone.Optional),
                    ConvaiEditorChips.ActionNeeded, true);
                AssertChip(ConvaiChipFacts.For(light, true, false, Severity.Error, ConvaiSetupTone.Optional, switchedOff: true),
                    ConvaiEditorChips.Off, false);
                AssertChip(ConvaiChipFacts.For(light, true, true, Severity.Warning, ConvaiSetupTone.Optional),
                    ConvaiEditorChips.Off, false);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void For_Asset_ReadsTheSetupVerdict()
        {
            var profile = ScriptableObject.CreateInstance<ConvaiEmotionProfile>();
            try
            {
                AssertChip(ConvaiChipFacts.For(profile, false, false, Severity.Ok, ConvaiSetupTone.Required),
                    ConvaiEditorChips.NotSetUp, true);
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }
    }
}
