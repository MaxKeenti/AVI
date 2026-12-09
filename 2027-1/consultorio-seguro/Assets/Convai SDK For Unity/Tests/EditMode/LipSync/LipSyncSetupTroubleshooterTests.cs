using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Models.LipSync;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.LipSync;
using Convai.Modules.LipSync.Editor;
using Convai.Modules.LipSync.Profiles;
using Convai.Runtime.Components;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.LipSync
{
    public sealed class LipSyncSetupTroubleshooterTests
    {
        private static readonly FieldInfo Registry = typeof(LipSyncSetupTroubleshooter)
            .GetField("_defaultMapRegistry", BindingFlags.Static | BindingFlags.NonPublic);
        private readonly List<Object> _cleanup = new();
        private ConvaiLipSyncDefaultMapRegistry _previousRegistry;

        [SetUp]
        public void SetUp() => _previousRegistry = (ConvaiLipSyncDefaultMapRegistry)Registry.GetValue(null);

        [TearDown]
        public void TearDown()
        {
            Registry.SetValue(null, _previousRegistry);
            for (int i = _cleanup.Count - 1; i >= 0; i--)
                if (_cleanup[i] != null) Object.DestroyImmediate(_cleanup[i]);
            _cleanup.Clear();
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void EffectiveMap_ControlsInspectorAndHealthReadiness(bool mismatchedAssignment, bool hasDefault)
        {
            using QuietConsole quiet = QuietConsole.HideWarnings();
            var root = Track(new GameObject("Lip Sync Map Check"));
            root.AddComponent<ConvaiCharacter>();
            var component = root.AddComponent<ConvaiLipSyncComponent>();
            var renderer = root.AddComponent<SkinnedMeshRenderer>();
            var mesh = Track(new Mesh { vertices = new[] { Vector3.zero } });
            foreach (string channel in LipSyncProfileCatalog.GetSourceBlendshapeNamesOrEmpty(LipSyncProfileId.ARKit))
                mesh.AddBlendShapeFrame(channel, 100f, new[] { Vector3.one }, null, null);
            renderer.sharedMesh = mesh;

            var registry = Track(ScriptableObject.CreateInstance<ConvaiLipSyncDefaultMapRegistry>());
            using (var serialized = new SerializedObject(registry))
            {
                SerializedProperty entries = serialized.FindProperty("_entries");
                entries.arraySize = hasDefault ? 1 : 0;
                if (hasDefault)
                {
                    SerializedProperty entry = entries.GetArrayElementAtIndex(0);
                    entry.FindPropertyRelative("_profileId").stringValue = LipSyncProfileId.ARKit.Value;
                    entry.FindPropertyRelative("_defaultMap").objectReferenceValue = Map(LipSyncProfileId.ARKit);
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            Registry.SetValue(null, registry);
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty("_lockedProfileId").stringValue = LipSyncProfileId.ARKit.Value;
                serialized.FindProperty("_mapping").objectReferenceValue = mismatchedAssignment ? Map(LipSyncProfileId.Cc4Extended) : null;
                SerializedProperty meshes = serialized.FindProperty("_targetMeshes");
                meshes.arraySize = 1;
                meshes.GetArrayElementAtIndex(0).objectReferenceValue = renderer;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            List<ConvaiSetupFinding> findings = LipSyncSetupTroubleshooter.Evaluate(component);
            if (mismatchedAssignment || !hasDefault)
            {
                string mappingId = mismatchedAssignment
                    ? LipSyncSetupTroubleshooter.MappingProfileMismatchId : LipSyncSetupTroubleshooter.DefaultMappingMissingId;
                ConvaiSetupFinding mapping = findings.Single(finding => finding.Id == mappingId);
                Assert.That(mapping.Severity, Is.EqualTo(hasDefault
                    ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Error));
            }
            else Assert.That(findings, Is.Empty);

            Assert.That(ConvaiSetupStatus.Chip(true, ConvaiSetupStatus.Worst(findings), LipSyncSetupTroubleshooter.Tone),
                Is.EqualTo(hasDefault ? ConvaiEditorChips.Ready : ConvaiEditorChips.ActionNeeded));
            ConvaiSetupHealthResult health = new ConvaiLipSyncSetupHealthProvider().Inspect(root);
            Assert.That(health.Readiness, Is.EqualTo(hasDefault ? ConvaiCapabilityReadiness.Working : ConvaiCapabilityReadiness.Blocked));
            Assert.That(health.IsHealthy, Is.EqualTo(hasDefault));
        }

        private ConvaiLipSyncMapAsset Map(LipSyncProfileId profile)
        {
            var map = Track(ScriptableObject.CreateInstance<ConvaiLipSyncMapAsset>());
            using var serialized = new SerializedObject(map);
            serialized.FindProperty("_targetProfileId").stringValue = profile.Value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            map.InitializeWithDefaults();
            return map;
        }

        private T Track<T>(T value) where T : Object
        {
            _cleanup.Add(value);
            return value;
        }
    }
}
