using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Persistence;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>Builds a complete room-manager bundle; tests override only the pieces they care about.</summary>
    internal static class TestRoomManagerDependencies
    {
        public static ConvaiRoomManagerDependencies Create(
            IEventHub eventHub,
            ILogger logger = null,
            IAgentRegistry agentRegistry = null,
            ISessionStateMachine sessionStateMachine = null,
            ITransportProvider transportProvider = null)
        {
            logger ??= new TestLogger();
            return new ConvaiRoomManagerDependencies(
                eventHub,
                logger,
                agentRegistry ?? new AgentRegistry(),
                new KeyValueStoreSessionPersistence(new PlayerPrefsKeyValueStore()),
                CredentialProviderFactory.Create(),
                sessionStateMachine ?? new SessionStateMachine(eventHub, logger),
                transportProvider: transportProvider);
        }
    }
}
