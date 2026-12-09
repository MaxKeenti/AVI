using System;
using System.Collections.Generic;
using System.Globalization;
using Convai.CoreApi;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Checks a group conversation connect against <see cref="GroupConversationLimits" />. The connect refuses
    ///     on the first problem; the Editor lists them all, and MCP authoring checks each value before writing it.
    ///     Every problem names the field at fault.
    /// </summary>
    internal static class GroupConversationRequestValidator
    {
        /// <summary>Every problem with <paramref name="request" />, in the order a connect checks them.</summary>
        /// <param name="rosterCharacterIds">The room's Character IDs; a topic starter must be one of them.</param>
        internal static List<string> Validate(GroupConversationConnectRequest request,
            IReadOnlyList<string> rosterCharacterIds)
        {
            var problems = new List<string>();
            Add(problems, DescribeInvalidBrief(request.Scene?.Brief));
            Add(problems, DescribeInvalidPlayerDisplayName(request.Player?.DisplayName));

            GroupConversationSpatialOverrides spatial = request.Spatial;
            if (spatial != null)
            {
                AddSpatial(problems, "Hearing Range M", "hearing_range_m", spatial.HearingRangeM);
                AddSpatial(problems, "Pause Hysteresis M", "pause_hysteresis_m", spatial.PauseHysteresisM);
                AddSpatial(problems, "Address Radius M", "address_radius_m", spatial.AddressRadiusM);
                AddSpatial(problems, "Group Radius M", "group_radius_m", spatial.GroupRadiusM);
                AddSpatial(problems, "Gaze Dwell Threshold", "gaze_dwell_threshold", spatial.GazeDwellThreshold);
            }

            GroupConversationTimingOverrides timing = request.Timing;
            if (timing != null)
            {
                AddTiming(problems, "Lull Seconds", "lull_seconds", timing.LullSeconds);
                AddTiming(problems, "Player Reply Wait Seconds", "player_reply_wait_seconds",
                    timing.PlayerReplyWaitSeconds);
                AddTiming(problems, "Reply To Question Window Seconds", "reply_to_question_window_seconds",
                    timing.ReplyToQuestionWindowSeconds);
                AddTiming(problems, "Empty Transcript Timeout Seconds", "empty_transcript_timeout_seconds",
                    timing.EmptyTranscriptTimeoutSeconds);
                AddTiming(problems, "Greeting Reentry Seconds", "greeting_reentry_seconds",
                    timing.GreetingReentrySeconds);
                AddTiming(problems, "Line Timeout Seconds", "line_timeout_seconds", timing.LineTimeoutSeconds);
            }

            List<GroupConversationTopic> topics = request.Scene?.Topics;
            if (topics == null) return problems;

            Add(problems, DescribeInvalidTopicCount("group_conversation.scene.topics", topics.Count));
            var topicIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < topics.Count; i++)
            {
                string field = $"group_conversation.scene.topics[{i}]";
                GroupConversationTopic topic = topics[i];
                Add(problems, DescribeInvalidTopicId(field, topic?.Id, topicIds));
                if (topic == null) continue;

                Add(problems, DescribeInvalidTopicText(field, topic.Text));
                string starter = Trimmed(topic.StarterCharacterId);
                if (starter != null && !ContainsCharacterId(rosterCharacterIds, starter))
                    problems.Add($"{field}.starter_character_id '{starter}' is not a character in this room.");
            }

            return problems;
        }

        internal static string DescribeInvalidBrief(string brief)
        {
            if (string.IsNullOrWhiteSpace(brief)) return "group_conversation.scene.brief is required.";
            return brief.Length > GroupConversationLimits.MaxBriefLength
                ? $"group_conversation.scene.brief has {brief.Length} characters; the limit is " +
                  $"{GroupConversationLimits.MaxBriefLength}."
                : null;
        }

        internal static string DescribeInvalidPlayerDisplayName(string displayName)
        {
            displayName = displayName?.Trim();
            return displayName?.Length > GroupConversationLimits.MaxPlayerDisplayNameLength
                ? $"Player Display Name (group_conversation.player.display_name) has {displayName.Length} " +
                  $"characters; the limit is {GroupConversationLimits.MaxPlayerDisplayNameLength}."
                : null;
        }

        internal static string DescribeInvalidTopicCount(string field, int count) =>
            count > GroupConversationLimits.MaxTopics
                ? $"{field} has {count} entries; the limit is {GroupConversationLimits.MaxTopics}."
                : null;

        /// <param name="earlierIds">The ids of the topics before this one; a valid id is added to it.</param>
        internal static string DescribeInvalidTopicId(string field, string id, ISet<string> earlierIds)
        {
            if (string.IsNullOrWhiteSpace(id)) return $"{field}.id is required.";
            if (id.Length > GroupConversationLimits.MaxTopicIdLength)
                return $"{field}.id has {id.Length} characters; the limit is " +
                       $"{GroupConversationLimits.MaxTopicIdLength}.";
            if (id.StartsWith(GroupConversationLimits.FreeTopicIdPrefix, StringComparison.Ordinal))
                return $"{field}.id '{id}' starts with '{GroupConversationLimits.FreeTopicIdPrefix}', which the " +
                       "service uses for topics it picks once the authored ones run out. Rename the topic.";
            return earlierIds.Add(id) ? null : $"{field}.id '{id}' is already used by an earlier topic.";
        }

        internal static string DescribeInvalidTopicText(string field, string text) =>
            text?.Length > GroupConversationLimits.MaxTopicTextLength
                ? $"{field}.text has {text.Length} characters; the limit is " +
                  $"{GroupConversationLimits.MaxTopicTextLength}."
                : null;

        /// <param name="aliases">One character's aliases, trimmed, without blanks.</param>
        internal static string DescribeInvalidAliases(string field, IReadOnlyList<string> aliases)
        {
            foreach (string alias in aliases)
                if (alias.Length > GroupConversationLimits.MaxAliasLength)
                    return $"{field}: '{alias}' has {alias.Length} characters; the limit is " +
                           $"{GroupConversationLimits.MaxAliasLength}.";

            return aliases.Count > GroupConversationLimits.MaxAliases
                ? $"{field} has {aliases.Count} entries; the limit is {GroupConversationLimits.MaxAliases}."
                : null;
        }

        private static void AddSpatial(List<string> problems, string field, string key, float? value) =>
            AddOverride(problems, "Spatial Overrides", field, "spatial", key, value);

        private static void AddTiming(List<string> problems, string field, string key, float? value) =>
            AddOverride(problems, "Timing Overrides", field, "timing", key, value);

        // Named by its Group Conversation inspector field, where the author fixes it, and by its wire path.
        private static void AddOverride(List<string> problems, string inspectorSection, string field,
            string wireSection, string key, float? value)
        {
            if (value is not float sent) return;

            string problem = GroupConversationLimits.DescribeInvalidOverride(key, sent);
            if (problem != null)
                problems.Add($"{inspectorSection} > {field} (group_conversation.{wireSection}.{key}) is " +
                             $"{sent.ToString(CultureInfo.InvariantCulture)}; it {problem}.");
        }

        private static bool ContainsCharacterId(IReadOnlyList<string> characterIds, string characterId)
        {
            foreach (string id in characterIds)
                if (string.Equals(Trimmed(id), characterId, StringComparison.Ordinal))
                    return true;
            return false;
        }

        private static void Add(List<string> problems, string problem)
        {
            if (problem != null) problems.Add(problem);
        }

        private static string Trimmed(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
