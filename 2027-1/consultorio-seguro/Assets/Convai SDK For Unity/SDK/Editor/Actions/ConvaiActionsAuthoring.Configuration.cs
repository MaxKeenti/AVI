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
        // Planning owns the captured components. Read request collections and attention only at
        // their original write points, after component/placeholder creation can run Editor callbacks.
        internal static ConvaiActionConfigSource ConfigureActions(
            GameObject host, ConvaiActionConfigSource source, ConvaiActionDispatcher dispatcher,
            ConvaiActionDefinitionDto[] definitions, Func<IEnumerable<(string Name, string Description, long ObjectId)>> objects,
            Func<IEnumerable<(string Name, string Description, long ObjectId)>> characters, Func<string> initialAttention,
            Func<long, UnityEngine.Object> resolve)
        {
            source ??= Undo.AddComponent<ConvaiActionConfigSource>(host);
            dispatcher ??= Undo.AddComponent<ConvaiActionDispatcher>(host);
            Undo.RecordObject(source, "Configure Convai Actions");
            UpsertDefinitions(source, definitions, resolve);
            source.SetObjects(UpsertTargets(source.Objects, objects(), item => item?.Name,
                (item, input) =>
                {
                    item.Name = input.Name.Trim();
                    item.Description = input.Description ?? string.Empty;
                    item.GameObjectReference = resolve(input.ObjectId) as GameObject;
                }));
            source.SetCharacters(UpsertTargets(source.Characters, characters(), item => item?.Name,
                (item, input) =>
                {
                    item.Name = input.Name.Trim();
                    item.Bio = input.Description ?? string.Empty;
                    item.GameObjectReference = resolve(input.ObjectId) as GameObject;
                }));
            source.SetInitialAttentionObject(initialAttention());
            EditorUtility.SetDirty(source);
            PrefabUtility.RecordPrefabInstancePropertyModifications(source);
            return source;
        }

        private static void UpsertDefinitions(ConvaiActionConfigSource source, ConvaiActionDefinitionDto[] inputs, Func<long, UnityEngine.Object> resolve)
        {
            var list = new List<ConvaiActionDefinition>(source.Definitions);
            for (int i = 0; i < inputs.Length; i++)
            {
                ConvaiActionDefinitionDto input = inputs[i];
                int index = FindByName(list, input.Name, item => item.ActionName);
                ConvaiActionDefinition definition = index < 0 ? new ConvaiActionDefinition() : list[index];
                definition.ActionName = input.Name.Trim();
                definition.Description = input.Description ?? string.Empty;
                definition.Parameters = ConvaiActionsTransferModel.ToParameters(input.Parameters);
                definition.TargetRequirement = input.TargetRequirement;
                definition.TimeoutSeconds = Mathf.Max(0f, input.TimeoutSeconds);
                definition.WaitForBotSpeech = input.WaitForBotSpeech;
                definition.DelayAfterBotSpeechSeconds = Mathf.Max(0f, input.DelayAfterBotSpeechSeconds);
                if (input.Enabled.HasValue) definition.Enabled = input.Enabled.Value;
                if (input.FailurePolicy.HasValue) definition.FailurePolicyOverride = input.FailurePolicy.Value;
                if (input.AnswerDelivery.HasValue) definition.AnswerDelivery = input.AnswerDelivery.Value;
                if (input.Category != null) definition.Category = input.Category;
                MonoBehaviour executor = input.ExecutorInstanceId == 0
                    ? definition.Executor
                    : resolve(input.ExecutorInstanceId) as MonoBehaviour;
                definition.Executor = executor != null ? executor : ConvaiActionsAuthoringDefaults.AddPlaceholderExecutor(source);
                if (index < 0) list.Add(definition);
            }
            source.SetDefinitions(list);
        }

        private static List<T> UpsertTargets<T>(IReadOnlyList<T> existing, IEnumerable<(string Name, string Description, long ObjectId)> inputs,
            Func<T, string> nameOf, Action<T, (string Name, string Description, long ObjectId)> write) where T : class, new()
        {
            var list = new List<T>(existing);
            inputs ??= Array.Empty<(string Name, string Description, long ObjectId)>();
            foreach (var input in inputs)
            {
                if (string.IsNullOrWhiteSpace(input.Name)) continue;
                int index = FindByName(list, input.Name, nameOf);
                T item = index < 0 ? new T() : list[index];
                write(item, input);
                if (index < 0) list.Add(item);
            }
            return list;
        }

        private static int FindByName<T>(IReadOnlyList<T> list, string name, Func<T, string> nameOf) where T : class
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && string.Equals(nameOf(list[i]), name?.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }
}
