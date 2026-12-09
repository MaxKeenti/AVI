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
    ///     Typed dependency bundle for <see cref="Convai.Runtime.Room.ConvaiRoomManager" />.
    ///     Provides compile-time safety for dependency injection without handing a raw
    ///     locator or container into the component.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Provides the coordinator architecture to ConvaiRoomManager, enabling it to
    ///         function as a thin facade delegating to coordinators.
    ///     </para>
    ///     <para>
    ///         The room manager wires its coordinators to the stateful room connection module.
    ///     </para>
    /// </remarks>
    internal interface IConvaiRoomManagerDependencies
    {
        #region Platform Providers

        /// <summary>
        ///     Transport provider for platform-specific factories.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Provides access to <see cref="ITransportProvider.CreateMicrophoneFactory" />,
        ///         <see cref="ITransportProvider.CreateRoomControllerFactory" />, and other
        ///         platform-specific factory methods.
        ///     </para>
        ///     <para>
        ///         Optional. When present, the room manager uses it as the authoritative source
        ///         for platform-specific factories.
        ///     </para>
        /// </remarks>
        public ITransportProvider TransportProvider { get; }

        #endregion

        #region Core Services

        /// <summary>
        ///     Event hub for publishing and subscribing to domain events.
        /// </summary>
        public IEventHub EventHub { get; }

        /// <summary>
        ///     Agent registry shared with the runtime.
        /// </summary>
        public IAgentRegistry AgentRegistry { get; }

        /// <summary>
        ///     Logger for diagnostic output.
        /// </summary>
        public ILogger Logger { get; }

        /// <summary>
        ///     Session persistence service.
        /// </summary>
        public ISessionPersistence SessionPersistence { get; }

        /// <summary>
        ///     Credential provider for runtime authentication.
        /// </summary>
        public ICredentialProvider CredentialProvider { get; }

        /// <summary>
        ///     End-user identity provider for transport/session metadata.
        /// </summary>
        public IEndUserIdentityProvider EndUserIdentityProvider { get; }

        /// <summary>
        ///     Optional end-user metadata provider for transport/session metadata.
        /// </summary>
        public IEndUserMetadataProvider EndUserMetadataProvider { get; }

        /// <summary>
        ///     Session state machine for connection state tracking.
        /// </summary>
        public ISessionStateMachine SessionStateMachine { get; }

        /// <summary>
        ///     Ownership provider used for startup composition and rebind logic.
        /// </summary>
        public IRoomOwnershipProvider RoomOwnershipProvider { get; }

        /// <summary>
        ///     Runtime settings service.
        /// </summary>
        public IConvaiRuntimeSettingsService RuntimeSettingsService { get; }

        /// <summary>
        ///     Microphone device service used by runtime settings.
        /// </summary>
        public IMicrophoneDeviceService MicrophoneDeviceService { get; }

        #endregion
    }
}
