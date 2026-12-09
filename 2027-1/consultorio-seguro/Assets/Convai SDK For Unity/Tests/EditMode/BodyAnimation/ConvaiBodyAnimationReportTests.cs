using System.Linq;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Runtime.Components;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.BodyAnimation
{
    public sealed class ConvaiBodyAnimationReportTests
    {
        private GameObject _root;
        private Avatar _avatar;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            if (_avatar != null) Object.DestroyImmediate(_avatar);
        }

        [Test]
        public void For_NullController_IsAbsentAndEmpty()
        {
            var report = ConvaiBodyAnimationReport.For((ConvaiBodyAnimationController)null);
            Assert.That(report.IsPresent, Is.False);
            Assert.That(report.Checks, Is.Empty);
            Assert.That(report.IsConfigured, Is.False);
            Assert.That(report.Worst, Is.EqualTo(Severity.Ok));
        }

        [Test]
        public void Worst_IgnoresFindingsUntilConfigured()
        {
            _root = new GameObject("Body Animation Report Test");
            _root.AddComponent<ConvaiCharacter>();
            var animator = _root.AddComponent<Animator>();
            _avatar = HumanoidRigFixture.BuildAvatar(_root);
            animator.avatar = _avatar;
            var report = ConvaiBodyAnimationReport.For(_root.AddComponent<ConvaiBodyAnimationController>());
            Assert.That(report.IsConfigured, Is.False);
            Assert.That(report.Findings.Any(f => f.Id == BodyAnimationFindingIds.NoSet && f.Severity == Severity.Error), Is.True);
            Assert.That(report.Worst, Is.Not.EqualTo(Severity.Error));
            Assert.That(report.ChipFacts.Chip, Is.EqualTo(ConvaiEditorChips.NotSetUp));
        }

        [Test]
        public void DisplayChecks_RaisesOnlyTheContentRowWhenContentIsNeeded()
        {
            var content = new ConvaiSetupFinding(BodyAnimationSetupService.CheckContent, Severity.Info,
                "Content", "Assign content", "Assign", () => { });
            var checks = new[] { content, new ConvaiSetupFinding("other", Severity.Info, "Other", "Other check") };
            Assert.That(ConvaiBodyAnimationReport.DisplayChecks(checks, false), Is.SameAs(checks));
            var rows = ConvaiBodyAnimationReport.DisplayChecks(checks, true);
            Assert.That(rows.Count, Is.EqualTo(2));
            Assert.That(rows[1], Is.EqualTo(checks[1]));
            Assert.That(rows[0].Severity, Is.EqualTo(Severity.Warning));
            Assert.That((rows[0].Id, rows[0].Title, rows[0].Message, rows[0].FixLabel, rows[0].Fix),
                Is.EqualTo((content.Id, content.Title, content.Message, content.FixLabel, content.Fix)));
        }
    }
}
