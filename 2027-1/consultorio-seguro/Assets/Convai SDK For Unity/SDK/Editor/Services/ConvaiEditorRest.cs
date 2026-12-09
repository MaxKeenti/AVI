using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Runtime.Identity;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Convai.Editor.Services
{
    /// <summary>
    ///     What the editor's REST tools share: the project's legacy-host client, the character name read, plain
    ///     error text, and the end-user ID Play Mode uses in this Editor by default.
    /// </summary>
    internal static class ConvaiEditorRest
    {
        /// <summary>
        ///     A legacy-host client for the project's API key and environment, or <c>null</c> without an API key.
        /// </summary>
        internal static ConvaiPlatformClient CreateProjectClient()
        {
            ConvaiSettings settings = ConvaiSettings.Instance;
            return settings != null && settings.HasApiKey
                ? new ConvaiPlatformClient(ConvaiRestOptionsFactory.CreatePlatformOptions(settings.ApiKey))
                : null;
        }

        /// <summary>
        ///     Reads a character's dashboard name with the project's API key, keeping the selected Live or pinned
        ///     reference.
        /// </summary>
        internal static Task<string> ReadCharacterNameAsync(string characterReference,
            CancellationToken cancellationToken = default) =>
            ReadCharacterNameAsync(
                ConvaiRestOptionsFactory.CreateCharacterReadOptions(characterReference, preserveSelectedReference: true),
                () => ConvaiRestOptionsFactory.CreatePlatformOptions(),
                characterReference,
                cancellationToken);

        /// <summary>Reads a character's dashboard name through the Character API, else the legacy record.</summary>
        /// <param name="platformOptions">Built only for the fallback, so a bad REST Base URL can't fail an api2 read.</param>
        internal static async Task<string> ReadCharacterNameAsync(ConvaiCharacterApiOptions characterOptions,
            Func<ConvaiPlatformOptions> platformOptions, string characterReference,
            CancellationToken cancellationToken = default, IConvaiApiTransport transport = null)
        {
            try
            {
                using var client = new ConvaiCharacterApiClient(characterOptions, transport);
                return (await client.Characters.GetAsync(characterReference, cancellationToken).ConfigureAwait(false))
                    .CharacterName;
            }
            // The Character API gates character reads by plan and answers 403; legacy character/get is not gated.
            // Only bare references can fall back, because the legacy route cannot read a version.
            catch (ConvaiApiException ex) when (ex.StatusCode == 403 &&
                                                !ConvaiCharacterVersionReference.IsQualified(characterReference))
            {
                using var legacy = new ConvaiPlatformClient(platformOptions(), transport);
                JObject character = await legacy.ReadCharacterAsync(characterReference, cancellationToken)
                    .ConfigureAwait(false);
                return (string)character["character_name"];
            }
        }

        /// <summary>A short, safe description of a failed REST request.</summary>
        /// <param name="exception">The failure.</param>
        /// <param name="notFound">The text to show for a 404.</param>
        internal static string DescribeError(Exception exception, string notFound)
        {
            if (exception is not ConvaiApiException api) return "The request failed.";

            return api.Category switch
            {
                ConvaiApiErrorCategory.NotFound => notFound,
                ConvaiApiErrorCategory.Authentication or ConvaiApiErrorCategory.Authorization =>
                    $"Authentication failed ({api.StatusCode}).",
                ConvaiApiErrorCategory.RateLimited => "Rate limited (429). Wait, then retry.",
                ConvaiApiErrorCategory.Timeout => "The request timed out.",
                ConvaiApiErrorCategory.Transport => "The service could not be reached.",
                ConvaiApiErrorCategory.Serialization => "The API returned an empty or unreadable reply, so the result is unknown.",
                _ => api.StatusCode > 0 ? $"The request failed ({api.StatusCode})." : "The request failed."
            };
        }

        /// <summary>
        ///     The end-user ID Play Mode sends from this Editor when no custom identity is set, or empty when Play
        ///     Mode hasn't created one yet. Reading it never creates one.
        /// </summary>
        internal static string ReadEditorEndUserId() =>
            PlayerPrefs.GetString(DeviceEndUserIdProvider.FallbackIdKey, string.Empty).Trim();
    }
}
