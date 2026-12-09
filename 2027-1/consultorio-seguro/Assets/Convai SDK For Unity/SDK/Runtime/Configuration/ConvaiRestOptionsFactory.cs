using System;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.CoreApi;
using Convai.PlatformApi;

namespace Convai.Runtime.Configuration
{
    /// <summary>
    ///     Creates the options for the three REST owner clients from <see cref="ConvaiSettings" />, honoring the
    ///     project-wide <see cref="ConvaiApiEnvironment" /> preset: <see cref="ConvaiPlatformOptions" /> for the
    ///     legacy REST host, <see cref="ConvaiCharacterApiOptions" /> for the Character API and
    ///     <see cref="ConvaiCoreApiOptions" /> for <c>/connect</c>. Use it instead of constructing options directly so
    ///     the Preview, Staging and Custom presets apply.
    /// </summary>
    public static class ConvaiRestOptionsFactory
    {
        private const string ProductionRestBaseUrl = "https://api.convai.com/";

        /// <summary>
        ///     Legacy REST host options for the given key (or the configured key when null), using the environment
        ///     configured in <see cref="ConvaiSettings" />.
        /// </summary>
        /// <exception cref="ConvaiApiException">
        ///     The custom REST URL is not an absolute URL (<see cref="ConvaiApiErrorCategory.BadRequest" />).
        /// </exception>
        public static ConvaiPlatformOptions CreatePlatformOptions(string apiKey = null)
        {
            ConvaiSettings settings = ConvaiSettings.Instance;
            return CreatePlatformOptions(
                apiKey ?? settings?.ApiKey,
                settings?.ApiEnvironment ?? ConvaiApiEnvironment.Production,
                settings?.RestBaseUrlOverride);
        }

        /// <summary>
        ///     Legacy REST host options for an explicit key/environment combination, e.g. to validate credentials
        ///     that are not saved to <see cref="ConvaiSettings" /> yet.
        /// </summary>
        /// <exception cref="ConvaiApiException">
        ///     The custom REST URL is not an absolute URL (<see cref="ConvaiApiErrorCategory.BadRequest" />).
        /// </exception>
        public static ConvaiPlatformOptions CreatePlatformOptions(string apiKey,
            ConvaiApiEnvironment environment, string customRestBaseUrl)
        {
            if (!Uri.TryCreate(ResolveRestBaseUrl(environment, customRestBaseUrl), UriKind.Absolute, out Uri baseUri))
                throw new ConvaiApiException(
                    "Base URL is required and must be absolute.",
                    ConvaiApiErrorCategory.BadRequest);

            return new ConvaiPlatformOptions(baseUri, ConvaiCredential.ApiKey(apiKey));
        }

        /// <summary>
        ///     Character API options for an explicit key/environment combination, with the workspace applied.
        /// </summary>
        public static ConvaiCharacterApiOptions CreateCharacterApiOptions(string apiKey,
            ConvaiApiEnvironment environment,
            string customCharacterApiBaseUrl = null,
            string workspaceId = null)
        {
            ConvaiCharacterApiOptions options = environment switch
            {
                ConvaiApiEnvironment.Preview => ConvaiCharacterApiOptions.Preview(apiKey),
                ConvaiApiEnvironment.Staging => ConvaiCharacterApiOptions.Staging(apiKey),
                ConvaiApiEnvironment.Custom when !string.IsNullOrWhiteSpace(customCharacterApiBaseUrl) =>
                    ConvaiCharacterApiOptions.Custom(new Uri(customCharacterApiBaseUrl.Trim()), apiKey),
                _ => ConvaiCharacterApiOptions.Production(apiKey)
            };
            return options.WithReadContext(workspaceId);
        }

        /// <summary>
        ///     Character API options for a character read with the given key (or the configured key when null).
        ///     A draft read applies only to a bare reference; selected Live and pinned references are kept as they
        ///     are, and <paramref name="preserveSelectedReference" /> keeps the saved reference during authoring.
        /// </summary>
        public static ConvaiCharacterApiOptions CreateCharacterReadOptions(string characterReference,
            string apiKey = null, bool useDraft = false, bool preserveSelectedReference = false)
        {
            ConvaiSettings settings = ConvaiSettings.Instance;
            ConvaiCharacterApiOptions options = CreateCharacterApiOptions(
                apiKey ?? settings?.ApiKey,
                settings?.ApiEnvironment ?? ConvaiApiEnvironment.Production,
                settings?.CharacterApiBaseUrlOverride,
                settings?.CharacterWorkspaceId);
            bool hasSelector = ConvaiCharacterVersionReference.IsQualified(characterReference);
            return options.WithReadContext(options.WorkspaceId,
                useDraft: useDraft && !hasSelector && !preserveSelectedReference);
        }

        /// <summary>
        ///     REST base URL for the environment preset, or the custom URL when one is set.
        /// </summary>
        internal static string ResolveRestBaseUrl(ConvaiApiEnvironment environment, string customRestBaseUrl) =>
            environment switch
            {
                ConvaiApiEnvironment.Preview => "https://api-preview.convai.com/",
                ConvaiApiEnvironment.Staging => "https://api-stg.convai.com/",
                ConvaiApiEnvironment.Custom when !string.IsNullOrWhiteSpace(customRestBaseUrl) => customRestBaseUrl.Trim(),
                _ => ProductionRestBaseUrl
            };

        /// <summary>
        ///     Character API options for the project settings, with the workspace applied.
        ///     For callers that only reach the Character API, such as the character list and released versions.
        /// </summary>
        internal static ConvaiCharacterApiOptions CreateCharacterApiOptions(ConvaiSettings settings) =>
            CreateCharacterApiOptions(settings.ApiKey, settings.ApiEnvironment, settings.CharacterApiBaseUrlOverride,
                settings.CharacterWorkspaceId);

        /// <summary>
        ///     Core-service <c>/connect</c> options for a resolved runtime credential, with the project's
        ///     connection timeout and the SDK version as the invocation client version.
        /// </summary>
        /// <exception cref="ConvaiApiException">
        ///     <paramref name="connectUrl" /> is not an absolute URL (<see cref="ConvaiApiErrorCategory.BadRequest" />).
        /// </exception>
        internal static ConvaiCoreApiOptions CreateCoreApiOptions(string connectUrl, string credential,
            bool usesAuthToken)
            => CreateCoreApiOptions(connectUrl, credential, usesAuthToken, ConvaiSettings.Instance);

        internal static ConvaiCoreApiOptions CreateCoreApiOptions(string connectUrl, string credential,
            bool usesAuthToken, ConvaiSettings settings)
        {
            if (!Uri.TryCreate(connectUrl, UriKind.Absolute, out Uri connectUri))
                throw new ConvaiApiException(
                    "Core service URL is required and must be absolute.",
                    ConvaiApiErrorCategory.BadRequest);

            return new ConvaiCoreApiOptions(
                connectUri,
                RuntimeCredential(credential, usesAuthToken),
                ConnectionTimeout(settings),
                ConvaiSDK.Version.ToString());
        }

        private static ConvaiCredential RuntimeCredential(string credential, bool usesAuthToken) =>
            new(credential, usesAuthToken ? ConvaiCredentialKind.AuthToken : ConvaiCredentialKind.ApiKey);

        private static TimeSpan ConnectionTimeout(ConvaiSettings settings) => TimeSpan.FromSeconds(
            settings == null || settings.ConnectionTimeout <= 0f
                ? 30f
                : settings.ConnectionTimeout);
    }
}
