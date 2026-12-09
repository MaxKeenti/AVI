using Convai.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors;
using Convai.Runtime.Components;
using Convai.Shared.Compatibility;
using Convai.Shared;
using UnityEditor;
using UnityEngine;
using static Convai.Editor.AI.ConvaiMcpResponses;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;
using AuthoringFailure = Convai.Editor.AI.ConvaiMcpAuthoringRun.Failure;

namespace Convai.Modules.Narrative.Editor.AI
{
    public sealed class NarrativeSectionInput
    {
        [ConvaiMcpParameter(Required = true)]
        public string SectionId { get; set; } = string.Empty;
        public string SectionName { get; set; } = string.Empty;
    }

    public sealed class NarrativeTemplateKeyInput
    {
        [ConvaiMcpParameter(Required = true)]
        public string Key { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }

    public sealed class NarrativeTriggerInput
    {
        public long HostInstanceId { get; set; }
        [ConvaiMcpParameter(Required = true)]
        public string TriggerId { get; set; } = string.Empty;
        public string TriggerName { get; set; } = string.Empty;
        public TriggerActivationMode ActivationMode { get; set; } = TriggerActivationMode.Collision;
        public float ProximityRadius { get; set; } = 3f;
        public float TimeDelay { get; set; }
        public bool TriggerOnce { get; set; } = true;
        public int PlayerLayerMask { get; set; } = -1;
        public string PlayerTag { get; set; } = "Player";
    }

    [ConvaiMcpTool("Convai.ConfigureNarrative")]
    public sealed class ConfigureNarrativeRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public long ManagerHostInstanceId { get; set; }
        public NarrativeSectionInput[] Sections { get; set; } = Array.Empty<NarrativeSectionInput>();
        public NarrativeTemplateKeyInput[] TemplateKeys { get; set; } = Array.Empty<NarrativeTemplateKeyInput>();
        public NarrativeTriggerInput[] Triggers { get; set; } = Array.Empty<NarrativeTriggerInput>();
        public bool DryRun { get; set; } = true;
    }

    [ConvaiMcpTool("Convai.DiagnoseNarrative")]
    public sealed class DiagnoseNarrativeRequest
    {
        public long CharacterInstanceId { get; set; }
        public bool IncludeInactive { get; set; } = true;
        public bool IncludeContent { get; set; }
    }

    internal static class ConvaiNarrativeMcpTools
    {
        private const string ConfigureTool = Convai.Editor.ConvaiMcpToolCatalog.ConfigureNarrative;

        public static object Configure(ConfigureNarrativeRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanConfigure(request));

        private static Plan PlanConfigure(ConfigureNarrativeRequest request)
        {
            request ??= new ConfigureNarrativeRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));
            if (!ValidateInputs(request, out error)) return Stop(AuthoringFailure.Create("INVALID_INPUT", error));
            if (!ConvaiMcpResolvers.TryHost(request.ManagerHostInstanceId, character.gameObject, true,
                    out GameObject managerHost, out error))
                return Stop(AuthoringFailure.Create("INVALID_MANAGER_HOST", error));
            ConvaiNarrativeDesignManager manager = managerHost.GetComponent<ConvaiNarrativeDesignManager>();

            var changes = new List<string>();
            if (manager == null) changes.Add($"Add ConvaiNarrativeDesignManager to {managerHost.name}");
            if (manager == null || manager.CharacterComponent != character) changes.Add("Bind narrative manager character");
            CollectManagerChanges(manager, request, changes);
            foreach (NarrativeTriggerInput input in request.Triggers)
            {
                if (!ConvaiMcpResolvers.TryHost(input.HostInstanceId, character.gameObject, true,
                        out GameObject host, out error))
                    return Stop(AuthoringFailure.Create("INVALID_TRIGGER_HOST", error));
                ConvaiNarrativeDesignTrigger trigger = FindTrigger(host, input.TriggerId);
                if (trigger == null) changes.Add($"Add ConvaiNarrativeDesignTrigger to {host.name}");
                if (trigger == null || !TriggerMatches(trigger, input, character)) changes.Add($"Configure narrative trigger '{input.TriggerId}' on {host.name}");
            }

            var affected = new List<long> { ConvaiMcpEntityRef.ToToolId(character) };
            return Prepare(request.DryRun, "Configure Convai Narrative", () => character.gameObject.scene,
                changes.Count == 0 ? null : Apply, dryRun => Result.Success(
                    dryRun ? "Previewed Convai narrative configuration." : "Configured Convai narrative components.",
                    dryRun, true, changes, character: character, component: manager,
                    affectedInstanceIds: affected,
                    details: new { managerInstanceId = manager != null ? (long?)ConvaiMcpEntityRef.ToToolId(manager) : null, backendWrites = false }),
                UndoNameTiming.BeforeApply);

            void Apply()
            {
                manager ??= Undo.AddComponent<ConvaiNarrativeDesignManager>(managerHost);
                ConfigureManager(manager, character, request);
                affected.Add(ConvaiMcpEntityRef.ToToolId(manager));
                foreach (NarrativeTriggerInput input in request.Triggers)
                {
                    ConvaiMcpResolvers.TryHost(input.HostInstanceId, character.gameObject, true,
                        out GameObject host, out _);
                    ConvaiNarrativeDesignTrigger trigger = FindTrigger(host, input.TriggerId) ?? Undo.AddComponent<ConvaiNarrativeDesignTrigger>(host);
                    ConfigureTrigger(trigger, character, input);
                    affected.Add(ConvaiMcpEntityRef.ToToolId(trigger));
                }
            }
        }

        public static object Diagnose(DiagnoseNarrativeRequest request)
        {
            request ??= new DiagnoseNarrativeRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Failure(ConvaiMcpResolvers.CharacterErrorCode, error);
            var managers = new List<ConvaiNarrativeDesignManager>();
            var triggers = new List<ConvaiNarrativeDesignTrigger>();
            NarrativeSetupTroubleshooter.CollectBound(character, request.IncludeInactive, managers, triggers);
            long characterId = ConvaiMcpEntityRef.ToToolId(character);
            var issues = new List<object>();
            bool ready = true;
            foreach (ConvaiSetupFinding finding in NarrativeSetupTroubleshooter.Evaluate(character, request.IncludeInactive))
            {
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;
                // Triggers work without a manager, so the shared report calls it Info. Asked about
                // narrative specifically, a character with no manager is not set up.
                bool managerMissing = finding.Id == NarrativeSetupTroubleshooter.ManagerMissingId;
                ConvaiModuleFindingSeverity severity = managerMissing ? ConvaiModuleFindingSeverity.Error : finding.Severity;
                if (severity == ConvaiModuleFindingSeverity.Error || severity == ConvaiModuleFindingSeverity.Warning) ready = false;
                long affectedId = finding.Locate != null ? ConvaiMcpEntityRef.ToToolId(finding.Locate) : characterId;
                // Only what ConfigureNarrative resolves: it adds the manager and sets the player layer.
                // The collider fixes are Inspector buttons the suggested Configure call cannot apply.
                bool autoFixable = managerMissing || finding.Id == NarrativeSetupTroubleshooter.PlayerLayerEmptyId;
                issues.Add(CharacterIssue(finding.Id, severity.ToString(), finding.Message, finding.Title, affectedId, characterId, autoFixable, ConfigureTool));
            }

            return Envelope(true, ready ? "Convai narrative setup is ready." : "Convai narrative diagnosis found issues.", new
            {
                ready,
                issues,
                contentIncluded = request.IncludeContent,
                managers = managers.Select(manager => new
                {
                    instanceId = ConvaiMcpEntityRef.ToToolId(manager),
                    sectionCount = manager.SectionConfigs.Count,
                    sectionIds = manager.SectionConfigs.Select(section => section.SectionId).ToArray(),
                    templateKeyCount = manager.TemplateKeyConfigs.Count,
                    templateKeys = manager.TemplateKeyConfigs.Select(key => key.Key).ToArray(),
                    templateValues = request.IncludeContent ? manager.TemplateKeyConfigs.Select(key => key.Value).ToArray() : Array.Empty<string>(),
                    manager.IsFetching,
                    lastSyncTime = manager.LastSyncTime,
                    hasSyncError = !string.IsNullOrEmpty(manager.LastFetchError)
                }).ToArray(),
                triggers = triggers.Select(trigger => new
                {
                    instanceId = ConvaiMcpEntityRef.ToToolId(trigger),
                    triggerId = trigger.TriggerId,
                    triggerName = request.IncludeContent ? trigger.TriggerName : string.Empty,
                    activationMode = trigger.ActivationMode.ToString(),
                    trigger.TriggerOnce,
                    trigger.PlayerTag,
                    playerLayerMask = trigger.PlayerLayer.value,
                    runtimeStatus = trigger.CurrentStatus.ToString(),
                    trigger.HasTriggered,
                    trigger.PlayerInZone
                }).ToArray(),
                backendWrites = false
            });
        }

        private static bool ValidateInputs(ConfigureNarrativeRequest request, out string error)
        {
            error = string.Empty;
            if ((request.Sections ?? Array.Empty<NarrativeSectionInput>()).Any(section => section == null || string.IsNullOrWhiteSpace(section.SectionId))) error = "Every section requires sectionId.";
            else if ((request.TemplateKeys ?? Array.Empty<NarrativeTemplateKeyInput>()).Any(key => key == null || string.IsNullOrWhiteSpace(key.Key))) error = "Every template key requires key.";
            else if ((request.Triggers ?? Array.Empty<NarrativeTriggerInput>()).Any(trigger => trigger == null || string.IsNullOrWhiteSpace(trigger.TriggerId))) error = "Every trigger requires triggerId.";
            else if ((request.Sections ?? Array.Empty<NarrativeSectionInput>()).GroupBy(section => section.SectionId.Trim(), StringComparer.Ordinal).Any(group => group.Count() > 1)) error = "Section IDs must be unique within one request.";
            else if ((request.TemplateKeys ?? Array.Empty<NarrativeTemplateKeyInput>()).GroupBy(key => key.Key.Trim(), StringComparer.Ordinal).Any(group => group.Count() > 1)) error = "Template keys must be unique within one request.";
            else if ((request.Triggers ?? Array.Empty<NarrativeTriggerInput>()).GroupBy(trigger => (trigger.HostInstanceId, trigger.TriggerId.Trim())).Any(group => group.Count() > 1)) error = "Trigger host and ID pairs must be unique within one request.";
            return string.IsNullOrEmpty(error);
        }

        private static void CollectManagerChanges(ConvaiNarrativeDesignManager manager, ConfigureNarrativeRequest request, ICollection<string> changes)
        {
            foreach (NarrativeSectionInput input in request.Sections ?? Array.Empty<NarrativeSectionInput>())
            {
                string sectionId = input.SectionId.Trim();
                string sectionName = input.SectionName ?? string.Empty;
                UnitySectionEventConfig existing = manager?.SectionConfigs.FirstOrDefault(section => section.SectionId == sectionId);
                if (existing == null || existing.SectionName != sectionName || existing.IsOrphaned) changes.Add($"Upsert narrative section '{sectionId}'");
            }
            foreach (NarrativeTemplateKeyInput input in request.TemplateKeys ?? Array.Empty<NarrativeTemplateKeyInput>())
            {
                string key = input.Key.Trim();
                string value = input.Value ?? string.Empty;
                UnityTemplateKeyConfig existing = manager?.TemplateKeyConfigs.FirstOrDefault(candidate => candidate.Key == key);
                if (existing == null || existing.Value != value) changes.Add($"Upsert narrative template key '{key}'");
            }
        }

        private static void ConfigureManager(ConvaiNarrativeDesignManager manager, ConvaiCharacter character, ConfigureNarrativeRequest request)
        {
            Undo.RecordObject(manager, "Configure Narrative Design Manager");
            var serialized = new SerializedObject(manager);
            Require(serialized, "_characterComponent").objectReferenceValue = character;
            SerializedProperty sections = Require(serialized, "_sectionConfigs");
            foreach (NarrativeSectionInput input in request.Sections ?? Array.Empty<NarrativeSectionInput>())
            {
                string sectionId = input.SectionId.Trim();
                int index = FindArrayElement(sections, "_sectionId", sectionId);
                if (index < 0) { index = sections.arraySize; sections.InsertArrayElementAtIndex(index); ClearSection(sections.GetArrayElementAtIndex(index)); }
                SerializedProperty element = sections.GetArrayElementAtIndex(index);
                Require(element, "_sectionId").stringValue = sectionId;
                Require(element, "_sectionName").stringValue = input.SectionName ?? string.Empty;
                Require(element, "_isOrphaned").boolValue = false;
            }
            SerializedProperty keys = Require(serialized, "_templateKeys");
            foreach (NarrativeTemplateKeyInput input in request.TemplateKeys ?? Array.Empty<NarrativeTemplateKeyInput>())
            {
                string key = input.Key.Trim();
                int index = FindArrayElement(keys, "_key", key);
                if (index < 0) { index = keys.arraySize; keys.InsertArrayElementAtIndex(index); }
                SerializedProperty element = keys.GetArrayElementAtIndex(index);
                Require(element, "_key").stringValue = key;
                Require(element, "_value").stringValue = input.Value ?? string.Empty;
            }
            serialized.ApplyModifiedProperties();
        }

        private static void ClearSection(SerializedProperty element)
        {
            Require(element, "_sectionId").stringValue = string.Empty;
            Require(element, "_sectionName").stringValue = string.Empty;
            Require(element, "_isOrphaned").boolValue = false;
            Require(element, "_onSectionStart").FindPropertyRelative("m_PersistentCalls.m_Calls").ClearArray();
            Require(element, "_onSectionEnd").FindPropertyRelative("m_PersistentCalls.m_Calls").ClearArray();
        }

        private static void ConfigureTrigger(ConvaiNarrativeDesignTrigger trigger, ConvaiCharacter character, NarrativeTriggerInput input)
        {
            Undo.RecordObject(trigger, "Configure Narrative Design Trigger");
            var serialized = new SerializedObject(trigger);
            Require(serialized, "_characterComponent").objectReferenceValue = character;
            Require(serialized, "_autoFindCharacter").boolValue = false;
            Require(serialized, "_triggerId").stringValue = input.TriggerId.Trim();
            Require(serialized, "_triggerName").stringValue = input.TriggerName ?? string.Empty;
            Require(serialized, "_activationMode").enumValueIndex = (int)input.ActivationMode;
            Require(serialized, "_proximityRadius").floatValue = Mathf.Max(0.1f, input.ProximityRadius);
            Require(serialized, "_timeDelay").floatValue = Mathf.Max(0f, input.TimeDelay);
            Require(serialized, "_triggerOnce").boolValue = input.TriggerOnce;
            Require(serialized, "_playerLayer").intValue = input.PlayerLayerMask;
            Require(serialized, "_playerTag").stringValue = input.PlayerTag ?? "Player";
            serialized.ApplyModifiedProperties();
        }

        private static bool TriggerMatches(ConvaiNarrativeDesignTrigger trigger, NarrativeTriggerInput input, ConvaiCharacter character) =>
            trigger.CharacterComponent == character && trigger.TriggerId == input.TriggerId.Trim() && trigger.TriggerName == (input.TriggerName ?? string.Empty) &&
            trigger.ActivationMode == input.ActivationMode && Mathf.Approximately(trigger.ProximityRadius, Mathf.Max(0.1f, input.ProximityRadius)) &&
            Mathf.Approximately(trigger.TimeDelay, Mathf.Max(0f, input.TimeDelay)) && trigger.TriggerOnce == input.TriggerOnce &&
            trigger.PlayerLayer.value == input.PlayerLayerMask && trigger.PlayerTag == (input.PlayerTag ?? "Player");

        private static ConvaiNarrativeDesignTrigger FindTrigger(GameObject host, string triggerId) =>
            host.GetComponents<ConvaiNarrativeDesignTrigger>()
                .FirstOrDefault(value => string.Equals(value.TriggerId, triggerId?.Trim(), StringComparison.Ordinal));

        private static int FindArrayElement(SerializedProperty array, string field, string value)
        {
            for (int i = 0; i < array.arraySize; i++) if (Require(array.GetArrayElementAtIndex(i), field).stringValue == value) return i;
            return -1;
        }

        private static SerializedProperty Require(SerializedObject serialized, string name) => serialized.FindProperty(name) ?? throw new InvalidOperationException($"Missing serialized property {name} on {serialized.targetObject.GetType().Name}.");
        private static SerializedProperty Require(SerializedProperty property, string name) => property.FindPropertyRelative(name) ?? throw new InvalidOperationException($"Missing serialized property {name}.");
    }
}
