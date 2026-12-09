using System;
using System.Collections.Generic;
using System.Text;
using Convai.Domain.Logging;
using Convai.Runtime.Protocol.Messages;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Profiling;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Stateless protocol gateway responsible for translating raw JSON envelopes into
    ///     strongly-typed message callbacks. Transport layers push packets through
    ///     <see cref="ProcessIncoming" /> and supply handlers via <see cref="RegisterHandler" />.
    /// </summary>
    public sealed class ProtocolGateway
    {
        private static readonly ProfilerMarker ParseMarker = new("Convai.RTVI.Parse");
        private static readonly ProfilerMarker HandleMessageMarker = new("Convai.RTVI.HandleMessage");
        private static readonly ProfilerMarker PayloadDeserializeMarker = new("Convai.RTVI.PayloadDeserialize");
        private static readonly ProfilerMarker HandlerMarker = new("Convai.RTVI.Handler");

        private readonly Dictionary<string, IProtocolMessageHandler> _handlers = new(StringComparer.Ordinal);
        private readonly ILogger _logger;
        private readonly JsonSerializer _serializer;

        /// <summary>Initializes a gateway whose debug filter is checked before diagnostic construction.</summary>
        /// <param name="serializerSettings">Optional JSON serializer settings.</param>
        /// <param name="logger">
        ///     Optional logger for Transport diagnostics. Debug lines are built only while it reports Debug enabled;
        ///     null disables all diagnostics.
        /// </param>
        public ProtocolGateway(JsonSerializerSettings serializerSettings = null, ILogger logger = null)
        {
            _serializer = JsonSerializer.Create(serializerSettings ?? new JsonSerializerSettings());
            _logger = logger;
        }

        /// <summary>
        ///     Registers a handler for a message type.
        /// </summary>
        /// <param name="messageType">Message type discriminator, matched exactly.</param>
        /// <param name="fields">Where messages of this type carry their fields.</param>
        /// <param name="handler">Handler invoked for matching messages.</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="messageType" /> is null/empty.</exception>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler" /> is null.</exception>
        public void RegisterHandler(string messageType, ProtocolFieldLocation fields, Action<ProtocolMessage> handler)
        {
            if (string.IsNullOrWhiteSpace(messageType))
                throw new ArgumentException("Message type cannot be null or empty", nameof(messageType));

            if (handler == null) throw new ArgumentNullException(nameof(handler));

            _handlers[messageType] = new DelegateMessageHandler(fields, handler);
        }

        /// <summary>
        ///     Registers a typed handler for a message type.
        /// </summary>
        /// <typeparam name="TPayload">Payload type deserialised from the message's fields.</typeparam>
        /// <param name="messageType">Message type discriminator, matched exactly.</param>
        /// <param name="fields">Where messages of this type carry their fields.</param>
        /// <param name="handler">Handler invoked for matching messages.</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="messageType" /> is null/empty.</exception>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler" /> is null.</exception>
        public void RegisterHandler<TPayload>(string messageType, ProtocolFieldLocation fields,
            Action<ProtocolMessage<TPayload>> handler)
        {
            if (string.IsNullOrWhiteSpace(messageType))
                throw new ArgumentException("Message type cannot be null or empty", nameof(messageType));

            if (handler == null) throw new ArgumentNullException(nameof(handler));

            _handlers[messageType] = new DelegateMessageHandler<TPayload>(_serializer, fields, handler);
        }

        /// <summary>
        ///     Maps each message to the participant it came from before a handler sees it. A room with several
        ///     characters names the sending character inside the message, which the transport's sender id can lack.
        /// </summary>
        internal Func<ProtocolEnvelope, string, string> SenderResolver { get; set; }

        /// <summary>
        ///     Processes an incoming packet and dispatches it to a registered handler.
        /// </summary>
        /// <param name="packet">Incoming transport packet.</param>
        public void ProcessIncoming(ProtocolPacket packet)
        {
            if (packet.Payload.IsEmpty)
            {
                if (DebugEnabled) LogDebug("[ProtocolGateway] Ignoring empty payload.");
                return;
            }

            ProtocolEnvelope envelope;
            using (ParseMarker.Auto())
            {
                string json;
                try
                {
                    json = Encoding.UTF8.GetString(packet.Payload.Span);
                }
                catch (Exception ex)
                {
                    LogError($"[ProtocolGateway] Failed to decode UTF-8 payload: exception={ex.GetType().Name}, bytes={packet.Payload.Length}.");
                    return;
                }

                try
                {
                    envelope = ProtocolEnvelope.Parse(json);
                }
                catch (Exception ex)
                {
                    LogError($"[ProtocolGateway] Envelope parse error: exception={ex.GetType().Name}, bytes={packet.Payload.Length}.");
                    return;
                }
            }

            if (SenderResolver != null)
            {
                try
                {
                    packet = new ProtocolPacket(packet.Payload, SenderResolver(envelope, packet.ParticipantId),
                        packet.IsReliable);
                }
                catch (Exception ex)
                {
                    // The message still reaches its handler, from the sender the transport named.
                    LogError($"[ProtocolGateway] Sender resolution threw: exception={ex.GetType().Name}, bytes={packet.Payload.Length}.");
                }
            }

            if (DebugEnabled &&
                (envelope.Type.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                 envelope.Type.Contains("transcription", StringComparison.OrdinalIgnoreCase)))
            {
                // Packet fields and exception messages can contain conversation content. Only
                // emit a fixed classification, token kind, size and delivery metadata.
                string kind = envelope.Type.Contains("transcription", StringComparison.OrdinalIgnoreCase)
                    ? "transcription" : "user";
                LogDebug($"[ProtocolGateway] Received message kind={kind}, dataKind={envelope.Raw["data"]?.Type ?? JTokenType.None}, " +
                          $"bytes={packet.Payload.Length}, reliable={packet.IsReliable}.");
            }

            if (!_handlers.TryGetValue(envelope.Type, out IProtocolMessageHandler handler))
            {
                if (DebugEnabled)
                    LogDebug($"[ProtocolGateway] No handler registered; type={DescribeType(envelope.Type)}, " +
                              $"bytes={packet.Payload.Length}.");
                return;
            }

            try
            {
                using ProfilerMarker.AutoScope _ = HandleMessageMarker.Auto();
                handler.Handle(envelope, packet);
            }
            catch (Exception ex)
            {
                LogError($"[ProtocolGateway] Handler threw: exception={ex.GetType().Name}, bytes={packet.Payload.Length}.");
            }
        }

        private bool DebugEnabled => _logger != null && _logger.IsEnabled(LogLevel.Debug, LogCategory.Transport);
        private void LogDebug(string message) => _logger.Debug(message, LogCategory.Transport);
        private void LogError(string message) => _logger?.Error(message, LogCategory.Transport);

        // RTVI message types are lowercase kebab-case. Anything else might be content, so it is not echoed.
        // Some server-sent reason codes are snake_case; allowUnderscore accepts those too.
        internal static string DescribeType(string type, bool allowUnderscore = false)
        {
            if (string.IsNullOrEmpty(type) || type.Length > 64) return "<unrecognised>";
            foreach (char c in type)
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || (allowUnderscore && c == '_')))
                    return "<unrecognised>";
            return type;
        }

        private static JToken SelectFields(ProtocolEnvelope envelope, ProtocolFieldLocation location) =>
            location == ProtocolFieldLocation.BesideType ? envelope.Raw : envelope.Raw["data"];

        private interface IProtocolMessageHandler
        {
            public void Handle(ProtocolEnvelope envelope, ProtocolPacket packet);
        }

        private sealed class DelegateMessageHandler : IProtocolMessageHandler
        {
            private readonly ProtocolFieldLocation _fields;
            private readonly Action<ProtocolMessage> _handler;

            public DelegateMessageHandler(ProtocolFieldLocation fields, Action<ProtocolMessage> handler)
            {
                _fields = fields;
                _handler = handler;
            }

            public void Handle(ProtocolEnvelope envelope, ProtocolPacket packet) =>
                _handler(new ProtocolMessage(envelope, packet, SelectFields(envelope, _fields)));
        }

        private sealed class DelegateMessageHandler<TPayload> : IProtocolMessageHandler
        {
            private readonly ProtocolFieldLocation _fields;
            private readonly Action<ProtocolMessage<TPayload>> _handler;
            private readonly JsonSerializer _serializer;

            public DelegateMessageHandler(JsonSerializer serializer, ProtocolFieldLocation fields,
                Action<ProtocolMessage<TPayload>> handler)
            {
                _serializer = serializer;
                _fields = fields;
                _handler = handler;
            }

            public void Handle(ProtocolEnvelope envelope, ProtocolPacket packet)
            {
                TPayload payload = default;
                JToken fields = SelectFields(envelope, _fields);
                if (fields != null && fields.Type != JTokenType.Null)
                    using (PayloadDeserializeMarker.Auto())
                        payload = fields.ToObject<TPayload>(_serializer);

                using ProfilerMarker.AutoScope _ = HandlerMarker.Auto();
                _handler(new ProtocolMessage<TPayload>(envelope, packet, payload));
            }
        }
    }

    /// <summary>Where a message type carries its fields.</summary>
    public enum ProtocolFieldLocation
    {
        /// <summary>In the message's <c>data</c> object, as pipecat's own messages and room control events carry them.</summary>
        Data,

        /// <summary>
        ///     Beside <c>type</c>, as Convai's server messages and the bot lifecycle messages carry them. Their
        ///     <c>data</c> object, when present, holds only room attribution.
        /// </summary>
        BesideType
    }

    /// <summary>Transport packet wrapper used by the protocol gateway.</summary>
    public readonly struct ProtocolPacket
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="ProtocolPacket" /> struct.
        /// </summary>
        /// <param name="payload">Raw payload bytes.</param>
        /// <param name="participantId">Participant identifier associated with the packet.</param>
        /// <param name="isReliable">Whether the transport marked the packet as reliable.</param>
        public ProtocolPacket(ReadOnlyMemory<byte> payload, string participantId, bool isReliable)
        {
            Payload = payload;
            ParticipantId = participantId ?? string.Empty;
            IsReliable = isReliable;
        }

        /// <summary>Gets the raw payload bytes.</summary>
        public ReadOnlyMemory<byte> Payload { get; }

        /// <summary>Gets the participant identifier associated with the packet.</summary>
        public string ParticipantId { get; }

        /// <summary>Gets a value indicating whether the packet is reliable.</summary>
        public bool IsReliable { get; }
    }

    /// <summary>Parsed protocol envelope extracted from an incoming JSON message.</summary>
    public sealed class ProtocolEnvelope
    {
        private ProtocolEnvelope(string type, string id, JObject raw)
        {
            Type = type;
            Id = id;
            Raw = raw;
        }

        /// <summary>Gets the message type discriminator.</summary>
        public string Type { get; }

        /// <summary>Gets the message identifier.</summary>
        public string Id { get; }

        /// <summary>Gets the message object: for a <c>server-message</c>, the message it wraps.</summary>
        public JObject Raw { get; }

        /// <summary>
        ///     Parses a JSON message into a <see cref="ProtocolEnvelope" />. A <c>server-message</c> whose
        ///     <c>data</c> is a typed object is unwrapped, so its inner message reads as if it had arrived alone.
        /// </summary>
        /// <param name="json">Raw JSON string.</param>
        /// <returns>The parsed envelope.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the JSON is missing a required <c>type</c> field.</exception>
        public static ProtocolEnvelope Parse(string json)
        {
            JObject obj = JObject.Parse(json);
            string type = obj.Value<string>("type") ?? string.Empty;
            string id = obj.Value<string>("id") ?? string.Empty;

            if (string.IsNullOrEmpty(type))
                throw new InvalidOperationException("Protocol message missing 'type' field.");

            if (type == RtviMessageTypes.ServerMessage && obj["data"] is JObject inner &&
                inner["type"] is JValue { Type: JTokenType.String } innerType &&
                !string.IsNullOrEmpty((string)innerType))
                return new ProtocolEnvelope((string)innerType, id, inner);

            return new ProtocolEnvelope(type, id, obj);
        }
    }

    /// <summary>Protocol message wrapper containing the parsed envelope and source packet.</summary>
    public readonly struct ProtocolMessage
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="ProtocolMessage" /> struct.
        /// </summary>
        /// <param name="envelope">Parsed envelope.</param>
        /// <param name="packet">Source packet.</param>
        /// <param name="fields">The message's fields, from where its type carries them.</param>
        public ProtocolMessage(ProtocolEnvelope envelope, ProtocolPacket packet, JToken fields)
        {
            Envelope = envelope;
            Packet = packet;
            Fields = fields;
        }

        /// <summary>Gets the parsed envelope.</summary>
        public ProtocolEnvelope Envelope { get; }

        /// <summary>Gets the source packet.</summary>
        public ProtocolPacket Packet { get; }

        /// <summary>
        ///     Gets the message's fields, from the <see cref="ProtocolFieldLocation" /> its type was registered with.
        ///     Null when that location is absent.
        /// </summary>
        public JToken Fields { get; }
    }

    /// <summary>Typed protocol message wrapper containing the parsed envelope, source packet, and payload.</summary>
    /// <typeparam name="TPayload">Payload type mapped from the envelope.</typeparam>
    public readonly struct ProtocolMessage<TPayload>
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="ProtocolMessage{TPayload}" /> struct.
        /// </summary>
        /// <param name="envelope">Parsed envelope.</param>
        /// <param name="packet">Source packet.</param>
        /// <param name="payload">Typed payload deserialised from the message's fields.</param>
        public ProtocolMessage(ProtocolEnvelope envelope, ProtocolPacket packet, TPayload payload)
        {
            Envelope = envelope;
            Packet = packet;
            Payload = payload;
        }

        /// <summary>Gets the parsed envelope.</summary>
        public ProtocolEnvelope Envelope { get; }

        /// <summary>Gets the source packet.</summary>
        public ProtocolPacket Packet { get; }

        /// <summary>Gets the typed payload.</summary>
        public TPayload Payload { get; }
    }
}
