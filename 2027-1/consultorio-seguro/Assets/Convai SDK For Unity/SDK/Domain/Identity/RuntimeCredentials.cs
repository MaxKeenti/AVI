namespace Convai.Domain.Identity
{
    /// <summary>
    ///     Runtime credentials required for Convai room/session requests.
    /// </summary>
    public readonly struct RuntimeCredentials
    {
        public RuntimeCredentials(string apiKey, string coreServerUrl)
        {
            ApiKey = apiKey ?? string.Empty;
            CoreServerUrl = coreServerUrl ?? string.Empty;
        }

        public string ApiKey { get; }
        public string CoreServerUrl { get; }
        public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(CoreServerUrl);
    }
}
