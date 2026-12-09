using System.Threading;
using System.Threading.Tasks;

namespace Convai.Runtime.Configuration
{
    /// <summary>
    ///     Runtime credential source for room connections: an API key from project settings, or an auth token
    ///     resolved for each connection attempt.
    /// </summary>
    /// <remarks>
    ///     Implementations never log or expose the credential.
    /// </remarks>
    internal interface ICredentialProvider
    {
        /// <summary>Whether credentials are configured well enough to attempt a connection.</summary>
        public bool HasValidCredentials { get; }

        /// <summary>The API key or the auth token resolved for the current connection; empty or null when none.</summary>
        public string CurrentCredential { get; }

        /// <summary>Whether <see cref="SetAuthTokenForNextConnection" /> is accepted.</summary>
        public bool SupportsExplicitAuthToken { get; }

        /// <summary>Error code describing invalid configuration; empty when the configuration is valid or unknown.</summary>
        public string ConfigurationErrorCode { get; }

        /// <summary>Error detail describing invalid configuration; empty when the configuration is valid or unknown.</summary>
        public string ConfigurationErrorMessage { get; }

        /// <summary>Gets the server URL for API connections.</summary>
        public string GetServerUrl();

        /// <summary>Supplies a one-shot auth token that the next <see cref="EnsureCredentialsAsync" /> consumes.</summary>
        public void SetAuthTokenForNextConnection(string authToken);

        /// <summary>Drops any credential resolved for a connection attempt, so the next attempt resolves afresh.</summary>
        public void ClearResolvedCredential();

        /// <summary>Resolves the credential for the pending connection attempt.</summary>
        public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken);
    }

    /// <summary>Outcome of <see cref="ICredentialProvider.EnsureCredentialsAsync" />.</summary>
    internal readonly struct CredentialResolution
    {
        private CredentialResolution(bool succeeded, string credential, ConvaiAuthMode kind, string errorMessage)
        {
            Succeeded = succeeded;
            Credential = credential;
            Kind = kind;
            ErrorMessage = errorMessage;
        }

        public bool Succeeded { get; }
        public string Credential { get; }
        public ConvaiAuthMode Kind { get; }
        public string ErrorMessage { get; }

        public static CredentialResolution Success(string credential, ConvaiAuthMode kind) =>
            new(true, credential, kind, string.Empty);

        public static CredentialResolution Failure(ConvaiAuthMode kind, string errorMessage) =>
            new(false, string.Empty, kind, errorMessage);
    }
}
