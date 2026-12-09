using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class RoomConnectionBindingTests
    {
        [Test]
        public async Task Connect_UsesTheCurrentControllerAndRosterAfterCredentialsResolve()
        {
            var credentialsReady = new TaskCompletionSource<CredentialResolution>();
            var credentials = new Credentials { Resolve = () => credentialsReady.Task };
            var original = new TestCharacterAgent("original");
            var removed = new TestCharacterAgent("removed");
            var replacement = new TestCharacterAgent("replacement");
            var oldController = new TestRoomController(null) { IsConnectedToRoom = false };
            RoomConnectRequest sent = null;
            var currentController = new TestRoomController(null)
            {
                InitializeHandler = (options, _) =>
                {
                    sent = options;
                    return Task.FromResult(RoomConnectionAttemptResult.Success());
                }
            };
            using var connection = CreateConnection(credentials);
            connection.Bind(oldController, original, new[] { original, removed });

            Task<RoomConnectionAttemptResult> connect = connection.ConnectAsync(null, CancellationToken.None);
            Assert.IsFalse(connect.IsCompleted, "Credentials hold the connect before it reads the roster.");
            connection.Bind(currentController, replacement, new[] { original, replacement });
            credentialsReady.SetResult(Credentials.Resolved());
            await AsyncTestDeadline.WithinAsync(connect,
                "The connect must finish with the replacement controller.");
            RoomConnectionAttemptResult result = await connect;

            Assert.IsTrue(result.Succeeded);
            Assert.IsEmpty(oldController.StoredSessionIds);
            Assert.AreEqual(1, currentController.StoredSessionIds.Count);
            Assert.AreEqual("original", currentController.CharacterIds[0],
                "The active character was selected before credentials, as before the refactor.");
            CollectionAssert.AreEqual(new[] { "original", "replacement" },
                sent.CharacterRoster.Select(character => character.CharacterId));
            Assert.IsTrue(connection.IsConnected);
            currentController.IsConnectedToRoom = false;
            Assert.IsFalse(connection.IsConnected, "Connectivity is read from the bound controller, not cached.");
        }

        [Test]
        public async Task Connect_RetryUsesTheControllerBoundAfterTheFailedAttempt()
        {
            var character = new TestCharacterAgent();
            var failedController = new TestRoomController(null)
            {
                InitializeHandler = (_, _) => Task.FromResult(RoomConnectionAttemptResult.Fail(
                    ConnectionFailure.Create(SessionErrorCodes.ConnectionFailed, "Transient test failure",
                        SessionErrorStage.Runtime, true)))
            };
            var replacementController = new TestRoomController(null)
            {
                InitializeHandler = (_, _) => Task.FromResult(RoomConnectionAttemptResult.Success())
            };
            using var connection = CreateConnection(new Credentials());
            connection.Bind(failedController, character, new[] { character });
            bool replaced = false;
            connection.RetryDelay = (_, _) =>
            {
                if (replaced) return null;
                replaced = true;
                connection.Bind(replacementController, character, new[] { character });
                return TimeSpan.Zero;
            };

            Task<RoomConnectionAttemptResult> connect = connection.ConnectAsync(null, CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(connect, "The replacement must complete the retry.");
            RoomConnectionAttemptResult result = await connect;

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(1, failedController.StoredSessionIds.Count);
            Assert.AreEqual(1, replacementController.StoredSessionIds.Count);
            Assert.AreEqual(1, connection.ConnectAttemptCount, "A transport retry belongs to the same connect.");
        }

        [Test]
        public void Reinitialize_PreservesRuntimeChoicesAndDeliversOnlyTheNewStateSource()
        {
            var oldHub = new FakeEventHub();
            var oldStates = new SessionStateMachine(oldHub);
            var delivered = new List<SessionState>();
            var host = new RecordingRoomConnectionHost { State = change => delivered.Add(change.NewState) };
            using var connection = new RoomConnectionRuntimeAdapter(settings: new RoomConnectionSettings(),
                dependencies: RoomConnectionTestServices.Create(hub: oldHub, states: oldStates), host: host);
            connection.Bind(new TestRoomController(null), null, null);
            TurnTakingOptions source = TurnTakingOptions.CreatePushToTalkDefault();
            connection.PrepareSessionTurnTakingState(source, TurnTakingOptionsResolver.ResolveFromSource(source));
            connection.SetMicrophoneAllowed(false);
            int notifications = 0;
            connection.StateChanged += _ => notifications++;

            var newHub = new FakeEventHub();
            connection.Initialize(RoomConnectionTestServices.Create(hub: newHub));
            oldStates.ForceTransition(SessionState.Error);
            connection.UpdateSessionState(SessionState.Connecting);
            connection.UpdateSessionState(SessionState.Connected);

            CollectionAssert.AreEqual(new[] { SessionState.Connecting, SessionState.Connected }, delivered);
            Assert.AreEqual(2, notifications);
            Assert.AreEqual(ConversationInputMode.PushToTalk, connection.ActiveConversationInputMode);
            Assert.IsFalse(connection.IsMicrophoneAllowed);

            connection.Dispose();
            connection.UpdateSessionState(SessionState.Disconnecting);
            Assert.AreEqual(2, notifications, "Disposal detaches the module from state notifications.");
        }

        private static RoomConnectionRuntimeAdapter CreateConnection(ICredentialProvider credentials) =>
            new(settings: new RoomConnectionSettings { CoreServerUrl = "https://core.convai.com/connect" },
                dependencies: RoomConnectionTestServices.Create(credentials: credentials));

        private sealed class Credentials : ICredentialProvider
        {
            internal Func<Task<CredentialResolution>> Resolve = () => Task.FromResult(Resolved());
            internal static CredentialResolution Resolved() =>
                CredentialResolution.Success("test-only-credential", ConvaiAuthMode.ApiKey);
            public bool HasValidCredentials => true;
            public string CurrentCredential => "test-only-credential";
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://core.convai.com";
            public void SetAuthTokenForNextConnection(string authToken) => throw new NotSupportedException();
            public void ClearResolvedCredential() { }
            public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken) => Resolve();
        }
    }
}
