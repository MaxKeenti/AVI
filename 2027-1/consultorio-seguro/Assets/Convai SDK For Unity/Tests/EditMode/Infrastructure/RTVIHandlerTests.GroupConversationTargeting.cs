using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime.Components;
using Convai.Runtime.Conversation;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Automatic conversation targeting in a group conversation, through the manager's own evaluation. The server
    ///     decides who answers from gaze and names, so the target only owns the microphone and stays put while it can
    ///     hear: every move closes player input for a round trip and costs the server two route changes.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void GroupTargeting_LookingAtAnotherMember_KeepsTheTargetWhileItCanHear()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, groupConversation: true, out ConvaiRoomManager room,
                context.EventHub);
            List<string> requested = RecordRequestedTargets(manager);

            TickConversationTargetingNow(manager);
            TickConversationTargetingNow(manager);

            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"),
                "a look at another member must not move the microphone");
            Assert.That(requested, Is.Empty);
            Assert.IsFalse(room.IsConversationTargetRoutingInFlight, "player input stays open");
            Assert.AreEqual("membership-a", context.Registry.CurrentMultiCharacterSession.ActiveMembershipId);
            Assert.AreEqual(ConversationTargetSwitchVerdict.HeldForGroupConversation,
                manager.ConversationTargetingStatus, "the status says why the target is held");
        }

        [Test]
        public void GroupTargeting_WithNoTarget_ChoosesTheMemberInView()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, groupConversation: true, out _, context.EventHub);
            context.Registry.CurrentMultiCharacterSession.ApplyInteractionTarget(string.Empty, 1);
            List<string> requested = RecordRequestedTargets(manager);

            TickConversationTargetingNow(manager);

            AssertTargetMovedToAdrian(context, requested);
        }

        [Test]
        public void OutsideAGroupConversation_LookingAtAnotherCharacter_StillMovesTheTarget()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, groupConversation: false, out _, context.EventHub);
            List<string> requested = RecordRequestedTargets(manager);

            TickConversationTargetingNow(manager);

            AssertTargetMovedToAdrian(context, requested);
        }

        // Elena (membership-a) holds the conversation off to the camera's right; the camera looks straight at Adrian
        // (membership-b). With no switch delay, ordinary targeting moves to Adrian on its first evaluation.
        private ConvaiManager CreateGroupTargetingScene(RtviTestContext context, bool groupConversation,
            out ConvaiRoomManager room, IEventHub events = null)
        {
            context.Registry.RegisterCharacter(CreateTargetingMember("char-a", "Elena", new Vector3(6f, 0f, 0f)));
            context.Registry.RegisterCharacter(CreateTargetingMember("char-b", "Adrian", new Vector3(0f, 0f, 4f)));
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            session.MarkReady(session.FindByMembershipId("membership-a"), "participant-a");
            session.MarkReady(session.FindByMembershipId("membership-b"), "participant-b");
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");

            room = groupConversation ? CreateGroupRoom(context, out _) : CreateRoomManager(context, out _);
            ConvaiManager manager = CreateTargetingManager(room, events);
            var view = new GameObject("GroupTargetingView");
            _roomManagerHosts.Add(view);
            SetManagerField(manager, "_conversationViewCamera", view.AddComponent<Camera>());
            manager.ConversationTargeting.SwitchDelaySeconds = 0f;
            return manager;
        }

        private ConvaiCharacter CreateTargetingMember(string characterId, string characterName, Vector3 position)
        {
            var host = new GameObject(characterName);
            _roomManagerHosts.Add(host);
            host.transform.position = position;
            var character = host.AddComponent<ConvaiCharacter>();
            SetCharacterField(character, "_characterId", characterId);
            SetCharacterField(character, "_characterName", characterName);
            return character;
        }

        // Edit Mode time does not advance inside a test, so the fifteen-a-second throttle is reopened by hand.
        private static void TickConversationTargetingNow(ConvaiManager manager)
        {
            SetManagerField(manager, "_nextTargetEvaluationTime", 0f);
            typeof(ConvaiManager)
                .GetMethod("TickConversationTargeting", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(manager, null);
        }

        // One interaction-target for Adrian went out. The server's answer moves the route and ends the command's waits.
        // Character ids of the Requested phases, in order. The manager must be built with the context's event hub.
        private static List<string> RecordRequestedTargets(ConvaiManager manager)
        {
            var requested = new List<string>();
            manager.EventsOrNull.OnConversationTargetChanged += e =>
            {
                if (e.Phase == ConversationTargetChangePhase.Requested) requested.Add(e.CharacterId);
            };
            return requested;
        }

        private static void AssertTargetMovedToAdrian(RtviTestContext context, List<string> requested)
        {
            JObject sent = context.Transport.SentPayloads.Select(JObject.Parse)
                .Single(payload => payload.Value<string>("type") == "interaction-target");
            Assert.AreEqual("membership-b", sent["data"].Value<string>("target_membership_id"));
            Assert.That(requested, Is.EqualTo(new[] { "char-b" }));

            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            context.Gateway.ProcessIncoming(TargetAnswer(sent.Value<string>("id"), "membership-b", session.RouteEpoch + 1));
            Assert.AreEqual("membership-b", session.ActiveMembershipId);
        }
    }
}
