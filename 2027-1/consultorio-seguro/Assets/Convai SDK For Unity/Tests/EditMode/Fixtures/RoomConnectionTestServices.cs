using System;
using System.Collections.Generic;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>In-memory services for the same room connection module the scene manager uses.</summary>
    internal static class RoomConnectionTestServices
    {
        internal static ConvaiRoomManagerDependencies Create(
            IAgentRegistry registry = null, ISessionPersistence persistence = null,
            ICredentialProvider credentials = null, IEndUserIdentityProvider identity = null,
            IEndUserMetadataProvider metadata = null, IEventHub hub = null,
            ISessionStateMachine states = null, ILogger logger = null)
        {
            hub ??= new FakeEventHub();
            return new ConvaiRoomManagerDependencies(hub, logger ?? new TestLogger(), registry ?? new AgentRegistry(),
                persistence, credentials, states ?? new SessionStateMachine(hub), identity, metadata);
        }
    }

    internal sealed class RecordingRoomConnectionHost : RoomConnectionHost
    {
        internal Action<ConnectionFailure> Failure;
        internal Action<SessionStateChanged> State;
        internal Action<RoomConnectRequest> Join;
        public override void ConnectionFailed(ConnectionFailure failure) => Failure?.Invoke(failure);
        public override void StateChanged(SessionStateChanged change) => State?.Invoke(change);
        public override void JoinAttemptStarting(RoomConnectRequest options) => Join?.Invoke(options);
    }

    internal sealed class TestEndUserContext : IEndUserIdentityProvider, IEndUserMetadataProvider
    {
        internal string Id;
        internal Func<IReadOnlyDictionary<string, object>> Metadata;
        public string GetEndUserId() => Id;
        public IReadOnlyDictionary<string, object> GetEndUserMetadata() => Metadata?.Invoke();
    }
}
