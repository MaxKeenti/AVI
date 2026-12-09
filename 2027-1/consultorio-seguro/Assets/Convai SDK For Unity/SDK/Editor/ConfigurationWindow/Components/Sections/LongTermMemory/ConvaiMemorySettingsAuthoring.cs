using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.UI;
using Convai.Api.Transport;
using Convai.Editor.Services;
using Convai.PlatformApi;

namespace Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory
{
    /// <summary>
    ///     A character's long-term memory settings in plain values, or why they couldn't be read or written. The
    ///     Inspector, the Long-Term Memory panel and the AI tools all read them this way.
    /// </summary>
    internal sealed class ConvaiMemorySettingsSnapshot
    {
        private ConvaiMemorySettingsSnapshot(bool succeeded, bool enabled, bool endUserIdRequired, string error)
        {
            Succeeded = succeeded;
            Enabled = enabled;
            EndUserIdRequired = endUserIdRequired;
            Error = error ?? string.Empty;
        }

        internal bool Succeeded { get; }
        internal bool Enabled { get; }
        internal bool EndUserIdRequired { get; }
        internal string Error { get; }

        internal static ConvaiMemorySettingsSnapshot From(MemorySettings settings) =>
            new(true, settings.IsEnabled, settings.EndUserIdRequirement == EndUserIdRequirement.Required, null);

        internal static ConvaiMemorySettingsSnapshot Failed(string error) => new(false, false, true, error);
    }

    /// <summary>
    ///     Reads and changes a character's long-term memory settings with the project's API key. A change applies
    ///     to every app that uses the character.
    /// </summary>
    internal static class ConvaiMemorySettingsAuthoring
    {
        internal const string MissingApiKeyError =
            "Needs an API key: set one in " + ConvaiEditorMenu.SettingsPage + ". No request was sent.";

        internal const string NotEditableError = "This character can't be read or edited with this API key.";

        /// <summary>Creates the client; <c>null</c> means no API key. Tests replace it.</summary>
        internal static Func<ConvaiPlatformClient> CreateClient { get; set; } = ConvaiEditorRest.CreateProjectClient;

        internal static Task<ConvaiMemorySettingsSnapshot> GetAsync(string characterId, CancellationToken cancellationToken) =>
            GetWithClientAsync(characterId, CreateClient, cancellationToken);

        /// <summary>Reads the settings on a client from <paramref name="createClient" />; <c>null</c> means no API key.</summary>
        internal static Task<ConvaiMemorySettingsSnapshot> GetWithClientAsync(string characterId,
            Func<ConvaiPlatformClient> createClient, CancellationToken cancellationToken) =>
            RunAsync(characterId, createClient,
                client => client.GetMemorySettingsAsync(characterId, cancellationToken));

        /// <param name="characterId">The character ID.</param>
        /// <param name="enabled">Turns memory on or off; <c>null</c> keeps it.</param>
        /// <param name="endUserIdRequired">Whether connects must send an end-user ID; <c>null</c> keeps it.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        internal static Task<ConvaiMemorySettingsSnapshot> UpdateAsync(
            string characterId,
            bool? enabled,
            bool? endUserIdRequired,
            CancellationToken cancellationToken) =>
            RunAsync(characterId, CreateClient, client => client.UpdateMemorySettingsAsync(
                characterId,
                enabled,
                endUserIdRequired.HasValue
                    ? endUserIdRequired.Value ? EndUserIdRequirement.Required : EndUserIdRequirement.Optional
                    : (EndUserIdRequirement?)null,
                cancellationToken));

        private static async Task<ConvaiMemorySettingsSnapshot> RunAsync(
            string characterId,
            Func<ConvaiPlatformClient> createClient,
            Func<ConvaiPlatformClient, Task<MemorySettings>> call)
        {
            if (string.IsNullOrWhiteSpace(characterId))
                return ConvaiMemorySettingsSnapshot.Failed("A character ID is required.");

            try
            {
                using ConvaiPlatformClient client = createClient();
                if (client == null) return ConvaiMemorySettingsSnapshot.Failed(MissingApiKeyError);

                return ConvaiMemorySettingsSnapshot.From(await call(client));
            }
            catch (ConvaiApiException api) when (api.StatusCode is 403 or 404)
            {
                return ConvaiMemorySettingsSnapshot.Failed(NotEditableError);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ConvaiMemorySettingsSnapshot.Failed(
                    ConvaiEditorRest.DescribeError(exception, NotEditableError));
            }
        }
    }
}
