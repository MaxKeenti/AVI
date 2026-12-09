using System;
using System.Threading;
using System.Threading.Tasks;

namespace Convai.Runtime.Configuration
{
    /// <summary>
    ///     Credential provider that reads from ConvaiSettings (project settings).
    /// </summary>
    /// <remarks>
    ///     This is the default credential provider for development builds.
    ///     It reads API key and server URL from Unity's Project Settings.
    /// </remarks>
    internal sealed class ProjectSettingsCredentialProvider : ICredentialProvider
    {
        private readonly ConvaiSettings _settings;

        /// <summary>
        ///     Creates a new ProjectSettingsCredentialProvider.
        /// </summary>
        /// <param name="settings">Optional settings instance. Uses ConvaiSettings.Instance if null.</param>
        public ProjectSettingsCredentialProvider(ConvaiSettings settings = null)
        {
            _settings = settings ?? ConvaiSettings.Instance;
        }

        /// <inheritdoc />
        public bool HasValidCredentials
        {
            get
            {
                string apiKey = _settings?.ApiKey;
                return !string.IsNullOrWhiteSpace(apiKey);
            }
        }

        /// <inheritdoc />
        public string CurrentCredential => _settings?.ApiKey;

        /// <inheritdoc />
        public bool SupportsExplicitAuthToken => false;

        /// <inheritdoc />
        public string ConfigurationErrorCode => string.Empty;

        /// <inheritdoc />
        public string ConfigurationErrorMessage => string.Empty;

        /// <inheritdoc />
        public string GetServerUrl() => _settings?.ServerUrl;

        /// <inheritdoc />
        public void SetAuthTokenForNextConnection(string authToken) =>
            throw new NotSupportedException("Explicit auth tokens require Auth Token mode.");

        /// <inheritdoc />
        /// <remarks>The API key is not resolved per connection, so there is nothing to clear.</remarks>
        public void ClearResolvedCredential() { }

        /// <inheritdoc />
        public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(CredentialResolution.Success(CurrentCredential, ConvaiAuthMode.ApiKey));
    }
}
