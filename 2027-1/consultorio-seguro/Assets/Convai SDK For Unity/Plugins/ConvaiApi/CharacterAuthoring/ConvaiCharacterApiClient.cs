#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi.Contracts;
using Convai.CharacterApi.Runtime;

namespace Convai.CharacterApi
{
    public sealed class ConvaiCharacterApiClient : IDisposable
    {
        private readonly ConvaiCharacterApiOptions _options;
        private readonly IConvaiApiTransport _transport;
        private readonly bool _ownsTransport;
        private bool _disposed;

        public ConvaiCharacterApiClient(
            ConvaiCharacterApiOptions options,
            IConvaiApiTransport? transport = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _transport = transport ?? ConvaiApiTransportFactory.Create(options.Timeout);
            _ownsTransport = transport == null;
            ReadClient = new ConvaiCharacterNarrativeClient(options, _transport);
            Access = new CharacterApiResourceClient(this, "access");
            ActionEvents = new CharacterApiResourceClient(this, "action-events");
            Animations = new CharacterApiResourceClient(this, "animations");
            Assets = new CharacterApiResourceClient(this, "assets");
            Avatars = new CharacterApiResourceClient(this, "avatars");
            Characters = new CharacterResourceClient(this);
            CharacterVersions = new CharacterApiResourceClient(this, "character-versions");
            ChatHistory = new CharacterApiResourceClient(this, "chat-history");
            ChatPublications = new CharacterApiResourceClient(this, "chat-publications");
            Domains = new CharacterApiResourceClient(this, "domains");
            Experiences = new CharacterApiResourceClient(this, "experience");
            Functions = new CharacterApiResourceClient(this, "functions");
            InteractionLogs = new CharacterApiResourceClient(this, "interaction-logs");
            LlmModels = new CharacterApiResourceClient(this, "llm-models");
            LongTermMemory = new CharacterApiResourceClient(this, "long-term-memory");
            Mcp = new CharacterApiResourceClient(this, "mcp");
            Mindview = new CharacterApiResourceClient(this, "mindview");
            Narrative = new NarrativeResourceClient(this);
            Project = new CharacterApiResourceClient(this, "project");
            Snapshots = new CharacterApiResourceClient(this, "snapshots");
            Tts = new CharacterApiResourceClient(this, "tts");
            VoiceClone = new CharacterApiResourceClient(this, "voice-clone");
            ExperienceSessions = new CharacterApiResourceClient(this, "experience-sessions");
            KnowledgeBank = new CharacterApiResourceClient(this, "knowledge-bank");
            StreamAccess = new CharacterApiResourceClient(this, "stream-access");
            UserAccount = new CharacterApiResourceClient(this, "user-account");
            Workspaces = new CharacterApiResourceClient(this, "workspaces");
            WorkspacePreview = new CharacterApiResourceClient(this, "workspace-preview");
            XpStreams = new CharacterApiResourceClient(this, "xp-streams");
        }

        public ConvaiApiTransportCapabilities TransportCapabilities => _transport.Capabilities;
        internal ConvaiCharacterNarrativeClient ReadClient { get; }
        public CharacterApiResourceClient Access { get; }
        public CharacterApiResourceClient ActionEvents { get; }
        public CharacterApiResourceClient Animations { get; }
        public CharacterApiResourceClient Assets { get; }
        public CharacterApiResourceClient Avatars { get; }
        public CharacterResourceClient Characters { get; }
        public CharacterApiResourceClient CharacterVersions { get; }
        public CharacterApiResourceClient ChatHistory { get; }
        public CharacterApiResourceClient ChatPublications { get; }
        public CharacterApiResourceClient Domains { get; }
        public CharacterApiResourceClient Experiences { get; }
        public CharacterApiResourceClient Functions { get; }
        public CharacterApiResourceClient InteractionLogs { get; }
        public CharacterApiResourceClient LlmModels { get; }
        public CharacterApiResourceClient LongTermMemory { get; }
        public CharacterApiResourceClient Mcp { get; }
        public CharacterApiResourceClient Mindview { get; }
        public NarrativeResourceClient Narrative { get; }
        public CharacterApiResourceClient Project { get; }
        public CharacterApiResourceClient Snapshots { get; }
        public CharacterApiResourceClient Tts { get; }
        public CharacterApiResourceClient VoiceClone { get; }
        public CharacterApiResourceClient ExperienceSessions { get; }
        public CharacterApiResourceClient KnowledgeBank { get; }
        public CharacterApiResourceClient StreamAccess { get; }
        public CharacterApiResourceClient UserAccount { get; }
        public CharacterApiResourceClient Workspaces { get; }
        public CharacterApiResourceClient WorkspacePreview { get; }
        public CharacterApiResourceClient XpStreams { get; }

        public async Task<TResponse> ExecuteAsync<TResponse>(
            CharacterApiOperation operation,
            IReadOnlyDictionary<string, object?>? routeValues = null,
            IReadOnlyDictionary<string, object?>? query = null,
            object? body = null,
            IReadOnlyDictionary<string, string>? form = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            ValidateOperation(operation);
            if (operation.RequestMediaType == "multipart/form-data" ||
                operation.ResponseMediaType is not ("application/json" or ""))
                throw new ConvaiApiException("Use ExecuteSseAsync for streaming. Multipart uploads and binary responses are not supported by the JSON executor.",
                    ConvaiApiErrorCategory.Contract);
            ConvaiApiRequest request = CharacterApiRequestBuilder.Build(_options, operation, routeValues, query, body, form);
            ConvaiApiResponse response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            if (response.IsSuccess && typeof(TResponse) == typeof(CharacterApiEmptyResponse))
                return (TResponse)(object)new CharacterApiEmptyResponse();
            return CharacterApiRequestBuilder.ReadResponse<TResponse>(
                response, operation, CharacterApiRequestBuilder.JsonSettings);
        }

        public Task ExecuteSseAsync(
            CharacterApiOperation operation,
            Action<ConvaiApiSseEvent> onEvent,
            IReadOnlyDictionary<string, object?>? routeValues = null,
            IReadOnlyDictionary<string, object?>? query = null,
            object? body = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            ValidateOperation(operation);
            if (!string.Equals(operation.ResponseMediaType, "text/event-stream", StringComparison.Ordinal))
                throw new ConvaiApiException(
                    $"{operation.OperationId} is not an SSE operation.",
                    ConvaiApiErrorCategory.Contract);
            ConvaiApiRequest request = CharacterApiRequestBuilder.Build(_options, operation, routeValues, query, body);
            return _transport.SendSseAsync(request, onEvent, cancellationToken);
        }

        private void ValidateOperation(CharacterApiOperation operation)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ConvaiCharacterApiClient));
        }

        public void Dispose()
        {
            ReadClient.Dispose();
            if (_disposed) return;
            _disposed = true;
            if (_ownsTransport) _transport.Dispose();
        }
    }

    public sealed class CharacterApiEmptyResponse
    {
    }

    public class CharacterApiResourceClient
    {
        private readonly ConvaiCharacterApiClient _client;

        internal CharacterApiResourceClient(ConvaiCharacterApiClient client, string tag)
        {
            _client = client;
            Tag = tag;
            Operations = CharacterApiOperations.All
                .Where(operation => string.Equals(operation.Tag, tag, StringComparison.Ordinal))
                .ToArray();
        }

        public string Tag { get; }
        public IReadOnlyList<CharacterApiOperation> Operations { get; }

        public Task<TResponse> ExecuteAsync<TResponse>(
            CharacterApiOperation operation,
            IReadOnlyDictionary<string, object?>? routeValues = null,
            IReadOnlyDictionary<string, object?>? query = null,
            object? body = null,
            IReadOnlyDictionary<string, string>? form = null,
            CancellationToken cancellationToken = default)
        {
            if (!string.Equals(operation.Tag, Tag, StringComparison.Ordinal))
                throw new ConvaiApiException(
                    $"Operation {operation.OperationId} does not belong to the {Tag} resource.",
                    ConvaiApiErrorCategory.Contract);
            return _client.ExecuteAsync<TResponse>(
                operation, routeValues, query, body, form, cancellationToken);
        }

        protected ConvaiCharacterApiClient Client => _client;
    }
}
