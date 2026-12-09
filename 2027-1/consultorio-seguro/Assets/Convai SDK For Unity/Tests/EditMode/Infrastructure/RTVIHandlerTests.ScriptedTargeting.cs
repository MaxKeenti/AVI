using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Conversation;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public async Task TalkToCompletesAfterCanonicalConfirmationAndReopensInput()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out ConvaiRoomManager room, context.EventHub);
            var requested = new List<string>();
            var confirmed = new List<string>();
            manager.EventsOrNull.OnConversationTargetChanged += e =>
                (e.Phase == ConversationTargetChangePhase.Requested ? requested : confirmed).Add(e.MembershipId);
            ConvaiCharacter target = (ConvaiCharacter)Seat(context, "membership-b");

            Task<InteractionTargetResult> operation = manager.TalkToAsync(target).AsTask();

            Assert.That(operation.IsCompleted, Is.False);
            Assert.That(requested, Is.EqualTo(new[] { "membership-b" }));
            Assert.That(confirmed, Is.Empty);
            Assert.That(room.IsConversationTargetRoutingInFlight, Is.True);
            AnswerScriptedTarget(context, "membership-b", 1);
            await AsyncTestDeadline.WithinAsync(operation, "TalkTo must settle from the acknowledgement.");
            InteractionTargetResult result = await operation;

            Assert.That(result.ActiveMembershipId, Is.EqualTo("membership-b"));
            Assert.That(confirmed, Is.EqualTo(new[] { "membership-b" }));
            Assert.That(room.IsConversationTargetRoutingInFlight, Is.False);
        }

        [Test]
        public async Task ClearReplacesADeferredTalkToAndWaitsForSpeechToEnd()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            SetManagerField(manager, "_playerIsSpeaking", true);
            Task<InteractionTargetResult> replaced = manager.TalkToAsync((ConvaiCharacter)Seat(context, "membership-b")).AsTask();
            Task<InteractionTargetResult> clear = manager.ClearConversationTargetAsync().AsTask();

            await AsyncTestDeadline.ThrowsWithinAsync<InvalidOperationException>(replaced, "The newer clear supersedes the held target request.");
            Assert.That(clear.IsCompleted, Is.False);
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));

            SetManagerField(manager, "_playerIsSpeaking", false);
            FlushScriptedTarget(manager);
            AnswerScriptedTarget(context, null, 1);
            await AsyncTestDeadline.WithinAsync(clear, "A deferred clear must finish after its answer.");
            InteractionTargetResult result = await clear;
            Assert.That(result.ActiveMembershipId, Is.Null.Or.Empty);
        }

        [Test]
        public async Task ADeferredRequestFailsWhenItsMembershipLeavesBeforeSpeechEnds()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            SetManagerField(manager, "_playerIsSpeaking", true);
            Task<InteractionTargetResult> operation = manager.TalkToAsync((ConvaiCharacter)Seat(context, "membership-b")).AsTask();
            context.Registry.CurrentMultiCharacterSession.RemoveMembership("membership-b", 1);

            SetManagerField(manager, "_playerIsSpeaking", false);
            FlushScriptedTarget(manager);

            await AsyncTestDeadline.ThrowsWithinAsync<InvalidOperationException>(operation, "A held request cannot survive its exact membership.");
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));
        }

        [Test]
        public async Task InvalidTalkToReturnsAFailedOperationWithoutSending()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);

            await AsyncTestDeadline.ThrowsWithinAsync<ArgumentNullException>(manager.TalkToAsync(null).AsTask(), "A missing character must be observable by the caller.");
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));
        }

        [Test]
        public void TalkToWithoutAwaitingStillMovesTheTarget()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);

            manager.TalkTo((ConvaiCharacter)Seat(context, "membership-b"));
            AnswerScriptedTarget(context, "membership-b", 1);

            Assert.That(context.Registry.CurrentMultiCharacterSession.ActiveMembershipId, Is.EqualTo("membership-b"));
        }

        [Test]
        public void TalkToWithoutAwaitingReportsAMissingCharacterWithoutThrowing()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);

            Assert.DoesNotThrow(() => manager.TalkTo(null), "A UnityEvent caller has nowhere to catch an exception.");
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));
        }

        [Test]
        public async Task ScriptedSameEpochTargetHoldsUntilTheAutomaticProposalChanges()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            ConvaiCharacter first = (ConvaiCharacter)Seat(context, "membership-a");
            Task<InteractionTargetResult> operation = manager.TalkToAsync(first).AsTask();
            AnswerScriptedTarget(context, "membership-a", 0);
            await AsyncTestDeadline.WithinAsync(operation, "A request for the existing target can succeed without moving its epoch.");
            context.Transport.SentPayloads.Clear();

            TickConversationTargetingNow(manager);
            TickConversationTargetingNow(manager);
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"), "The unchanged automatic proposal must not undo TalkTo.");
            Assert.That(manager.ConversationTargetingStatus, Is.EqualTo(ConversationTargetSwitchVerdict.HeldForScriptedTarget),
                "The game moved the conversation; no other player did.");

            SetScriptedTargetView(manager, Vector3.right);
            TickConversationTargetingNow(manager);
            SetScriptedTargetView(manager, Vector3.forward);
            TickConversationTargetingNow(manager);
            Assert.That(SentTypes(context), Does.Contain("interaction-target"));
            AnswerScriptedTarget(context, "membership-b", 1);
        }

        [TestCase(ConversationTargetingMode.LookAt)]
        [TestCase(ConversationTargetingMode.Manual)]
        public async Task AnExplicitClearStaysUntilTheGameOrAutomaticChoiceChanges(ConversationTargetingMode mode)
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            manager.ConversationTargeting.Mode = mode;
            Task<InteractionTargetResult> clear = manager.ClearConversationTargetAsync().AsTask();
            AnswerScriptedTarget(context, null, 1);
            await AsyncTestDeadline.WithinAsync(clear, "The clear must settle from the authoritative answer.");
            context.Transport.SentPayloads.Clear();

            TickConversationTargetingNow(manager);
            TickConversationTargetingNow(manager);
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));

            SetScriptedTargetView(manager, Vector3.right);
            TickConversationTargetingNow(manager);
            if (mode == ConversationTargetingMode.Manual)
                Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));
            else
            {
                Assert.That(SentTypes(context), Does.Contain("interaction-target"));
                AnswerScriptedTarget(context, "membership-a", 2);
            }
        }

        [TestCase(ConversationTargetingMode.LookAt)]
        [TestCase(ConversationTargetingMode.Manual)]
        public async Task ARefusedTalkToAfterAClearLeavesTheRoomCleared(ConversationTargetingMode mode)
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            manager.ConversationTargeting.Mode = mode;
            // The player looks at nobody, so automatic targeting has nobody of its own to propose.
            SetScriptedTargetView(manager, Vector3.back);
            Task<InteractionTargetResult> clear = manager.ClearConversationTargetAsync().AsTask();
            AnswerScriptedTarget(context, null, 1);
            await AsyncTestDeadline.WithinAsync(clear, "The clear must settle from the authoritative answer.");
            TickConversationTargetingNow(manager);

            Task<InteractionTargetResult> refused = manager.TalkToAsync((ConvaiCharacter)Seat(context, "membership-b")).AsTask();
            AnswerScriptedTarget(context, null, 1, "error");
            await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(refused, "The room refused the request.");
            context.Transport.SentPayloads.Clear();

            TickConversationTargetingNow(manager);
            TickConversationTargetingNow(manager);

            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"),
                "A refused request moved nothing, so the clear still stands.");
        }

        [Test]
        public void ManualModeRecoversAnUnaddressedRoomButLeavesADisabledTargetToTheGame()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            manager.ConversationTargeting.Mode = ConversationTargetingMode.Manual;
            ConvaiCharacter first = (ConvaiCharacter)Seat(context, "membership-a");
            first.enabled = false;

            TickConversationTargetingNow(manager);
            Assert.That(SentTypes(context), Does.Not.Contain("interaction-target"));
            context.Registry.CurrentMultiCharacterSession.RemoveMembership("membership-a", 1);
            TickConversationTargetingNow(manager);

            Assert.That(SentTypes(context), Does.Contain("interaction-target"));
            AnswerScriptedTarget(context, "membership-b", 1);
        }

        [TestCase(ConversationTargetingMode.Manual)]
        [TestCase(ConversationTargetingMode.LookAt)]
        public void FailedInitialTargetDoesNotBlockRecoveryToAnotherReadyMember(ConversationTargetingMode mode)
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out _);
            manager.ConversationTargeting.Mode = mode;
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.MarkFailed(session.InitialCharacter, "character_failed");

            TickConversationTargetingNow(manager);

            Assert.That(SentTypes(context), Does.Contain("interaction-target"));
            AnswerScriptedTarget(context, "membership-b", 1);
        }

        [Test]
        public async Task RemovingABackgroundMemberKeepsTheCurrentPressAndInputOpen()
        {
            RtviTestContext context = CreateContext();
            CreateGroupTargetingScene(context, false, out ConvaiRoomManager room);
            WireGroupPushToTalk(context, room);
            // Push-to-talk has to be the room's active input mode, or the capture-close fan-out is skipped whatever
            // the removal does and the check below could not fail.
            room.UpdateConnectedSessionTurnTakingState(TurnTakingOptions.CreatePushToTalkDefault(),
                room.CurrentResolvedTurnTakingOptions);
            ConvaiPushToTalkController controller = CreatePttController(room);
            Assert.IsTrue(controller.Press());
            bool capturePrepared = false;
            RecordingPttController.Register(room, (_, _) => capturePrepared = true);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            Task<CharacterRosterUpdateResult> remove = room.RemoveCharacterAsync("membership-b").AsTask();
            JObject sent = context.Transport.SentPayloads.Select(JObject.Parse)
                .Single(payload => payload.Value<string>("type") == "character-roster-update");

            Assert.That(room.IsConversationTargetRoutingInFlight, Is.False);
            Assert.That(room.PendingConversationTarget, Is.Null);
            Assert.That(capturePrepared, Is.False);
            Assert.That(controller.IsPressed, Is.True);
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True);
            Assert.That(sent["data"]!.Value<string>("replacement_target_membership_id"), Is.EqualTo("membership-a"));

            session.CompleteRosterCommand(sent.Value<string>("id"), "success", null, null,
                null, null, new[] { "membership-b" }, "membership-a", 0, 1);
            await AsyncTestDeadline.WithinAsync(remove, "The background removal must finish without changing the target.");
            Assert.That(session.ActiveMembershipId, Is.EqualTo("membership-a"));
        }

        [Test]
        public async Task RemovingABackgroundMemberOffersTheTargetAndSurvivesALostAnswer()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.MarkReady(session.UpsertMembership(RosterMembership("membership-c", "char-c")), "participant-c");
            session.ApplyInteractionTarget("membership-c", 1);
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            var clock = new RoutingDelayClock();
            room.CanonicalRoutingDelay = clock.Delay;

            Task<CharacterRosterUpdateResult> remove = room.RemoveCharacterAsync("membership-b").AsTask();
            JObject sent = RosterPackets(context).Single();
            Assert.That(sent["data"]!.Value<string>("replacement_target_membership_id"), Is.EqualTo("membership-c"),
                "The target itself, not the first ready seat, so the route stays put whatever the service's record.");

            // The seat's own leave event arrives; the answer to the edit never does.
            session.RemoveMembership("membership-b", 2);
            clock.AdvanceTo(30);

            await AsyncTestDeadline.WithinAsync(remove, "The leave event proves the removal once its answer is overdue.");
            Assert.That((await remove).ActiveMembershipId, Is.EqualTo("membership-c"));
            Assert.That(context.Registry.CurrentMultiCharacterSession, Is.SameAs(session), "The room is not retired.");
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True);
        }

        [Test]
        public async Task TwoRemovalsAtOnceEachChooseTheirHandoverFromTheRoomTheyFind()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.MarkReady(session.UpsertMembership(RosterMembership("membership-c", "char-c")), "participant-c");
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            var secondSent = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () =>
            {
                if (RosterPackets(context).Length == 2) secondSent.TrySetResult(true);
                return Task.CompletedTask;
            };

            Task<CharacterRosterUpdateResult> removeA = room.RemoveCharacterAsync("membership-a").AsTask();
            Task<CharacterRosterUpdateResult> removeB = room.RemoveCharacterAsync("membership-b").AsTask();
            JObject first = RosterPackets(context).Single();
            Assert.That(first["data"]!.Value<string>("replacement_target_membership_id"), Is.EqualTo("membership-b"));
            session.CompleteRosterCommand(first.Value<string>("id"), "success", null, null,
                null, null, new[] { "membership-a" }, "membership-b", 1, 1);

            await AsyncTestDeadline.WithinAsync(secondSent.Task, "The second removal goes out once the first is answered.");
            JObject second = RosterPackets(context).Last();
            Assert.That(second["data"]!.Value<string>("replacement_target_membership_id"), Is.EqualTo("membership-c"),
                "Chosen after the first removal landed, not before it waited.");
            session.CompleteRosterCommand(second.Value<string>("id"), "success", null, null,
                null, null, new[] { "membership-b" }, "membership-c", 2, 2);

            await AsyncTestDeadline.WithinAsync(Task.WhenAll(removeA, removeB),
                "Neither caller named a replacement, so neither can fail on one.");
            Assert.That(session.ActiveMembershipId, Is.EqualTo("membership-c"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task LostAddAcknowledgementUsesTheObservedMembershipUnlessItFailed(bool failed)
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            var joining = new TestCharacterAgent("char-c", "Third");
            CharacterRosterCommandRegistration add = session.RegisterTrackedRosterCommand(
                "lost-add", joining, null, default);
            CharacterRoomMembership member = session.UpsertMembership(RosterMembership("membership-c", "char-c"));
            if (failed) session.MarkFailed(member, "dispatch_failed");

            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout("lost-add", new TimeoutException("deadline"));

            if (failed)
            {
                Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery));
                await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(add.CanonicalCompletion,
                    "A failed seat does not prove a successful add.");
            }
            else
            {
                Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.ProvenWithoutAnswer));
                await AsyncTestDeadline.WithinAsync(add.CanonicalCompletion, "The lifecycle event proves the add.");
                Assert.That((await add.CanonicalCompletion).Added, Is.EqualTo(new[] { member }));
                Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True);
            }
        }

        private static void FlushScriptedTarget(ConvaiManager manager) =>
            typeof(ConvaiManager).GetMethod("FlushDeferredConversationTarget", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(manager, null);

        private static void SetScriptedTargetView(ConvaiManager manager, Vector3 forward)
        {
            var camera = (Camera)typeof(ConvaiManager).GetField("_conversationViewCamera", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(manager);
            camera.transform.forward = forward;
        }

        private static void AnswerScriptedTarget(RtviTestContext context, string membershipId, int routeEpoch,
            string status = "success")
        {
            JObject sent = context.Transport.SentPayloads.Select(JObject.Parse)
                .Last(payload => payload.Value<string>("type") == "interaction-target");
            context.Gateway.ProcessIncoming(TargetAnswer(sent.Value<string>("id"), membershipId, routeEpoch, status));
        }

        private static JObject[] RosterPackets(RtviTestContext context) => context.Transport.SentPayloads
            .Select(JObject.Parse).Where(packet => packet.Value<string>("type") == "character-roster-update").ToArray();
    }
}
