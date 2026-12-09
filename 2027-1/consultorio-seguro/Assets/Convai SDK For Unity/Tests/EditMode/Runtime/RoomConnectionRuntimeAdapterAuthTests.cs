using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Errors;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class RoomConnectionRuntimeAdapterAuthTests
    {
        [Test]
        public async Task WaitForStartCompletionAsync_WhenCallerCancels_PropagatesCancellation()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                new TestCredentialProvider("api-key"),
                () => new TestCharacterAgent());
            using var cancellation = new CancellationTokenSource();

            Task<bool> wait = adapter.WaitForStartCompletionAsync(cancellation.Token);
            cancellation.Cancel();

            await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(wait,
                "A cancelled caller must see the start wait cancelled.");
            Assert.That(wait.IsCanceled, Is.True);
        }

        [Test]
        public async Task WaitForConnectionResolutionAsync_WhenCallerCancels_PropagatesCancellation()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                new TestCredentialProvider("api-key"),
                () => new TestCharacterAgent());
            using var cancellation = new CancellationTokenSource();

            Task<bool> wait = adapter.WaitForConnectionResolutionAsync(cancellation.Token);
            cancellation.Cancel();

            await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(wait,
                "A cancelled caller must see the connection wait cancelled.");
            Assert.That(wait.IsCanceled, Is.True);
        }

        /// <summary>
        ///     Resolving the connection wait must not resume its caller inside the lock that guards
        ///     the connection-state signal.
        /// </summary>
        /// <remarks>
        ///     Same rule as
        ///     <c>ConvaiCharacterLifecycleTests.CharacterReady_DoesNotResumeCallersInsideTheReadinessLock</c>:
        ///     a task source completed while a lock is held runs everything waiting on it inside that
        ///     lock, on the thread that signalled. Here the waiter is the connection coordinator and
        ///     the signal arrives from the session-state path, so the whole remainder of connecting
        ///     used to run inside <c>_connectionStateLock</c> — with every other caller of the wait
        ///     queued behind it.
        /// </remarks>
        [Test]
        public async Task ConnectionResolution_DoesNotResumeCallersInsideTheConnectionStateLock()
        {
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                new TestCredentialProvider("api-key"),
                () => new TestCharacterAgent());
            Task<bool> wait = adapter.WaitForConnectionResolutionAsync(CancellationToken.None);
            bool lockHeldWhenCallerResumed = false;
            int awaitingThread = Thread.CurrentThread.ManagedThreadId;
            int resumedThread = 0;

            async Task ResumeLikeACallerAsync()
            {
                await wait;
                lockHeldWhenCallerResumed = adapter.IsConnectionStateLockHeld;
                resumedThread = Thread.CurrentThread.ManagedThreadId;
            }

            Task caller = ResumeLikeACallerAsync();
            adapter.SignalConnectionStateWaiters(SessionState.Connected);

            await AsyncTestDeadline.WithinAsync(caller,
                "Reaching the Connected state must resolve the connection wait.");
            Assert.IsFalse(lockHeldWhenCallerResumed,
                "Code awaiting the connection resolution resumed while the adapter still held its " +
                "connection-state lock, so the SDK is running the rest of connecting inside its own " +
                "critical section.");
            Assert.AreEqual(awaitingThread, resumedThread,
                "Scheduling the resumption must not move the caller off the thread it awaited on.");
        }

        [Test]
        public async Task ConnectAsync_MissingActiveCharacter_DoesNotResolveAsyncCredential()
        {
            var sequence = new List<string>();
            var provider = new TestAsyncCredentialProvider((_, _) =>
            {
                sequence.Add("resolve");
                return Task.FromResult("fresh-token");
            });
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () =>
                {
                    sequence.Add("active-character");
                    return null;
                });

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(null, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionFailed));
            Assert.That(sequence, Is.EqualTo(new[] { "active-character" }));
            Assert.That(provider.ResolutionCount, Is.Zero,
                "A connection that cannot proceed must not mint a short-lived credential.");
            Assert.That(provider.CurrentCredential, Is.Null,
                "A credential from a failed connection attempt must not remain retained.");
        }

        [Test]
        public async Task ConnectAsync_WhenResolutionReturnsNoToken_FailsAfterActiveCharacterValidation()
        {
            ConnectionFailure? recordedFailure = null;
            var provider = new TestAsyncCredentialProvider(
                (_, _) => Task.FromResult<string>(null),
                "The token endpoint response did not contain a token.");
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent(),
                failure => recordedFailure = failure);

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(null, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionAuthTokenFetchFailed));
            Assert.That(result.Failure.Message,
                Is.EqualTo("The token endpoint response did not contain a token."));
            Assert.That(result.Failure.Stage, Is.EqualTo(SessionErrorStage.ConnectApi));
            Assert.That(result.Failure.IsRecoverable, Is.True);
            Assert.That(recordedFailure.HasValue, Is.True);
            Assert.That(recordedFailure.Value.Code, Is.EqualTo(result.Failure.Code));
        }

        [Test]
        public async Task ConnectAsync_WhenResolutionThrows_RecordsFetchFailureAfterActiveCharacterValidation()
        {
            var exception = new InvalidOperationException("backend unavailable");
            var provider = new TestAsyncCredentialProvider((_, _) => Task.FromException<string>(exception));
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent());

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(null, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionAuthTokenFetchFailed));
            Assert.That(result.Failure.Message,
                Is.EqualTo("Auth token provider failed (InvalidOperationException)."));
            Assert.That(result.Failure.Message, Does.Not.Contain("backend unavailable"));
            Assert.That(result.Failure.Exception, Is.SameAs(exception));
        }

        [Test]
        public async Task ConnectAsync_Twice_ResolvesFreshCredentialForEachAttempt()
        {
            var provider = new TestAsyncCredentialProvider(
                (attempt, _) => Task.FromResult($"token-{attempt}"));
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(provider, () => new TestCharacterAgent());

            await adapter.ConnectAsync(null, CancellationToken.None);
            await adapter.ConnectAsync(null, CancellationToken.None);

            Assert.That(provider.ResolutionCount, Is.EqualTo(2));
            Assert.That(provider.CurrentCredential, Is.Null);
        }

        [Test]
        public async Task DisconnectAsync_ClearsResolvedAsyncCredential()
        {
            var provider = new TestAsyncCredentialProvider((_, _) => Task.FromResult("session-token"));
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(provider, () => null);
            await provider.EnsureCredentialsAsync(CancellationToken.None);
            Assert.That(provider.CurrentCredential, Is.EqualTo("session-token"));

            await adapter.DisconnectAsync(CancellationToken.None);

            Assert.That(provider.CurrentCredential, Is.Null);
        }

        [Test]
        public void ConnectAsync_WhenCallerCancelsResolution_RestoresDisconnectedWithoutRecordingFailure()
        {
            bool failureRecorded = false;
            SessionState? finalState = null;
            var provider = new TestAsyncCredentialProvider(
                (_, ct) => Task.FromCanceled<string>(ct));
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent(),
                _ => failureRecorded = true,
                updateSessionState: (state, _) => finalState = state);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            Assert.CatchAsync<OperationCanceledException>(async () =>
                await adapter.ConnectAsync(null, cancellation.Token));

            Assert.That(failureRecorded, Is.False);
            Assert.That(finalState, Is.EqualTo(SessionState.Disconnected));
            Assert.That(provider.CurrentCredential, Is.Null);
        }

        [Test]
        public void ConnectAsync_WhenFaultRacesCallerCancellation_PrefersCancellationAndRestoresDisconnected()
        {
            using var cancellation = new CancellationTokenSource();
            bool failureRecorded = false;
            SessionState? finalState = null;
            var provider = new TestAsyncCredentialProvider((_, _) =>
            {
                cancellation.Cancel();
                return Task.FromException<string>(
                    new InvalidOperationException("provider fault after cancellation"));
            });
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent(),
                _ => failureRecorded = true,
                updateSessionState: (state, _) => finalState = state);

            Assert.CatchAsync<OperationCanceledException>(async () =>
                await adapter.ConnectAsync(null, cancellation.Token));

            Assert.That(failureRecorded, Is.False);
            Assert.That(finalState, Is.EqualTo(SessionState.Disconnected));
            Assert.That(provider.CurrentCredential, Is.Null);
        }

        [Test]
        public async Task ConnectAsync_ExplicitToken_IsAppliedBeforeCredentialResolution()
        {
            var options = new RoomSessionConnectOptions { EndUserId = "player-42", EndUserName = "Player 42" };
            options.SetAuthToken("  explicit-token  ");
            var provider = new TestExplicitAuthTokenCredentialProvider();
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent());

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(options, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionFailed));
            Assert.That(provider.ReceivedAuthToken, Is.EqualTo("explicit-token"));
            Assert.That(provider.ResolutionCount, Is.EqualTo(1));
            Assert.That(options.ConsumeExplicitAuthToken(), Is.Null,
                "The per-call token must be removed from connect options as soon as it is handed off.");
        }

        [Test]
        public async Task ConnectAsync_ExplicitTokenInApiKeyMode_ReturnsConfigurationFailure()
        {
            var options = new RoomSessionConnectOptions();
            options.SetAuthToken("explicit-token");
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                new TestCredentialProvider("api-key"),
                () => new TestCharacterAgent());

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(options, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConfigAuthTokenModeRequired));
            Assert.That(result.Failure.Message, Does.Contain("require Auth Token mode"));
            Assert.That(result.Failure.Stage, Is.EqualTo(SessionErrorStage.Configuration));
        }

        [Test]
        public async Task ConnectAsync_EmptyExplicitToken_IsRefusedBeforeCredentialResolution()
        {
            var options = new RoomSessionConnectOptions { EndUserId = "player-42", EndUserName = "Player 42" };
            options.SetAuthToken("   ");
            var provider = new TestExplicitAuthTokenCredentialProvider();
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent());

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(options, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionInvalidToken));
            Assert.That(result.Failure.Stage, Is.EqualTo(SessionErrorStage.Configuration));
            Assert.That(provider.ResolutionCount, Is.Zero);
        }

        [TestCase(null, "Player 42")]
        [TestCase("player-42", null)]
        public async Task ConnectAsync_ExplicitTokenWithoutEndUserIdOrName_IsRefusedAndTheTokenDropped(
            string endUserId,
            string endUserName)
        {
            var options = new RoomSessionConnectOptions { EndUserId = endUserId, EndUserName = endUserName };
            options.SetAuthToken("explicit-token");
            var provider = new TestExplicitAuthTokenCredentialProvider();
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                provider,
                () => new TestCharacterAgent());

            RoomConnectionAttemptResult result = await adapter.ConnectAsync(options, CancellationToken.None);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
            Assert.That(result.Failure.Stage, Is.EqualTo(SessionErrorStage.Configuration));
            Assert.That(provider.CurrentCredential, Is.Null, "The refused connect must not keep the resolved token.");
        }

        [TestCase(true, 0)]
        [TestCase(false, 1)]
        public async Task ConnectAsync_AsksTheConfiguredMetadataProviderOnlyWhenTheConnectBringsNoMetadata(
            bool connectBringsMetadata,
            int expectedProviderCalls)
        {
            int providerCalls = 0;
            var options = new RoomSessionConnectOptions
            {
                EndUserMetadata = connectBringsMetadata ? new Dictionary<string, object> { ["tier"] = "gold" } : null
            };
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(
                new TestCredentialProvider("api-key"),
                () => new TestCharacterAgent(),
                endUserMetadataProvider: () =>
                {
                    providerCalls++;
                    return null;
                });

            await adapter.ConnectAsync(options, CancellationToken.None);

            Assert.That(providerCalls, Is.EqualTo(expectedProviderCalls),
                "A configured provider can throw or do work; a connect that brings its own metadata must not run it.");
        }

        private static RoomConnectionRuntimeAdapter CreateAdapter(
            ICredentialProvider credentialProvider,
            Func<IConvaiCharacterAgent> activeCharacterProvider,
            Action<ConnectionFailure> recordConnectionFailure = null,
            Action<SessionState, SessionError?> updateSessionState = null,
            Func<IReadOnlyDictionary<string, object>> endUserMetadataProvider = null)
        {
            var host = new RecordingRoomConnectionHost
            {
                Failure = recordConnectionFailure,
                State = change => updateSessionState?.Invoke(change.NewState, change.Error)
            };
            var metadata = new TestEndUserContext { Metadata = endUserMetadataProvider };
            var adapter = new RoomConnectionRuntimeAdapter(
                settings: new RoomConnectionSettings { CoreServerUrl = "https://core.convai.com/connect" },
                dependencies: RoomConnectionTestServices.Create(credentials: credentialProvider, metadata: metadata), host: host);
            adapter.Bind(null, activeCharacterProvider(), Array.Empty<IConvaiCharacterAgent>());
            return adapter;
        }

        private sealed class TestCredentialProvider : ICredentialProvider
        {
            private readonly string _apiKey;

            public TestCredentialProvider(string apiKey)
            {
                _apiKey = apiKey;
            }

            public bool HasValidCredentials => !string.IsNullOrWhiteSpace(_apiKey);
            public string CurrentCredential => _apiKey;
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://core.convai.com";
            public void SetAuthTokenForNextConnection(string authToken) => throw new NotSupportedException();
            public void ClearResolvedCredential() { }

            public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken) =>
                Task.FromResult(CredentialResolution.Success(_apiKey, ConvaiAuthMode.ApiKey));
        }

        private sealed class TestAsyncCredentialProvider : ICredentialProvider
        {
            private readonly string _resolutionErrorMessage;
            private readonly Func<int, CancellationToken, Task<string>> _resolver;
            private string _apiKey;

            public TestAsyncCredentialProvider(
                Func<int, CancellationToken, Task<string>> resolver,
                string resolutionErrorMessage = null)
            {
                _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
                _resolutionErrorMessage = resolutionErrorMessage;
            }

            public int ResolutionCount { get; private set; }
            public bool HasValidCredentials => true;
            public string CurrentCredential => _apiKey;
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://core.convai.com";
            public void SetAuthTokenForNextConnection(string authToken) => throw new NotSupportedException();

            public async Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken)
            {
                _apiKey = null;
                ResolutionCount++;
                _apiKey = await _resolver(ResolutionCount, cancellationToken);
                return string.IsNullOrWhiteSpace(_apiKey)
                    ? CredentialResolution.Failure(ConvaiAuthMode.AuthToken, _resolutionErrorMessage)
                    : CredentialResolution.Success(_apiKey, ConvaiAuthMode.AuthToken);
            }

            public void ClearResolvedCredential()
            {
                _apiKey = null;
            }
        }

        private sealed class TestExplicitAuthTokenCredentialProvider : ICredentialProvider
        {
            private string _apiKey;
            private string _nextAuthToken;

            public string ReceivedAuthToken { get; private set; }
            public int ResolutionCount { get; private set; }
            public bool HasValidCredentials => false;
            public string CurrentCredential => _apiKey;
            public bool SupportsExplicitAuthToken => true;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://core.convai.com";

            public void SetAuthTokenForNextConnection(string authToken)
            {
                ReceivedAuthToken = authToken?.Trim();
                _nextAuthToken = ReceivedAuthToken;
            }

            public Task<CredentialResolution> EnsureCredentialsAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ResolutionCount++;
                _apiKey = _nextAuthToken;
                _nextAuthToken = null;
                return Task.FromResult(string.IsNullOrWhiteSpace(_apiKey)
                    ? CredentialResolution.Failure(ConvaiAuthMode.AuthToken, null)
                    : CredentialResolution.Success(_apiKey, ConvaiAuthMode.AuthToken));
            }

            public void ClearResolvedCredential()
            {
                _apiKey = null;
                _nextAuthToken = null;
            }
        }
    }
}
