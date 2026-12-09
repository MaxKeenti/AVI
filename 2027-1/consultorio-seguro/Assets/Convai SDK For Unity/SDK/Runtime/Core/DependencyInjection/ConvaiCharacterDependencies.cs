using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Room;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>
    ///     Concrete implementation of <see cref="IConvaiCharacterDependencies" />.
    ///     Created from the manager-owned service graph during runtime binding.
    /// </summary>
    internal sealed class ConvaiCharacterDependencies : IConvaiCharacterDependencies
    {
        /// <summary>
        ///     Creates a new dependency bundle with all required and optional dependencies.
        /// </summary>
        /// <param name="eventHub">Required: Event hub for domain events.</param>
        /// <param name="connectionService">Required: Room connection service.</param>
        /// <param name="audioService">Required: Room audio service.</param>
        /// <param name="agentRegistry">Optional: Agent registry for tracking.</param>
        /// <param name="logger">Optional: Logger for diagnostics.</param>
        /// <param name="manager">Optional: The manager that owns the character.</param>
        public ConvaiCharacterDependencies(
            IEventHub eventHub,
            IRoomSessionEvents connectionService,
            IConvaiRoomAudioService audioService,
            IAgentRegistry agentRegistry = null,
            ILogger logger = null,
            ConvaiManager manager = null)
        {
            EventHub = eventHub;
            ConnectionService = connectionService;
            SessionEvents = connectionService;
            AudioService = audioService;
            AgentRegistry = agentRegistry;
            Logger = logger.WithSource("ConvaiCharacter", LogCategory.Character);
            Manager = manager;
        }

        /// <inheritdoc />
        public IEventHub EventHub { get; }

        internal IConvaiRoomConnectionService ConnectionService { get; }

        IConvaiRoomConnectionService IConvaiCharacterDependencies.ConnectionService => ConnectionService;

        /// <summary>The same room's session announcements, heard in the room's order.</summary>
        internal IRoomSessionEvents SessionEvents { get; }

        internal IConvaiRoomAudioService AudioService { get; }

        IConvaiRoomAudioService IConvaiCharacterDependencies.AudioService => AudioService;

        /// <inheritdoc />
        public IAgentRegistry AgentRegistry { get; }

        /// <inheritdoc />
        public ILogger Logger { get; }

        /// <inheritdoc />
        public ConvaiManager Manager { get; }
    }
}
