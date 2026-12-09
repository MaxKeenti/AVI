#nullable enable
using System;
using System.Collections.Generic;

namespace Convai.Api.Transport
{
    public enum ConvaiCredentialKind
    {
        /// <summary>An account API key.</summary>
        ApiKey,

        /// <summary>A short-lived token minted by the user connect endpoint.</summary>
        AuthToken
    }

    /// <summary>A Convai API key or auth token, sent to core-service and the platform host.</summary>
    public sealed class ConvaiCredential
    {
        public ConvaiCredential(string value, ConvaiCredentialKind kind)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Credential is required.", nameof(value));

            Value = value;
            Kind = kind;
        }

        public string Value { get; }
        public ConvaiCredentialKind Kind { get; }

        public static ConvaiCredential ApiKey(string apiKey) => new(apiKey, ConvaiCredentialKind.ApiKey);

        public static ConvaiCredential AuthToken(string authToken) => new(authToken, ConvaiCredentialKind.AuthToken);

        public override string ToString() => $"ConvaiCredential({Kind})";
    }

    /// <summary>Header names each host reads a <see cref="ConvaiCredential" /> from.</summary>
    internal static class ConvaiAuthHeaders
    {
        internal const string AuthToken = "API-AUTH-TOKEN";

        /// <summary>core-service: <c>x-api-key</c> or <c>API-AUTH-TOKEN</c>.</summary>
        internal static KeyValuePair<string, string> Core(ConvaiCredential credential) =>
            Header(credential, "x-api-key");

        /// <summary>Platform host and Vision: <c>CONVAI-API-KEY</c> or <c>API-AUTH-TOKEN</c>.</summary>
        internal static KeyValuePair<string, string> Platform(ConvaiCredential credential) =>
            Header(credential, "CONVAI-API-KEY");

        private static KeyValuePair<string, string> Header(ConvaiCredential credential, string apiKeyHeader) =>
            new(credential.Kind == ConvaiCredentialKind.ApiKey ? apiKeyHeader : AuthToken, credential.Value);
    }
}
