using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Factory interface for creating IConvaiRoomController instances.
    ///     Platform-specific implementations provide the appropriate controller type.
    /// </summary>
    public interface IConvaiRoomControllerFactory
    {
        /// <summary>
        ///     Creates an IConvaiRoomController instance with the specified dependencies.
        /// </summary>
        /// <param name="agentRegistry">Registry for agent management.</param>
        /// <param name="playerSession">Player session for transcription events.</param>
        /// <param name="transportConfiguration">Configuration provider.</param>
        /// <param name="scheduler">Main thread scheduler.</param>
        /// <param name="logger">Logger instance.</param>
        /// <param name="eventHub">Event hub for domain events.</param>
        /// <returns>A new IConvaiRoomController instance.</returns>
        public IConvaiRoomController Create(
            IAgentRegistry agentRegistry,
            IPlayerSession playerSession,
            ITransportConfiguration transportConfiguration,
            IUnityScheduler scheduler,
            ILogger logger,
            IEventHub eventHub);
    }
}
