using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.Errors;

namespace Convai.Runtime.Configuration
{
    /// <summary>Credential provider that resolves a fresh auth token for each connection attempt.</summary>
    internal sealed class AuthTokenCredentialProvider : ICredentialProvider
    {
        private const string MissingProviderMessage =
            "Auth Token mode requires a registered IConvaiAuthTokenProvider or a configured endpoint URL.";

        private const string InvalidEndpointMessage = EndpointAuthTokenProvider.InvalidEndpointMessage;

        private readonly object _sync = new();
        private readonly bool _usesSingletonSettings;
        private string _nextConnectionAuthToken = string.Empty;
        private string _resolvedToken = string.Empty;
        private ConvaiSettings _settings;

        /// <summary>Creates an auth-token credential provider.</summary>
        /// <param name="settings">Settings source. Null follows <see cref="ConvaiSettings.Instance" />.</param>
        internal AuthTokenCredentialProvider(ConvaiSettings settings = null)
        {
            _usesSingletonSettings = settings == null;
            _settings = settings ?? ConvaiSettings.Instance;
        }

        /// <inheritdoc />
        public bool HasValidCredentials
        {
            get
            {
                if (ConvaiAuthTokenProviderRegistry.TryGetProvider(out _))
                    return true;

                return _settings?.TryGetAuthTokenEndpointUri(out _) == true;
            }
        }

        /// <inheritdoc />
        public string ConfigurationErrorCode
        {
            get
            {
                if (HasValidCredentials)
                    return string.Empty;

                return string.IsNullOrWhiteSpace(_settings?.AuthTokenEndpointUrl)
                    ? SessionErrorCodes.ConfigAuthTokenProviderMissing
                    : SessionErrorCodes.ConfigAuthTokenEndpointInvalid;
            }
        }

        /// <inheritdoc />
        public string ConfigurationErrorMessage
        {
            get
            {
                if (HasValidCredentials)
                    return string.Empty;

                return string.IsNullOrWhiteSpace(_settings?.AuthTokenEndpointUrl)
                    ? MissingProviderMessage
                    : InvalidEndpointMessage;
            }
        }

        /// <inheritdoc />
        public string CurrentCredential
        {
            get
            {
                lock (_sync)
                    return _resolvedToken;
            }
        }

        /// <inheritdoc />
        public bool SupportsExplicitAuthToken => true;

        /// <inheritdoc />
        public string GetServerUrl() => _settings?.ServerUrl ?? string.Empty;

        /// <inheritdoc />
        /// <remarks>Also drops a pending one-shot token and re-reads the settings singleton when following it.</remarks>
        public void ClearResolvedCredential()
        {
            if (_usesSingletonSettings)
                _settings = ConvaiSettings.Instance;

            lock (_sync)
            {
                _resolvedToken = string.Empty;
                _nextConnectionAuthToken = string.Empty;
            }
        }

        /// <inheritdoc />
        public void SetAuthTokenForNextConnection(string authToken)
        {
            string normalizedToken = authToken?.Trim();
            if (string.IsNullOrEmpty(normalizedToken))
                throw new ArgumentException("A non-empty Convai auth token is required.", nameof(authToken));

            lock (_sync)
                _nextConnectionAuthToken = normalizedToken;
        }

        /// <inheritdoc />
        public async Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken)
        {
            // A token belongs only to one connection attempt. Clear it before every resolution, including failures,
            // so a previous session's credential can never be reused accidentally.
            SetResolvedToken(string.Empty);
            string explicitAuthToken = ConsumeNextConnectionAuthToken();
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrEmpty(explicitAuthToken))
                return Succeed(explicitAuthToken);

            IConvaiAuthTokenProvider tokenProvider;
            if (!ConvaiAuthTokenProviderRegistry.TryGetProvider(out tokenProvider))
            {
                if (_settings?.TryGetAuthTokenEndpointUri(out _) != true)
                    return Fail(ConfigurationErrorMessage);

                tokenProvider = new EndpointAuthTokenProvider(_settings);
            }

            AuthTokenResult result;
            try
            {
                result = await tokenProvider.GetTokenAsync(cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SetResolvedToken(string.Empty);
                throw;
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested)
            {
                SetResolvedToken(string.Empty);
                throw new OperationCanceledException(
                    "Auth token resolution was cancelled.",
                    exception,
                    cancellationToken);
            }
            catch (Exception exception)
            {
                return Fail($"Auth token provider failed ({exception.GetType().Name}).");
            }

            if (!result.IsSuccess)
            {
                return Fail(string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "Auth token provider failed to resolve a token."
                    : result.ErrorMessage);
            }

            string token = result.Token?.Trim();
            if (string.IsNullOrEmpty(token))
                return Fail("Auth token provider returned an empty token.");

            // ExpiresAtUtc is informational here. The token was resolved for this connection attempt,
            // and the Convai service is authoritative instead of the player's potentially skewed clock.
            return Succeed(token);
        }

        private void SetResolvedToken(string token)
        {
            lock (_sync)
                _resolvedToken = token;
        }

        private CredentialResolution Succeed(string token)
        {
            SetResolvedToken(token);
            return CredentialResolution.Success(token, ConvaiAuthMode.AuthToken);
        }

        private CredentialResolution Fail(string errorMessage)
        {
            SetResolvedToken(string.Empty);
            return CredentialResolution.Failure(
                ConvaiAuthMode.AuthToken,
                string.IsNullOrWhiteSpace(errorMessage) ? "Auth token resolution failed." : errorMessage);
        }

        private string ConsumeNextConnectionAuthToken()
        {
            lock (_sync)
            {
                string authToken = _nextConnectionAuthToken;
                _nextConnectionAuthToken = string.Empty;
                return authToken;
            }
        }
    }
}
