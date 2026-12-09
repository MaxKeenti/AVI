#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi.Contracts;
using Convai.CharacterApi.Contracts.Model;

namespace Convai.CharacterApi.Runtime
{
    /// <summary>Minimal read-only Character API shipped with the default runtime.</summary>
    public sealed class ConvaiCharacterNarrativeClient : IDisposable
    {
        private readonly ConvaiCharacterApiOptions _options;
        private readonly IConvaiApiTransport _transport;
        private readonly bool _ownsTransport;
        private bool _disposed;

        public ConvaiCharacterNarrativeClient(
            Uri baseUri, string apiKey, TimeSpan? timeout = null, IConvaiApiTransport? transport = null)
            : this(ConvaiCharacterApiOptions.Custom(baseUri, apiKey, timeout: timeout), transport)
        {
        }

        public ConvaiCharacterNarrativeClient(ConvaiCharacterApiOptions options, IConvaiApiTransport? transport = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _transport = transport ?? ConvaiApiTransportFactory.Create(options.Timeout);
            _ownsTransport = transport == null;
        }

        public Task<CharacterResponse> GetCharacterAsync(string characterId, CancellationToken cancellationToken = default) =>
            GetAsync<CharacterResponse>(CharacterApiOperations.CharacterGet, characterId, cancellationToken);

        public Task<IReadOnlyList<SectionResponse>> ListSectionsAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            GetListAsync<SectionResponse>(CharacterApiOperations.ListSectionsCharacterNarrativeSectionsListGet,
                characterId, cancellationToken);

        public Task<IReadOnlyList<TriggerResponse>> ListTriggersAsync(
            string characterId,
            CancellationToken cancellationToken = default) =>
            GetListAsync<TriggerResponse>(CharacterApiOperations.ListTriggersCharacterNarrativeTriggersListGet,
                characterId, cancellationToken);

        private async Task<IReadOnlyList<T>> GetListAsync<T>(CharacterApiOperation operation, string characterId,
            CancellationToken cancellationToken) =>
            await GetAsync<List<T>>(operation, characterId, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);

        private async Task<T> GetAsync<T>(CharacterApiOperation operation, string characterId, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ConvaiCharacterNarrativeClient));
            string reference = _options.GetReadReference(characterId);
            if (reference != characterId)
            {
                // Existing unversioned and public characters cannot be read through explicit draft.
                // Probe the bare reference before choosing an authoring snapshot; never swallow a 404/409.
                CharacterResponse current = await SendAsync<CharacterResponse>(
                    CharacterApiOperations.CharacterGet, characterId, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                if (!current.EditCharacterAccess || string.IsNullOrEmpty(current.ResolvedRevisionId))
                {
                    reference = characterId;
                    if (typeof(T) == typeof(CharacterResponse))
                        return (T)(object)current;
                }
            }
            return await SendAsync<T>(operation, reference, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
        }

        private async Task<T> SendAsync<T>(CharacterApiOperation operation, string reference, CancellationToken cancellationToken)
        {
            ConvaiApiRequest request = CharacterApiRequestBuilder.Build(_options, operation,
                query: new Dictionary<string, object?> { ["character_id"] = reference });
            ConvaiApiResponse response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            return CharacterApiRequestBuilder.ReadResponse<T>(response, operation);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsTransport) _transport.Dispose();
        }
    }
}
