using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Errors;
using Convai.Domain.Identity;
using Convai.Api.Transport;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Identity;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Every attempt of one connect sends the identity snapshot the connect took, on the native and the
    ///     WebGL request path alike. Each attempt here runs exactly what the two room controllers run:
    ///     <see cref="RoomConnectionRequestFactory.Create" />, request preparation and the
    ///     shared wire serializer.
    /// </summary>
    [TestFixture]
    internal sealed class ConnectionIdentityRequestTests
    {
        private const string CharacterId = "character-id";

        private readonly List<GameObject> _objects = new();
        private ConvaiPlayer _player;
        private PlayerSessionAdapter _playerSession;
        private MutableEndUserContextProvider _endUser;
        private Dictionary<string, object> _configuredMetadata;

        [SetUp]
        public void SetUp()
        {
            var playerObject = new GameObject("Player");
            _objects.Add(playerObject);
            _player = playerObject.AddComponent<ConvaiPlayer>();
            _player.Configure("Ada");
            _playerSession = new PlayerSessionAdapter(_player, null);

            _configuredMetadata = new Dictionary<string, object>
            {
                ["tier"] = "gold", ["profile"] = new Dictionary<string, object> { ["level"] = 7 }
            };
            _endUser = new MutableEndUserContextProvider();
            _endUser.SetProviders(new FixedEndUser("user-1", _configuredMetadata), new FixedEndUser("user-1", _configuredMetadata));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject value in _objects)
                Object.DestroyImmediate(value);
            _objects.Clear();
        }

        [Test]
        public void ARetry_SendsTheSamePayload_WhateverChangedAfterTheSnapshot()
        {
            // What the connection adapter does once per connect.
            var joinOptions = new RoomConnectRequest("audio", "https://core.convai.com/connect", CharacterId,
                identity: ConnectionIdentity.Create(_endUser.GetEndUserId(), _endUser.GetEndUserMetadata(),
                    playerName: _playerSession.PlayerName));

            string first = Attempt(joinOptions);
            ChangeEverythingTheSnapshotWasTakenFrom();
            string retry = Attempt(joinOptions);

            Assert.That(retry, Is.EqualTo(first));
            AssertSentOriginalIdentity(JObject.Parse(first));
        }

        [Test]
        public void WithoutASnapshot_AnAttemptRefusesToSend()
        {
            Assert.Throws<InvalidOperationException>(() => Attempt(null));
            Assert.Throws<InvalidOperationException>(() => Attempt(new RoomConnectRequest("audio", null, CharacterId)));
        }

        [Test]
        public async Task Connect_KeepsItsIdentityThroughTheJoinFallbackAndRetry()
        {
            var callerMetadata = new Dictionary<string, object>
            {
                ["tier"] = "gold", ["profile"] = new Dictionary<string, object> { ["level"] = 7 }
            };
            var payloads = new List<JObject>();
            var controller = new TestRoomController(null);
            controller.InitializeHandler = (joinOptions, _) =>
            {
                payloads.Add(JObject.Parse(Attempt(joinOptions)));
                if (payloads.Count > 1) return Task.FromResult(RoomConnectionAttemptResult.Success());

                ChangeEverythingTheSnapshotWasTakenFrom();
                callerMetadata["tier"] = "lead";
                ((Dictionary<string, object>)callerMetadata["profile"])["level"] = 99;
                return Task.FromResult(RoomConnectionAttemptResult.Fail(ConnectionFailure.FromException(
                    new TimeoutException("test timeout"), SessionErrorCodes.ConnectionFailed, "test timeout",
                    SessionErrorStage.Runtime, true)));
            };
            var invocation = new RoomSessionConnectOptions { EndUserMetadata = callerMetadata };
            RoomConnectionRuntimeAdapter adapter = CreateAdapter(controller, new List<ConnectionFailure>(),
                new ConnectionContext("previous-room", "previous-session", "room-session", CharacterId,
                    DateTime.UtcNow, DateTime.UtcNow, null, null));

            RoomConnectionAttemptResult result = await Connect(adapter, invocation);

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(payloads.Count, Is.EqualTo(2));
            Assert.That(payloads[0]["mode"]?.Value<string>(), Is.EqualTo("join"));
            Assert.That(payloads[1]["mode"]?.Value<string>(), Is.EqualTo("create"));
            foreach (JObject payload in payloads)
                AssertSentOriginalIdentity(payload);
            Assert.That(JToken.DeepEquals(payloads[0]["end_user_metadata"], payloads[1]["end_user_metadata"]), Is.True);
        }

        [Test]
        public async Task Connect_RefusesAnInvalidIdentityBeforeSendingAnything()
        {
            var failures = new List<ConnectionFailure>();
            int attempts = 0;
            var controller = new TestRoomController(null)
            {
                InitializeHandler = (_, _) =>
                {
                    attempts++;
                    return Task.FromResult(RoomConnectionAttemptResult.Success());
                }
            };
            string tooLong = new string('u', ConnectionIdentity.MaxEndUserIdLength + 1);
            var invocation = new RoomSessionConnectOptions { EndUserId = tooLong };

            RoomConnectionAttemptResult result =
                await Connect(CreateAdapter(controller, failures, ConnectionContext.Empty), invocation);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(attempts, Is.Zero);
            Assert.That(result.Failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
            Assert.That(result.Failure.Stage, Is.EqualTo(SessionErrorStage.Configuration));
            Assert.That(result.Failure.IsRecoverable, Is.False);
            Assert.That(result.Failure.Message, Does.Not.Contain(tooLong));
            Assert.That(failures.Count, Is.EqualTo(1));
        }

        private static string Attempt(RoomConnectRequest request)
        {
            RoomSessionStartupPlan plan = RoomConnectionRequestFactory.Create(request, null, LipSyncTransportOptions.Disabled);
            return RoomConnectionRequestTransportSerializer.SerializeForTransport(
                plan.Request, "unity_sdk", null);
        }

        /// <summary>A provider swapped for another, the caller's dictionaries edited and the player renamed.</summary>
        private void ChangeEverythingTheSnapshotWasTakenFrom()
        {
            _configuredMetadata["tier"] = "lead";
            ((Dictionary<string, object>)_configuredMetadata["profile"])["level"] = 99;
            var other = new FixedEndUser("user-2", new Dictionary<string, object> { ["name"] = "Eve" });
            _endUser.SetProviders(other, other);
            _player.SetRuntimeDisplayName("Bob");
        }

        private static void AssertSentOriginalIdentity(JObject payload)
        {
            Assert.That(payload["end_user_id"]?.Value<string>(), Is.EqualTo("user-1"));
            Assert.That(payload["end_user_metadata"]?["name"]?.Value<string>(), Is.EqualTo("Ada"));
            Assert.That(payload["end_user_metadata"]?["tier"]?.Value<string>(), Is.EqualTo("gold"));
            Assert.That(payload["end_user_metadata"]?["profile"]?["level"]?.Value<int>(), Is.EqualTo(7));
        }

        private RoomConnectionRuntimeAdapter CreateAdapter(
            IConvaiRoomController controller,
            List<ConnectionFailure> failures,
            ConnectionContext context)
        {
            var character = new TestCharacterAgent(CharacterId);
            var adapter = new RoomConnectionRuntimeAdapter(
                settings: new RoomConnectionSettings { CoreServerUrl = "https://core.convai.com/connect" },
                dependencies: RoomConnectionTestServices.Create(identity: _endUser, metadata: _endUser),
                host: new RecordingRoomConnectionHost { Failure = failures.Add });
            adapter.Bind(controller, character, new IConvaiCharacterAgent[] { character }, _playerSession);
            adapter.RecordConnectionSuccess(context);
            return adapter;
        }

        private static async Task<RoomConnectionAttemptResult> Connect(
            RoomConnectionRuntimeAdapter adapter,
            RoomSessionConnectOptions invocation)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task<RoomConnectionAttemptResult> task = adapter.ConnectAsync(invocation, deadline.Token);
            await AsyncTestDeadline.WithinAsync(task, "The in-memory connection must complete.");
            return await task;
        }

        private sealed class FixedEndUser : IEndUserIdentityProvider, IEndUserMetadataProvider
        {
            private readonly string _id;
            private readonly IReadOnlyDictionary<string, object> _metadata;

            public FixedEndUser(string id, IReadOnlyDictionary<string, object> metadata)
            {
                _id = id;
                _metadata = metadata;
            }

            public string GetEndUserId() => _id;
            public IReadOnlyDictionary<string, object> GetEndUserMetadata() => _metadata;
        }
    }
}
