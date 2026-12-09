using System.Collections.Generic;
using System.Linq;
using Convai.Editor.Diagnostics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Editor;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.Gaze
{
    public sealed class ConvaiGazeReportTests
    {
        private GameObject _root;

        private ConvaiGazeController BuildCharacter()
        {
            _root = new GameObject("Gaze Report Test");
            _root.AddComponent<ConvaiCharacter>();
            return _root.AddComponent<ConvaiGazeController>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
        }

        [Test]
        public void For_NullController_IsAbsentAndEmpty()
        {
            foreach (var report in new[] { ConvaiGazeReport.For((ConvaiGazeController)null), ConvaiGazeReport.For((GameObject)null) })
            {
                Assert.That(report.IsPresent, Is.False);
                Assert.That(report.IsConfigured, Is.False);
                Assert.That(report.Preflight.Checks, Is.Empty);
                Assert.That(report.Findings, Is.Empty);
                Assert.That(report.Worst, Is.EqualTo(Severity.Ok));
            }
        }

        [Test]
        public void For_HeadlessCharacter_BlocksInChecksAndFindings()
        {
            var report = ConvaiGazeReport.For(BuildCharacter());
            Assert.That(report.Preflight.HasBlocker, Is.True);
            Assert.That(report.Worst, Is.EqualTo(Severity.Error));
            Assert.That(report.Findings.Any(f => f.Title == "Head Bone" && f.Severity == Severity.Error), Is.True);
        }

        [Test]
        public void Findings_MatchTheTroubleshooterOverOneGather()
        {
            var controller = BuildCharacter();
            var expected = new List<ConvaiSetupFinding>();
            GazeSetupTroubleshooter.Evaluate(controller, GazeSetupService.Gather(controller), expected);
            var report = ConvaiGazeReport.For(controller);
            Assert.That(report.Findings.Select(f => (f.Id, f.Title, f.Severity)),
                Is.EqualTo(expected.Select(f => (f.Id, f.Title, f.Severity))));
        }
    }
}
