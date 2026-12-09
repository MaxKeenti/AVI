using System;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Tests.EditMode.Editor
{
    [TestFixture]
    internal class ConvaiSetupStatusTests
    {
        [Test]
        public void FindingBoxes_UseInformationalSuggestionsAndKeepErrorsBlocking()
        {
            Assert.That(ConvaiSetupStatus.BoxTint(Severity.Warning, ConvaiSetupTone.Optional), Is.EqualTo(Theme.StatusInfo));
            Assert.That(ConvaiSetupStatus.Glyph(Severity.Warning, ConvaiSetupTone.Optional), Is.EqualTo(ConvaiEditorGlyphs.Status.Info));
            Assert.That(ConvaiSetupStatus.BoxTint(Severity.Warning, ConvaiSetupTone.Required), Is.EqualTo(Theme.StatusWarn));
            Assert.That(ConvaiSetupStatus.BoxTint(Severity.Info, ConvaiSetupTone.Optional), Is.EqualTo(Theme.StatusInfo));
            foreach (ConvaiSetupTone tone in Enum.GetValues(typeof(ConvaiSetupTone)))
            {
                Assert.That(ConvaiSetupStatus.BoxTint(Severity.Error, tone), Is.EqualTo(Theme.StatusError));
                Assert.That(ConvaiSetupStatus.Glyph(Severity.Error, tone), Is.EqualTo(ConvaiEditorGlyphs.Status.Fail));
            }
        }

        [Test]
        public void RequiredRows_UseTheCoreSetupVocabulary()
        {
            AssertRow(Severity.Ok, ConvaiSetupTone.Required, Theme.StatusReady, null);
            AssertRow(Severity.Info, ConvaiSetupTone.Required, Theme.StatusReady, null);
            AssertRow(Severity.Warning, ConvaiSetupTone.Required, Theme.StatusWarn, "Check this");
            AssertRow(Severity.Error, ConvaiSetupTone.Required, Theme.StatusError, "Blocked");
        }

        [Test]
        public void OptionalRows_PresentWarningsAsSuggestions()
        {
            AssertRow(Severity.Ok, ConvaiSetupTone.Optional, Theme.StatusReady, null);
            AssertRow(Severity.Info, ConvaiSetupTone.Optional, Theme.StatusIdle, "Optional");
            AssertRow(Severity.Warning, ConvaiSetupTone.Optional, Theme.StatusInfo, "Suggested");
            AssertRow(Severity.Error, ConvaiSetupTone.Optional, Theme.StatusError, "Blocked");
        }

        private static void AssertRow(Severity severity, ConvaiSetupTone tone, Color tint, string word)
        {
            Assert.That(ConvaiSetupStatus.Tint(severity, tone), Is.EqualTo(tint), severity.ToString());
            Assert.That(ConvaiSetupStatus.Word(severity, tone), Is.EqualTo(word), severity.ToString());
        }

        [Test]
        public void Worst_WithoutFindings_IsOk()
        {
            Assert.That(ConvaiSetupStatus.Worst(null), Is.EqualTo(Severity.Ok));
            Assert.That(ConvaiSetupStatus.Worst(Array.Empty<ConvaiSetupFinding>()), Is.EqualTo(Severity.Ok));
        }

        [TestCase(Severity.Ok, Severity.Ok, Severity.Ok)]
        [TestCase(Severity.Info, Severity.Info, Severity.Ok)]
        [TestCase(Severity.Warning, Severity.Info, Severity.Warning, Severity.Ok)]
        [TestCase(Severity.Error, Severity.Warning, Severity.Error, Severity.Info)]
        public void Worst_ReturnsHighestSeverity(Severity expected, params Severity[] severities)
        {
            var findings = Array.ConvertAll(severities, severity => new ConvaiSetupFinding("id", severity, "title", "message"));
            Assert.That(ConvaiSetupStatus.Worst(findings), Is.EqualTo(expected));
        }

        [Test]
        public void Worst_CountsFindingsOnlyOnceConfigured()
        {
            var checks = new[] { new ConvaiSetupFinding("check", Severity.Info, "Check", "") };
            var findings = new[] { new ConvaiSetupFinding("finding", Severity.Error, "Finding", "") };
            Assert.That(ConvaiSetupStatus.Worst(checks, findings, false), Is.EqualTo(Severity.Info));
            Assert.That(ConvaiSetupStatus.Worst(checks, findings, true), Is.EqualTo(Severity.Error));
            checks[0] = new ConvaiSetupFinding("check", Severity.Error, "Check", "");
            findings[0] = new ConvaiSetupFinding("finding", Severity.Warning, "Finding", "");
            Assert.That(ConvaiSetupStatus.Worst(checks, findings, false), Is.EqualTo(Severity.Error));
            Assert.That(ConvaiSetupStatus.Worst(null, null, true), Is.EqualTo(Severity.Ok));
        }

        [Test]
        public void Chip_ReflectsABlockerThenConfigurationThenWorstSeverity()
        {
            Assert.That(ConvaiSetupStatus.Chip(false, Severity.Error), Is.EqualTo(ConvaiEditorChips.ActionNeeded));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Error), Is.EqualTo(ConvaiEditorChips.ActionNeeded));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Warning), Is.EqualTo(ConvaiEditorChips.NeedsAttention));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Info), Is.EqualTo(ConvaiEditorChips.Ready));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Ok), Is.EqualTo(ConvaiEditorChips.Ready));
        }

        [Test]
        public void OptionalChip_TreatsAWarningAsAnOffer()
        {
            Assert.That(ConvaiSetupStatus.Chip(false, Severity.Warning, ConvaiSetupTone.Optional), Is.EqualTo(ConvaiEditorChips.NotSetUp));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Error, ConvaiSetupTone.Optional), Is.EqualTo(ConvaiEditorChips.ActionNeeded));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Warning, ConvaiSetupTone.Optional), Is.EqualTo(ConvaiEditorChips.Ready));
            Assert.That(ConvaiSetupStatus.Chip(true, Severity.Info, ConvaiSetupTone.Optional), Is.EqualTo(ConvaiEditorChips.Ready));
        }

        [Test]
        public void SectionAccent_WarnsOnlyForWhatNeedsAttentionInTheToneAndShowsAnErrorAsAnError()
        {
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Ok), Is.Null);
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Info), Is.Null);
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Warning), Is.EqualTo(Theme.StatusWarn));
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Error), Is.EqualTo(Theme.StatusError));
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Warning, ConvaiSetupTone.Optional), Is.Null);
            Assert.That(ConvaiSetupStatus.SectionAccent(Severity.Error, ConvaiSetupTone.Optional), Is.EqualTo(Theme.StatusError));
        }

        [Test]
        public void TryGetAction_OffersNoActionForACheckThatPassed()
        {
            Action fix = () => { };
            Action open = () => { };

            Assert.That(ConvaiSetupStatus.TryGetAction(
                new ConvaiSetupFinding("id", Severity.Ok, "title", "message", "Set Up", fix), out _, out _), Is.False);
            Assert.That(ConvaiSetupStatus.TryGetAction(
                new ConvaiSetupFinding("id", Severity.Ok, "title", "message", openLabel: "Open", open: open), out _, out _), Is.False);

            Assert.That(ConvaiSetupStatus.TryGetAction(
                new ConvaiSetupFinding("id", Severity.Warning, "title", "message", "Enable", fix), out string label, out Action action), Is.True);
            Assert.That(label, Is.EqualTo("Enable"));
            Assert.That(action, Is.SameAs(fix));

            Assert.That(ConvaiSetupStatus.TryGetAction(
                new ConvaiSetupFinding("id", Severity.Info, "title", "message", openLabel: "Open", open: open), out label, out action), Is.True);
            Assert.That(label, Is.EqualTo("Open"));
            Assert.That(action, Is.SameAs(open));
        }

        [Test]
        public void Glyph_GivesEachSeverityItsStatusMark()
        {
            Assert.That(ConvaiSetupStatus.Glyph(Severity.Ok), Is.EqualTo(ConvaiEditorGlyphs.Status.Ok));
            Assert.That(ConvaiSetupStatus.Glyph(Severity.Info), Is.EqualTo(ConvaiEditorGlyphs.Status.Info));
            Assert.That(ConvaiSetupStatus.Glyph(Severity.Warning), Is.EqualTo(ConvaiEditorGlyphs.Status.Warn));
            Assert.That(ConvaiSetupStatus.Glyph(Severity.Error), Is.EqualTo(ConvaiEditorGlyphs.Status.Fail));
        }
    }
}
