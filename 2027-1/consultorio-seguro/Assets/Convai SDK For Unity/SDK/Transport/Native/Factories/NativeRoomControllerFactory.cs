using System;
using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Factory for creating <see cref="IConvaiRoomController" /> instances on native platforms.
    ///     Creates a <see cref="TransportRoomController" /> over the native transport.
    /// </summary>
    internal sealed class NativeRoomControllerFactory : IConvaiRoomControllerFactory
    {
        private readonly Func<IRealtimeTransport> _createTransport;

        /// <summary>
        ///     Creates a new factory instance with the specified transport factory.
        /// </summary>
        /// <param name="createTransport">
        ///     Factory function that creates IRealtimeTransport instances.
        ///     Must be provided by the caller (typically an ITransportProvider).
        /// </param>
        /// <exception cref="ArgumentNullException">Thrown if createTransport is null.</exception>
        internal NativeRoomControllerFactory(Func<IRealtimeTransport> createTransport)
        {
            _createTransport = createTransport ?? throw new ArgumentNullException(nameof(createTransport));
        }

        /// <inheritdoc />
        public IConvaiRoomController Create(
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            ITransportConfiguration transportConfiguration,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub)
        {
            IRealtimeTransport transport = _createTransport.Invoke();
            return new TransportRoomController(
                agentRegistry,
                playerSession,
                transportConfiguration,
                scheduler,
                logger,
                eventHub,
                transport);
        }
    }
}
