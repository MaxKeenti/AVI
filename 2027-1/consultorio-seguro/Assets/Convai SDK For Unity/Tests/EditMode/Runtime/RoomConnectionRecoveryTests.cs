using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Errors;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A connection that was cancelled, or that failed, leaves a session the next connect can
    ///     start from: never a failure recorded for a cancel, and never an Error that refuses every
    ///     connect after it.
    /// </summary>
    [TestFixture]
    public sealed class RoomConnectionRecoveryTests
    {
        private SessionState _state;
        private SessionStateMachine _states;
        private List<SessionState> _transitions;
        private List<ConnectionFailure> _failures;
        private StallingRoomController _controller;
        private AgentRegistry _registry;

        [SetUp]
        public void CreateState()
        {
            _state = SessionState.Disconnected;
            _transitions = new List<SessionState>();
            _failures = new List<ConnectionFailure>();
            _controller = new StallingRoomController();
            _registry = new AgentRegistry();
        }

        // --- The adapter ----------------------------------------------------------------------------

        [Test]
        public async Task ConnectAsync_CancelledWhileJoiningTheRoom_EndsDisconnectedWithoutAFailure()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter();
            using var cancellation = new CancellationTokenSource();

            Task<RoomConnectionAttemptResult> connect = adapter.ConnectAsync(null, cancellation.Token);
            await AsyncTestDeadline.WithinAsync(_controller.Joining,
                "The attempt must reach the room before it is cancelled.");
            cancellation.Cancel();

            await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(connect,
                "A cancelled connect must end cancelled, not as a failed attempt.");
            Assert.IsEmpty(_failures, "a cancel is not a connection failure; recording one put the session in Error");
            Assert.AreEqual(SessionState.Disconnected, _state, "the next connect starts from Disconnected");
            CollectionAssert.DoesNotContain(_transitions, SessionState.Error);
            CollectionAssert.DoesNotContain(_transitions, SessionState.Disconnecting,
                "a session that never connected is not Disconnecting from anything");
            Assert.AreEqual(1, _controller.Disconnects, "whatever the attempt had joined is closed");
        }

        [Test]
        public async Task DisconnectAsync_FromAFailedSession_GoesStraightToDisconnected()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter();
            _states.ForceTransition(SessionState.Error);
            _transitions.Clear();

            await AsyncTestDeadline.WithinAsync(adapter.DisconnectAsync(CancellationToken.None),
                "Closing a failed session must finish.");

            CollectionAssert.AreEqual(new[] { SessionState.Disconnected }, _transitions,
                "Error may only move to Disconnected; passing through Disconnecting was a forced transition");
            Assert.AreEqual(1, _controller.Disconnects);
        }

        [Test]
        public async Task DisconnectAsync_FromAnEstablishedSession_StillPassesThroughDisconnecting()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter();
            _states.ForceTransition(SessionState.Connected);
            _transitions.Clear();

            await AsyncTestDeadline.WithinAsync(adapter.DisconnectAsync(CancellationToken.None),
                "Closing a connected session must finish.");

            CollectionAssert.AreEqual(new[] { SessionState.Disconnecting, SessionState.Disconnected }, _transitions);
        }

        [TestCase(SessionState.Error, false)]
        [TestCase(SessionState.Error, true)]
        [TestCase(SessionState.Connected, false)]
        [TestCase(SessionState.Connected, true)]
        public async Task DisconnectAsync_WhenTheRoomDoesNotClose_EndsInError(SessionState initialState, bool cancelled)
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter();
            _states.ForceTransition(initialState);
            _transitions.Clear();
            _controller.DisconnectFailure = cancelled
                ? new OperationCanceledException()
                : new InvalidOperationException("the room would not close");

            Exception exception = await AsyncTestDeadline.ThrowsWithinAsync<Exception>(
                adapter.DisconnectAsync(CancellationToken.None),
                "The caller still learns that the room did not close cleanly.");

            Assert.That(exception, Is.InstanceOf(_controller.DisconnectFailure.GetType()));
            Assert.AreEqual(SessionState.Error, _state,
                "A later retry must clear the room before connecting again.");
            CollectionAssert.DoesNotContain(_transitions, SessionState.Disconnected);
        }

        [Test]
        public async Task ConnectAsync_WhenTheFirstCharacterNeverBecomesReady_ClosesTheJoinedRoom()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter();
            // The room is joined, then its session ends before its first character is ready.
            _controller.JoinedRoom = () => _registry.Configure(CreateRoomWithOneCharacter(), null).Retire();

            Task<RoomConnectionAttemptResult> connect = adapter.ConnectAsync(null, CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(connect, "A connect whose character never becomes ready must end.");

            Assert.IsFalse((await connect).Succeeded);
            Assert.AreEqual(1, _failures.Count, "the failure is still reported");
            Assert.AreEqual(1, _controller.Disconnects,
                "The joined room stayed open until the next connect cleared the failed session.");
        }

        // --- A refused resume id ---------------------------------------------------------------------

        [Test]
        public async Task ConnectAsync_WhenTheStoredSessionIsRefused_RetriesOnceWithANewSession()
        {
            var persistence = new StoredSessionPersistence("stored-session");
            TestRoomController controller = CreateScriptedController(RefusedResume(403), Joined());
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                controller, new TestCharacterAgent { EnableSessionResume = true }, persistence);

            Task<RoomConnectionAttemptResult> connect = adapter.ConnectAsync(null, CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(connect, "The connect must finish.");
            RoomConnectionAttemptResult result = await connect;

            Assert.IsTrue(result.Succeeded, "the retry without the refused id connects");
            CollectionAssert.AreEqual(new[] { "stored-session", null }, controller.StoredSessionIds);
            Assert.IsEmpty(_failures);
        }

        [Test]
        public async Task ConnectAsync_WhenTheRetryWithANewSessionSucceeds_ClearsTheStoredSession()
        {
            var persistence = new StoredSessionPersistence("stored-session");
            TestRoomController controller = CreateScriptedController(RefusedResume(404), Joined());
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                controller, new TestCharacterAgent { EnableSessionResume = true }, persistence);

            await AsyncTestDeadline.WithinAsync(adapter.ConnectAsync(null, CancellationToken.None), "The connect must finish.");

            Assert.AreEqual(1, persistence.Clears, "the refused id is not offered to the next connect");
        }

        [Test]
        public async Task ConnectAsync_WhenTheAppSuppliedSessionIsRefused_DoesNotRetry()
        {
            TestRoomController controller = CreateScriptedController(RefusedResume(403), Joined());
            var options = new RoomSessionConnectOptions { CharacterSessionId = "app-session" };
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                controller,
                new TestCharacterAgent { EnableSessionResume = true },
                new StoredSessionPersistence(null));

            Task<RoomConnectionAttemptResult> connect = adapter.ConnectAsync(options, CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(connect, "The connect must finish.");
            RoomConnectionAttemptResult result = await connect;

            Assert.IsFalse(result.Succeeded, "the app asked for that conversation, so its refusal stands");
            Assert.AreEqual(SessionErrorCodes.ConnectionConnectInvalidSessionId, result.Failure.Code);
            Assert.AreEqual(1, controller.StoredSessionIds.Count);
        }

        [Test]
        public async Task ConnectAsync_WhenTheRetryWithANewSessionIsRefused_DoesNotRetryAgain()
        {
            var persistence = new StoredSessionPersistence("stored-session");
            TestRoomController controller = CreateScriptedController(RefusedResume(403), RefusedResume(403), Joined());
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                controller, new TestCharacterAgent { EnableSessionResume = true }, persistence);

            Task<RoomConnectionAttemptResult> connect = adapter.ConnectAsync(null, CancellationToken.None);
            await AsyncTestDeadline.WithinAsync(connect, "The connect must finish.");
            RoomConnectionAttemptResult result = await connect;

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(2, controller.StoredSessionIds.Count, "one retry, not a second");
            Assert.AreEqual(1, _failures.Count);
            Assert.AreEqual(0, persistence.Clears, "a failed retry keeps the stored id for the next connect");
        }

        // --- The coordinator ------------------------------------------------------------------------

        [Test]
        public async Task ConnectAsync_AfterAFailedAttempt_ClearsTheFailureAndConnects()
        {
            var runtime = new ScriptedConnectionRuntime { State = SessionState.Error };
            var coordinator = new RoomConnectionCoordinator(runtime);

            Task<RoomSession> connect = coordinator.ConnectAsync().AsTask();
            await AsyncTestDeadline.WithinAsync(connect,
                "A connect after a failure must go ahead, as a Try again expects.");
            RoomSession session = await connect;

            Assert.AreEqual(1, runtime.Disconnects, "the failed session is cleared first");
            Assert.AreEqual(1, runtime.Connects);
            Assert.IsTrue(session.IsValid);
        }

        [Test]
        public async Task ConnectAsync_TwiceAtOnceFromAFailedSession_ClearsItOnceAndConnectsOnce()
        {
            // A double-tapped Try again: two connects overlap while the failed session is still being
            // cleared. The teardown (mic unpublish, controller disconnect, state reset) must run once.
            var runtime = new ScriptedConnectionRuntime
            {
                State = SessionState.Error,
                DisconnectGate = new TaskCompletionSource<bool>()
            };
            var coordinator = new RoomConnectionCoordinator(runtime);

            Task<RoomSession> first = coordinator.ConnectAsync().AsTask();
            Task<RoomSession> second = coordinator.ConnectAsync().AsTask();
            Assert.AreEqual(1, runtime.Disconnects, "the second connect joins the clearing already under way");

            runtime.DisconnectGate.SetResult(true);
            await AsyncTestDeadline.WithinAsync(Task.WhenAll(first, second),
                "Both connects must finish once the failed session is cleared.");

            Assert.AreEqual(1, runtime.Disconnects, "the failed session is cleared once");
            Assert.AreEqual(1, runtime.Connects, "and one room is joined for both");
            Assert.IsTrue((await first).IsValid);
            Assert.IsTrue((await second).IsValid);
        }

        [Test]
        public async Task ConnectAsync_WhenTheFailedSessionCannotBeCleared_FailsWithoutConnecting()
        {
            var runtime = new ScriptedConnectionRuntime { State = SessionState.Error, DisconnectLeavesError = true };
            var coordinator = new RoomConnectionCoordinator(runtime);

            Task<RoomSession> connect = coordinator.ConnectAsync().AsTask();
            ConvaiOperationException exception = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                connect, "A session that stays in Error must not be connected over.");

            Assert.AreEqual(SessionErrorCodes.ConnectionFailed, exception.Code);
            Assert.AreEqual(0, runtime.Connects);
        }

        [Test]
        public async Task ConnectAsync_WithOptionsFromDisconnected_PassesThemToTheAttempt()
        {
            var runtime = new ScriptedConnectionRuntime { State = SessionState.Disconnected };
            var coordinator = new RoomConnectionCoordinator(runtime);
            var options = new RoomSessionConnectOptions { EndUserId = "player-42" };

            await AsyncTestDeadline.WithinAsync(coordinator.ConnectAsync(options).AsTask(),
                "A connect with options from a disconnected room must go ahead.");

            Assert.AreEqual(1, runtime.Connects);
            Assert.AreSame(options, runtime.LastConnectOptions);
        }

        [TestCase(SessionState.Connected)]
        [TestCase(SessionState.Connecting)]
        public async Task ConnectAsync_WithOptionsWhileConnectingOrConnected_IsRefused(SessionState state)
        {
            var runtime = new ScriptedConnectionRuntime { State = state };
            var coordinator = new RoomConnectionCoordinator(runtime);

            ConvaiOperationException exception = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                coordinator.ConnectAsync(new RoomSessionConnectOptions { EndUserId = "player-42" }).AsTask(),
                "Options for a room already connecting or connected must not be dropped silently.");

            Assert.AreEqual(SessionErrorCodes.SessionInvalidState, exception.Code);
            Assert.AreEqual(0, runtime.Connects);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task ConnectAsync_WhenTheControllerCleanupFails_RefusesUntilCleanupSucceeds(bool cancelled)
        {
            var runtime = new ScriptedConnectionRuntime { State = SessionState.Error };
            int completions = 0;
            var disconnectAdapter = new RoomDisconnectRuntimeAdapter(
                () => null,
                () => _controller,
                (state, _) => runtime.State = state,
                (_, updateState, _) =>
                {
                    completions++;
                    if (updateState) runtime.State = SessionState.Disconnected;
                },
                () => { });
            runtime.DisconnectOverride = ct => disconnectAdapter.DisconnectAsync(ct, false);
            _controller.DisconnectFailure = cancelled
                ? new OperationCanceledException()
                : new InvalidOperationException("the existing room is still live");
            using var coordinator = new RoomConnectionCoordinator(runtime);

            ConvaiOperationException exception = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                coordinator.ConnectAsync().AsTask(), "Failed cleanup must prevent a new connection.");

            Assert.AreEqual(SessionErrorCodes.ConnectionFailed, exception.Code);
            Assert.AreEqual(1, _controller.Disconnects);
            Assert.AreEqual(0, completions, "failed cleanup cannot announce a completed disconnection");
            Assert.AreEqual(0, runtime.Connects);
            Assert.AreEqual(SessionState.Error, runtime.State);

            _controller.DisconnectFailure = null;
            Task<RoomSession> retry = coordinator.ConnectAsync().AsTask();
            await AsyncTestDeadline.WithinAsync(retry, "A later successful cleanup permits recovery.");

            Assert.AreEqual(2, _controller.Disconnects);
            Assert.AreEqual(1, completions);
            Assert.AreEqual(1, runtime.Connects);
            Assert.IsTrue((await retry).IsValid);
        }

        [TestCase(SessionState.Connecting, false)]
        [TestCase(SessionState.Error, false)]
        [TestCase(SessionState.Connected, true)]
        [TestCase(SessionState.Reconnecting, true)]
        public void IsEstablished_OnlyForASessionThatReachedTheRoom(SessionState state, bool established)
        {
            Assert.AreEqual(established, RoomConnectionRuntimeAdapter.IsEstablished(state));
        }

        // --- Fixtures -------------------------------------------------------------------------------

        private static RoomDetails CreateRoomWithOneCharacter()
        {
            const string charactersJson = @"[
              {
                'membership_id':'membership-1',
                'character_id':'character-1',
                'session_id':'session-1',
                'character_session_id':'character-session-1',
                'participant_identity':'character:membership-1',
                'is_initial':true,
                'provisioning_status':'dispatch_accepted'
              }
            ]";
            return new RoomDetails(
                "token",
                "room-name",
                "session-1",
                "wss://room",
                roomSessionId: "room-1",
                activeMembershipId: "membership-1",
                routeEpoch: 0,
                characters: JsonConvert.DeserializeObject<List<RoomCharacterDetails>>(charactersJson));
        }

        private void UpdateState(SessionState state, SessionError? error)
        {
            _transitions.Add(state);
            _state = state;
        }

        private RoomConnectionRuntimeAdapter CreateAdapter(
            IConvaiRoomController controller = null,
            IConvaiCharacterAgent character = null,
            ISessionPersistence persistence = null)
        {
            controller ??= _controller;
            var hub = new FakeEventHub();
            _states = new SessionStateMachine(hub);
            var host = new RecordingRoomConnectionHost
            {
                Failure = failure => _failures.Add(failure),
                State = change => UpdateState(change.NewState, change.Error)
            };
            var adapter = new RoomConnectionRuntimeAdapter(
                settings: new RoomConnectionSettings { CoreServerUrl = "https://core.convai.com/connect" },
                dependencies: RoomConnectionTestServices.Create(registry: _registry, persistence: persistence,
                    credentials: new TestCredentialProvider(), hub: hub, states: _states), host: host);
            adapter.Bind(controller, character ?? new TestCharacterAgent(), Array.Empty<IConvaiCharacterAgent>());
            return adapter;
        }

        private static TestRoomController CreateScriptedController(params RoomConnectionAttemptResult[] results)
        {
            int call = 0;
            return new TestRoomController(null)
            {
                InitializeHandler = (_, _) => Task.FromResult(results[Math.Min(call++, results.Length - 1)])
            };
        }

        private static RoomConnectionAttemptResult RefusedResume(int statusCode) =>
            RoomConnectionAttemptResult.Fail(ConnectionFailure.Create(
                SessionErrorCodes.ConnectionConnectInvalidSessionId,
                "Conversation does not belong to this Personal credential",
                SessionErrorStage.Runtime,
                httpStatusCode: statusCode));

        private static RoomConnectionAttemptResult Joined() => RoomConnectionAttemptResult.Success();

        /// <summary>Holds one stored session id under every key and counts the clears.</summary>
        private sealed class StoredSessionPersistence : ISessionPersistence
        {
            private readonly string _sessionId;

            public StoredSessionPersistence(string sessionId) => _sessionId = sessionId;

            public int Clears { get; private set; }
            public string LoadSession(string characterId) => _sessionId;
            public void SaveSession(string characterId, string sessionId) { }
            public void ClearSession(string characterId) => Clears++;
        }

        /// <summary>A room whose join never answers on its own, so a connect can be cancelled mid-join.</summary>
        private sealed class StallingRoomController : IConvaiRoomController
        {
            private readonly TaskCompletionSource<bool> _joining =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Joining => _joining.Task;
            public int Disconnects { get; private set; }

            public bool HasRoomDetails => false;
            public bool IsConnectedToRoom => false;
            public string SessionID => "session-id";
            public string CharacterSessionID => "character-session-id";
            public string RoomName => "room-name";
            public string RoomURL => "wss://room-url";
            public string Token => "token";
            public string ResolvedSpeakerId => string.Empty;
            public string RequestTraceId => string.Empty;
            public string ResolvedEndUserId => string.Empty;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom => null;

            public event Action<DisconnectReason> OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }

            public async Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions,
                CancellationToken cancellationToken = default)
            {
                _joining.TrySetResult(true);
                if (JoinedRoom != null)
                {
                    JoinedRoom();
                    return RoomConnectionAttemptResult.Success();
                }

                await Task.Delay(Timeout.Infinite, cancellationToken);
                return RoomConnectionAttemptResult.Success();
            }

            /// <summary>When set, the join succeeds at once after running this.</summary>
            public Action JoinedRoom { get; set; }

            public Exception DisconnectFailure { get; set; }

            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default)
            {
                Disconnects++;
                return DisconnectFailure == null ? Task.CompletedTask : Task.FromException(DisconnectFailure);
            }

            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }

        /// <summary>A connection runtime that answers at once, and clears a failed session unless told not to.</summary>
        private sealed class ScriptedConnectionRuntime : IRoomConnectionRuntimeAdapter
        {
            public SessionState State;
            public RoomSessionConnectOptions LastConnectOptions;
            public bool DisconnectLeavesError;
            public Func<CancellationToken, Task> DisconnectOverride;
            public TaskCompletionSource<bool> DisconnectGate;
            public int Connects, Disconnects;

            public SessionState CurrentState => State;
            public bool IsConnected => State == SessionState.Connected;
            public string CurrentSessionId => "session-id";
            public bool CanConnect => true;
            public bool HasStarted => true;
            public event Action<SessionStateChanged> StateChanged { add { } remove { } }

            public Task<bool> WaitForStartCompletionAsync(CancellationToken ct) => Task.FromResult(true);
            public bool PrepareConnection() => true;
            public Task<bool> WaitForConnectionResolutionAsync(CancellationToken ct) => Task.FromResult(IsConnected);

            public Task<RoomConnectionAttemptResult> ConnectAsync(
                RoomSessionConnectOptions options,
                CancellationToken ct)
            {
                Connects++;
                LastConnectOptions = options;
                State = SessionState.Connected;
                return Task.FromResult(RoomConnectionAttemptResult.Success());
            }

            public async Task DisconnectAsync(CancellationToken ct)
            {
                Disconnects++;
                if (DisconnectOverride != null)
                {
                    await DisconnectOverride(ct);
                    return;
                }
                if (DisconnectGate != null) await DisconnectGate.Task;
                if (!DisconnectLeavesError) State = SessionState.Disconnected;
            }

            public void NotifyStateChanged(SessionStateChanged stateChanged) { }
        }

        private sealed class TestCredentialProvider : ICredentialProvider
        {
            public bool HasValidCredentials => true;
            public string CurrentCredential => "api-key";
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://core.convai.com";
            public void SetAuthTokenForNextConnection(string authToken) => throw new NotSupportedException();
            public void ClearResolvedCredential() { }

            public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken) =>
                Task.FromResult(CredentialResolution.Success(CurrentCredential, ConvaiAuthMode.ApiKey));
        }
    }
}
