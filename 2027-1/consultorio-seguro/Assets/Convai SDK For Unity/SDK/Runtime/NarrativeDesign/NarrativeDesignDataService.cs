using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.CharacterApi.Contracts.Model;
using Convai.CharacterApi.Runtime;
using Convai.Domain.Abstractions;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;

namespace Convai.Runtime.NarrativeDesign
{
    /// <summary>
    ///     Infrastructure service for fetching narrative design data from the Convai backend.
    ///     Reads through the Character API and falls back to the legacy list routes when the plan denies the read.
    /// </summary>
    public class NarrativeDesignDataService : INarrativeDesignDataService
    {
        private readonly Func<string> _apiKeyProvider;
        private readonly bool _useDraft;
        private readonly bool _preserveSelectedReference;
        private readonly IConvaiApiTransport _transport;

        /// <param name="apiKeyProvider">Function to retrieve the API key at runtime.</param>
        /// <param name="useDraft">Reads the draft narrative for authoring tools instead of the published one.</param>
        /// <param name="preserveSelectedReference">Keeps the selected Live or release reference during authoring reads.</param>
        /// <param name="transport">Transport override for tests; null uses the default.</param>
        internal NarrativeDesignDataService(Func<string> apiKeyProvider, bool useDraft = false,
            bool preserveSelectedReference = false, IConvaiApiTransport transport = null)
        {
            _useDraft = useDraft;
            _preserveSelectedReference = preserveSelectedReference;
            _transport = transport;
            _apiKeyProvider = apiKeyProvider ?? throw new ArgumentNullException(nameof(apiKeyProvider));
        }

        /// <summary>
        ///     Reads the published narrative. The key is the project settings key, else the provider's credential.
        /// </summary>
        internal static NarrativeDesignDataService ForRuntime(ICredentialProvider credentialProvider = null) =>
            new(() =>
            {
                string key = ConvaiSettings.Instance?.ApiKey;
                return string.IsNullOrWhiteSpace(key) ? credentialProvider?.CurrentCredential : key;
            }, preserveSelectedReference: true);

        /// <summary>Reads the draft narrative for authoring tools with the project settings key.</summary>
        /// <param name="preserveSelectedReference">Keeps the selected Live or release reference instead of the draft.</param>
        internal static NarrativeDesignDataService ForAuthoring(bool preserveSelectedReference) =>
            new(() => ConvaiSettings.Instance?.ApiKey, useDraft: true, preserveSelectedReference);

        /// <summary>The reference narrative reads use: the selected version when the character has one, else its ID.</summary>
        internal static string GetCharacterReadReference(IConvaiCharacterAgent character) =>
            character is ICharacterVersionSource versionSource
                ? versionSource.CharacterReference
                : character?.CharacterId;

        /// <inheritdoc />
        public async Task<NarrativeFetchResult<List<NarrativeSectionInfo>>> FetchSectionsAsync(string characterId,
            string apiKey = null)
        {
            if (string.IsNullOrEmpty(characterId))
                return NarrativeFetchResult<List<NarrativeSectionInfo>>.Failed("Character ID is required.");

            string key = apiKey ?? _apiKeyProvider();
            if (string.IsNullOrEmpty(key))
            {
                return NarrativeFetchResult<List<NarrativeSectionInfo>>.Failed(
                    "API key is not configured. Please set it in Project Settings > Convai SDK.");
            }

            try
            {
                IReadOnlyList<SectionResponse> sections = await ReadListAsync(characterId, key,
                    client => client.ListSectionsAsync(characterId),
                    legacy => legacy.ListNarrativeSectionsAsync(characterId));

                var result = new List<NarrativeSectionInfo>();
                foreach (SectionResponse section in sections)
                    result.Add(new NarrativeSectionInfo(section.SectionId, section.SectionName));
                return NarrativeFetchResult<List<NarrativeSectionInfo>>.Succeeded(result);
            }
            catch (Exception ex)
            {
                return NarrativeFetchResult<List<NarrativeSectionInfo>>.Failed($"Exception: {ex.Message}");
            }
        }

        /// <inheritdoc />
        public async Task<NarrativeFetchResult<List<NarrativeTriggerInfo>>> FetchTriggersAsync(string characterId,
            string apiKey = null)
        {
            if (string.IsNullOrEmpty(characterId))
                return NarrativeFetchResult<List<NarrativeTriggerInfo>>.Failed("Character ID is required.");

            string key = apiKey ?? _apiKeyProvider();
            if (string.IsNullOrEmpty(key))
            {
                return NarrativeFetchResult<List<NarrativeTriggerInfo>>.Failed(
                    "API key is not configured. Please set it in Project Settings > Convai SDK.");
            }

            try
            {
                IReadOnlyList<TriggerResponse> triggers = await ReadListAsync(characterId, key,
                    client => client.ListTriggersAsync(characterId),
                    legacy => legacy.ListNarrativeTriggersAsync(characterId));

                var result = new List<NarrativeTriggerInfo>();
                foreach (TriggerResponse trigger in triggers)
                {
                    result.Add(new NarrativeTriggerInfo(
                        trigger.TriggerId,
                        trigger.TriggerName,
                        trigger.TriggerMessage,
                        trigger.DestinationSection));
                }

                return NarrativeFetchResult<List<NarrativeTriggerInfo>>.Succeeded(result);
            }
            catch (Exception ex)
            {
                return NarrativeFetchResult<List<NarrativeTriggerInfo>>.Failed($"Exception: {ex.Message}");
            }
        }

        private async Task<IReadOnlyList<T>> ReadListAsync<T>(string characterId, string key,
            Func<ConvaiCharacterNarrativeClient, Task<IReadOnlyList<T>>> read,
            Func<ConvaiPlatformClient, Task<List<T>>> readLegacy)
        {
            ConvaiCharacterApiOptions options = ConvaiRestOptionsFactory.CreateCharacterReadOptions(characterId, key,
                _useDraft, _preserveSelectedReference);
            try
            {
                using var client = new ConvaiCharacterNarrativeClient(options, _transport);
                return await read(client);
            }
            // The Character API gates narrative reads by plan and answers 403; the legacy routes are not gated.
            // Only bare references can fall back, because the legacy routes cannot read a version.
            catch (ConvaiApiException ex) when (ex.StatusCode == 403 &&
                                                !ConvaiCharacterVersionReference.IsQualified(characterId))
            {
                using var legacy = new ConvaiPlatformClient(
                    ConvaiRestOptionsFactory.CreatePlatformOptions(key), _transport);
                return await readLegacy(legacy);
            }
        }
    }
}
