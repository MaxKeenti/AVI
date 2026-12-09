#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Convai.Api.Transport;
using Convai.CharacterApi.Contracts;
using Newtonsoft.Json;

namespace Convai.CharacterApi.Runtime
{
    /// <summary>Builds Character API requests from generated operations and maps their responses.</summary>
    internal static class CharacterApiRequestBuilder
    {
        internal static readonly JsonSerializerSettings JsonSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore
        };

        // Read context is deliberately limited to these documented, scoped reads.
        // It never rewrites mutation targets or an explicitly qualified character reference.
        private static readonly HashSet<CharacterApiOperation> ScopedReads = new()
        {
            CharacterApiOperations.CharacterGet,
            CharacterApiOperations.CharacterList,
            CharacterApiOperations.ListSectionsCharacterNarrativeSectionsListGet,
            CharacterApiOperations.ListTriggersCharacterNarrativeTriggersListGet
        };

        internal static ConvaiApiRequest Build(
            ConvaiCharacterApiOptions options,
            CharacterApiOperation operation,
            IReadOnlyDictionary<string, object?>? routeValues = null,
            IReadOnlyDictionary<string, object?>? query = null,
            object? body = null,
            IReadOnlyDictionary<string, string>? form = null)
        {
            string path = operation.Path;
            if (routeValues != null)
            {
                foreach (KeyValuePair<string, object?> pair in routeValues)
                    path = path.Replace("{" + pair.Key + "}", Escape(pair.Value));
            }
            if (path.IndexOf('{') >= 0)
                throw new ConvaiApiException($"Missing route value for {operation.Path}.", ConvaiApiErrorCategory.BadRequest);

            if (ScopedReads.Contains(operation))
            {
                var scoped = new Dictionary<string, object?>();
                if (query != null)
                    foreach (var pair in query) scoped[pair.Key] = pair.Value;
                if (!scoped.ContainsKey("workspace_id") && options.WorkspaceId != null)
                    scoped["workspace_id"] = options.WorkspaceId;
                query = scoped;
            }
            var uriBuilder = new UriBuilder(new Uri(options.BaseUri, path.TrimStart('/')));
            if (query != null && query.Count > 0)
            {
                uriBuilder.Query = string.Join("&", query
                    .Where(pair => pair.Value != null)
                    .SelectMany(ExpandQuery)
                    .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
            }

            byte[]? payload = null;
            string? contentType = null;
            if (form != null)
            {
                payload = ConvaiApiRequest.Utf8(string.Join("&", form.Select(pair =>
                    $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")));
                contentType = "application/x-www-form-urlencoded";
            }
            else if (body != null)
            {
                payload = ConvaiApiRequest.Utf8(JsonConvert.SerializeObject(body, JsonSettings));
                contentType = string.IsNullOrEmpty(operation.RequestMediaType)
                    ? "application/json"
                    : operation.RequestMediaType;
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (options.CredentialKind == CharacterApiCredentialKind.ApiKey)
                headers["CONVAI-API-KEY"] = options.Credential;
            else
                headers["Authorization"] = "Bearer " + options.Credential;

            return new ConvaiApiRequest(
                uriBuilder.Uri,
                (ConvaiApiHttpMethod)Enum.Parse(typeof(ConvaiApiHttpMethod), operation.Method, true),
                headers,
                payload,
                contentType,
                string.IsNullOrEmpty(operation.ResponseMediaType) ? "application/json" : operation.ResponseMediaType,
                options.Timeout);
        }

        /// <summary>Throws <see cref="ConvaiApiException"/> for a failed or malformed response, otherwise deserializes it.</summary>
        internal static T ReadResponse<T>(
            ConvaiApiResponse response,
            CharacterApiOperation operation,
            JsonSerializerSettings? settings = null)
        {
            if (!response.IsSuccess) throw ConvaiApiException.FromResponse(response);
            try
            {
                T? value = JsonConvert.DeserializeObject<T>(response.BodyText, settings);
                return value ?? throw new JsonSerializationException("Response was null.");
            }
            catch (JsonException ex)
            {
                throw new ConvaiApiException(
                    $"Response for {operation.OperationId} did not match the generated contract.",
                    ConvaiApiErrorCategory.Serialization,
                    response.StatusCode,
                    response.Header("x-request-trace-id") ?? response.Header("x-request-id"),
                    innerException: ex,
                    responseBody: response.BodyText,
                    requestUri: response.Uri);
            }
        }

        private static IEnumerable<KeyValuePair<string, string>> ExpandQuery(KeyValuePair<string, object?> pair)
        {
            if (pair.Value is System.Collections.IEnumerable values && pair.Value is not string)
            {
                foreach (object? value in values)
                    yield return new KeyValuePair<string, string>(pair.Key, Invariant(value));
                yield break;
            }
            yield return new KeyValuePair<string, string>(pair.Key, Invariant(pair.Value));
        }

        private static string Escape(object? value) => Uri.EscapeDataString(Invariant(value));
        private static string Invariant(object? value) =>
            value is IFormattable formatted
                ? formatted.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty
                : value?.ToString() ?? string.Empty;
    }
}
