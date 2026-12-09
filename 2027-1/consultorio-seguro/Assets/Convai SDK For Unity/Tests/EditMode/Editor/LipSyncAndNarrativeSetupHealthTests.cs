using System.Collections.Generic;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors;
using Convai.Modules.LipSync;
using Convai.Modules.LipSync.Editor;
using Convai.Modules.Narrative;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class LipSyncAndNarrativeSetupHealthTests
    {
        private readonly List<GameObject> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in _created)
                if (gameObject != null) Object.DestroyImmediate(gameObject);
            _created.Clear();
        }

        [Test]
        public void LipSync_NoTargetMeshes_BlocksWithAutoFindFix()
        {
            ConvaiLipSyncComponent component = Create("Lip Sync Character").AddComponent<ConvaiLipSyncComponent>();

            List<ConvaiSetupFinding> findings = LipSyncSetupTroubleshooter.Evaluate(component);

            ConvaiSetupFinding meshes = findings.Single(f => f.Id == LipSyncSetupTroubleshooter.MeshesMissingId);
            Assert.That(meshes.Severity, Is.EqualTo(ConvaiModuleFindingSeverity.Error));
            Assert.That(meshes.FixLabel, Is.EqualTo("Auto-Find"));
            Assert.That(meshes.IsFixable, Is.True);
        }

        [Test]
        public void LipSyncProvider_AppliesOnlyToCharactersWithTheComponent()
        {
            var provider = new ConvaiLipSyncSetupHealthProvider();
            GameObject without = Create("No Lip Sync");
            GameObject with = Create("With Lip Sync");
            with.AddComponent<ConvaiLipSyncComponent>();

            Assert.That(provider.AppliesTo(without), Is.False);
            Assert.That(provider.AppliesTo(with), Is.True);
            Assert.That(provider.Inspect(without).Readiness, Is.EqualTo(ConvaiCapabilityReadiness.NotInstalled));
            Assert.That(provider.Inspect(without).IssueCount, Is.EqualTo(0));
        }

        [Test]
        public void Narrative_TriggerOnlyCharacter_ReportsMissingManagerAsInfo()
        {
            ConvaiCharacter character = Create("Narrative Character").AddComponent<ConvaiCharacter>();
            Bind(Create("Bound Trigger").AddComponent<ConvaiNarrativeDesignTrigger>(), character, autoFind: false);

            List<ConvaiSetupFinding> findings = NarrativeSetupTroubleshooter.Evaluate(character, true);

            ConvaiSetupFinding missing = findings.Single(f => f.Id == NarrativeSetupTroubleshooter.ManagerMissingId);
            Assert.That(missing.IsIssue, Is.False, "Triggers work without a manager.");
            Assert.That(NarrativeSetupTroubleshooter.HasBound(character), Is.True);
        }

        [Test]
        public void Narrative_UnboundTrigger_IsReportedOnceBySceneNotByCharacter()
        {
            ConvaiCharacter character = Create("Narrative Character").AddComponent<ConvaiCharacter>();
            ConvaiNarrativeDesignTrigger unbound = Create("Unbound Trigger").AddComponent<ConvaiNarrativeDesignTrigger>();
            Bind(unbound, null, autoFind: false);

            Assert.That(NarrativeSetupTroubleshooter.HasBound(character), Is.False);
            Assert.That(
                NarrativeSetupTroubleshooter.Evaluate(character, true).Any(f => f.Locate == unbound), Is.False);
            Assert.That(
                NarrativeSetupTroubleshooter.EvaluateScene().Count(f => f.Locate == unbound), Is.EqualTo(1));
        }

        [Test]
        public void Narrative_UnboundTriggerWithAutoFind_IsNotReported()
        {
            ConvaiNarrativeDesignTrigger trigger = Create("Auto Find Trigger").AddComponent<ConvaiNarrativeDesignTrigger>();
            Bind(trigger, null, autoFind: true);

            Assert.That(NarrativeSetupTroubleshooter.EvaluateScene().Any(f => f.Locate == trigger), Is.False);
        }

        private GameObject Create(string name)
        {
            var gameObject = new GameObject(name);
            _created.Add(gameObject);
            return gameObject;
        }

        private static void Bind(ConvaiNarrativeDesignTrigger trigger, ConvaiCharacter character, bool autoFind)
        {
            using var serialized = new SerializedObject(trigger);
            serialized.FindProperty("_characterComponent").objectReferenceValue = character;
            serialized.FindProperty("_autoFindCharacter").boolValue = autoFind;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
