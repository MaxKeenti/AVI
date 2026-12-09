#nullable enable
using System;
using Convai.Api.Transport;

namespace Convai.PlatformApi
{
    /// <summary>
    /// Immutable configuration for <see cref="ConvaiPlatformClient" />.
    /// </summary>
    public sealed class ConvaiPlatformOptions
    {
        public ConvaiPlatformOptions(
            Uri baseUri,
            ConvaiCredential credential,
            TimeSpan? timeout = null)
        {
            if (baseUri == null || !baseUri.IsAbsoluteUri)
                throw new ArgumentException("Base URI must be absolute.", nameof(baseUri));
            TimeSpan resolvedTimeout = timeout ?? TimeSpan.FromSeconds(30);
            if (resolvedTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout));

            BaseUri = NormalizeBaseUri(baseUri);
            Credential = credential ?? throw new ArgumentNullException(nameof(credential));
            Timeout = resolvedTimeout;
        }

        public Uri BaseUri { get; }
        public ConvaiCredential Credential { get; }
        public TimeSpan Timeout { get; }

        private static Uri NormalizeBaseUri(Uri baseUri)
        {
            var builder = new UriBuilder(baseUri);
            if (!builder.Path.EndsWith("/", StringComparison.Ordinal))
                builder.Path += "/";
            return builder.Uri;
        }
    }
}
