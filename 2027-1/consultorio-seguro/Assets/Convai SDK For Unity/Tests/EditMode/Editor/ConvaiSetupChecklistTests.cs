using System;
using System.Linq;
using Convai.Editor.Diagnostics;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.Editor
{
    internal sealed class ConvaiSetupChecklistTests
    {
        [TestCase(1, "One Thing Needs You First")]
        [TestCase(3, "3 Things Need You First")]
        public void BlockerTitle_CountsTheBlockingRows(int count, string expected) =>
            Assert.That(ConvaiSetupChecklist.BlockerTitle(count), Is.EqualTo(expected));

        [TestCase(Severity.Error, ConvaiSetupTone.Optional, "Action Needed")]
        [TestCase(Severity.Warning, ConvaiSetupTone.Required, "Needs Attention")]
        [TestCase(Severity.Warning, ConvaiSetupTone.Optional, "Suggested")]
        [TestCase(Severity.Info, ConvaiSetupTone.Required, "Ready")]
        [TestCase(Severity.Ok, ConvaiSetupTone.Required, "Ready")]
        public void Summary_FollowsTheWorstRowInTheTone(Severity severity, ConvaiSetupTone tone, string expected)
        {
            var rows = new[] { new ConvaiSetupFinding("id", severity, "Check", "") };
            Assert.That(ConvaiSetupChecklist.Summary(rows, tone), Is.EqualTo(expected));
        }

        [TestCase(Severity.Info, false)]
        [TestCase(Severity.Ok, false)]
        [TestCase(Severity.Warning, true)]
        [TestCase(Severity.Error, true)]
        public void HasIssue_IgnoresInfoAndOk(Severity severity, bool expected)
        {
            var rows = new[] { new ConvaiSetupFinding("id", severity, "Check", "") };
            Assert.That(ConvaiSetupChecklist.HasIssue(rows), Is.EqualTo(expected));
        }

        [Test]
        public void OffersButton_FollowsSeverityAndTheSetupAction()
        {
            ConvaiSetupFinding Fixable(Severity severity) => new("id", severity, "Check", "", "Fix", () => { });
            Assert.That(ConvaiSetupChecklist.OffersButton(Fixable(Severity.Ok), false), Is.False);
            Assert.That(ConvaiSetupChecklist.OffersButton(Fixable(Severity.Warning), false), Is.True);
            Assert.That(ConvaiSetupChecklist.OffersButton(Fixable(Severity.Warning), true), Is.False);
            Assert.That(ConvaiSetupChecklist.OffersButton(Fixable(Severity.Error), true), Is.True);
            var open = new ConvaiSetupFinding("id", Severity.Warning, "Check", "", openLabel: "Open", open: () => { });
            Assert.That(ConvaiSetupChecklist.OffersButton(open, false), Is.True);
            var noAction = new ConvaiSetupFinding("id", Severity.Error, "Check", "");
            Assert.That(ConvaiSetupChecklist.OffersButton(noAction, false), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RunLater_DefersRepairRevalidatesTargetAndRefreshes(bool destroyTarget)
        {
            var target = new GameObject("Deferred Finding Target");
            bool repaired = false;
            bool refreshed = false;
            var finding = new ConvaiSetupFinding("fix", Severity.Error, "Repair", "Repair the target", "Fix", () => repaired = true);
            Delegate[] before = EditorApplication.delayCall?.GetInvocationList() ?? Array.Empty<Delegate>();
            EditorApplication.CallbackFunction pending = null;
            try
            {
                ConvaiSetupChecklist.RunLater(new ConvaiFindingCommand(ConvaiFindingCommandKind.Fix, finding),
                    () => refreshed = true, () => target != null);
                Assert.That(repaired, Is.False, "Drawing must not execute the repair.");
                Assert.That(refreshed, Is.False);
                pending = (EditorApplication.CallbackFunction)EditorApplication.delayCall.GetInvocationList().Except(before).Single();
                EditorApplication.delayCall -= pending;
                if (destroyTarget) UnityEngine.Object.DestroyImmediate(target);
                pending();
                Assert.That(repaired, Is.EqualTo(!destroyTarget));
                Assert.That(refreshed, Is.True);
            }
            finally
            {
                if (pending != null) EditorApplication.delayCall -= pending;
                if (target != null) UnityEngine.Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void Title_IsSetupCheck() => Assert.That(ConvaiSetupChecklist.Title, Is.EqualTo("Setup Check"));
    }
}
