using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.Editor
{
    internal sealed class ConvaiTroubleshooterViewTests
    {
        private GameObject _character;

        [SetUp]
        public void SetUp() => _character = new GameObject("Setup Summary Test");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_character);

        private ConvaiTroubleshooterView View(params ConvaiSetupHealthResult[] results) =>
            ConvaiTroubleshooterView.Build(new ConvaiSetupHealthSnapshot(_character, results, 0d));

        private static ConvaiSetupHealthResult WithFixes(Severity severity, ConvaiSetupTone tone)
        {
            var findings = new[]
            {
                new ConvaiSetupFinding("a", severity, "First", "First finding", "Fix", () => { }),
                new ConvaiSetupFinding("b", severity, "Second", "Second finding", "Fix", () => { })
            };
            return new ConvaiSetupHealthResult(tone.ToString(), "Feature", ConvaiCapabilityReadiness.Working,
                "Summary", blocker: null, findings: findings, order: 100, tone: tone);
        }

        [Test]
        public void FixAll_LeavesOutSuggestions()
        {
            var view = View(WithFixes(Severity.Warning, ConvaiSetupTone.Optional),
                WithFixes(Severity.Error, ConvaiSetupTone.Required));
            Assert.That(view.FixAllButton.text, Does.EndWith("Fix All (2)"));
        }

        [Test]
        public void FixAll_CollectsOnlyFixableWorkAcrossModulesInDisplayOrder()
        {
            ConvaiSetupFinding Fix(string id, Severity severity) =>
                new(id, severity, id, "Finding", "Fix", () => { });
            var optional = new ConvaiSetupHealthResult("optional", "Optional", ConvaiCapabilityReadiness.Working,
                "Summary", blocker: null, findings: new[]
                {
                    Fix("suggestion", Severity.Warning),
                    Fix("blocker", Severity.Error),
                    Fix("note", Severity.Info)
                }, order: 100, tone: ConvaiSetupTone.Optional);
            var required = new ConvaiSetupHealthResult("required", "Required", ConvaiCapabilityReadiness.Blocked,
                "Summary", findings: new[]
                {
                    Fix("review", Severity.Warning),
                    new ConvaiSetupFinding("manual", Severity.Error, "Manual", "Fix in the scene"),
                    Fix("passed", Severity.Ok),
                    Fix("repair", Severity.Error)
                });
            var snapshot = new ConvaiSetupHealthSnapshot(_character, new[] { optional, required }, 0d);
            var fixes = ConvaiTroubleshooterWindow.CollectFixes(snapshot);
            Assert.That(fixes.Select(f => f.Id), Is.EqualTo(new[] { "blocker", "review", "repair" }));
        }

        [Test]
        public void HeroChip_IgnoresSuggestions()
        {
            var view = View(WithFixes(Severity.Warning, ConvaiSetupTone.Optional));
            Assert.That(view.Chip.text, Is.EqualTo(ConvaiEditorChips.Ready.Content.text));
            Assert.That(view.ChipTint, Is.EqualTo(ConvaiEditorChips.Ready.Tint));
        }

        [Test]
        public void ModuleSummary_ReadsSuggestedForSuggestionsOnly()
        {
            var view = View(WithFixes(Severity.Warning, ConvaiSetupTone.Optional));
            Assert.That(view.Modules[0].Summary, Is.EqualTo("Suggested"));
        }
    }
}
