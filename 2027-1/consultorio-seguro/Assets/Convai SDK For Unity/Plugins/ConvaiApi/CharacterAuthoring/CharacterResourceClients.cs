#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.CharacterApi.Contracts;
using Convai.CharacterApi.Contracts.Model;
using Convai.Api.Transport;

namespace Convai.CharacterApi
{
    public sealed class CharacterResourceClient : CharacterApiResourceClient
    {
        internal CharacterResourceClient(ConvaiCharacterApiClient client) : base(client, "character")
        {
        }

        public Task<CharacterResponse> GetAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            Client.ReadClient.GetCharacterAsync(characterId, cancellationToken);

        public Task<PageCharacterListItem> ListAsync(
            int limit = 50,
            int offset = 0,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync<PageCharacterListItem>(
                CharacterApiOperations.CharacterList,
                query: new Dictionary<string, object?> { ["limit"] = limit, ["offset"] = offset },
                cancellationToken: cancellationToken);

        public Task<CharacterCreateResponse> CreateAsync(
            CharacterCreate request,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync<CharacterCreateResponse>(
                CharacterApiOperations.CharacterCreate,
                body: request,
                cancellationToken: cancellationToken);

        public Task<CharacterResponse> UpdateAsync(
            CharacterUpdate request,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync<CharacterResponse>(
                CharacterApiOperations.CharacterUpdate,
                body: request,
                cancellationToken: cancellationToken);

        public Task<Message> DeleteAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync<Message>(
                CharacterApiOperations.CharacterDeleteCanonical,
                routeValues: Query("character_id", characterId),
                cancellationToken: cancellationToken);

        private static IReadOnlyDictionary<string, object?> Query(string name, object value) =>
            new Dictionary<string, object?> { [name] = value };
    }

    public sealed class NarrativeResourceClient : CharacterApiResourceClient
    {
        internal NarrativeResourceClient(ConvaiCharacterApiClient client) : base(client, "narrative")
        {
        }

        public async Task<List<SectionResponse>> ListSectionsAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            (await Client.ReadClient.ListSectionsAsync(characterId, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext)).ToList();

        public async Task<List<TriggerResponse>> ListTriggersAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            (await Client.ReadClient.ListTriggersAsync(characterId, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext)).ToList();

    }
}
