using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using ISessionPersistence = Convai.Domain.Abstractions.ISessionPersistence;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>
    ///     Concrete implementation of <see cref="IConvaiRoomManagerDependencies" />.
    ///     Created from the manager-owned service graph during runtime binding.
    /// </summary>
    internal sealed class ConvaiRoomManagerDependencies : IConvaiRoomManagerDependencies
    {
        /// <summary>
        ///     Creates a new dependency bundle with the runtime services required by
        ///     <see cref="Convai.Runtime.Room.ConvaiRoomManager" />.
        /// </summary>
        /// <param name="eventHub">Required: Event hub for domain events.</param>
        /// <param name="logger">Required: Logger for diagnostics.</param>
        /// <param name="agentRegistry">Required: Shared agent registry.</param>
        /// <param name="sessionPersistence">Required: Session persistence service.</param>
        /// <param name="credentialProvider">Required: Runtime credential provider.</param>
        /// <param name="sessionStateMachine">Required: Session state machine.</param>
        /// <param name="endUserIdentityProvider">Optional: End-user identity provider.</param>
        /// <param name="endUserMetadataProvider">Optional: End-user metadata provider.</param>
        /// <param name="roomOwnershipProvider">Optional: Room ownership provider.</param>
        /// <param name="runtimeSettingsService">Optional: Runtime settings service.</param>
        /// <param name="microphoneDeviceService">Optional: Microphone device service.</param>
        /// <param name="transportProvider">Optional: Transport provider for platform factories.</param>
        public ConvaiRoomManagerDependencies(
            IEventHub eventHub,
            ILogger logger,
            IAgentRegistry agentRegistry,
            ISessionPersistence sessionPersistence,
            ICredentialProvider credentialProvider,
            ISessionStateMachine sessionStateMachine,
            IEndUserIdentityProvider endUserIdentityProvider = null,
            IEndUserMetadataProvider endUserMetadataProvider = null,
            IRoomOwnershipProvider roomOwnershipProvider = null,
            IConvaiRuntimeSettingsService runtimeSettingsService = null,
            IMicrophoneDeviceService microphoneDeviceService = null,
            ITransportProvider transportProvider = null)
        {
            EventHub = eventHub;
            AgentRegistry = agentRegistry;
            Logger = logger;
            SessionPersistence = sessionPersistence;
            CredentialProvider = credentialProvider;
            EndUserIdentityProvider = endUserIdentityProvider;
            EndUserMetadataProvider = endUserMetadataProvider;
            SessionStateMachine = sessionStateMachine;
            RoomOwnershipProvider = roomOwnershipProvider;
            RuntimeSettingsService = runtimeSettingsService;
            MicrophoneDeviceService = microphoneDeviceService;
            TransportProvider = transportProvider;
        }

        /// <inheritdoc />
        public IEventHub EventHub { get; }

        /// <inheritdoc />
        public IAgentRegistry AgentRegistry { get; }

        /// <inheritdoc />
        public ILogger Logger { get; }

        /// <inheritdoc />
        public ISessionPersistence SessionPersistence { get; }

        /// <inheritdoc />
        public ICredentialProvider CredentialProvider { get; }

        /// <inheritdoc />
        public IEndUserIdentityProvider EndUserIdentityProvider { get; }

        /// <inheritdoc />
        public IEndUserMetadataProvider EndUserMetadataProvider { get; }

        /// <inheritdoc />
        public ISessionStateMachine SessionStateMachine { get; }

        /// <inheritdoc />
        public IRoomOwnershipProvider RoomOwnershipProvider { get; }

        /// <inheritdoc />
        public IConvaiRuntimeSettingsService RuntimeSettingsService { get; }

        /// <inheritdoc />
        public IMicrophoneDeviceService MicrophoneDeviceService { get; }

        /// <inheritdoc />
        public ITransportProvider TransportProvider { get; }
    }
}
