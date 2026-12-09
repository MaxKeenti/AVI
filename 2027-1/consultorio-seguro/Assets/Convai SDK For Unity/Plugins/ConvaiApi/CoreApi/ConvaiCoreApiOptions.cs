#nullable enable
using System;
using Convai.Api.Transport;

namespace Convai.CoreApi
{
    /// <summary>Immutable endpoint, credential and invocation metadata configuration for core-service.</summary>
    public sealed class ConvaiCoreApiOptions
    {
        public const string DefaultInvocationSource = "unity_sdk";

        /// <param name="connectUri">The absolute <c>/connect</c> URI.</param>
        /// <param name="credential">The API key or auth token.</param>
        /// <param name="timeout">Request timeout. Defaults to 30 seconds.</param>
        /// <param name="clientVersion">
        ///     Sent as <c>invocation_metadata.client_version</c> when the request has none; omitted when null.
        /// </param>
        /// <param name="invocationSource">Sent as <c>invocation_metadata.source</c> when the request has none.</param>
        public ConvaiCoreApiOptions(
            Uri connectUri,
            ConvaiCredential credential,
            TimeSpan? timeout = null,
            string? clientVersion = null,
            string invocationSource = DefaultInvocationSource)
        {
            if (connectUri == null || !connectUri.IsAbsoluteUri)
                throw new ArgumentException("Connect URI must be absolute.", nameof(connectUri));
            TimeSpan resolvedTimeout = timeout ?? TimeSpan.FromSeconds(30);
            if (resolvedTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout));

            ConnectUri = connectUri;
            Credential = credential ?? throw new ArgumentNullException(nameof(credential));
            Timeout = resolvedTimeout;
            ClientVersion = clientVersion;
            InvocationSource = invocationSource;
        }

        public Uri ConnectUri { get; }
        public ConvaiCredential Credential { get; }
        public TimeSpan Timeout { get; }
        public string? ClientVersion { get; }
        public string InvocationSource { get; }
    }
}
