using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Shared.Actions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Convai.Editor.Actions
{
    /// <summary>Edits authored Actions data with the existing operation-specific Undo and persistence rules.</summary>
    internal static partial class ConvaiActionsAuthoring
    {
        internal static ConvaiActionDefinition AddArchetypeAction(ConvaiActionConfigSource source, ConvaiActionArchetypeCatalogEntry entry)
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Add Convai Action");

            try
            {
                Undo.RecordObject(source, "Add Convai Action");
                ConvaiActionDefinition definition = entry.BuildDefinition();

                // Searches the whole character, not just the root, so a behavior the author has moved
                // onto the action behaviors object is reused rather than duplicated beside it.
                var existingExecutor = source.GetComponentInChildren(entry.ExecutorType, true) as MonoBehaviour;
                existingExecutor ??= ConvaiActionBehaviorHosting.AddBehavior(source, entry.ExecutorType);
                if (existingExecutor == null)
                    throw new InvalidOperationException($"Could not add {entry.ExecutorType.Name}.");

                // Character-side requirements are deterministic: the archetype names the exact
                // component and there is only one character being authored. Provision them now so a
                // catalog action does not begin life knowingly broken. Target-side requirements stay
                // in Setup Health because choosing which scene object owns them is an authoring choice.
                Type peerType = entry.RequiredPeerHint;
                if (peerType != null && source.GetComponentInChildren(peerType, true) == null)
                {
                    Component peer = Undo.AddComponent(source.gameObject, peerType);
                    if (peer == null)
                        throw new InvalidOperationException($"Could not add required component {peerType.Name}.");
                    EditorUtility.SetDirty(source.gameObject);
                }

                definition.Executor = existingExecutor;

                var definitions = new List<ConvaiActionDefinition>(source.Definitions) { definition };
                source.SetDefinitions(definitions);
                MarkDirty(source);
                Undo.CollapseUndoOperations(undoGroup);
                return definition;
            }
            catch (Exception exception)
            {
                Undo.RevertAllDownToGroup(undoGroup);
                Debug.LogError($"[Convai Actions] The action was not added: {exception.Message}", source);
                return null;
            }
        }

        internal static ConvaiActionDefinition AddCustomAction(ConvaiActionConfigSource source)
        {
            Undo.RecordObject(source, "Add Action");
            var definition = new ConvaiActionDefinition
            {
                ActionName = "New Action",
                Parameters = new List<ConvaiActionParameterDefinition>()
            };

            var definitions = new List<ConvaiActionDefinition>(source.Definitions) { definition };
            source.SetDefinitions(definitions);
            MarkDirty(source);
            return definition;
        }

        internal static void MoveAction(ConvaiActionConfigSource source, ConvaiActionRow row, int delta)
        {
            var definitions = new List<ConvaiActionDefinition>(source.Definitions);
            int index = row.OwnerIndex;
            int target = index + delta;
            if (index < 0 || index >= definitions.Count || target < 0 || target >= definitions.Count)
                return;

            Undo.RecordObject(source, "Reorder Actions");
            (definitions[index], definitions[target]) = (definitions[target], definitions[index]);
            source.SetDefinitions(definitions);
            MarkDirty(source);
        }

        private static void MarkDirty(UnityEngine.Object owner)
        {
            if (owner == null)
                return;

            EditorUtility.SetDirty(owner);
            if (owner is Component component && component.gameObject.scene.IsValid())
                EditorSceneManager.MarkSceneDirty(component.gameObject.scene);
        }

        private static int IndexOfDefinition(IReadOnlyList<ConvaiActionDefinition> definitions, ConvaiActionDefinition definition)
        {
            if (definitions == null || definition == null)
                return -1;

            for (int i = 0; i < definitions.Count; i++)
            {
                if (ReferenceEquals(definitions[i], definition))
                    return i;
            }

            return -1;
        }

        internal static ConvaiActionDefinition RemoveAction(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            IReadOnlyList<ConvaiActionDefinition> owned = source.Definitions;
            if (row.OwnerIndex < 0 || row.OwnerIndex >= owned.Count)
                return null;

            Undo.RecordObject(source, "Remove Action");
            var definitions = new List<ConvaiActionDefinition>(owned);
            ConvaiActionDefinition removed = definitions[row.OwnerIndex];
            definitions.RemoveAt(row.OwnerIndex);
            source.SetDefinitions(definitions);
            MarkDirty(source);

            return removed;
        }

        internal static void RenameAction(UnityEngine.Object owner, ConvaiActionDefinition definition, string newName)
        {
            Undo.RecordObject(owner, "Rename Action");
            definition.ActionName = newName;
            MarkDirty(owner);
        }

        internal static void SetActionDescription(UnityEngine.Object owner, ConvaiActionDefinition definition, string newDescription)
        {
            Undo.RecordObject(owner, "Edit Action Description");
            definition.Description = newDescription;
            MarkDirty(owner);
        }

        internal static void SetActionEnabled(UnityEngine.Object owner, ConvaiActionDefinition definition, bool newEnabled)
        {
            Undo.RecordObject(owner, newEnabled ? "Enable Action" : "Disable Action");
            definition.Enabled = newEnabled;
            MarkDirty(owner);
        }

        internal static void SetActionTargetRequirement(UnityEngine.Object owner, ConvaiActionDefinition definition, ConvaiActionTargetRequirement requirement)
        {
            Undo.RecordObject(owner, "Change Action Target");
            definition.TargetRequirement = requirement;
            MarkDirty(owner);
        }

        internal static void SetActionAnswerDelivery(UnityEngine.Object owner, ConvaiActionDefinition definition, ConvaiActionAnswerDelivery newDelivery)
        {
            Undo.RecordObject(owner, "Change Action Answer Delivery");
            definition.AnswerDelivery = newDelivery;
            MarkDirty(owner);
        }

        internal static void AssignActionBehavior(UnityEngine.Object owner, ConvaiActionDefinition definition, MonoBehaviour picked)
        {
            Undo.RecordObject(owner, "Assign Action Behavior");
            definition.Executor = picked;
            MarkDirty(owner);
        }

        internal static void SetActionTimeout(UnityEngine.Object owner, ConvaiActionDefinition definition, float newTimeout)
        {
            Undo.RecordObject(owner, "Edit Action Timeout");
            definition.TimeoutSeconds = Mathf.Max(0f, newTimeout);
            MarkDirty(owner);
        }

        internal static void SetActionFailurePolicy(UnityEngine.Object owner, ConvaiActionDefinition definition, ConvaiActionFailurePolicyOverride policy)
        {
            Undo.RecordObject(owner, "Edit Failure Policy");
            definition.FailurePolicyOverride = policy;
            MarkDirty(owner);
        }

        internal static void SetActionSpeechGate(UnityEngine.Object owner, ConvaiActionDefinition definition, bool newWait)
        {
            Undo.RecordObject(owner, "Edit Speech Gate");
            definition.WaitForBotSpeech = newWait;
            MarkDirty(owner);
        }

        internal static void SetActionSpeechDelay(UnityEngine.Object owner, ConvaiActionDefinition definition, float newDelay)
        {
            Undo.RecordObject(owner, "Edit Speech Gate Delay");
            definition.DelayAfterBotSpeechSeconds = Mathf.Max(0f, newDelay);
            MarkDirty(owner);
        }

        internal static void SetParameterDescription(UnityEngine.Object owner, ConvaiActionParameterDefinition parameter, string value)
        {
            Undo.RecordObject(owner, "Edit Parameter Description");
            parameter.Description = value;
            MarkDirty(owner);
        }

        internal static void SetParameterName(UnityEngine.Object owner, ConvaiActionParameterDefinition parameter, string value)
        {
            Undo.RecordObject(owner, "Edit Parameter Name");
            parameter.Name = value;
            MarkDirty(owner);
        }

        internal static void SetParameterType(UnityEngine.Object owner, ConvaiActionParameterDefinition parameter, ConvaiActionParameterType value)
        {
            Undo.RecordObject(owner, "Edit Parameter Type");
            parameter.Type = value;
            MarkDirty(owner);
        }

        internal static void SetParameterConnector(UnityEngine.Object owner, ConvaiActionParameterDefinition parameter, string value)
        {
            Undo.RecordObject(owner, "Edit Parameter Connector");
            parameter.Connector = value;
            MarkDirty(owner);
        }

        internal static void AddParameter(UnityEngine.Object owner, ConvaiActionDefinition definition)
        {
            Undo.RecordObject(owner, "Add Parameter");
            var parameters = definition.Parameters ??= new List<ConvaiActionParameterDefinition>();
            parameters.Add(new ConvaiActionParameterDefinition
            {
                Name = string.Empty,
                Description = string.Empty,
                Type = ConvaiActionParameterType.Auto,
                Connector = string.Empty,
                Choices = new List<string>()
            });
            MarkDirty(owner);
        }

        internal static void MoveParameter(UnityEngine.Object owner, List<ConvaiActionParameterDefinition> parameters, int index, int delta)
        {
            Undo.RecordObject(owner, "Reorder Parameters");
            (parameters[index], parameters[index + delta]) = (parameters[index + delta], parameters[index]);
            MarkDirty(owner);
        }

        internal static void RemoveParameter(UnityEngine.Object owner, List<ConvaiActionParameterDefinition> parameters, int p)
        {
            Undo.RecordObject(owner, "Remove Parameter");
            parameters.RemoveAt(p);
            MarkDirty(owner);
        }

        internal static List<string> EnsureChoices(ConvaiActionParameterDefinition parameter) =>
            parameter.Choices ??= new List<string>();

        internal static void SetChoice(UnityEngine.Object owner, List<string> choices, int c, string newChoice)
        {
            Undo.RecordObject(owner, "Edit Choice");
            choices[c] = newChoice;
            MarkDirty(owner);
        }

        internal static void RemoveChoice(UnityEngine.Object owner, List<string> choices, int c)
        {
            Undo.RecordObject(owner, "Remove Choice");
            choices.RemoveAt(c);
            MarkDirty(owner);
        }

        internal static void AddChoice(UnityEngine.Object owner, List<string> choices)
        {
            Undo.RecordObject(owner, "Add Choice");
            choices.Add(string.Empty);
            MarkDirty(owner);
        }

        internal static void EnableActions(ConvaiCharacter character)
        {
            Undo.AddComponent<ConvaiActionConfigSource>(character.gameObject);
            EditorUtility.SetDirty(character.gameObject);
        }

        internal static void ClampNonnegativeSetting(SerializedProperty property)
        {
            if (property.floatValue < 0f) property.floatValue = 0f;
        }

        internal static void CommitSettings(SerializedObject settings) => settings.ApplyModifiedProperties();

        internal static void AddDispatcherComponent(ConvaiCharacter character)
        {
            if (character == null)
                return;

            Undo.AddComponent<ConvaiActionDispatcher>(character.gameObject);
            EditorUtility.SetDirty(character.gameObject);
        }

        internal static bool EnsureActionFeedbackForCharacter(ConvaiCharacter character)
        {
            if (character == null || EditorApplication.isPlaying ||
                character.GetComponentInChildren<ConvaiActionFeedbackRelay>(true) != null)
                return false;

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Add Action Feedback");
            ConvaiActionFeedbackRelay relay = Undo.AddComponent<ConvaiActionFeedbackRelay>(character.gameObject);
            EditorUtility.SetDirty(character.gameObject);
            Undo.CollapseUndoOperations(undoGroup);
            return relay != null;
        }

        internal static void SetActionsOffered(ConvaiActionConfigSource source, IReadOnlyList<ConvaiActionRow> rows, bool offered)
        {
            string label = offered ? "Offer Actions" : "Stop Offering Actions";
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);

            for (int i = 0; i < rows.Count; i++)
            {
                Undo.RecordObject(source, label);
                rows[i].Definition.Enabled = offered;
                MarkDirty(source);
            }

            Undo.CollapseUndoOperations(undoGroup);
        }

        internal static ConvaiActionDefinition DuplicateActions(ConvaiActionConfigSource source, IReadOnlyList<ConvaiActionRow> rows)
        {
            Undo.RecordObject(source, "Duplicate Actions");
            List<string> names = ConvaiActionsProductivityModel.CollectEffectiveActionNames(source);
            var inline = new List<ConvaiActionDefinition>(source.Definitions);
            ConvaiActionDefinition lastCopy = null;
            for (int i = 0; i < rows.Count; i++)
            {
                ConvaiActionDefinition copy = rows[i].Definition?.Clone();
                if (copy == null)
                    continue;

                copy.ActionName = ConvaiActionsProductivityModel.MakeDuplicateActionName(copy.ActionName, names);
                names.Add(copy.ActionName);
                inline.Add(copy);
                lastCopy = copy;
            }

            source.SetDefinitions(inline);
            MarkDirty(source);

            return lastCopy;
        }

        internal static void DeleteActions(ConvaiActionConfigSource source, IReadOnlyList<ConvaiActionRow> rows)
        {
            Undo.RecordObject(source, "Delete Actions");
            var inline = new List<ConvaiActionDefinition>(source.Definitions);
            for (int i = 0; i < rows.Count; i++)
            {
                int index = IndexOfDefinition(inline, rows[i].Definition);
                if (index >= 0)
                    inline.RemoveAt(index);
            }

            source.SetDefinitions(inline);
            MarkDirty(source);
        }

        internal static ConvaiActionDefinition DuplicateAction(ConvaiActionConfigSource source, ConvaiActionRow row)
        {
            Undo.RecordObject(source, "Duplicate Action");
            List<string> names = ConvaiActionsProductivityModel.CollectEffectiveActionNames(source);
            ConvaiActionDefinition copy = row.Definition.Clone();
            copy.ActionName = ConvaiActionsProductivityModel.MakeDuplicateActionName(copy.ActionName, names);

            var inline = new List<ConvaiActionDefinition>(source.Definitions);
            int insertAt = Mathf.Clamp(row.OwnerIndex + 1, 0, inline.Count);
            inline.Insert(insertAt, copy);
            source.SetDefinitions(inline);
            MarkDirty(source);

            return copy;
        }

        internal static void PasteAction(ConvaiActionConfigSource source, ConvaiActionDefinition pasted, Type behaviorType)
        {
            Undo.RecordObject(source, "Paste Action");
            List<string> names = ConvaiActionsProductivityModel.CollectEffectiveActionNames(source);
            pasted.ActionName = ConvaiActionsProductivityModel.MakeUniqueActionName(pasted.ActionName, names);
            ConvaiActionArchetypeCatalog.BindToBehavior(source, pasted, behaviorType);

            var inline = new List<ConvaiActionDefinition>(source.Definitions) { pasted };
            source.SetDefinitions(inline);
            MarkDirty(source);
        }

        internal static bool AssignCategory(
            ConvaiActionConfigSource source, List<ConvaiActionRow> rows, string category)
        {
            if (source == null || rows == null || rows.Count == 0)
                return false;

            string normalized = ConvaiActionCategory.Normalize(category);
            string label = normalized.Length == 0 ? "Remove Actions From Category" : $"File Actions Under '{normalized}'";

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);

            bool changedAnything = false;
            for (int i = 0; i < rows.Count; i++)
            {
                ConvaiActionDefinition definition = rows[i].Definition;
                if (definition == null || ConvaiActionCategory.AreSame(definition.Category, normalized))
                    continue;

                Undo.RecordObject(source, label);
                definition.Category = normalized;
                MarkDirty(source);
                changedAnything = true;
            }

            Undo.CollapseUndoOperations(undoGroup);

            return changedAnything;
        }

        internal static void ApplyCategorySuggestions(
            ConvaiActionConfigSource source, List<ConvaiActionsGrouping.CategorySuggestion> accepted)
        {
            if (source == null || accepted == null || accepted.Count == 0)
                return;

            const string label = "File Actions Under Categories";
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);

            for (int i = 0; i < accepted.Count; i++)
            {
                ConvaiActionsGrouping.CategorySuggestion suggestion = accepted[i];
                string category = ConvaiActionCategory.Normalize(suggestion.Category);
                if (category.Length == 0)
                    continue;

                for (int r = 0; r < suggestion.Rows.Count; r++)
                {
                    ConvaiActionDefinition definition = suggestion.Rows[r].Definition;
                    if (definition == null || ConvaiActionCategory.AreSame(definition.Category, category))
                        continue;

                    Undo.RecordObject(source, label);
                    definition.Category = category;
                    MarkDirty(source);
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
        }

        internal static bool DropRows(
            ConvaiActionConfigSource source,
            IReadOnlyList<ConvaiActionRow> draggedRows,
            ConvaiActionDefinition anchor,
            bool after,
            string category)
        {
            if (source == null || draggedRows.Count == 0)
                return false;

            IReadOnlyList<ConvaiActionDefinition> owned = source.Definitions;

            var moving = new List<ConvaiActionDefinition>(draggedRows.Count);
            bool categoryChanges = false;
            for (int i = 0; i < draggedRows.Count; i++)
            {
                ConvaiActionDefinition definition = draggedRows[i].Definition;
                if (definition == null)
                    continue;

                moving.Add(definition);
                categoryChanges |= !ConvaiActionCategory.AreSame(definition.Category, category);
            }

            if (moving.Count == 0)
                return false;

            List<ConvaiActionDefinition> reordered =
                ConvaiActionsGrouping.MoveWithin(owned, moving, anchor, after);

            if (!categoryChanges && SameOrder(owned, reordered))
                return false;

            string label = ConvaiActionCategory.IsUncategorized(category)
                ? "Move Actions"
                : $"File Actions Under '{category}'";

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);

            Undo.RecordObject(source, label);
            for (int i = 0; i < moving.Count; i++)
                moving[i].Category = category;

            source.SetDefinitions(reordered);
            MarkDirty(source);
            Undo.CollapseUndoOperations(undoGroup);

            return true;
        }

        private static bool SameOrder(
            IReadOnlyList<ConvaiActionDefinition> left, IReadOnlyList<ConvaiActionDefinition> right)
        {
            if (left == null || right == null || left.Count != right.Count)
                return false;

            for (int i = 0; i < left.Count; i++)
            {
                if (!ReferenceEquals(left[i], right[i]))
                    return false;
            }

            return true;
        }

        internal static bool ApplyLivePresetTemplates(ConvaiActionConfigSource source, IConvaiActionDebugPresetProvider provider)
        {
            if (UnityEngine.Application.isPlaying)
            {
                ConvaiLogger.Warning("Applying templates is edit-mode only.", LogCategory.Editor, callerFilePath: "ConvaiActionsEditorWindow.LiveAdvanced.cs");
                return false;
            }

            if (source == null)
            {
                ConvaiLogger.Warning("No ConvaiActionConfigSource found.", LogCategory.Editor, callerFilePath: "ConvaiActionsEditorWindow.LiveAdvanced.cs");
                return false;
            }

            IReadOnlyList<ConvaiActionDefinition> templates = provider?.BuildTemplates();
            if (templates == null || templates.Count == 0)
            {
                ConvaiLogger.Warning($"Provider '{provider?.DisplayName}' supplied no templates.", LogCategory.Editor, callerFilePath: "ConvaiActionsEditorWindow.LiveAdvanced.cs");
                return false;
            }

            Undo.RecordObject(source, $"Apply {provider.DisplayName} Action Templates");
            IReadOnlyList<ConvaiActionDefinition> existing = source.Definitions;

            var definitions = new List<ConvaiActionDefinition>(templates.Count);
            for (int i = 0; i < templates.Count; i++)
            {
                ConvaiActionDefinition template = templates[i];
                if (template == null || string.IsNullOrWhiteSpace(template.ActionName))
                    continue;

                definitions.Add(MergeLivePresetDefinition(template, FindLivePresetDefinition(existing, template.ActionName)));
            }

            CopyUnknownLivePresetDefinitions(existing, definitions);
            source.SetDefinitions(definitions);
            MarkDirty(source);

            ConvaiLogger.Info($"Applied '{provider.DisplayName}' action templates.", LogCategory.Editor, callerFilePath: "ConvaiActionsEditorWindow.LiveAdvanced.cs");
            return true;
        }

        private static ConvaiActionDefinition MergeLivePresetDefinition(
            ConvaiActionDefinition template, ConvaiActionDefinition previous)
        {
            ConvaiActionDefinition merged = template.Clone();
            if (previous == null)
                return merged;

            // Preserve scene wiring and authored dispatch tuning across template re-application.
            merged.Executor = previous.Executor != null ? previous.Executor : merged.Executor;
            merged.TimeoutSeconds = previous.TimeoutSeconds > 0f ? previous.TimeoutSeconds : merged.TimeoutSeconds;
            merged.FailurePolicyOverride = previous.FailurePolicyOverride != ConvaiActionFailurePolicyOverride.UseDispatcherDefault
                ? previous.FailurePolicyOverride
                : merged.FailurePolicyOverride;
            merged.WaitForBotSpeech = previous.WaitForBotSpeech || merged.WaitForBotSpeech;
            merged.DelayAfterBotSpeechSeconds = previous.DelayAfterBotSpeechSeconds > 0f
                ? previous.DelayAfterBotSpeechSeconds
                : merged.DelayAfterBotSpeechSeconds;
            return merged;
        }

        private static void CopyUnknownLivePresetDefinitions(
            IReadOnlyList<ConvaiActionDefinition> existing, List<ConvaiActionDefinition> definitions)
        {
            if (existing == null)
                return;

            for (int i = 0; i < existing.Count; i++)
            {
                ConvaiActionDefinition definition = existing[i];
                if (definition == null || string.IsNullOrWhiteSpace(definition.ActionName))
                    continue;

                if (FindLivePresetDefinition(definitions, definition.ActionName) != null)
                    continue;

                definitions.Add(definition.Clone());
            }
        }

        private static ConvaiActionDefinition FindLivePresetDefinition(
            IReadOnlyList<ConvaiActionDefinition> definitions, string actionName)
        {
            if (definitions == null || string.IsNullOrWhiteSpace(actionName))
                return null;

            for (int i = 0; i < definitions.Count; i++)
            {
                ConvaiActionDefinition definition = definitions[i];
                if (string.Equals(definition?.ActionName, actionName, StringComparison.OrdinalIgnoreCase))
                    return definition;
            }

            return null;
        }

        internal static (ConvaiActionsTransferModel.ImportResult Actions, int ObjectsAdded, int CharactersAdded) ImportActions(
            ConvaiActionConfigSource source, ConvaiActionsTransferModel.ExportDocument document,
            ConvaiActionsImportCollisionMode collisionMode, Action attentionChanged = null)
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Import Actions");
            Undo.RecordObject(source, "Import Actions");

            ConvaiActionsTransferModel.ImportResult result = ConvaiActionsTransferModel.ApplyImport(
                source.Definitions,
                ConvaiActionsProductivityModel.CollectEffectiveActionNames(source),
                document,
                collisionMode);
            for (int i = 0; i < result.Imported.Count; i++)
            {
                ConvaiActionsTransferModel.ImportedAction imported = result.Imported[i];
                if (ConvaiActionArchetypeCatalog.TryResolveBehaviorTypeName(imported.BehaviorTypeName, out Type behaviorType))
                    ConvaiActionArchetypeCatalog.BindToBehavior(source, imported.Definition, behaviorType);
            }
            source.SetDefinitions(result.Definitions);

            int objectsAdded = 0;
            if (document.Objects != null && document.Objects.Count > 0)
            {
                var objects = new List<ConvaiActionObjectDefinition>(source.Objects);
                objectsAdded = ConvaiActionsTransferModel.MergeKnownObjects(objects, document.Objects);
                if (objectsAdded > 0)
                    source.SetObjects(objects);
            }

            int charactersAdded = 0;
            if (document.Characters != null && document.Characters.Count > 0)
            {
                var characters = new List<ConvaiActionCharacterDefinition>(source.Characters);
                charactersAdded = ConvaiActionsTransferModel.MergeKnownCharacters(characters, document.Characters);
                if (charactersAdded > 0)
                    source.SetCharacters(characters);
            }

            MarkDirty(source);

            // Only fills a blank starting focus — an authored one is never silently overwritten.
            if (!string.IsNullOrWhiteSpace(document.InitialAttentionObject) &&
                string.IsNullOrWhiteSpace(source.InitialAttentionObject))
            {
                if (WriteInitialAttention(source, document.InitialAttentionObject)) attentionChanged?.Invoke();
            }

            Undo.CollapseUndoOperations(undoGroup);
            return (result, objectsAdded, charactersAdded);
        }
    }
}
