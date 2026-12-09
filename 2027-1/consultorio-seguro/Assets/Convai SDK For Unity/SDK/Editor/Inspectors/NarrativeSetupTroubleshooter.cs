using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Narrative;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     The Narrative Design setup checks. The manager and trigger inspectors, the setup health
    ///     provider, scene validation and the MCP diagnosis all read these findings.
    /// </summary>
    /// <remarks>
    ///     A character only owns the managers and triggers bound to it. A manager or trigger with no
    ///     character belongs to no one, so it is reported once by scene validation rather than once
    ///     per character.
    /// </remarks>
    internal static class NarrativeSetupTroubleshooter
    {
        internal const string ModuleId = "convai.narrative";

        internal const string ManagerMissingId = ModuleId + ".manager.missing";
        internal const string ManagerDuplicateId = ModuleId + ".manager.duplicate";
        internal const string ManagerUnboundId = ModuleId + ".manager.unbound";
        internal const string ManagerCharacterInvalidId = ModuleId + ".manager.character-invalid";
        internal const string ManagerVersionChangedId = ModuleId + ".manager.version-changed";
        internal const string ManagerVersionInvalidId = ModuleId + ".manager.version-invalid";
        internal const string SectionDuplicateId = ModuleId + ".section.duplicate";
        internal const string SectionOrphanedId = ModuleId + ".section.orphaned";
        internal const string TemplateKeyDuplicateId = ModuleId + ".template-key.duplicate";
        internal const string SyncFailedId = ModuleId + ".sync.failed";
        internal const string TriggerUnboundId = ModuleId + ".trigger.unbound";
        internal const string TriggerCharacterInvalidId = ModuleId + ".trigger.character-invalid";
        internal const string TriggerIdMissingId = ModuleId + ".trigger.id-missing";
        internal const string PlayerTagInvalidId = ModuleId + ".trigger.player-tag-invalid";
        internal const string PlayerLayerEmptyId = ModuleId + ".trigger.player-layer-empty";
        internal const string TriggerValidationId = ModuleId + ".trigger.validation";
        internal const string ColliderMissingId = ModuleId + ".trigger.collider-missing";
        internal const string ColliderNotTriggerId = ModuleId + ".trigger.collider-not-trigger";

        /// <summary>The managers and triggers in <paramref name="character" />'s scene that are bound to it.</summary>
        internal static void CollectBound(
            ConvaiCharacter character,
            bool includeInactive,
            List<ConvaiNarrativeDesignManager> managers,
            List<ConvaiNarrativeDesignTrigger> triggers)
        {
            FindObjectsInactive mode = includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude;

            foreach (ConvaiNarrativeDesignManager manager in ConvaiObjectFind.All<ConvaiNarrativeDesignManager>(mode))
                if (manager.CharacterComponent == character && manager.gameObject.scene == character.gameObject.scene)
                    managers.Add(manager);

            foreach (ConvaiNarrativeDesignTrigger trigger in ConvaiObjectFind.All<ConvaiNarrativeDesignTrigger>(mode))
                if (trigger.CharacterComponent == character && trigger.gameObject.scene == character.gameObject.scene)
                    triggers.Add(trigger);
        }

        /// <summary>Whether any manager or trigger in the character's scene, active or not, is bound to it.</summary>
        internal static bool HasBound(ConvaiCharacter character)
        {
            var managers = new List<ConvaiNarrativeDesignManager>();
            var triggers = new List<ConvaiNarrativeDesignTrigger>();
            CollectBound(character, true, managers, triggers);
            return managers.Count > 0 || triggers.Count > 0;
        }

        /// <summary>
        ///     Every finding for the managers and triggers bound to <paramref name="character" />.
        /// </summary>
        /// <remarks>
        ///     A missing manager is Info here: triggers work without one, so it is not a defect in a
        ///     scene that only uses triggers. The narrative diagnosis, which is asked about narrative
        ///     specifically, reports it as an Error.
        /// </remarks>
        internal static List<ConvaiSetupFinding> Evaluate(ConvaiCharacter character, bool includeInactive)
        {
            var managers = new List<ConvaiNarrativeDesignManager>();
            var triggers = new List<ConvaiNarrativeDesignTrigger>();
            CollectBound(character, includeInactive, managers, triggers);

            var findings = new List<ConvaiSetupFinding>();
            if (managers.Count == 0)
                findings.Add(new ConvaiSetupFinding(
                    ManagerMissingId, ConvaiModuleFindingSeverity.Info, "No Narrative Design Manager",
                    $"No Narrative Design Manager is bound to {character.name}, so its narrative sections " +
                    "and template keys are not synced. Add one with Convai.ConfigureNarrative if this " +
                    "character uses Narrative Design."));
            else if (managers.Count > 1)
                findings.Add(new ConvaiSetupFinding(
                    ManagerDuplicateId, ConvaiModuleFindingSeverity.Error, "Several Narrative Design Managers",
                    $"{managers.Count} Narrative Design Managers are bound to {character.name}. Each one " +
                    "syncs and raises the same section events, so keep one and remove the others.",
                    locate: managers[1]));

            foreach (ConvaiNarrativeDesignManager manager in managers)
                findings.AddRange(EvaluateManager(manager));
            foreach (ConvaiNarrativeDesignTrigger trigger in triggers)
                findings.AddRange(EvaluateTrigger(trigger));

            return findings;
        }

        /// <summary>The checks on one manager, its character binding included.</summary>
        internal static List<ConvaiSetupFinding> EvaluateManager(ConvaiNarrativeDesignManager manager)
        {
            var findings = new List<ConvaiSetupFinding>();
            MonoBehaviour character = manager.CharacterComponent;

            if (character == null)
                findings.Add(new ConvaiSetupFinding(
                    ManagerUnboundId, ConvaiModuleFindingSeverity.Warning, "No Character Assigned",
                    $"The Narrative Design Manager on '{manager.name}' has no character, so it cannot sync " +
                    "sections or raise section events. Assign the Convai Character it belongs to.",
                    locate: manager, locateHint: "Character"));
            else if (!(character is IConvaiCharacterAgent))
                findings.Add(new ConvaiSetupFinding(
                    ManagerCharacterInvalidId, ConvaiModuleFindingSeverity.Warning, "Not A Convai Character",
                    $"The Narrative Design Manager on '{manager.name}' references a component that is not a " +
                    "Convai character. Assign the Convai Character component instead.",
                    locate: manager, locateHint: "Character"));

            AddDuplicateIdFindings(findings, manager, SectionDuplicateId, "Duplicate Section IDs",
                "Narrative section IDs must be unique and non-empty", manager.SectionConfigs,
                static section => section.SectionId);

            if (manager.OrphanedSectionCount > 0)
                findings.Add(new ConvaiSetupFinding(
                    SectionOrphanedId, ConvaiModuleFindingSeverity.Warning, "Orphaned Sections",
                    $"{manager.OrphanedSectionCount} {(manager.OrphanedSectionCount == 1 ? "section" : "sections")} on '{manager.name}' {(manager.OrphanedSectionCount == 1 ? "was" : "were")} deleted on the " +
                    "backend. Their events are kept, but they never fire.",
                    locate: manager, locateHint: "Narrative Sections"));

            AddDuplicateIdFindings(findings, manager, TemplateKeyDuplicateId, "Duplicate Template Keys",
                "Template keys must be unique and non-empty", manager.TemplateKeyConfigs,
                static key => key.Key);

            AddVersionFinding(findings, manager);

            if (!string.IsNullOrEmpty(manager.LastFetchError))
                findings.Add(new ConvaiSetupFinding(
                    SyncFailedId, ConvaiModuleFindingSeverity.Warning, "Sync Failed",
                    $"The last narrative sync for '{manager.name}' failed: {manager.LastFetchError}",
                    locate: manager, locateHint: "Sync Status"));

            return findings;
        }

        /// <summary>The checks on one trigger, its character binding and collider included.</summary>
        internal static List<ConvaiSetupFinding> EvaluateTrigger(ConvaiNarrativeDesignTrigger trigger, bool isFetching = false)
        {
            var findings = new List<ConvaiSetupFinding>();
            MonoBehaviour character = trigger.CharacterComponent;

            if (character == null && !AutoFindsCharacter(trigger))
                findings.Add(new ConvaiSetupFinding(
                    TriggerUnboundId, ConvaiModuleFindingSeverity.Warning, "No Character Assigned",
                    $"The Narrative Design Trigger on '{trigger.name}' has no character and Auto Resolve Character is off, " +
                    "so it has nothing to talk to. Assign a character or turn on Auto Resolve Character.",
                    locate: trigger, locateHint: "Character"));
            else if (character != null && !(character is IConvaiCharacterAgent))
                findings.Add(new ConvaiSetupFinding(
                    TriggerCharacterInvalidId, ConvaiModuleFindingSeverity.Warning, "Not A Convai Character",
                    "The assigned component is not a Convai character, so this trigger has nothing to " +
                    "talk to. Assign the Convai Character component instead, or turn on Auto Resolve Character.",
                    locate: trigger, locateHint: "Character"));

            if (string.IsNullOrWhiteSpace(trigger.TriggerId))
                findings.Add(new ConvaiSetupFinding(
                    TriggerIdMissingId, ConvaiModuleFindingSeverity.Error, "No Trigger Selected",
                    $"The Narrative Design Trigger on '{trigger.name}' has no trigger ID, so it fires nothing. " +
                    (string.IsNullOrEmpty(trigger.GetCharacterId())
                        ? "Assign a Convai Character with a Character ID in the Character section, then pick a trigger."
                        : isFetching ? "Wait for the refresh to finish, then pick a trigger."
                        : "Refresh the character's triggers and pick one."),
                    locate: trigger, locateHint: "Trigger"));

            if (Array.IndexOf(InternalEditorUtility.tags, trigger.PlayerTag) < 0)
                findings.Add(new ConvaiSetupFinding(
                    PlayerTagInvalidId, ConvaiModuleFindingSeverity.Error, "Undefined Player Tag",
                    $"Player Tag '{trigger.PlayerTag}' is not defined in this project, so the trigger never " +
                    "recognizes the player. Pick a defined tag.",
                    locate: trigger, locateHint: "Activation Settings → Player Tag"));

            if (trigger.PlayerLayer.value == 0)
                findings.Add(new ConvaiSetupFinding(
                    PlayerLayerEmptyId, ConvaiModuleFindingSeverity.Warning, "Empty Player Layer",
                    "Player Layer is set to Nothing, so no object can activate this trigger.",
                    locate: trigger, locateHint: "Activation Settings → Player Layer"));

            if (trigger.ValidationWarnings.Count > 0)
                findings.Add(new ConvaiSetupFinding(
                    TriggerValidationId, ConvaiModuleFindingSeverity.Warning, "Trigger Validation",
                    $"The trigger reported {trigger.ValidationWarnings.Count} validation warning{(trigger.ValidationWarnings.Count == 1 ? "" : "s")}: " +
                    string.Join(" ", trigger.ValidationWarnings),
                    locate: trigger));

            AddColliderFinding(findings, trigger);
            return findings;
        }

        /// <summary>
        ///     The managers and triggers no character owns, one finding each. Scene validation reports
        ///     these, since a per-character report would repeat them for every character.
        /// </summary>
        internal static IEnumerable<ConvaiSetupFinding> EvaluateScene()
        {
            foreach (ConvaiNarrativeDesignManager manager in
                     ConvaiObjectFind.All<ConvaiNarrativeDesignManager>(FindObjectsInactive.Include))
            {
                if (manager.CharacterComponent != null) continue;
                yield return new ConvaiSetupFinding(
                    $"scene.narrative.manager-unbound.{manager.gameObject.name}",
                    ConvaiModuleFindingSeverity.Warning, "Narrative Design",
                    $"The Narrative Design Manager on '{manager.gameObject.name}' has no character, so it " +
                    "cannot sync sections or raise section events. Assign the Convai Character it belongs to.",
                    locate: manager, locateHint: "Character");
            }

            foreach (ConvaiNarrativeDesignTrigger trigger in
                     ConvaiObjectFind.All<ConvaiNarrativeDesignTrigger>(FindObjectsInactive.Include))
            {
                if (trigger.CharacterComponent != null || AutoFindsCharacter(trigger)) continue;
                yield return new ConvaiSetupFinding(
                    $"scene.narrative.trigger-unbound.{trigger.gameObject.name}",
                    ConvaiModuleFindingSeverity.Warning, "Narrative Design",
                    $"The Narrative Design Trigger on '{trigger.gameObject.name}' has no character and Auto Resolve " +
                    "Character is off, so it has nothing to talk to. Assign a character or turn on Auto Resolve Character.",
                    locate: trigger, locateHint: "Character");
            }
        }

        private static void AddDuplicateIdFindings<T>(
            List<ConvaiSetupFinding> findings,
            ConvaiNarrativeDesignManager manager,
            string id,
            string title,
            string rule,
            IReadOnlyList<T> entries,
            Func<T, string> keyOf) where T : class
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] == null) continue;
                string key = keyOf(entries[i]) ?? string.Empty;
                counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
            }

            foreach (KeyValuePair<string, int> pair in counts)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value < 2) continue;
                string subject = string.IsNullOrWhiteSpace(pair.Key) ? "an empty value" : $"'{pair.Key}'";
                findings.Add(new ConvaiSetupFinding(
                    id, ConvaiModuleFindingSeverity.Error, title,
                    $"{rule}. '{manager.name}' has {subject} {(pair.Value == 1 ? "once" : $"{pair.Value} times")}.",
                    locate: manager));
            }
        }

        private static void AddVersionFinding(List<ConvaiSetupFinding> findings, ConvaiNarrativeDesignManager manager)
        {
            bool hasSynced = !string.IsNullOrEmpty(manager.LastSyncTime) ||
                             manager.ActiveSectionCount > 0 || manager.OrphanedSectionCount > 0;
            try
            {
                string reference = manager.GetCharacterReadReference();
                if (hasSynced &&
                    !string.Equals(reference, manager.LastSyncedCharacterReference, StringComparison.Ordinal))
                    findings.Add(new ConvaiSetupFinding(
                        ManagerVersionChangedId, ConvaiModuleFindingSeverity.Warning, "Character Version Changed",
                        "Press Refresh in Sync Status to load sections for the selected version. Existing event " +
                        "bindings are kept when section IDs match.",
                        locate: manager, locateHint: "Sync Status"));
            }
            catch (ArgumentException exception)
            {
                findings.Add(new ConvaiSetupFinding(
                    ManagerVersionInvalidId, ConvaiModuleFindingSeverity.Warning, "Character Version",
                    exception.Message, locate: manager, locateHint: "Character"));
            }
        }

        private static void AddColliderFinding(List<ConvaiSetupFinding> findings, ConvaiNarrativeDesignTrigger trigger)
        {
            if (trigger.ActivationMode != TriggerActivationMode.Collision &&
                trigger.ActivationMode != TriggerActivationMode.TimeBased)
                return;

            var collider = trigger.GetComponent<Collider>();
            if (collider == null)
                findings.Add(new ConvaiSetupFinding(
                    ColliderMissingId, ConvaiModuleFindingSeverity.Warning, "Missing Collider",
                    "Collision and Time Based activation need a Collider on this GameObject.",
                    fixLabel: "Add Box Collider",
                    fix: () => Undo.AddComponent<BoxCollider>(trigger.gameObject),
                    locate: trigger));
            else if (!collider.isTrigger)
                findings.Add(new ConvaiSetupFinding(
                    ColliderNotTriggerId, ConvaiModuleFindingSeverity.Warning, "Collider Is Not A Trigger",
                    "Enable 'Is Trigger' on the Collider, or the trigger never sees the player enter.",
                    fixLabel: "Enable Is Trigger",
                    fix: () =>
                    {
                        Undo.RecordObject(collider, "Enable Is Trigger");
                        collider.isTrigger = true;
                    },
                    locate: collider));
        }

        private static bool AutoFindsCharacter(ConvaiNarrativeDesignTrigger trigger)
        {
            using var serialized = new SerializedObject(trigger);
            SerializedProperty autoFind = serialized.FindProperty("_autoFindCharacter");
            return autoFind != null && autoFind.boolValue;
        }
    }
}
