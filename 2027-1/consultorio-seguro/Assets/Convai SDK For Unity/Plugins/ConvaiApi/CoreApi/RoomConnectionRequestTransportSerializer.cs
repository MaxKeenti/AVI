#nullable enable
using System;
using System.Collections.Generic;
using Convai.Api.Transport;
using Convai.Shared.Actions;
using Newtonsoft.Json;

namespace Convai.CoreApi
{
    /// <summary>
    /// Prepares and serializes room-connect requests so every transport sends the same wire contract.
    /// </summary>
    internal static class RoomConnectionRequestTransportSerializer
    {
        internal const int MultiCharacterMaxCharacters = 50;

        private static readonly JsonSerializerSettings ConnectRequestJsonSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore
        };

        internal static void PrepareForTransport(
            RoomConnectionRequest request,
            string invocationSource,
            string? clientVersion)
        {
            ValidateRequest(request);
            NormalizeIdentityFields(request);
            PopulateInvocationMetadata(request, invocationSource, clientVersion);
        }

        internal static string SerializeForTransport(
            RoomConnectionRequest request,
            string invocationSource,
            string? clientVersion)
        {
            PrepareForTransport(request, invocationSource, clientVersion);
            return JsonConvert.SerializeObject(request, ConnectRequestJsonSettings);
        }

        internal static void PopulateInvocationMetadata(
            RoomConnectionRequest request,
            string invocationSource,
            string? clientVersion)
        {
            request.InvocationMetadata ??= new RoomInvocationMetadata();

            if (string.IsNullOrWhiteSpace(request.InvocationMetadata.Source))
            {
                request.InvocationMetadata.Source = invocationSource;
            }

            if (string.IsNullOrWhiteSpace(request.InvocationMetadata.ClientVersion))
            {
                request.InvocationMetadata.ClientVersion = clientVersion;
            }
        }

        internal static void ValidateRequest(RoomConnectionRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            ValidateCharacterTopology(request);

            if (!string.IsNullOrWhiteSpace(request.SharedSessionKey) &&
                string.IsNullOrWhiteSpace(request.EndUserId))
                throw BadRequest("shared_session_key requires end_user_id for memory isolation");

            if (string.IsNullOrWhiteSpace(request.Transport))
                throw BadRequest("Transport type is required");

            string connectionType = request.ConnectionType?.Trim().ToLowerInvariant() ?? string.Empty;
            if (connectionType != "audio" && connectionType != "video")
                throw BadRequest("connection_type must be audio or video");
            request.ConnectionType = connectionType;

            if (request.GroupConversation != null)
                ValidateGroupConversationTopology(request);
        }

        /// <summary>The room shape a group conversation requires (contract section 1.1).</summary>
        private static void ValidateGroupConversationTopology(RoomConnectionRequest request)
        {
            int characterCount = request.Characters?.Count ?? 0;
            if (characterCount < 2 || characterCount > 4)
                throw BadRequest("group_conversation requires characters with 2 to 4 entries");
            if (!string.Equals(request.Mode, "create", StringComparison.OrdinalIgnoreCase))
                throw BadRequest("group_conversation requires mode=create");
            if (request.ConnectionType != "audio")
                throw BadRequest("group_conversation requires connection_type=audio");
            if (request.MaxNumParticipants != 1)
                throw BadRequest("group_conversation requires max_num_participants=1");
        }

        private static void ValidateCharacterTopology(RoomConnectionRequest request)
        {
            bool hasCharacter = !string.IsNullOrWhiteSpace(request.CharacterId);
            bool hasRoster = request.Characters != null;
            bool isJoin = string.Equals(request.Mode, "join", StringComparison.OrdinalIgnoreCase);
            bool topologyFreeJoin = isJoin && !hasCharacter && !hasRoster;

            if (topologyFreeJoin)
            {
                int locatorCount = (string.IsNullOrWhiteSpace(request.RoomSessionId) ? 0 : 1) +
                                   (string.IsNullOrWhiteSpace(request.SharedSessionKey) ? 0 : 1);
                if (locatorCount != 1)
                    throw BadRequest(
                        "Multi-character joins require exactly one of room_session_id or shared_session_key");
                if (string.IsNullOrWhiteSpace(request.EndUserId))
                    throw BadRequest("Multi-character joins require end_user_id");
                if (!string.IsNullOrWhiteSpace(request.CharacterSessionId))
                    throw BadRequest("Multi-character joins must not include character_session_id");
                if (!string.IsNullOrWhiteSpace(request.RoomName))
                    throw BadRequest("Multi-character joins must not include room_name");
                if (request.SpawnAgent.HasValue)
                    throw BadRequest("Multi-character joins must not include spawn_agent");
                if (request.MaxNumParticipants.HasValue)
                    throw BadRequest("Multi-character joins must not include max_num_participants");
                return;
            }

            if (hasCharacter == hasRoster)
                throw BadRequest("Provide exactly one of character_id or characters");

            if (!hasRoster) return;
            if (isJoin)
                throw BadRequest("characters is only valid when creating a room");
            if (request.Characters!.Count < 1 || request.Characters.Count > MultiCharacterMaxCharacters)
                throw BadRequest($"characters must contain between 1 and {MultiCharacterMaxCharacters} entries");
            if (string.IsNullOrWhiteSpace(request.EndUserId))
                throw BadRequest("Multi-character rooms require end_user_id");
            if (request.SpawnAgent != true)
                throw BadRequest("Multi-character rooms require spawn_agent=true");
            if (!string.Equals(request.Transport, "livekit", StringComparison.OrdinalIgnoreCase))
                throw BadRequest("Multi-character rooms require LiveKit transport");
            if (!string.IsNullOrWhiteSpace(request.CharacterSessionId))
                throw BadRequest("Top-level character_session_id is invalid with characters");

            var sessionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (RoomConnectionCharacterRequest character in request.Characters)
            {
                if (character == null || string.IsNullOrWhiteSpace(character.CharacterId))
                    throw BadRequest("Every characters entry requires character_id");
                if (!string.IsNullOrWhiteSpace(character.CharacterSessionId) &&
                    !sessionIds.Add(character.CharacterSessionId.Trim()))
                    throw BadRequest("character_session_id values must be unique within a roster");
            }
        }

        private static ConvaiApiException BadRequest(string message) =>
            new(message, ConvaiApiErrorCategory.BadRequest);

        private static void NormalizeIdentityFields(RoomConnectionRequest request)
        {
            request.CharacterId = NormalizeTextOrNull(request.CharacterId);
            request.CharacterSessionId = NormalizeTextOrNull(request.CharacterSessionId);
            request.RoomSessionId = NormalizeTextOrNull(request.RoomSessionId);
            request.SharedSessionKey = NormalizeTextOrNull(request.SharedSessionKey);
            if (request.Characters != null)
            {
                foreach (RoomConnectionCharacterRequest character in request.Characters)
                {
                    if (character == null) continue;
                    character.CharacterId = NormalizeTextOrNull(character.CharacterId) ?? string.Empty;
                    character.CharacterSessionId = NormalizeTextOrNull(character.CharacterSessionId);
                    character.ActionConfig = NormalizeActionConfig(character.ActionConfig);
                    character.Aliases = NormalizeAliases(character.Aliases);
                }
            }
            request.EndUserId = string.IsNullOrWhiteSpace(request.EndUserId)
                ? null
                : request.EndUserId.Trim();
            request.EndUserMetadata = NormalizeEndUserMetadata(request.EndUserMetadata);
            request.ActionConfig = NormalizeActionConfig(request.ActionConfig);
        }

        private static IReadOnlyDictionary<string, object>? NormalizeEndUserMetadata(
            IReadOnlyDictionary<string, object>? metadata)
        {
            if (metadata == null || metadata.Count == 0)
                return null;

            var normalized = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> entry in metadata)
            {
                if (string.IsNullOrWhiteSpace(entry.Key))
                    continue;

                normalized[entry.Key.Trim()] = entry.Value;
            }

            return normalized.Count == 0 ? null : normalized;
        }

        private static List<string>? NormalizeAliases(List<string>? aliases)
        {
            if (aliases == null)
                return null;

            var normalized = new List<string>(aliases.Count);
            foreach (string alias in aliases)
            {
                string? trimmed = NormalizeTextOrNull(alias);
                if (trimmed != null)
                    normalized.Add(trimmed);
            }

            return normalized.Count == 0 ? null : normalized;
        }

        private static ConvaiActionConfig? NormalizeActionConfig(ConvaiActionConfig? actionConfig)
        {
            if (actionConfig == null)
                return null;

            actionConfig.Actions = NormalizeActions(actionConfig.Actions);
            actionConfig.Objects = NormalizeObjects(actionConfig.Objects);
            actionConfig.Characters = NormalizeCharacters(actionConfig.Characters);
            actionConfig.CurrentAttentionObject = NormalizeName(actionConfig.CurrentAttentionObject);

            if (actionConfig.Actions.Count == 0)
                return null;

            ValidateUniqueNames(actionConfig.Objects, static entry => entry.Name, "object");
            ValidateUniqueNames(actionConfig.Characters, static entry => entry.Name, "character");

            if (!string.IsNullOrWhiteSpace(actionConfig.CurrentAttentionObject) &&
                !ContainsName(actionConfig.Objects, actionConfig.CurrentAttentionObject))
            {
                throw BadRequest(
                    "action_config.current_attention_object must match one of action_config.objects[].name");
            }

            return actionConfig;
        }

        private static List<string> NormalizeActions(IReadOnlyList<string>? actions)
        {
            var normalized = new List<string>();
            if (actions == null)
                return normalized;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string action in actions)
            {
                string? trimmed = NormalizeName(action);
                if (string.IsNullOrWhiteSpace(trimmed) || !seen.Add(trimmed))
                    continue;

                normalized.Add(trimmed);
            }

            return normalized;
        }

        private static List<ConvaiActionObjectDefinition> NormalizeObjects(
            IReadOnlyList<ConvaiActionObjectDefinition>? objects)
        {
            var normalized = new List<ConvaiActionObjectDefinition>();
            if (objects == null)
                return normalized;

            foreach (ConvaiActionObjectDefinition actionObject in objects)
            {
                if (actionObject == null)
                    continue;

                string? name = NormalizeName(actionObject.Name);
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                normalized.Add(new ConvaiActionObjectDefinition
                {
                    Name = name,
                    Description = NormalizeText(actionObject.Description),
                    GameObjectReference = actionObject.GameObjectReference
                });
            }

            return normalized;
        }

        private static List<ConvaiActionCharacterDefinition> NormalizeCharacters(
            IReadOnlyList<ConvaiActionCharacterDefinition>? characters)
        {
            var normalized = new List<ConvaiActionCharacterDefinition>();
            if (characters == null)
                return normalized;

            foreach (ConvaiActionCharacterDefinition character in characters)
            {
                if (character == null)
                    continue;

                string? name = NormalizeName(character.Name);
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                normalized.Add(new ConvaiActionCharacterDefinition
                {
                    Name = name,
                    Bio = NormalizeText(character.Bio),
                    GameObjectReference = character.GameObjectReference
                });
            }

            return normalized;
        }

        private static void ValidateUniqueNames<T>(
            IReadOnlyList<T> entries,
            Func<T, string> nameSelector,
            string label)
        {
            if (entries == null || entries.Count == 0)
                return;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (T entry in entries)
            {
                string? name = NormalizeName(nameSelector(entry));
                if (string.IsNullOrWhiteSpace(name) || seen.Add(name))
                    continue;

                throw BadRequest($"Duplicate action_config {label} name '{name}'. Names must be unique.");
            }
        }

        private static bool ContainsName(
            IReadOnlyList<ConvaiActionObjectDefinition> objects,
            string targetName)
        {
            if (objects == null || objects.Count == 0)
                return false;

            foreach (ConvaiActionObjectDefinition actionObject in objects)
            {
                if (string.Equals(actionObject?.Name, targetName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string? NormalizeName(string value) => string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();

        private static string? NormalizeTextOrNull(string? value) => string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();

        private static string NormalizeText(string value) => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim();
    }
}
