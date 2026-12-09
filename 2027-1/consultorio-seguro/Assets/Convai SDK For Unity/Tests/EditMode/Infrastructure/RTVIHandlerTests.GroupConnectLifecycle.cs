using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public async Task PublicGroupConnect_WaitsForReadiness_StartsOnce_AndDisconnectRestoresDispatchers()
        {
            const string firstCharacterId = "11111111-1111-4111-8111-111111111111";
            const string secondCharacterId = "22222222-2222-4222-8222-222222222222";
            RtviTestContext context = CreateContext();
            ConvaiActionDispatcher first = CreateMemberWithDispatcher(firstCharacterId, "First", cancelOnUserSpeech: true);
            ConvaiActionDispatcher second = CreateMemberWithDispatcher(secondCharacterId, "Second", cancelOnUserSpeech: false);
            var characters = new List<IConvaiCharacterAgent>
            {
                first.GetComponent<ConvaiCharacter>(), second.GetComponent<ConvaiCharacter>()
            };
            foreach (IConvaiCharacterAgent character in characters) context.Registry.RegisterCharacter(character);

            ConvaiRoomManager room = CreateRoomManager(context, out TestRoomController controller, new GroupConnectCredentials());
            controller.IsConnectedToRoom = false;
            room.SetConnectionRoster(characters[0], characters);
            SetRoomField(room, "_roomOwnershipProvider", new GroupConnectOwnership(characters));
            SetRoomField(room, "_turnTakingOptions", TurnTakingOptions.CreatePushToTalkDefault());
            SetRoomField(room, "_suppressAutomaticMicrophoneStartForValidation", true);
            PrepareGroupPushToTalk(context, room);
            var authored = room.gameObject.AddComponent<ConvaiGroupConversation>();
            authored.SceneBrief = "Two technicians discuss an inspection.";
            ConnectionAdapter(room).SignalStartCompleted();

            // Edit Mode does not invoke a regular MonoBehaviour's enable/disable callbacks.
            // Register the authored scene source with the room through its lifecycle before the public connect.
            using var scene = new ActiveRoomScope(room);
            var services = new ConvaiSceneServices(scene.Manager);
            ConvaiSceneComponents.Attach(services);
            try
            {
                typeof(ConvaiGroupConversation).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(authored, null);
                Assert.AreSame(authored, room.GroupConversationConnectSource);
                RoomConnectRequest sentOptions = null;
                int initializeCalls = 0;
                int disconnectCalls = 0;
                controller.InitializeHandler = (options, _) =>
                {
                    initializeCalls++;
                    sentOptions = options;
                    context.Registry.Configure(new RoomDetails("token", "room", "session", "wss://room",
                        roomSessionId: "room-1", activeMembershipId: "membership-a",
                        characters: new List<RoomCharacterDetails>
                        {
                            RosterMembership("membership-a", firstCharacterId),
                            RosterMembership("membership-b", secondCharacterId)
                        }), characters);
                    controller.IsConnectedToRoom = true;
                    return Task.FromResult(RoomConnectionAttemptResult.Success());
                };
                controller.DisconnectHandler = _ =>
                {
                    disconnectCalls++;
                    controller.IsConnectedToRoom = false;
                    return Task.CompletedTask;
                };
                var sessions = new List<GroupConversationSession>();
                room.GroupConversationSessionChanged += sessions.Add;
                IConvaiRoomConnectionService connection = room;

                Task<Convai.Runtime.Core.Coordinators.RoomSession> connect = connection.ConnectAsync().AsTask();

                await Until(() => initializeCalls == 1 || connect.IsCompleted);
                if (connect.IsCompleted) await connect;
                Assert.AreEqual(1, initializeCalls);
                Assert.IsNotNull(sentOptions.GroupConversation, "The authored mode must travel through the production connect adapter.");
                Assert.AreEqual(2, sentOptions.CharacterRoster.Count);
                Assert.IsFalse(connect.IsCompleted, "The initial member must be ready before connection success.");
                Assert.IsNull(room.GroupConversationSession);
                context.Gateway.ProcessIncoming(Attributed("bot-ready", BotReadyData("1.0.0"),
                    "membership-a", "participant-a"));
                await AsyncTestDeadline.WithinAsync(connect, "The public connect must finish after initial readiness.");

                GroupConversationSession session = room.GroupConversationSession;
                Assert.IsNotNull(session);
                Assert.AreEqual(SessionState.Connected, connection.CurrentState);
                Assert.That(sessions, Is.EqualTo(new[] { session }));
                Assert.IsTrue(room.IsGroupConversationRoom);
                Assert.IsFalse(first.CancelOnUserSpeech);
                Assert.IsFalse(second.CancelOnUserSpeech);
                Assert.That(SentTypes(context), Does.Not.Contain("client-ready"), "The second member is still starting.");

                context.Gateway.ProcessIncoming(Attributed("bot-ready", BotReadyData("1.0.0"),
                    "membership-b", "participant-b"));
                await Until(() => session.IsStarted);
                context.Gateway.ProcessIncoming(Attributed("bot-ready", BotReadyData("1.0.0"),
                    "membership-b", "participant-b"));
                Assert.AreEqual(1, SentTypes(context).Count(type => type == "client-ready"));

                await AsyncTestDeadline.WithinAsync(connection.DisconnectAsync().AsTask(), "Public disconnect must close the group session.");

                Assert.AreEqual(1, disconnectCalls);
                Assert.AreEqual(SessionState.Disconnected, connection.CurrentState);
                Assert.IsFalse(connection.IsConnected);
                Assert.IsNull(room.GroupConversationSession);
                Assert.That(sessions, Is.EqualTo(new[] { session, null }));
                Assert.IsNull(session.BeginPress("membership-a"), "The old session must be disposed, not merely detached.");
                Assert.IsTrue(first.CancelOnUserSpeech, "Restore the setting the session changed.");
                Assert.IsFalse(second.CancelOnUserSpeech, "Preserve the authored false setting.");
            }
            finally
            {
                typeof(ConvaiGroupConversation).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(authored, null);
                ConvaiSceneComponents.Detach(services);
            }
        }

        private sealed class GroupConnectOwnership : IRoomOwnershipProvider
        {
            private readonly RoomOwnershipSnapshot _snapshot;
            internal GroupConnectOwnership(IReadOnlyList<IConvaiCharacterAgent> characters) =>
                _snapshot = new RoomOwnershipSnapshot(null, characters, new ActiveConversationTarget(characters[0]));
            public RoomOwnershipSnapshot CaptureOwnership() => _snapshot;
        }

        private sealed class GroupConnectCredentials : ICredentialProvider
        {
            public bool HasValidCredentials => true;
            public string CurrentCredential => "test-key";
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => "https://example.invalid";
            public void SetAuthTokenForNextConnection(string authToken) => throw new System.NotSupportedException();
            public void ClearResolvedCredential() { }

            public Task<CredentialResolution> EnsureCredentialsAsync(System.Threading.CancellationToken cancellationToken) =>
                Task.FromResult(CredentialResolution.Success(CurrentCredential, ConvaiAuthMode.ApiKey));
        }
    }
}
