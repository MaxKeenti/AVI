using System;
using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Domain.Types;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using UnityEditor;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Shared.Compatibility;
using UnityEngine;

namespace Convai.Editor
{
    /// <summary>Shared group conversation setup checks for the Inspector, scene validator and MCP authoring.</summary>
    internal static class ConvaiGroupConversationValidation
    {
        internal const string MissingBriefWarning = "A Scene Brief is required for group conversation.";

        /// <summary>Each finding's message, for scene readiness and MCP authoring callers.</summary>
        /// <param name="includeAuthored">
        ///     False skips the checks of the component's authored values, for a caller that has already checked the
        ///     values it is about to write.
        /// </param>
        internal static void Collect(GameObject host, ConvaiGroupConversation component,
            ICollection<string> warnings, string brief = null, bool includeAuthored = true)
        {
            var findings = new List<ConvaiSetupFinding>();
            CollectFindings(host, component, findings, brief, includeAuthored, true);
            foreach (ConvaiSetupFinding finding in findings) warnings.Add(finding.Message);
        }

        /// <summary>
        ///     Every group conversation check, with an Inspector title, message and an undoable Room Manager fix.
        ///     Authored-value errors retain the backend validator's wire paths.
        /// </summary>
        internal static void CollectFindings(GameObject host, ConvaiGroupConversation component,
            List<ConvaiSetupFinding> findings, string brief = null, bool includeAuthored = true) =>
            CollectFindings(host, component, findings, brief, includeAuthored, false);

        /// <param name="forTools">
        ///     True words the two Room Manager findings for an MCP caller, naming the tool and argument
        ///     that fix them; false words them for the Inspector, naming the field a person sets.
        /// </param>
        private static void CollectFindings(GameObject host, ConvaiGroupConversation component,
            List<ConvaiSetupFinding> findings, string brief, bool includeAuthored, bool forTools)
        {
            void Add(string slug, string title, string message, string fixLabel = null, Action fix = null,
                UnityEngine.Object locate = null, string locateHint = null) => findings.Add(new ConvaiSetupFinding(
                    "convai.group." + slug, ConvaiModuleFindingSeverity.Error, title, message,
                    fixLabel: fixLabel, fix: fix, locate: locate, locateHint: locateHint));

            brief ??= component != null ? component.SceneBrief : null;
            if (string.IsNullOrWhiteSpace(brief)) Add("brief-missing", "Scene Brief Missing", MissingBriefWarning);
            else if (GroupConversationRequestValidator.DescribeInvalidBrief(brief) is { } briefProblem)
                Add("brief-invalid", "Scene Brief Invalid", briefProblem);
            // Only an enabled component registers itself with the connect, in OnEnable.
            if ((component != null && !component.enabled) || !host.activeInHierarchy)
                Add("off", "Group Conversation Off",
                    $"The Convai Group Conversation on '{host.name}' is disabled or inactive, so the room will " +
                    "connect as an ordinary multi-character room.");
            if (ConvaiObjectFind.All<ConvaiGroupConversation>(true).Any(other =>
                    other != component && other.enabled && other.gameObject.activeInHierarchy &&
                    other.gameObject.scene.IsValid()))
                Add("duplicate", "Another Group Conversation",
                    "The loaded scenes hold another enabled Convai Group Conversation. Only the most recently " +
                    "enabled one drives the room; remove or disable the others.");

            // TryGetComponent, not ?? on GetComponent: the Editor's fake null for a missing component is not null.
            ConvaiManager manager = host.TryGetComponent(out ConvaiManager onHost) ? onHost : Single<ConvaiManager>();
            if (manager == null)
                Add("manager-missing", "Convai Manager Missing", "A single Convai Manager is required to select the group conversation room.");
            else
            {
                ConvaiCharacter[] roster = manager.ResolveNextConnectionRoster().ToArray();
                int characters = roster.Length;
                if (component != null && includeAuthored) CollectAuthored(component, roster, (title, message) => Add("settings-invalid", title, message));
                if (characters < GroupConversationLimits.MinCharacters || characters > GroupConversationLimits.MaxCharacters)
                    Add("character-count", "Wrong Number Of Characters",
                        $"The next room would hold {characters} Convai Character{(characters == 1 ? "" : "s")}. A group conversation needs {GroupConversationLimits.MinCharacters} " +
                        $"to {GroupConversationLimits.MaxCharacters}, and the connect is refused otherwise.");
            }

            ConvaiRoomManager room = manager != null && manager.TryGetComponent(out ConvaiRoomManager onManager)
                ? onManager
                : Single<ConvaiRoomManager>();
            if (room == null)
            {
                Add("room-missing", "Convai Room Manager Missing", "A Convai Room Manager is required for group conversation.");
                return;
            }

            TurnTakingOptions turnTaking = room.EffectiveTurnTakingOptions;
            ConversationInputMode inputMode = turnTaking.Mode;
            if (inputMode != ConversationInputMode.PushToTalk)
                Add("push-to-talk", "Push To Talk Required",
                    forTools
                        ? $"The room uses {inputMode} input. A group conversation hears the player only through " +
                          "push-to-talk and refuses to connect without it; set inputMode to PushToTalk with " +
                          "Convai.ConfigureRoom."
                        : "A group conversation hears the player only through Push To Talk, and the connect is refused " +
                          "without it. Set How The Player Talks to Push To Talk on the Convai Room Manager.",
                    "Use Push To Talk", () => SetRoomEnum(room, "_turnTakingOptions.<Mode>k__BackingField",
                        (int)ConversationInputMode.PushToTalk, "Use Push To Talk"), room, "Conversation");
            if (room.EffectiveVisionContextEnabled)
                Add("vision", "Vision Must Be Off",
                    forTools
                        ? "The room has Vision on. A group conversation room connects with audio only, without " +
                          "vision; set visionMode to Off with Convai.ConfigureRoom."
                        : "A group conversation room connects with audio only. Set Vision to Off on the Convai Room Manager.",
                    "Turn Vision Off", () => SetRoomEnum(room, "_visionContextMode",
                        (int)ConvaiVisionContextMode.Off, "Turn Vision Off"), room, "Connection");
        }

        /// <summary>Writes one Room Manager enum as one named Undo step.</summary>
        private static void SetRoomEnum(ConvaiRoomManager room, string propertyPath, int value, string undoName)
        {
            if (room == null) return;
            using var serialized = new SerializedObject(room);
            SerializedProperty property = serialized.FindProperty(propertyPath);
            if (property == null || property.intValue == value) return;
            property.intValue = value;
            serialized.ApplyModifiedProperties();
            Undo.SetCurrentGroupName(undoName);
        }

        private static void CollectAuthored(ConvaiGroupConversation component, ConvaiCharacter[] roster,
            Action<string, string> add)
        {
            const string title = "Group Settings Invalid";
            GroupConversationConnectRequest request = component.BuildRequest(roster, out string error);
            if (error != null) add(title, error);

            // Collect has checked the brief already, as the value about to be written.
            string briefProblem = GroupConversationRequestValidator.DescribeInvalidBrief(request.Scene.Brief);
            string[] characterIds = roster.Select(character => character.CharacterId).ToArray();
            foreach (string problem in GroupConversationRequestValidator.Validate(request, characterIds))
                if (problem != briefProblem) add(title, problem);

            foreach (ConvaiCharacter character in roster)
                if (GroupConversationRequestValidator.DescribeInvalidAliases(
                        $"'{character.name}' Aliases", component.GetAliases(character)) is { } aliasProblem)
                    add(title, aliasProblem);
        }

        private static T Single<T>() where T : Component
        {
            T[] components = ConvaiObjectFind.All<T>(true)
                .Where(item => item.gameObject.scene.IsValid()).ToArray();
            return components.Length == 1 ? components[0] : null;
        }
    }
}
