using System;
using System.Collections.Generic;
using Convai.Runtime;
using Convai.Editor.Actions;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Domain.Types;
using Convai.Runtime.Events;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;

namespace Convai.Editor.AI
{
    internal static class ConvaiFeatureAuthoringService
    {
        internal static object ConfigureActions(ConvaiConfigureActionsRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanActions(request));

        private static Plan PlanActions(ConvaiConfigureActionsRequest request)
        {
            if (request == null || request.CharacterInstanceId == 0)
                return Stop(Failure.Create("TARGET_REQUIRED", "characterInstanceId is required."));
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(Failure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));

            ConvaiActionDefinitionDto[] definitions = request.Definitions ?? Array.Empty<ConvaiActionDefinitionDto>();
            if (!ValidateActionInputs(character.gameObject.scene, definitions, request.Objects, request.Characters, out error))
                return Stop(Failure.Create("INVALID_ACTION_INPUT", error));

            var changes = new List<string>();
            var blocked = new List<string>();
            ConvaiActionConfigSource source = character.GetComponent<ConvaiActionConfigSource>();
            ConvaiActionDispatcher dispatcher = character.GetComponent<ConvaiActionDispatcher>();
            if (source == null) changes.Add("Add ConvaiActionConfigSource");
            if (dispatcher == null) changes.Add("Add ConvaiActionDispatcher");
            BuildActionDiff(source, definitions, request.Objects, request.Characters,
                request.InitialAttentionObject, changes, blocked);

            bool hasChanges = changes.Count > 0;
            return Prepare(request.DryRun, "Configure Convai Actions", () => character.gameObject.scene,
                hasChanges ? Apply : null, Describe,
                UndoNameTiming.BeforeApply);

            void Apply()
            {
                source = ConvaiActionsAuthoring.ConfigureActions(character.gameObject, source, dispatcher,
                    definitions, () => ProjectTargets(request.Objects), () => ProjectTargets(request.Characters),
                    () => request.InitialAttentionObject, ResolveEntityObject);
            }

            Result Describe(bool dryRun)
            {
                if (!dryRun && hasChanges)
                {
                    ConvaiActionSetupReport report = ConvaiActionSetupReport.Run(character);
                    blocked.Clear();
                    for (int i = 0; i < report.Findings.Count; i++)
                    {
                        ConvaiSetupFinding finding = report.Findings[i];
                        if (finding.Severity == ConvaiModuleFindingSeverity.Error ||
                            finding.Id.StartsWith(ConvaiActionSetupReport.UnwiredBehaviorIdPrefix, StringComparison.Ordinal))
                            blocked.Add($"{finding.Title}: {finding.Message}");
                    }
                }
                return FeatureResult(dryRun, changes, blocked, character, character, source);
            }
        }

        internal static object ConfigureTranscripts(ConvaiConfigureTranscriptsRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanTranscripts(request));

        private static Plan PlanTranscripts(ConvaiConfigureTranscriptsRequest request)
        {
            request ??= new ConvaiConfigureTranscriptsRequest();
            if (!ConvaiMcpResolvers.TryManager(request.ManagerInstanceId, true,
                    out ConvaiManager manager, out string error))
                return Stop(Failure.Create(ConvaiMcpResolvers.ManagerErrorCode, error));
            if (!ConvaiMcpResolvers.TryHost(request.HostInstanceId, manager.gameObject, false,
                    out GameObject host, out error))
                return Stop(Failure.Create("INVALID_TARGET", error));

            var changes = new List<string>();
            ConvaiTranscriptEventRelay existingRelay = host.GetComponent<ConvaiTranscriptEventRelay>();
            GameObject transcriptPrefab = null;
            if (request.Mode == ConvaiTranscriptToolMode.EventRelay)
            {
                if (existingRelay == null) changes.Add("Add ConvaiTranscriptEventRelay");
                else if (!RelayMatches(existingRelay, manager, request)) changes.Add("Update ConvaiTranscriptEventRelay");
            }
            else if (request.Mode is ConvaiTranscriptToolMode.ChatUI or ConvaiTranscriptToolMode.WorldSpaceChatUI)
            {
                string file = request.Mode == ConvaiTranscriptToolMode.ChatUI
                    ? "TranscriptUI_Chat.prefab"
                    : "TranscriptUI_Chat_WorldSpace.prefab";
                string path = $"{ConvaiSdkLocation.AssetRoot}Prefabs/TranscriptUI/{file}";
                transcriptPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (transcriptPrefab == null)
                    return Stop(Failure.Create("PREFAB_NOT_FOUND", $"Shipped transcript prefab not found: {path}"));
                if (!HasPrefabInstance(transcriptPrefab, host.scene))
                    changes.Add($"Instantiate shipped {request.Mode} prefab");
            }
            var blocked = new List<string>();
            if (ConvaiSettings.Instance == null || !ConvaiSettings.Instance.TranscriptSystemEnabled)
                blocked.Add("Enable Transcript System in Edit > Project Settings > Convai SDK.");

            return Prepare(request.DryRun, "Configure Convai Transcripts", () => host.scene,
                changes.Count == 0 ? null : Apply, dryRun => FeatureResult(dryRun, changes, blocked, host.transform,
                    null, request.Mode == ConvaiTranscriptToolMode.EventRelay ? host.GetComponent<ConvaiTranscriptEventRelay>() : null),
                UndoNameTiming.BeforeApply);

            void Apply()
            {
                if (request.Mode == ConvaiTranscriptToolMode.EventRelay)
                {
                    ConvaiTranscriptEventRelay relay = host.GetComponent<ConvaiTranscriptEventRelay>() ?? Undo.AddComponent<ConvaiTranscriptEventRelay>(host);
                    Undo.RecordObject(relay, "Configure Transcript Relay");
                    var serialized = new SerializedObject(relay);
                    serialized.FindProperty("_manager").objectReferenceValue = manager;
                    serialized.FindProperty("_autoResolveManager").boolValue = false;
                    serialized.FindProperty("_speakerFilter").enumValueIndex = (int)request.SpeakerFilter;
                    serialized.FindProperty("_characterIdFilter").stringValue = request.CharacterIdFilter ?? string.Empty;
                    serialized.ApplyModifiedProperties();
                }
                else if (request.Mode is ConvaiTranscriptToolMode.ChatUI or ConvaiTranscriptToolMode.WorldSpaceChatUI)
                {
                    if (!HasPrefabInstance(transcriptPrefab, host.scene))
                    {
                        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(transcriptPrefab, host.scene);
                        Undo.RegisterCreatedObjectUndo(instance, "Create Transcript UI");
                    }
                }
            }
        }

        private static Result FeatureResult(bool dryRun, IReadOnlyList<string> changes,
            IReadOnlyList<string> blocked, Component target, ConvaiCharacter character, Component component) =>
            Result.Success(dryRun ? "Previewed Convai feature configuration." : "Configured Convai feature.",
                dryRun, true, changes, blockers: blocked, character: character, component: component,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(target) });

        private static bool ValidateActionInputs(
            Scene scene,
            ConvaiActionDefinitionDto[] definitions,
            ConvaiActionTargetInput[] objects,
            ConvaiActionTargetInput[] characters,
            out string error)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < definitions.Length; i++)
            {
                ConvaiActionDefinitionDto input = definitions[i];
                if (input == null || string.IsNullOrWhiteSpace(input.Name))
                {
                    error = $"Action definition #{i + 1} requires a name.";
                    return false;
                }
                if (!names.Add(input.Name.Trim()))
                {
                    error = $"Duplicate action definition '{input.Name.Trim()}'.";
                    return false;
                }
                if (input.ExecutorInstanceId != 0)
                {
                    MonoBehaviour executor = ResolveEntityObject(input.ExecutorInstanceId) as MonoBehaviour;
                    if (executor is not IConvaiActionExecutor || executor.gameObject.scene != scene)
                    {
                        error = $"Executor instance ID {input.ExecutorInstanceId} must implement IConvaiActionExecutor in the active scene.";
                        return false;
                    }
                }
            }

            if (!ValidateTargets(scene, objects, "object", out error) ||
                !ValidateTargets(scene, characters, "character", out error))
                return false;

            error = string.Empty;
            return true;
        }

        private static bool ValidateTargets(Scene scene, ConvaiActionTargetInput[] inputs, string label, out string error)
        {
            inputs ??= Array.Empty<ConvaiActionTargetInput>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < inputs.Length; i++)
            {
                ConvaiActionTargetInput input = inputs[i];
                if (input == null || string.IsNullOrWhiteSpace(input.Name))
                {
                    error = $"Action {label} #{i + 1} requires a name.";
                    return false;
                }
                if (!names.Add(input.Name.Trim()))
                {
                    error = $"Duplicate action {label} '{input.Name.Trim()}'.";
                    return false;
                }
                GameObject target = ResolveEntityObject(input.GameObjectInstanceId) as GameObject;
                if (target == null || target.scene != scene)
                {
                    error = $"Action {label} '{input.Name.Trim()}' requires a GameObject instance ID in the active scene.";
                    return false;
                }
            }
            error = string.Empty;
            return true;
        }

        private static void BuildActionDiff(
            ConvaiActionConfigSource source,
            ConvaiActionDefinitionDto[] definitions,
            ConvaiActionTargetInput[] objects,
            ConvaiActionTargetInput[] characters,
            string initialAttention,
            ICollection<string> changes,
            ICollection<string> blocked)
        {
            for (int i = 0; i < definitions.Length; i++)
            {
                ConvaiActionDefinitionDto input = definitions[i];
                int index = source == null ? -1 : FindByName(source.Definitions, input.Name, item => item?.ActionName);
                ConvaiActionDefinition existing = index < 0 ? null : source.Definitions[index];
                MonoBehaviour requestedExecutor = input.ExecutorInstanceId == 0
                    ? existing?.Executor
                    : ResolveEntityObject(input.ExecutorInstanceId) as MonoBehaviour;
                if (existing == null || !DefinitionMatches(existing, input, requestedExecutor))
                    changes.Add($"Upsert action '{input.Name.Trim()}'");
                if (requestedExecutor == null || ConvaiActionsAuthoringDefaults.IsUnwiredPlaceholder(requestedExecutor))
                    blocked.Add(ConvaiActionsAuthoringDefaults.UnwiredPlaceholderMessage(input.Name.Trim()));
            }

            AddTargetDiffs(source?.Objects, objects, "object",
                item => (item.Name, item.Description, item.GameObjectReference), changes);
            AddTargetDiffs(source?.Characters, characters, "character",
                item => (item.Name, item.Bio, item.GameObjectReference), changes);
            string normalizedAttention = initialAttention?.Trim() ?? string.Empty;
            if (source != null && !string.Equals(source.InitialAttentionObject ?? string.Empty, normalizedAttention, StringComparison.Ordinal))
                changes.Add("Update initial attention object");
        }

        // Nullable inputs mean "leave the authored value unchanged", so they only count when set.
        private static bool DefinitionMatches(ConvaiActionDefinition existing, ConvaiActionDefinitionDto input, MonoBehaviour executor) =>
            string.Equals(existing.ActionName ?? string.Empty, input.Name.Trim(), StringComparison.Ordinal) &&
            string.Equals(existing.Description ?? string.Empty, input.Description ?? string.Empty, StringComparison.Ordinal) &&
            existing.TargetRequirement == input.TargetRequirement &&
            Mathf.Approximately(existing.TimeoutSeconds, Mathf.Max(0f, input.TimeoutSeconds)) &&
            existing.WaitForBotSpeech == input.WaitForBotSpeech &&
            Mathf.Approximately(existing.DelayAfterBotSpeechSeconds, Mathf.Max(0f, input.DelayAfterBotSpeechSeconds)) &&
            existing.Executor == executor &&
            (!input.Enabled.HasValue || existing.Enabled == input.Enabled.Value) &&
            (!input.FailurePolicy.HasValue || existing.FailurePolicyOverride == input.FailurePolicy.Value) &&
            (!input.AnswerDelivery.HasValue || existing.AnswerDelivery == input.AnswerDelivery.Value) &&
            // Compared normalized, so "  Counter " is not reported as a change to "Counter".
            (input.Category == null || string.Equals(existing.Category, ConvaiActionDefinition.NormalizeCategory(input.Category), StringComparison.Ordinal)) &&
            ParametersMatch(existing.Parameters, ConvaiActionsTransferModel.ToParameters(input.Parameters));

        private static bool ParametersMatch(List<ConvaiActionParameterDefinition> existing, List<ConvaiActionParameterDefinition> requested)
        {
            existing ??= new List<ConvaiActionParameterDefinition>();
            if (existing.Count != requested.Count) return false;
            for (int i = 0; i < requested.Count; i++)
            {
                ConvaiActionParameterDefinition item = existing[i] ?? new ConvaiActionParameterDefinition();
                ConvaiActionParameterDefinition input = requested[i];
                if (!string.Equals(item.Name ?? string.Empty, input.Name, StringComparison.Ordinal) ||
                    !string.Equals(item.Description ?? string.Empty, input.Description, StringComparison.Ordinal) ||
                    item.Type != input.Type ||
                    !string.Equals(item.Connector ?? string.Empty, input.Connector, StringComparison.Ordinal))
                    return false;
                List<string> choices = item.Choices ?? new List<string>();
                if (choices.Count != input.Choices.Count) return false;
                for (int j = 0; j < choices.Count; j++)
                    if (!string.Equals(choices[j] ?? string.Empty, input.Choices[j] ?? string.Empty, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private static void AddTargetDiffs<T>(IReadOnlyList<T> list, ConvaiActionTargetInput[] inputs, string label,
            Func<T, (string Name, string Description, GameObject Target)> read, ICollection<string> changes) where T : class
        {
            inputs ??= Array.Empty<ConvaiActionTargetInput>();
            for (int i = 0; i < inputs.Length; i++)
            {
                ConvaiActionTargetInput input = inputs[i];
                int index = list == null ? -1 : FindByName(list, input.Name, item => read(item).Name);
                GameObject target = ResolveEntityObject(input.GameObjectInstanceId) as GameObject;
                if (index < 0 ||
                    !string.Equals(read(list[index]).Description ?? string.Empty, input.Description ?? string.Empty, StringComparison.Ordinal) ||
                    read(list[index]).Target != target)
                    changes.Add($"Upsert action {label} '{input.Name.Trim()}'");
            }
        }

        private static bool RelayMatches(ConvaiTranscriptEventRelay relay, ConvaiManager manager,
            ConvaiConfigureTranscriptsRequest request) =>
            relay.Manager == manager && !relay.AutoResolveManager && relay.SpeakerTypeFilter == request.SpeakerFilter &&
            string.Equals(relay.CharacterIdFilter ?? string.Empty, request.CharacterIdFilter ?? string.Empty, StringComparison.Ordinal);

        private static bool HasPrefabInstance(GameObject prefab, Scene scene)
        {
            GameObject[] objects = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < objects.Length; i++)
            {
                GameObject candidate = objects[i];
                if (candidate == null || candidate.scene != scene || !candidate.scene.IsValid()) continue;
                if (PrefabUtility.GetCorrespondingObjectFromSource(candidate) == prefab) return true;
            }
            return false;
        }



        private static IEnumerable<(string Name, string Description, long ObjectId)> ProjectTargets(ConvaiActionTargetInput[] inputs)
        {
            if (inputs == null) yield break;
            for (int i = 0; i < inputs.Length; i++)
            {
                ConvaiActionTargetInput input = inputs[i];
                if (input != null) yield return (input.Name, input.Description, input.GameObjectInstanceId);
            }
        }

        private static int FindByName<T>(IReadOnlyList<T> list, string name, Func<T, string> nameOf) where T : class
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && string.Equals(nameOf(list[i]), name?.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static UnityEngine.Object ResolveEntityObject(long id) => ConvaiMcpEntityRef.Resolve(id);
    }
}
