#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi.Contracts.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.PlatformApi
{
    /// <summary>
    /// Client for the routes that only the legacy REST host serves: API key validation, account usage, end users,
    /// long-term memory and memory settings, plus the raw character record and the narrative list fallbacks used
    /// when the Character API denies a read by plan.
    /// </summary>
    public sealed class ConvaiPlatformClient : IDisposable
    {
        private static readonly JsonSerializerSettings JsonSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore
        };

        private const int MaxReasonCharacters = 200;

        // character/get adds these to memory_settings; they are not settings and must never be written back.
        private static readonly string[] ReadOnlyMemorySettingKeys = { "kb_min_credit_cost_e8", "ltm_min_credit_cost_e8" };

        private readonly ConvaiPlatformOptions _options;
        private readonly IConvaiApiTransport _transport;
        private readonly bool _ownsTransport;
        private bool _disposed;

        public ConvaiPlatformClient(
            ConvaiPlatformOptions options,
            IConvaiApiTransport? transport = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _transport = transport ?? ConvaiApiTransportFactory.Create(options.Timeout);
            _ownsTransport = transport == null;
        }

        /// <summary>
        /// Validates the API key (<c>user/referral-source-status</c>). A rejected key throws
        /// <see cref="ConvaiApiException" /> with the authentication or authorization category.
        /// </summary>
        public Task<ReferralSourceStatus> ValidateApiKeyAsync(CancellationToken cancellationToken = default) =>
            PostAsync<ReferralSourceStatus>("user/referral-source-status", null, cancellationToken);

        /// <summary>The account's plan and usage for the current billing period (<c>user/user-api-usage</c>).</summary>
        public Task<UserUsageData> GetUsageAsync(CancellationToken cancellationToken = default) =>
            PostAsync<UserUsageData>("user/user-api-usage", new Dictionary<string, string>(), cancellationToken);

        public Task<EndUserDetails> GetEndUserAsync(
            string endUserId,
            CancellationToken cancellationToken = default) =>
            PostAsync<EndUserDetails>("user/end-users/get",
                new Dictionary<string, string> { { "end_user_id", endUserId } }, cancellationToken);

        public Task<EndUsersListResponse> ListEndUsersAsync(
            int limit = 50,
            string? cursor = null,
            string? activeAfter = null,
            string? activeBefore = null,
            CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object> { { "limit", limit } };
            if (!string.IsNullOrWhiteSpace(cursor))
                body["cursor"] = cursor!;
            if (!string.IsNullOrWhiteSpace(activeAfter))
                body["active_after"] = activeAfter!;
            if (!string.IsNullOrWhiteSpace(activeBefore))
                body["active_before"] = activeBefore!;

            return PostAsync<EndUsersListResponse>("user/end-users/list", body, cancellationToken);
        }

        /// <summary>
        /// Merges the given keys into the end user's metadata. Keys not in the patch are kept, and a key can't be
        /// removed this way.
        /// </summary>
        public Task<EndUserUpdateResponse> UpdateEndUserMetadataAsync(
            string endUserId,
            IReadOnlyDictionary<string, object> metadataPatch,
            CancellationToken cancellationToken = default) =>
            PostAsync<EndUserUpdateResponse>("user/end-users/update", new Dictionary<string, object>
            {
                { "end_user_id", endUserId },
                { "end_user_metadata", new Dictionary<string, object>(metadataPatch) }
            }, cancellationToken);

        /// <summary>
        /// Deactivates the end user. Their memories are not erased: they stay stored and can no longer be listed, and
        /// a later connect with the same end-user ID starts with no memories. To delete memories, use
        /// <see cref="DeleteAllMemoriesAsync" /> for each character first.
        /// </summary>
        public Task<EndUserDeleteResponse> DeleteEndUserAsync(
            string endUserId,
            CancellationToken cancellationToken = default) =>
            PostAsync<EndUserDeleteResponse>("user/end-users/delete",
                new Dictionary<string, string> { { "end_user_id", endUserId } }, cancellationToken);

        /// <summary>
        /// Stores memories for one character and end user. An end user the service doesn't know yet is created, and
        /// counts toward the plan's long-term memory end-user limit.
        /// </summary>
        public Task<AddMemoriesResponse> AddMemoriesAsync(
            string characterId,
            string endUserId,
            IReadOnlyList<string> memories,
            IReadOnlyDictionary<string, object>? metadata = null,
            CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object>
            {
                { "character_id", characterId },
                { "end_user_id", endUserId },
                { "memories", new List<string>(memories) }
            };
            if (metadata != null && metadata.Count > 0)
                body["metadata"] = new Dictionary<string, object>(metadata);

            return PostAsync<AddMemoriesResponse>("memory/add", body, cancellationToken);
        }

        public Task<MemoryListResponse> ListMemoriesAsync(
            string characterId,
            string endUserId,
            int page = 1,
            int pageSize = 50,
            CancellationToken cancellationToken = default) =>
            PostAsync<MemoryListResponse>("memory/list", new Dictionary<string, object>
            {
                { "character_id", characterId },
                { "end_user_id", endUserId },
                { "page", page },
                { "page_size", pageSize }
            }, cancellationToken);

        public Task<MemoryRecord> GetMemoryAsync(
            string characterId,
            string endUserId,
            string memoryId,
            CancellationToken cancellationToken = default) =>
            PostAsync<MemoryRecord>("memory/get", MemoryBody(characterId, endUserId, memoryId), cancellationToken);

        public Task<MemoryDeleteResponse> DeleteMemoryAsync(
            string characterId,
            string endUserId,
            string memoryId,
            CancellationToken cancellationToken = default) =>
            PostAsync<MemoryDeleteResponse>("memory/delete", MemoryBody(characterId, endUserId, memoryId),
                cancellationToken);

        /// <summary>
        /// Asks the service to delete every memory one character keeps for one end user. The service deletes them in
        /// the background, so a list made right after can still show some.
        /// </summary>
        public Task<MemoryDeleteAllResponse> DeleteAllMemoriesAsync(
            string characterId,
            string endUserId,
            CancellationToken cancellationToken = default) =>
            PostAsync<MemoryDeleteAllResponse>("memory/delete-all", new Dictionary<string, object>
            {
                { "character_id", characterId },
                { "end_user_id", endUserId }
            }, cancellationToken);

        /// <summary>Reads the character's long-term memory settings from the character record.</summary>
        public async Task<MemorySettings> GetMemorySettingsAsync(
            string characterId,
            CancellationToken cancellationToken = default)
        {
            JObject settings = await ReadMemorySettingsAsync(characterId, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            return ToMemorySettings(settings);
        }

        /// <summary>
        /// Changes the character's long-term memory settings, keeping every setting not passed in.
        /// </summary>
        /// <remarks>
        /// The change applies to every app that uses the character. The service replaces the whole settings object on
        /// write, so this reads the current settings first and writes them back with only the given changes. A
        /// character that connects through a pinned version keeps that version's memory on/off; the end-user ID
        /// requirement applies to every version at once. With no change given, nothing is written.
        /// </remarks>
        /// <param name="characterId">The character ID.</param>
        /// <param name="enabled">Turns memory on or off; <c>null</c> keeps it.</param>
        /// <param name="endUserIdRequirement">Whether connects must send an end-user ID; <c>null</c> keeps it.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The settings as written.</returns>
        public async Task<MemorySettings> UpdateMemorySettingsAsync(
            string characterId,
            bool? enabled = null,
            EndUserIdRequirement? endUserIdRequirement = null,
            CancellationToken cancellationToken = default)
        {
            JObject settings = await ReadMemorySettingsAsync(characterId, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            if (enabled == null && endUserIdRequirement == null)
                return ToMemorySettings(settings);

            foreach (string key in ReadOnlyMemorySettingKeys)
                settings.Remove(key);

            // The service refuses a write without a boolean "enabled".
            settings["enabled"] = enabled ?? ReadEnabled(settings);

            // Rewrite the mode only when it changes, so a value the SDK doesn't name (such as a reserved mode) stays.
            if (endUserIdRequirement.HasValue &&
                MemorySettings.ParseEndUserIdRequirement(ReadMode(settings)) != endUserIdRequirement.Value)
                settings["end_user_mode"] = MemorySettings.ToEndUserMode(endUserIdRequirement.Value);

            await PostCoreAsync("character/update", new Dictionary<string, object>
            {
                { "charID", characterId },
                { "memorySettings", settings }
            }, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);

            return ToMemorySettings(settings);
        }

        /// <summary>
        /// Reads the legacy character record (<c>character/get</c>) as raw JSON, so callers that write part of it
        /// back keep every key the SDK doesn't model. The Character API gates this read by plan; this route is not.
        /// </summary>
        internal async Task<JObject> ReadCharacterAsync(string characterId, CancellationToken cancellationToken = default)
        {
            JObject response = await PostAsync<JObject>("character/get",
                    new Dictionary<string, string> { { "charID", characterId } }, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            return response["response"] as JObject ?? response;
        }

        /// <summary>
        /// Lists the characters the API key's account owns: the characters whose memories this client can manage.
        /// </summary>
        internal async Task<IReadOnlyList<OwnedCharacter>> ListOwnedCharactersAsync(
            CancellationToken cancellationToken = default)
        {
            // An empty body lists every owned character. Never send metadata_filter: the service appends it to an
            // already ordered query.
            JObject response = await PostAsync<JObject>("character/list", new Dictionary<string, object>(),
                cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);

            JToken? characters = (response["response"] as JObject ?? response)["characters"];
            if (characters is not JArray list)
                return new List<OwnedCharacter>();

            return list
                .OfType<JObject>()
                .Select(item => new OwnedCharacter(
                    (string?)item["character_id"] ?? string.Empty,
                    (string?)item["character_name"] ?? string.Empty))
                .Where(character => character.Id.Length > 0)
                .ToList();
        }

        /// <summary>
        /// The narrative sections from the legacy route, for when the Character API denies the read by plan.
        /// It cannot read a version, so pass a bare character ID.
        /// </summary>
        internal Task<List<SectionResponse>> ListNarrativeSectionsAsync(string characterId,
            CancellationToken cancellationToken = default) =>
            PostAsync<List<SectionResponse>>("character/narrative/list-sections", CharacterBody(characterId),
                cancellationToken);

        /// <summary>
        /// The narrative triggers from the legacy route, for when the Character API denies the read by plan.
        /// It cannot read a version, so pass a bare character ID. A null body (the route's answer to a database
        /// error) throws.
        /// </summary>
        internal Task<List<TriggerResponse>> ListNarrativeTriggersAsync(string characterId,
            CancellationToken cancellationToken = default) =>
            PostAsync<List<TriggerResponse>>("character/narrative/list-triggers", CharacterBody(characterId),
                cancellationToken);

        // Dictionary bodies, not anonymous types: IL2CPP stripping can drop an anonymous type's properties.
        private static Dictionary<string, string> CharacterBody(string characterId) =>
            new() { ["character_id"] = characterId };

        private static Dictionary<string, object> MemoryBody(string characterId, string endUserId, string memoryId) =>
            new()
            {
                { "character_id", characterId },
                { "end_user_id", endUserId },
                { "memory_id", memoryId }
            };

        private async Task<JObject> ReadMemorySettingsAsync(string characterId, CancellationToken cancellationToken)
        {
            JObject details = await ReadCharacterAsync(characterId, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            return details["memory_settings"] as JObject ?? new JObject();
        }

        private static bool ReadEnabled(JObject settings) =>
            settings["enabled"] is JValue { Type: JTokenType.Boolean } value && (bool)value;

        private static string? ReadMode(JObject settings) =>
            settings["end_user_mode"] is JValue { Type: JTokenType.String } value ? (string?)value : null;

        private static MemorySettings ToMemorySettings(JObject settings) =>
            new(ReadEnabled(settings)) { EndUserMode = ReadMode(settings) };

        private async Task<TResponse> PostAsync<TResponse>(
            string relativePath,
            object? body,
            CancellationToken cancellationToken)
        {
            ConvaiApiResponse response = await PostCoreAsync(relativePath, body, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            try
            {
                TResponse? result = JsonConvert.DeserializeObject<TResponse>(response.BodyText, JsonSettings);
                if (result != null)
                    return result;
                throw new ConvaiApiException(
                    $"Failed to deserialize response to {typeof(TResponse).Name}: result was null",
                    ConvaiApiErrorCategory.Serialization,
                    response.StatusCode,
                    response.Header("x-request-trace-id"),
                    responseBody: TruncateBody(response.BodyText),
                    requestUri: response.Uri);
            }
            catch (JsonException ex)
            {
                throw new ConvaiApiException(
                    $"Failed to deserialize response to {typeof(TResponse).Name}: {ex.Message}",
                    ConvaiApiErrorCategory.Serialization,
                    response.StatusCode,
                    response.Header("x-request-trace-id"),
                    innerException: ex,
                    responseBody: TruncateBody(response.BodyText),
                    requestUri: response.Uri);
            }
        }

        private async Task<ConvaiApiResponse> PostCoreAsync(
            string relativePath,
            object? body,
            CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ConvaiPlatformClient));

            KeyValuePair<string, string> auth = ConvaiAuthHeaders.Platform(_options.Credential);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [auth.Key] = auth.Value };

            byte[]? payload = body == null
                ? null
                : ConvaiApiRequest.Utf8(JsonConvert.SerializeObject(body, JsonSettings));
            var request = new ConvaiApiRequest(
                new Uri(_options.BaseUri, relativePath.TrimStart('/')),
                ConvaiApiHttpMethod.Post,
                headers,
                payload,
                payload == null ? null : "application/json",
                "application/json",
                _options.Timeout);

            ConvaiApiResponse response = await _transport.SendAsync(request, cancellationToken)
                .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            if (!response.IsSuccess)
                throw ToException(response);
            return response;
        }

        /// <summary>
        /// The exception for a failed response.
        /// </summary>
        /// <remarks>
        /// The message names the status, the service's reason and the request trace ID, never the body:
        /// a body can echo the request, end-user id included, or be a whole error page, and the message
        /// is what reaches logs. The body stays on <see cref="ConvaiApiException.ResponseBody" />.
        /// </remarks>
        private static ConvaiApiException ToException(ConvaiApiResponse response)
        {
            ConvaiApiException status = ConvaiApiException.FromResponse(response);
            string body = response.BodyText;
            var message = $"HTTP {response.StatusCode} ({(HttpStatusCode)response.StatusCode})";
            string? reason = ConvaiApiException.ReadServiceReason(body);
            if (reason != null)
                message += " - " + (reason.Length <= MaxReasonCharacters
                    ? reason
                    : reason.Substring(0, MaxReasonCharacters) + "...");
            if (!string.IsNullOrWhiteSpace(status.RequestTraceId))
                message += $" (request trace ID: {status.RequestTraceId})";
            return new ConvaiApiException(message, status.Category, status.StatusCode, status.RequestTraceId,
                status.RetryAfter, responseBody: body, requestUri: response.Uri);
        }

        /// <summary>
        /// A parse error keeps the truncated body in its ResponseBody. Not for messages: a body can echo the request.
        /// </summary>
        private static string TruncateBody(string body, int maxLength = 500) =>
            body.Length <= maxLength ? body : body.Substring(0, maxLength) + "... (truncated)";

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsTransport) _transport.Dispose();
        }
    }
}
