using System;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Prepared collaborator bundle for constructing an <see cref="RTVIHandler" /> while preserving
    ///     controller-local timing of when the handler is actually created.
    /// </summary>
    internal readonly struct PreparedRtviHandlerDependencies
    {
        private readonly IAgentRegistry _agentRegistry;
        private readonly IUnityScheduler _scheduler;
        private readonly IEventHub _eventHub;
        private readonly ProtocolGateway _gateway;
        private readonly LipSyncTransportOptions _lipSyncTransportOptions;
        private readonly ILogger _logger;
        private readonly IPlayerSession _playerSession;
        private readonly IRealtimeTransport _transport;
        private readonly string _connectedCharacterId;

        internal PreparedRtviHandlerDependencies(
            ProtocolGateway gateway,
            IRealtimeTransport transport,
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub,
            LipSyncTransportOptions lipSyncTransportOptions,
            string connectedCharacterId)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _agentRegistry = agentRegistry ?? throw new ArgumentNullException(nameof(agentRegistry));
            _playerSession = playerSession ?? throw new ArgumentNullException(nameof(playerSession));
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _eventHub = eventHub;
            _lipSyncTransportOptions = lipSyncTransportOptions;
            _connectedCharacterId = connectedCharacterId;
        }

        /// <summary>
        ///     Creates the handler for a new connection and detaches <paramref name="replaced" />, the
        ///     previous connection's handler, from the transport both of them follow.
        /// </summary>
        /// <param name="replaced">The handler this one replaces, or null for the first connection.</param>
        public RTVIHandler CreateHandler(RTVIHandler replaced)
        {
            replaced?.DetachFromTransport();
            return CreateHandler();
        }

        private RTVIHandler CreateHandler() => new(
            _gateway,
            _transport,
            _agentRegistry,
            _playerSession,
            _scheduler,
            _logger,
            _eventHub,
            _lipSyncTransportOptions,
            _connectedCharacterId);
    }

    /// <summary>
    ///     Normalized result of the immediate transport connect attempt.
    ///     Keeps publishable failure message text separate from controller-specific log prefixes.
    /// </summary>
    internal readonly struct TransportConnectOutcome
    {
        internal TransportConnectOutcome(bool connected, string failureMessage, string failureLogMessage)
        {
            if (!connected && string.IsNullOrWhiteSpace(failureMessage))
            {
                throw new ArgumentException(
                    "Failure message is required when the transport connect outcome is unsuccessful.",
                    nameof(failureMessage));
            }

            Connected = connected;
            FailureMessage = connected ? null : failureMessage;
            FailureLogMessage = connected
                ? null
                : string.IsNullOrWhiteSpace(failureLogMessage)
                    ? failureMessage
                    : failureLogMessage;
        }

        public bool Connected { get; }
        public string FailureMessage { get; }
        public string FailureLogMessage { get; }

        public string FormatFailureLogMessage(string prefix = null) => string.IsNullOrWhiteSpace(prefix) ||
                                                                       string.IsNullOrWhiteSpace(FailureLogMessage)
            ? FailureLogMessage
            : $"{prefix} {FailureLogMessage}";
    }

    /// <summary>
    ///     Shared helper for the post-room-details transport connect path used by both Native and WebGL controllers.
    ///     Keeps controller-local connect options, event emission, and user-gesture messaging outside this seam.
    /// </summary>
    internal static class RoomTransportConnectSupport
    {
        internal static PreparedRtviHandlerDependencies PrepareRtviHandlerDependencies(
            ProtocolGateway gateway,
            IRealtimeTransport transport,
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub,
            LipSyncTransportOptions lipSyncTransportOptions,
            string connectedCharacterId) => new(
            gateway,
            transport,
            agentRegistry,
            playerSession,
            scheduler,
            logger,
            eventHub,
            lipSyncTransportOptions,
            connectedCharacterId);

        internal static TransportConnectOutcome FromConnectResult(
            bool connected,
            string failureMessage,
            string failureLogMessage = null) => connected
            ? new TransportConnectOutcome(true, null, null)
            : new TransportConnectOutcome(false, failureMessage, failureLogMessage);

        internal static TransportConnectOutcome FromException(
            Exception exception,
            string failureLogMessagePrefix = null)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));

            string failureMessage = exception.Message;
            string failureLogMessage = string.IsNullOrWhiteSpace(failureLogMessagePrefix)
                ? failureMessage
                : $"{failureLogMessagePrefix}: {failureMessage}";
            return new TransportConnectOutcome(false, failureMessage, failureLogMessage);
        }
    }
}
