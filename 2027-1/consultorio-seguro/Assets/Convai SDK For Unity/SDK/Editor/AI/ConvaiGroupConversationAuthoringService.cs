using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Types;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     Authoring for <see cref="ConvaiGroupConversation" />: the scene brief, topics, member aliases, anchor,
    ///     setting overrides and head-turns of a group voice conversation.
    /// </summary>
    /// <remarks>
    ///     Like <see cref="ConvaiMultiCharacterAuthoringService" />, every field is optional, omitting one leaves it
    ///     as authored, and the request is planned in full before anything is written, so one bad value changes
    ///     nothing. Each value is checked with the connect's own <see cref="GroupConversationRequestValidator" />, so
    ///     a scene that would be refused at connect is refused while it is still being authored.
    /// </remarks>
    internal static class ConvaiGroupConversationAuthoringService
    {
        private const string UndoName = "Configure Convai Group Conversation";
        private const string GazeDwellThresholdKey = "gaze_dwell_threshold";

        /// <summary>The connect's <c>spatial</c> and <c>timing</c> keys, and the serialized override behind each.</summary>
        private static readonly (string Key, string Path)[] OverrideFields =
        {
            ("hearing_range_m", "_spatial.HearingRangeM"),
            ("pause_hysteresis_m", "_spatial.PauseHysteresisM"),
            ("address_radius_m", "_spatial.AddressRadiusM"),
            ("group_radius_m", "_spatial.GroupRadiusM"),
            (GazeDwellThresholdKey, "_spatial.GazeDwellThreshold"),
            ("lull_seconds", "_timing.LullSeconds"),
            ("player_reply_wait_seconds", "_timing.PlayerReplyWaitSeconds"),
            ("reply_to_question_window_seconds", "_timing.ReplyToQuestionWindowSeconds"),
            ("empty_transcript_timeout_seconds", "_timing.EmptyTranscriptTimeoutSeconds"),
            ("greeting_reentry_seconds", "_timing.GreetingReentrySeconds"),
            ("line_timeout_seconds", "_timing.LineTimeoutSeconds")
        };

        internal static string[] OverrideKeys => OverrideFields.Select(field => field.Key).ToArray();

        /// <param name="hostInstanceId">The GameObject that holds, or would hold, the component.</param>
        internal static ConvaiAuthoringResult Configure(
            ConvaiConfigureGroupConversationRequest request,
            out long hostInstanceId)
        {
            request ??= new ConvaiConfigureGroupConversationRequest();
            hostInstanceId = 0;

            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return ConvaiAuthoringResult.Failure(
                    "PLAY_MODE_ACTIVE",
                    ConvaiMcpAuthoringRun.PlayModeRefusal,
                    request.DryRun);

            if (!TryResolveHost(request.TargetInstanceId, out GameObject host, out ConvaiGroupConversation component,
                    out string code, out string error))
                return ConvaiAuthoringResult.Failure(code, error, request.DryRun);

            hostInstanceId = ConvaiMcpEntityRef.ToToolId(host);
            var result = new ConvaiAuthoringResult { DryRun = request.DryRun };
            if (component == null) result.Changes.Add($"Add Convai Group Conversation to '{host.name}'");

            SerializedObject current = component != null ? new SerializedObject(component) : null;
            var writes = new List<Action<SerializedObject>>();
            if (!TryPlan(current, request, result, writes))
                return result;

            if (!request.DryRun && result.Changes.Count > 0)
            {
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(UndoName);
                try
                {
                    if (component == null) component = Undo.AddComponent<ConvaiGroupConversation>(host);
                    Undo.RecordObject(component, UndoName);
                    var serialized = new SerializedObject(component);
                    foreach (Action<SerializedObject> write in writes) write(serialized);
                    serialized.ApplyModifiedProperties();
                    EditorSceneManager.MarkSceneDirty(host.scene);
                    Undo.CollapseUndoOperations(group);
                }
                catch (Exception exception)
                {
                    Undo.RevertAllDownToGroup(group);
                    return ConvaiAuthoringResult.Failure("MUTATION_FAILED", exception.GetBaseException().Message,
                        false);
                }
            }

            // The connect refuses a group conversation without a brief, so it stays an open input until set.
            string brief = request.SceneBrief ?? current?.FindProperty("_sceneBrief")?.stringValue;
            if (string.IsNullOrWhiteSpace(brief)) result.RequiredInputs.Add("sceneBrief");

            // A dry run leaves the old values on the component; TryPlan already checked the requested ones.
            ConvaiGroupConversationValidation.Collect(host, component, result.Warnings, brief,
                includeAuthored: !request.DryRun);
            // RequiredInputs already names a missing brief.
            if (result.RequiredInputs.Contains("sceneBrief"))
                result.Warnings.Remove(ConvaiGroupConversationValidation.MissingBriefWarning);
            result.Complete = result.RequiredInputs.Count == 0;
            return result;
        }

        private static bool TryPlan(
            SerializedObject current,
            ConvaiConfigureGroupConversationRequest request,
            ConvaiAuthoringResult result,
            List<Action<SerializedObject>> writes)
        {
            if (request.SceneBrief != null)
            {
                string brief = request.SceneBrief.Trim();
                if (brief.Length == 0)
                    return Refuse(result, "INVALID_SCENE_BRIEF",
                        "A group conversation needs a scene brief. Omit sceneBrief to leave it unchanged.");
                if (GroupConversationRequestValidator.DescribeInvalidBrief(brief) is { } briefProblem)
                    return Refuse(result, "INVALID_SCENE_BRIEF", briefProblem);
                PlanString(current, "_sceneBrief", brief, $"Scene Brief: {brief.Length} characters", result, writes);
            }

            if (request.PlayerDisplayName != null)
            {
                string displayName = request.PlayerDisplayName.Trim();
                if (GroupConversationRequestValidator.DescribeInvalidPlayerDisplayName(displayName) is { } nameProblem)
                    return Refuse(result, "INVALID_PLAYER_DISPLAY_NAME", nameProblem);
                PlanString(current, "_playerDisplayName", displayName,
                    displayName.Length > 0 ? $"Player Name: {displayName}" : "Player Name: the server's default",
                    result, writes);
            }

            if (request.Topics != null && !TryPlanTopics(current, request.Topics, result, writes)) return false;
            if (request.Members != null && !TryPlanMembers(current, request.Members, result, writes)) return false;

            if (request.ClearAnchor == true)
                PlanReference(current, "_anchor", null, "Anchor: none (the characters' center when it starts)",
                    result, writes);
            else if (request.AnchorInstanceId.HasValue)
            {
                if (!ConvaiMcpResolvers.TryGameObjectInLoadedScenes(
                        request.AnchorInstanceId.Value, out GameObject anchor, out string error))
                    return Refuse(result, "ANCHOR_NOT_FOUND", error);
                PlanReference(current, "_anchor", anchor.transform, $"Anchor: {anchor.name}", result, writes);
            }

            if (request.Overrides != null && !TryPlanOverrides(current, request.Overrides, result, writes))
                return false;

            if (request.DriveGaze.HasValue)
                PlanBool(current, "_driveGaze", request.DriveGaze.Value,
                    $"Drive Gaze: {(request.DriveGaze.Value ? "on" : "off")}", result, writes);

            return true;
        }

        private static bool TryPlanTopics(
            SerializedObject current,
            ConvaiGroupConversationTopicInput[] topics,
            ConvaiAuthoringResult result,
            List<Action<SerializedObject>> writes)
        {
            if (GroupConversationRequestValidator.DescribeInvalidTopicCount("topics", topics.Length) is { } countProblem)
                return Refuse(result, "INVALID_TOPIC", countProblem);

            var planned = new (string Id, string Text, ConvaiCharacter Starter)[topics.Length];
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < topics.Length; i++)
            {
                string field = $"topics[{i}]";
                ConvaiGroupConversationTopicInput topic = topics[i] ?? new ConvaiGroupConversationTopicInput();
                string text = topic.Text?.Trim() ?? string.Empty;
                string id = topic.Id?.Trim() ?? string.Empty;
                if (text.Length == 0)
                    return Refuse(result, "INVALID_TOPIC", $"{field}.text is required.");
                if (GroupConversationRequestValidator.DescribeInvalidTopicText(field, text) is { } textProblem)
                    return Refuse(result, "INVALID_TOPIC", textProblem);
                // A blank id is named t1, t2, ... at connect.
                if (id.Length > 0 &&
                    GroupConversationRequestValidator.DescribeInvalidTopicId(field, id, ids) is { } idProblem)
                    return Refuse(result, "INVALID_TOPIC", idProblem);
                if (!TryResolveStarter(topic, out ConvaiCharacter starter, out string code, out string error))
                    return Refuse(result, code, $"{field}: {error}");

                planned[i] = (id, text, starter);
            }

            SerializedProperty list = current?.FindProperty("_topics");
            if (list != null && list.arraySize == planned.Length &&
                planned.Select((topic, i) => (topic, element: list.GetArrayElementAtIndex(i))).All(pair =>
                    pair.element.FindPropertyRelative("Id").stringValue == pair.topic.Id &&
                    pair.element.FindPropertyRelative("Text").stringValue == pair.topic.Text &&
                    pair.element.FindPropertyRelative("Starter").objectReferenceValue == pair.topic.Starter))
                return true;

            result.Changes.Add($"Topics: {planned.Length}" + (planned.Length == 0
                ? string.Empty
                : " (" + string.Join(", ", planned.Select((topic, i) =>
                    (topic.Id.Length > 0 ? topic.Id : $"topic {i + 1}") +
                    (topic.Starter != null ? $" opened by {topic.Starter.gameObject.name}" : string.Empty))) + ")"));
            writes.Add(serialized =>
            {
                SerializedProperty target = serialized.FindProperty("_topics");
                target.arraySize = planned.Length;
                for (int i = 0; i < planned.Length; i++)
                {
                    SerializedProperty element = target.GetArrayElementAtIndex(i);
                    element.FindPropertyRelative("Id").stringValue = planned[i].Id;
                    element.FindPropertyRelative("Text").stringValue = planned[i].Text;
                    element.FindPropertyRelative("Starter").objectReferenceValue = planned[i].Starter;
                }
            });
            return true;
        }

        private static bool TryPlanMembers(
            SerializedObject current,
            ConvaiGroupConversationMemberInput[] members,
            ConvaiAuthoringResult result,
            List<Action<SerializedObject>> writes)
        {
            var planned = new (ConvaiCharacter Character, string[] Aliases)[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                string field = $"members[{i}]";
                ConvaiGroupConversationMemberInput member = members[i] ?? new ConvaiGroupConversationMemberInput();
                if (!ConvaiMcpResolvers.TryComponentInLoadedScenes(
                        member.CharacterInstanceId, out ConvaiCharacter character, out string error))
                    return Refuse(result, "MEMBER_NOT_FOUND", $"{field}: {error}");
                for (int j = 0; j < i; j++)
                    if (planned[j].Character == character)
                        return Refuse(result, "DUPLICATE_MEMBER",
                            $"{field}: '{character.gameObject.name}' is already listed at members[{j}].");

                string[] aliases = (member.Aliases ?? Array.Empty<string>())
                    .Select(alias => alias?.Trim())
                    .Where(alias => !string.IsNullOrEmpty(alias))
                    .ToArray();
                string aliasProblem =
                    GroupConversationRequestValidator.DescribeInvalidAliases($"{field}.aliases", aliases);
                if (aliasProblem != null) return Refuse(result, "INVALID_ALIAS", aliasProblem);

                planned[i] = (character, aliases);
            }

            SerializedProperty list = current?.FindProperty("_members");
            if (list != null && list.arraySize == planned.Length &&
                planned.Select((member, i) => (member, element: list.GetArrayElementAtIndex(i))).All(pair =>
                    pair.element.FindPropertyRelative("Character").objectReferenceValue == pair.member.Character &&
                    ReadStrings(pair.element.FindPropertyRelative("Aliases")).SequenceEqual(pair.member.Aliases)))
                return true;

            result.Changes.Add("Members: " + (planned.Length == 0
                ? "none"
                : string.Join(", ", planned.Select(member => member.Character.gameObject.name +
                    (member.Aliases.Length > 0 ? $" ({string.Join(", ", member.Aliases)})" : string.Empty)))));
            writes.Add(serialized =>
            {
                SerializedProperty target = serialized.FindProperty("_members");
                target.arraySize = planned.Length;
                for (int i = 0; i < planned.Length; i++)
                {
                    SerializedProperty element = target.GetArrayElementAtIndex(i);
                    element.FindPropertyRelative("Character").objectReferenceValue = planned[i].Character;
                    SerializedProperty aliases = element.FindPropertyRelative("Aliases");
                    aliases.arraySize = planned[i].Aliases.Length;
                    for (int a = 0; a < planned[i].Aliases.Length; a++)
                        aliases.GetArrayElementAtIndex(a).stringValue = planned[i].Aliases[a];
                }
            });
            return true;
        }

        private static bool TryPlanOverrides(
            SerializedObject current,
            ConvaiGroupConversationOverrideInput[] overrides,
            ConvaiAuthoringResult result,
            List<Action<SerializedObject>> writes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConvaiGroupConversationOverrideInput item in overrides)
            {
                string key = item?.Key?.Trim() ?? string.Empty;
                string path = OverrideFields.FirstOrDefault(field => field.Key == key).Path;
                if (path == null)
                    return Refuse(result, "UNKNOWN_OVERRIDE",
                        $"'{key}' is not a group conversation setting. Use one of: {string.Join(", ", OverrideKeys)}.");
                if (!seen.Add(key))
                    return Refuse(result, "DUPLICATE_OVERRIDE", $"'{key}' is listed more than once.");

                if (item.UseServerDefault)
                {
                    PlanBool(current, path + ".Override", false, $"{key}: the server's default", result, writes);
                    continue;
                }

                // Without this an omitted value would read as 0 and switch the override on at 0.
                if (!item.Value.HasValue)
                    return Refuse(result, "INVALID_OVERRIDE", $"'{key}' needs a value, or useServerDefault: true.");

                float value = item.Value.Value;
                string requirement = GroupConversationLimits.DescribeInvalidOverride(key, value);
                if (requirement != null)
                    return Refuse(result, "INVALID_OVERRIDE", $"'{key}' {requirement}.");

                if (current != null && current.FindProperty(path + ".Override").boolValue &&
                    Mathf.Approximately(current.FindProperty(path + ".Value").floatValue, value))
                    continue;

                result.Changes.Add($"{key}: {value}");
                writes.Add(serialized =>
                {
                    serialized.FindProperty(path + ".Override").boolValue = true;
                    serialized.FindProperty(path + ".Value").floatValue = value;
                });
            }

            return true;
        }

        /// <summary>
        ///     The GameObject to configure: the explicit target, else the scene's one group conversation, else the
        ///     only Convai Manager's GameObject.
        /// </summary>
        private static bool TryResolveHost(
            long targetInstanceId,
            out GameObject host,
            out ConvaiGroupConversation component,
            out string code,
            out string error)
        {
            component = null;
            code = string.Empty;
            if (targetInstanceId != 0)
            {
                if (!ConvaiMcpResolvers.TryGameObjectInLoadedScenes(targetInstanceId, out host, out error))
                {
                    code = "TARGET_NOT_FOUND";
                    return false;
                }

                component = host.GetComponent<ConvaiGroupConversation>();
                return true;
            }

            host = null;
            ConvaiGroupConversation[] existing = InLoadedScenes<ConvaiGroupConversation>();
            if (existing.Length > 1)
            {
                code = "GROUP_CONVERSATION_AMBIGUOUS";
                error = $"The loaded scenes have {existing.Length} Convai Group Conversation components. " +
                        "Send targetInstanceId to say which one.";
                return false;
            }

            if (existing.Length == 1)
            {
                component = existing[0];
                host = component.gameObject;
                error = string.Empty;
                return true;
            }

            ConvaiManager[] managers = InLoadedScenes<ConvaiManager>();
            if (managers.Length == 1)
            {
                host = managers[0].gameObject;
                error = string.Empty;
                return true;
            }

            code = "MANAGER_NOT_FOUND";
            error = managers.Length == 0
                ? "The loaded scenes have no ConvaiManager. Run Convai.SetupConversationScene first, or send targetInstanceId."
                : $"The loaded scenes have {managers.Length} ConvaiManager components. Send targetInstanceId to " +
                  "say where the group conversation goes.";
            return false;
        }

        private static bool TryResolveStarter(
            ConvaiGroupConversationTopicInput topic,
            out ConvaiCharacter starter,
            out string code,
            out string error)
        {
            starter = null;
            code = "STARTER_NOT_FOUND";
            error = string.Empty;
            if (topic.StarterCharacterInstanceId != 0)
                return ConvaiMcpResolvers.TryComponentInLoadedScenes(topic.StarterCharacterInstanceId, out starter, out error);

            string name = topic.StarterCharacterName?.Trim();
            if (string.IsNullOrEmpty(name)) return true;

            ConvaiCharacter[] matches = InLoadedScenes<ConvaiCharacter>()
                .Where(character =>
                    string.Equals(character.CharacterName?.Trim(), name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(character.gameObject.name, name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length == 1)
            {
                starter = matches[0];
                return true;
            }

            if (matches.Length > 1)
            {
                code = "STARTER_AMBIGUOUS";
                error = $"{matches.Length} characters are named '{name}'. Send starterCharacterInstanceId instead.";
                return false;
            }

            error = $"No Convai Character in the loaded scenes is named '{name}'. Run Convai.InspectScene for names.";
            return false;
        }

        private static T[] InLoadedScenes<T>() where T : Component =>
            ConvaiObjectFind.All<T>(true).Where(item => item.gameObject.scene.IsValid()).ToArray();

        private static IEnumerable<string> ReadStrings(SerializedProperty array)
        {
            for (int i = 0; i < array.arraySize; i++) yield return array.GetArrayElementAtIndex(i).stringValue;
        }

        private static bool Refuse(ConvaiAuthoringResult result, string code, string message)
        {
            result.Success = false;
            result.FailureCode = code;
            result.FailureMessage = message;
            result.Changes.Clear();
            return false;
        }

        // Each Plan* compares with the component when it exists; a component still to be added changes everything.

        private static void PlanString(SerializedObject current, string path, string value, string label,
            ConvaiAuthoringResult result, List<Action<SerializedObject>> writes)
        {
            if (current != null && current.FindProperty(path).stringValue == value) return;
            result.Changes.Add(label);
            writes.Add(serialized => serialized.FindProperty(path).stringValue = value);
        }

        private static void PlanBool(SerializedObject current, string path, bool value, string label,
            ConvaiAuthoringResult result, List<Action<SerializedObject>> writes)
        {
            if (current != null && current.FindProperty(path).boolValue == value) return;
            result.Changes.Add(label);
            writes.Add(serialized => serialized.FindProperty(path).boolValue = value);
        }

        private static void PlanReference(SerializedObject current, string path, Object value, string label,
            ConvaiAuthoringResult result, List<Action<SerializedObject>> writes)
        {
            if (current != null && current.FindProperty(path).objectReferenceValue == value) return;
            result.Changes.Add(label);
            writes.Add(serialized => serialized.FindProperty(path).objectReferenceValue = value);
        }
    }
}
