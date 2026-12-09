#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Api.Transport
{
    public enum ConvaiApiErrorCategory
    {
        BadRequest,
        Authentication,
        Authorization,
        NotFound,
        Conflict,
        RateLimited,
        Server,
        Timeout,
        Transport,
        Serialization,
        Contract
    }

    public sealed class ConvaiApiException : Exception
    {
        public ConvaiApiException(
            string message,
            ConvaiApiErrorCategory category,
            int? statusCode = null,
            string? requestTraceId = null,
            TimeSpan? retryAfter = null,
            Exception? innerException = null,
            string? responseBody = null,
            Uri? requestUri = null)
            : base(message, innerException)
        {
            Category = category;
            StatusCode = statusCode;
            RequestTraceId = requestTraceId;
            RetryAfter = retryAfter;
            ResponseBody = responseBody;
            RequestUri = requestUri;
        }

        public ConvaiApiErrorCategory Category { get; }
        public int? StatusCode { get; }
        public string? RequestTraceId { get; }
        public TimeSpan? RetryAfter { get; }
        public string? ResponseBody { get; }
        /// <summary>The URI of the request that failed, including its query, when available.</summary>
        public Uri? RequestUri { get; }
        public bool IsRetryable => Category == ConvaiApiErrorCategory.Timeout ||
                                   Category == ConvaiApiErrorCategory.Transport ||
                                   Category == ConvaiApiErrorCategory.RateLimited ||
                                   Category == ConvaiApiErrorCategory.Server;

        public static ConvaiApiException FromResponse(ConvaiApiResponse response)
        {
            ConvaiApiErrorCategory category = response.StatusCode switch
            {
                400 or 422 => ConvaiApiErrorCategory.BadRequest,
                401 => ConvaiApiErrorCategory.Authentication,
                403 => ConvaiApiErrorCategory.Authorization,
                404 => ConvaiApiErrorCategory.NotFound,
                409 => ConvaiApiErrorCategory.Conflict,
                429 => ConvaiApiErrorCategory.RateLimited,
                >= 500 => ConvaiApiErrorCategory.Server,
                _ => ConvaiApiErrorCategory.Contract
            };

            TimeSpan? retryAfter = null;
            if (int.TryParse(response.Header("Retry-After"), out int retrySeconds))
                retryAfter = TimeSpan.FromSeconds(retrySeconds);

            string? traceId = response.Header("x-request-trace-id") ?? response.Header("x-request-id");
            return new ConvaiApiException(
                $"Convai API returned HTTP {response.StatusCode}.",
                category,
                response.StatusCode,
                traceId,
                retryAfter,
                responseBody: response.BodyText,
                requestUri: response.Uri);
        }

        /// <summary>
        /// The reason a Convai error response gives in the fields its error shapes use: a <c>detail</c>
        /// string, a <c>detail</c> object's message or code, each FastAPI validation error's location and
        /// message, a top-level <c>message</c>, or an <c>error</c> string or object. Null when the body is
        /// not a JSON object or names no reason.
        /// </summary>
        /// <remarks>
        /// Never the body itself. A validation error echoes the rejected request in its <c>input</c>, which
        /// can hold the end-user id and metadata, and a proxy answers with a whole HTML page.
        /// </remarks>
        internal static string? ReadServiceReason(string? responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return null;

            try
            {
                if (JToken.Parse(responseBody!) is not JObject root)
                    return null;

                return ReadReason(root["detail"]) ?? StringValue(root["message"]) ?? ReadReason(root["error"]);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? ReadReason(JToken? token)
        {
            switch (token)
            {
                case JValue { Type: JTokenType.String }:
                    return StringValue(token);
                case JObject error:
                    return StringValue(error["message"]) ?? StringValue(error["code"]);
                case JArray errors:
                    var reasons = new List<string>();
                    foreach (JToken item in errors)
                    {
                        if (item is not JObject entry || StringValue(entry["msg"]) is not { } text)
                            continue;
                        string? location = entry["loc"] is JArray path
                            ? string.Join(".", path.Select(part => part.ToString()))
                            : null;
                        reasons.Add(string.IsNullOrEmpty(location) ? text : $"{location}: {text}");
                    }

                    return reasons.Count > 0 ? string.Join("; ", reasons) : null;
                default:
                    return null;
            }
        }

        private static string? StringValue(JToken? token) =>
            token is JValue { Type: JTokenType.String } value && !string.IsNullOrWhiteSpace(value.ToString())
                ? value.ToString()
                : null;
    }
}
