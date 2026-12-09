using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Tests verifying runtime components can be instantiated without Unity (headless).
    ///     Keeping the runtime constructible without MonoBehaviours is what makes it testable.
    /// </summary>
    [Category("Headless")]
    public sealed class HeadlessRuntimeTests
    {
        #region Coordinator Tests

        [Test]
        public void RoomConnectionCoordinator_ForwardsRuntimeStateChangedEvents()
        {
            var adapter = new TestConnectionRuntimeAdapter();
            var coordinator = new RoomConnectionCoordinator(adapter);
            SessionStateChanged? forwarded = null;
            coordinator.StateChanged += evt => forwarded = evt;

            SessionStateChanged stateChanged =
                SessionStateChanged.Create(SessionState.Connecting, SessionState.Connected, "session-123");

            adapter.NotifyStateChanged(stateChanged);

            Assert.IsTrue(forwarded.HasValue);
            Assert.AreEqual(SessionState.Connecting, forwarded.Value.OldState);
            Assert.AreEqual(SessionState.Connected, forwarded.Value.NewState);
        }

        [Test]
        public async Task RoomConnectionCoordinator_UsesConnectionOrchestrationHooks()
        {
            SessionState state = SessionState.Disconnected;
            bool isConnected = false;
            bool hasStarted = false;
            bool prepareCalled = false;
            int connectCalls = 0;
            var adapter = new TestConnectionRuntimeAdapter
            {
                CurrentStateProvider = () => state,
                IsConnectedProvider = () => isConnected,
                CanConnectProvider = () => true,
                HasStartedProvider = () => hasStarted,
                ConnectAsyncImpl = async ct =>
                {
                    connectCalls++;
                    await Task.Delay(1, ct);
                    state = SessionState.Connected;
                    isConnected = true;
                    return RoomConnectionAttemptResult.Success();
                },
                DisconnectAsyncImpl = async ct => await Task.Delay(1, ct),
                WaitForStartCompletionAsyncImpl = async ct =>
                {
                    await Task.Delay(1, ct);
                    hasStarted = true;
                    return true;
                },
                PrepareConnectionImpl = () =>
                {
                    prepareCalled = true;
                    return true;
                },
                WaitForConnectionResolutionAsyncImpl = async ct =>
                {
                    await Task.Delay(1, ct);
                    return isConnected;
                },
                CurrentSessionIdValue = "session-123"
            };

            var coordinator = new RoomConnectionCoordinator(adapter);

            RoomSession session = await coordinator.ConnectAsync().AsTask();

            Assert.IsTrue(prepareCalled, "Preparation hook should be invoked before connect.");
            Assert.AreEqual(1, connectCalls, "Only one connect attempt should be issued.");
            Assert.IsTrue(session.IsValid, "Coordinator should surface a valid room session.");
        }

        #endregion

        private sealed class TestConnectionRuntimeAdapter : IRoomConnectionRuntimeAdapter
        {
            public event Action<SessionStateChanged> StateChanged;

            public Func<SessionState> CurrentStateProvider { get; set; }
            public Func<bool> IsConnectedProvider { get; set; }
            public Func<bool> CanConnectProvider { get; set; }
            public Func<bool> HasStartedProvider { get; set; }
            public Func<CancellationToken, Task<bool>> WaitForStartCompletionAsyncImpl { get; set; }
            public Func<bool> PrepareConnectionImpl { get; set; }
            public Func<CancellationToken, Task<bool>> WaitForConnectionResolutionAsyncImpl { get; set; }
            public Func<CancellationToken, Task<RoomConnectionAttemptResult>> ConnectAsyncImpl { get; set; }
            public Func<CancellationToken, Task> DisconnectAsyncImpl { get; set; }
            public SessionState CurrentStateValue { get; set; }
            public bool IsConnectedValue { get; set; }
            public bool CanConnectValue { get; set; } = true;
            public bool HasStartedValue { get; set; } = true;
            public string CurrentSessionIdValue { get; set; } = "session";

            public SessionState CurrentState => CurrentStateProvider?.Invoke() ?? CurrentStateValue;
            public bool IsConnected => IsConnectedProvider?.Invoke() ?? IsConnectedValue;
            public string CurrentSessionId => CurrentSessionIdValue;
            public bool CanConnect => CanConnectProvider?.Invoke() ?? CanConnectValue;
            public bool HasStarted => HasStartedProvider?.Invoke() ?? HasStartedValue;

            public Task<bool> WaitForStartCompletionAsync(CancellationToken ct) =>
                WaitForStartCompletionAsyncImpl?.Invoke(ct) ?? Task.FromResult(true);

            public bool PrepareConnection() => PrepareConnectionImpl?.Invoke() ?? true;

            public Task<bool> WaitForConnectionResolutionAsync(CancellationToken ct) =>
                WaitForConnectionResolutionAsyncImpl?.Invoke(ct) ?? Task.FromResult(IsConnected);

            public Task<RoomConnectionAttemptResult> ConnectAsync(
                RoomSessionConnectOptions options,
                CancellationToken ct) =>
                ConnectAsyncImpl?.Invoke(ct) ?? Task.FromResult(RoomConnectionAttemptResult.Success());

            public Task DisconnectAsync(CancellationToken ct) =>
                DisconnectAsyncImpl?.Invoke(ct) ?? Task.CompletedTask;

            public void NotifyStateChanged(SessionStateChanged stateChanged) =>
                StateChanged?.Invoke(stateChanged);
        }
    }
}
