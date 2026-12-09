using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Domain.EventSystem;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Tests.EditMode.Fixtures;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Push-to-talk in a group conversation through the room manager and a real handler, in the two-character roster
    ///     room where membership-a is the target: the order of everything a press and a release send, and what group
    ///     mode turns off (interrupt-bot, leftovers of a cut-off line, cancel-on-speech actions).
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public async Task GroupPress_SendsItsEdgesAroundSttAndTheForceStop_CommittedUnderThePressId()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            RoomPushToTalk ptt = WireGroupPushToTalk(context, room);
            List<CharacterLipSyncStopRequested> lipSyncStops = Collect<CharacterLipSyncStopRequested>(context);

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            string pressId = group.ActivePressId;
            await Until(() => ptt.PttState == PttState.Capturing);
            Assert.That(lipSyncStops.Select(stop => stop.CharacterId), Is.EquivalentTo(new[] { "char-a", "char-b" }),
                "the press silences the non-target too");

            Task<PttCommitResult> release = room.PushToTalk.ReleasePttCaptureAsync();
            await Until(() => SentTypes(context).Contains("force-user-stopped-speaking"));
            context.Gateway.ProcessIncoming(ReleaseCommitted(pressId, "participant-a"));
            Assert.AreEqual(PttCommitStatus.Committed, (await release).Status);

            Assert.That(SentTypes(context), Is.EqualTo(new[]
            {
                "player-speech-start", "stt-toggle", "player-speech-end", "stt-toggle", "force-user-stopped-speaking"
            }));
            JObject[] sent = context.Transport.SentPayloads.Select(JObject.Parse).ToArray();
            Assert.AreEqual(pressId, sent[0]["data"].Value<string>("press_id"));
            Assert.AreEqual("membership-a", sent[0]["data"].Value<string>("input_membership_id"));
            Assert.IsFalse(sent[1]["data"].Value<bool>("muted"));
            Assert.AreEqual(pressId, sent[2]["data"].Value<string>("press_id"));
            Assert.IsTrue(sent[3]["data"].Value<bool>("muted"));
            Assert.AreEqual(pressId, sent[4].Value<string>("id"), "the transcript is matched to the press by its id");
            Assert.That(context.Transport.SentDestinations[0], Is.Null.Or.Empty, "player-speech-start is broadcast");
            Assert.That(context.Transport.SentDestinations[2], Is.Null.Or.Empty, "player-speech-end is broadcast");
            Assert.That(context.Transport.SentDestinations[1], Is.EqualTo(new[] { "character:membership-a" }));
            Assert.AreEqual(PttState.Idle, room.PttState, "the server chooses who answers; nothing waits for the target");

            // Another member answers. The next press is accepted at once and, although the policy interrupts on
            // press, sends no interrupt-bot.
            Assert.IsTrue(room.CurrentResolvedTurnTakingOptions.InterruptBotOnPress);
            context.Gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-b", "response-b"));
            ClearSent(context);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "player-speech-start", "stt-toggle" }));
            Assert.AreNotEqual(pressId, group.ActivePressId);
        }

        // A one-to-one press whose turn the server already ended releases without a force-stop. A group press keeps
        // its own contract: the server swallows speech-to-text finals and resolves the press by its id.
        [Test]
        public async Task GroupPress_WhoseTurnTheServerSeemsToHaveEnded_StillSendsTheForceStopUnderThePressId()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            RoomPushToTalk ptt = WireGroupPushToTalk(context, room);

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            string pressId = group.ActivePressId;
            await Until(() => ptt.PttState == PttState.Capturing);
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-a"));
            Assert.IsNull(context.Handler.PttServerAnswer("participant-a"), "group presses are not tracked");
            ClearSent(context);

            Task<PttCommitResult> release = room.PushToTalk.ReleasePttCaptureAsync();
            await Until(() => SentTypes(context).Contains("force-user-stopped-speaking"));
            context.Gateway.ProcessIncoming(ReleaseCommitted(pressId, "participant-a"));

            Assert.AreEqual(PttCommitStatus.Committed, (await release).Status);
            Assert.That(SentTypes(context), Is.EqualTo(new[]
            {
                "player-speech-end", "stt-toggle", "force-user-stopped-speaking"
            }));
            Assert.AreEqual(pressId, JObject.Parse(context.Transport.SentPayloads[2]).Value<string>("id"));
            Assert.AreEqual(PttState.Idle, room.PttState);
        }

        [Test]
        public void GroupPress_WaitsForAllMembersAndClientReady_BeforeSilencingOrOpeningInput()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession roster = context.Registry.CurrentMultiCharacterSession;
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            context.Registry.SetParticipantId("char-a", "participant-a");
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            WireGroupPushToTalk(context, room);
            List<CharacterLipSyncStopRequested> lipSyncStops = Collect<CharacterLipSyncStopRequested>(context);
            Assert.IsTrue(roster.TryGetRoutedIdentity(Seat(context, "membership-a"), out _),
                "the target already owns a ready route");
            Assert.IsFalse(group.IsStarted, "the second member is still starting");

            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"));

            Assert.That(SentTypes(context), Is.Empty, "neither press edges nor STT unmute may be sent");
            Assert.That(lipSyncStops, Is.Empty);
            Assert.That(group.MutedMembershipIds, Is.Empty);
            Assert.IsNull(group.ActivePressId);
            Assert.AreEqual(PttState.Idle, room.PttState);
            StringAssert.Contains("still starting", room.PushToTalk.PttRefusalReason);

            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.Registry.SetParticipantId("char-b", "participant-b");
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));
            Assert.IsTrue(group.IsStarted);
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "client-ready" }));
            ClearSent(context);

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            Assert.IsEmpty(room.PushToTalk.PttRefusalReason);
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "player-speech-start", "stt-toggle" }));
            Assert.That(lipSyncStops.Select(stop => stop.CharacterId), Is.EquivalentTo(new[] { "char-a", "char-b" }));
            Assert.That(group.MutedMembershipIds, Has.Count.EqualTo(2));
        }

        [Test]
        public void GroupPress_ThatFailsToOpen_EndsThePressWithNoHold_AndTheNextPressSendsNothing()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            WireGroupPushToTalk(context, room);
            context.Transport.SendFailure = new InvalidOperationException("transport down");

            // stt-toggle fails before the press returns, after player-speech-start went out.
            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"));

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "player-speech-start", "stt-toggle", "player-speech-end" }));
            AssertAbortedPress(context, JObject.Parse(context.Transport.SentPayloads[0])["data"].Value<string>("press_id"));
            Assert.IsNull(group.ActivePressId);
            Assert.AreEqual(PttState.Error, room.PttState);

            // The failed coordinator takes no press until a reconnect, so a press must not cut anyone off meanwhile.
            ClearSent(context);
            List<CharacterLipSyncStopRequested> lipSyncStops = Collect<CharacterLipSyncStopRequested>(context);
            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"));
            Assert.That(SentTypes(context), Is.Empty);
            Assert.That(lipSyncStops, Is.Empty);
            Assert.IsNull(group.ActivePressId);
        }

        [Test]
        public async Task GroupPress_ThatFailsAfterItOpened_EndsThePressWithNoHold()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            // The room builds its own coordinator; on failure the controller drops the press and never releases it.
            PrepareGroupPushToTalk(context, room);
            var sends = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => sends.Task;
            string pressAtError = "error never reported";
            string[] sentAtError = null;
            room.PttStateChanged += state =>
            {
                if (state != PttState.Error) return;
                pressAtError = group.ActivePressId;
                sentAtError = SentTypes(context).ToArray();
            };

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            string pressId = group.ActivePressId;
            context.Transport.SendCompletion = null;
            sends.SetException(new InvalidOperationException("transport down"));
            await Until(() => room.PttState == PttState.Error);

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "player-speech-start", "stt-toggle", "player-speech-end" }));
            AssertAbortedPress(context, pressId);
            Assert.IsNull(group.ActivePressId);
            // A listener told of the error must already find the press ended.
            Assert.IsNull(pressAtError);
            Assert.That(sentAtError, Is.EqualTo(new[] { "player-speech-start", "stt-toggle", "player-speech-end" }));
        }

        [Test]
        public void GroupPress_LeftoverActionsAndEmotionsOfAMutedMember_AreDroppedUntilItsNewLine()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            List<CharacterActionReceived> actions = Collect<CharacterActionReceived>(context);
            List<CharacterEmotionChanged> emotions = Collect<CharacterEmotionChanged>(context);

            string pressId = group.BeginPress("membership-a");
            SendLeftovers(context, "participant-a");
            SendLeftovers(context, "participant-b");
            Assert.That(actions, Is.Empty);
            Assert.That(emotions, Is.Empty);

            group.EndPress();
            context.Gateway.ProcessIncoming(PlayerUtteranceEvent(pressId));
            SendLeftovers(context, "participant-b");
            Assert.That(actions, Is.Empty, "addressing does not revive the interrupted member's actions");
            Assert.That(emotions, Is.Empty);
            // The released press opened generation 1; a line of it unmutes only its speaker.
            context.Gateway.ProcessIncoming(RoomEvent(Bare, "conversation-line-started", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 2, ["generation"] = 1, ["line_id"] = "line-1",
                ["membership_id"] = "membership-a", ["reason"] = "addressed"
            }, "participant-b"));
            SendLeftovers(context, "participant-a");
            SendLeftovers(context, "participant-b");

            Assert.That(actions.Select(a => a.CharacterId), Is.EqualTo(new[] { "char-a" }));
            Assert.That(emotions.Select(e => e.CharacterId), Is.EqualTo(new[] { "char-a" }));
            Assert.IsTrue(group.IsSuppressed("char-b"));
        }

        [Test]
        public void GroupPress_DisposedSession_RefusesWithoutOpeningTheMicrophone()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            WireGroupPushToTalk(context, room);
            group.Dispose();
            ClearSent(context);

            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"));
            Assert.That(context.Transport.SentPayloads, Is.Empty);
            Assert.AreEqual(PttState.Idle, room.PttState);
            StringAssert.Contains("ended", room.PushToTalk.PttRefusalReason);
        }

        [Test]
        public async Task GroupPress_TargetChangeDuringThePress_SilencesAndInterruptsNobody()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            RoomPushToTalk ptt = WireGroupPushToTalk(context, room);
            // As after a connect: the room follows the session's target and is in push-to-talk.
            room.UpdateConnectedSessionTurnTakingState(TurnTakingOptions.CreatePushToTalkDefault(),
                room.CurrentResolvedTurnTakingOptions);
            typeof(ConvaiRoomManager)
                .GetMethod("ObserveConversationTargetSession", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(room, new object[] { room.CurrentMultiCharacterSession });
            ConvaiPushToTalkController controller = CreatePttController(room);
            Assert.IsTrue(controller.Press());
            string pressId = group.ActivePressId;
            await Until(() => ptt.PttState == PttState.Capturing);
            List<CharacterLipSyncStopRequested> lipSyncStops = Collect<CharacterLipSyncStopRequested>(context);
            ClearSent(context);

            context.Gateway.ProcessIncoming(TargetAnswer("another-players-command", "membership-b", routeEpoch: 1));

            Assert.AreEqual("membership-b", context.Registry.CurrentMultiCharacterSession.ActiveMembershipId);
            Assert.AreEqual("conversation-target-confirmed", controller.BlockedReason,
                "the room committed its push-to-talk controllers to the new target");
            Assert.That(lipSyncStops, Is.Empty);
            Assert.That(SentTypes(context), Does.Not.Contain("interrupt-bot"));
            Assert.That(SentTypes(context), Has.None.StartsWith("player-speech"));
            Assert.AreEqual(pressId, group.ActivePressId);
            Assert.AreEqual(PttState.Capturing, room.PttState, "the press goes on");
            Assert.AreEqual(pressId, room.PttReleaseId);
            Assert.That(group.MutedMembershipIds, Is.EquivalentTo(new[] { "membership-a", "membership-b" }));
        }

        // core-service delivers stt-toggle and force-user-stopped-speaking only to the seat that owns the microphone
        // route (data_channel_handler.py). A press nobody owns would cut everyone off for a transcript that never comes.
        [TestCase("no target")]
        [TestCase("target changing")]
        [TestCase("another member is the target")]
        public void GroupPress_WhenItsSeatDoesNotOwnTheMicrophoneRoute_IsRefusedBeforeAnythingIsSentOrSilenced(
            string routing)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            WireGroupPushToTalk(context, room);
            MultiCharacterRoomSession session = room.CurrentMultiCharacterSession;
            string pressed = "char-a";
            if (routing == "no target") session.ApplyInteractionTarget(string.Empty, 1);
            else if (routing == "target changing") _ = session.RegisterTargetCommand("move-to-b", default);
            else pressed = "char-b";
            ClearSent(context);
            List<CharacterLipSyncStopRequested> lipSyncStops = Collect<CharacterLipSyncStopRequested>(context);

            Assert.IsFalse(room.PushToTalk.BeginPttCapture(pressed));

            Assert.That(context.Transport.SentPayloads, Is.Empty, "no press edge and no stt-toggle");
            Assert.That(lipSyncStops, Is.Empty, "nobody is cut off");
            Assert.That(group.MutedMembershipIds, Is.Empty);
            Assert.IsNull(group.ActivePressId);
            Assert.AreEqual(PttState.Idle, room.PttState);
            Assert.AreEqual(1, context.Logger.Entries.Count(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("not the conversation target")));
            StringAssert.Contains("not the conversation target", room.PushToTalk.PttRefusalReason,
                "the push-to-talk controller reports the refusal's own reason");
        }

        [Test]
        public void GroupPress_OnceATargetChangeIsConfirmed_GoesToTheNewTargetsSeat()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            WireGroupPushToTalk(context, room);
            _ = room.CurrentMultiCharacterSession.RegisterTargetCommand("move-to-b", default);
            // The still-confirmed target is pressed, so only the pending switch can refuse it.
            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"), "the switch is still pending");

            context.Gateway.ProcessIncoming(TargetAnswer("move-to-b", "membership-b", routeEpoch: 1));
            ClearSent(context);

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-b"));
            Assert.IsEmpty(room.PushToTalk.PttRefusalReason, "an accepted press clears the earlier refusal");
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "player-speech-start", "stt-toggle" }));
            Assert.AreEqual("membership-b",
                JObject.Parse(context.Transport.SentPayloads[0])["data"].Value<string>("input_membership_id"));
            Assert.That(context.Transport.SentDestinations[1], Is.EqualTo(new[] { "character:membership-b" }));
            Assert.IsNotNull(group.ActivePressId);
        }

        [Test]
        public void GroupConversation_InterruptBot_SendsNothing_AndWarnsOnce()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);

            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.InterruptBot()));
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.InterruptBot()));

            Assert.That(context.Transport.SentPayloads, Is.Empty);
            Assert.AreEqual(1, context.Logger.Entries.Count(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("use push-to-talk")));
        }

        // The player is heard only through press edges. A Connected listener can switch before the session starts,
        // while only the connect in progress knows the room is a group conversation.
        [TestCase(true)]
        [TestCase(false)]
        public async Task GroupConversation_RefusesHandsFree_AndStaysOnPushToTalk(bool sessionStarted)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = sessionStarted ? CreateGroupRoom(context, out _) : CreateRoomManager(context, out _);
            if (!sessionStarted)
                ConnectionAdapter(room).ConnectingGroupConversation = new GroupConversationConnectRequest();

            SetRoomSessionState(room, SessionState.Connected);
            TurnTakingOptions pushToTalk = TurnTakingOptions.CreatePushToTalkDefault();
            room.UpdateConnectedSessionTurnTakingState(pushToTalk, TurnTakingOptionsResolver.ResolveFromSource(pushToTalk));
            var controls = new List<string>();
            room.ConversationInputModeSetMicMutedOverrideForTests = muted => controls.Add($"mic:{muted}");
            room.ConversationInputModeSetSttMutedOverrideForTests = muted =>
            {
                controls.Add($"stt:{muted}");
                return true;
            };
            RecordingPttController.Register(room, (_, reason) =>
            {
                controls.Add(reason);
                return true;
            });

            var toHandsFree = room.SetConversationInputModeAsync(ConversationInputMode.HandsFree);

            Assert.IsTrue(toHandsFree.IsCompleted, "refused before any switch starts");
            ConvaiOperationException refusal =
                Assert.ThrowsAsync<ConvaiOperationException>(async () => await toHandsFree.AsTask());
            Assert.AreEqual(SessionErrorCodes.SessionInvalidState, refusal.Code);
            Assert.That(refusal.Message, Does.Contain("Push To Talk"));
            Assert.AreEqual(ConversationInputMode.PushToTalk, room.ActiveConversationInputMode);
            Assert.That(controls, Is.Empty, "the microphone, speech recognition and controllers are left alone");

            await room.SetConversationInputModeAsync(ConversationInputMode.PushToTalk).AsTask();
            Assert.That(controls, Is.Empty);
        }

        [Test]
        public void GroupPlayerUtterance_EndsThePlayersTurn_WithNoUserStoppedSpeaking()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            ConvaiManager manager = CreateTargetingManager(room, context.EventHub);

            string press = group.BeginPress("membership-a");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
            group.EndPress();
            Assert.IsTrue(IsPlayerMidUtterance(manager));

            context.Gateway.ProcessIncoming(PlayerUtteranceEvent(press));

            Assert.IsFalse(IsPlayerMidUtterance(manager), "a missing user-stopped-speaking must not hold target switches");
        }

        // The server chooses who answers, so any member's reply ends the wait, and room events from different relaying
        // actors can come in any order.
        [TestCase(true)]
        [TestCase(false)]
        public void GroupQuestion_AnsweredByAMemberThatIsNotTheTarget_EndsTheWait(bool utteranceBeforeTheFinal)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            var waits = new List<AwaitingReplyChanged>();
            context.EventHub.Subscribe<AwaitingReplyChanged>(waits.Add);

            context.EventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));
            if (utteranceBeforeTheFinal) context.Gateway.ProcessIncoming(PlayerUtteranceEvent("press-1"));
            context.EventHub.Publish(FinalUserTranscriptionReceived.Create("Ryan, what did the alarm say?",
                SpeakerInfo.Empty));
            context.EventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));
            if (!utteranceBeforeTheFinal) context.Gateway.ProcessIncoming(PlayerUtteranceEvent("press-1"));
            Assert.IsTrue(room.IsAwaitingReply, "the question waits for its answer");

            context.Gateway.ProcessIncoming(CreateBotSpeechPacket("bot-started-speaking", "participant-b", "response-b"));

            Assert.IsFalse(room.IsAwaitingReply, "membership-b answered, and it is not the target");
            Assert.That(waits.Select(e => e.CharacterId), Is.All.Null,
                "the server picks who answers, so the hub names no target and every member waits");
            Assert.That(waits.Select(e => e.IsAwaiting), Is.EqualTo(new[] { true, false }));
        }

        // Contract §3.5: with nobody in range, or a transcript that came too late, the server resolves the press to
        // mode none and nobody answers. The press's final transcript can arrive before or after that.
        [TestCase(true)]
        [TestCase(false)]
        public void GroupPress_ResolvedToNobody_LeavesNoWaitForAReply(bool finalBeforeTheResolution)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            string press = group.BeginPress("membership-a");
            context.EventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));
            group.EndPress();
            context.EventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));
            if (finalBeforeTheResolution)
            {
                PublishFinalTranscript(context);
                Assert.IsTrue(room.IsAwaitingReply, "the question waits for its answer");
            }

            context.Gateway.ProcessIncoming(NobodyAnswersEvent(press));
            if (!finalBeforeTheResolution) PublishFinalTranscript(context);

            Assert.IsFalse(room.IsAwaitingReply, "nobody answers, so nothing is waited for");
        }

        // A late resolution of an earlier press says nothing about the newest one, held or released.
        [TestCase(true)]
        [TestCase(false)]
        public void GroupPress_AnEarlierPressResolvedToNobody_LeavesTheNewestPressWaiting(bool newestPressHeld)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            string earlier = group.BeginPress("membership-a");
            group.EndPress();
            group.BeginPress("membership-a");
            context.EventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));

            if (newestPressHeld) context.Gateway.ProcessIncoming(NobodyAnswersEvent(earlier));
            group.EndPress();
            if (!newestPressHeld) context.Gateway.ProcessIncoming(NobodyAnswersEvent(earlier));
            context.EventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));
            PublishFinalTranscript(context);

            Assert.IsTrue(room.IsAwaitingReply, "the newest press still waits for its answer");
        }

        // A group release is committed under its press id, which only the room's own push-to-talk sends.
        [Test]
        public void GroupConversation_ForceUserStoppedSpeakingAsync_FailsWithoutSending_AndWarnsOnce()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);

            IConvaiOperation<PttCommitResult> stop = room.ForceUserStoppedSpeakingAsync("release-1");
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.ForceUserStoppedSpeaking()));

            Assert.IsTrue(stop.IsCompleted, "refused before anything is sent");
            InvalidOperationException refusal =
                Assert.ThrowsAsync<InvalidOperationException>(async () => await stop.AsTask());
            StringAssert.Contains("use ConvaiPushToTalkController", refusal.Message);
            Assert.That(context.Transport.SentPayloads, Is.Empty);
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.StartsWith("force-user-stopped-speaking is not sent in a group conversation")));
        }

        // The SFU can drop every answer to a release. The press settles once the server reports it resolved, instead
        // of holding the next press until the commit times out.
        [Test]
        public async Task GroupPress_WhoseReleaseAnswerIsLost_SettlesOnItsPlayerUtterance()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            RoomPushToTalk ptt = WireGroupPushToTalk(context, room);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"));
            string pressId = group.ActivePressId;
            await Until(() => ptt.PttState == PttState.Capturing);

            Task<PttCommitResult> release = room.PushToTalk.ReleasePttCaptureAsync();
            await Until(() => SentTypes(context).Contains("force-user-stopped-speaking"));
            context.Gateway.ProcessIncoming(PlayerUtteranceEvent(pressId));

            Assert.AreEqual(PttCommitStatus.Committed, (await release).Status);
            Assert.AreEqual(PttState.Idle, room.PttState);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-a"), "the next press is taken at once");
        }

        // The room reports Connected, and its Connected listeners run, before the group session starts.
        [Test]
        public void GroupConversation_BeforeItsSessionStarts_RefusesPressesTriggersTypedTextAndInterrupts()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            MultiCharacterRoomSession roster = context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            PrepareGroupPushToTalk(context, room);
            // Called in Start(), before the room connected: held until Elena can hear it.
            Assert.IsTrue(elena.NarrativeDesign.InvokeTrigger("open_gate"));
            ConnectionAdapter(room).ConnectingGroupConversation = new GroupConversationConnectRequest();

            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            context.EventHub.Publish(CharacterReady.Create("char-a", "participant-a"));
            Assert.IsTrue(elena.IsInConversation);
            Assert.IsFalse(room.TrySendText("Hello there.", out string typedTextRefusal));
            Assert.IsNotNull(ServerCommandResult.UnsentStatus(room.InterruptBot()));
            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-a"));

            Assert.IsNull(room.GroupConversationSession);
            Assert.That(SentTypes(context).Intersect(new[]
                {
                    "trigger-message", "user_text_message", "interrupt-bot", "player-speech-start", "stt-toggle"
                }), Is.Empty, "nothing reaches the target outside floor control");
            StringAssert.Contains("still starting", room.PushToTalk.PttRefusalReason);
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("trigger-message is not sent in a group conversation")),
                "the held trigger is dropped");
            StringAssert.Contains("typed text is not available in a group conversation", typedTextRefusal);
        }

        // The real wiring: a group connect's recorded success starts the session, its members' readiness sends
        // client-ready, and the disconnect's bookkeeping ends the session and gives Cancel On User Speech back.
        [Test]
        public async Task GroupConnect_RecordedSuccessStartsTheSession_AndTheDisconnectEndsIt()
        {
            RtviTestContext context = CreateContext();
            ConvaiActionDispatcher elena = CreateMemberWithDispatcher("char-a", "Elena", cancelOnUserSpeech: true);
            ConvaiActionDispatcher adrian = CreateMemberWithDispatcher("char-b", "Adrian", cancelOnUserSpeech: true);
            context.Registry.RegisterCharacter(elena.GetComponent<ConvaiCharacter>());
            context.Registry.RegisterCharacter(adrian.GetComponent<ConvaiCharacter>());
            MultiCharacterRoomSession roster = context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            PrepareGroupPushToTalk(context, room);
            SetRoomField(room, "_suppressAutomaticMicrophoneStartForValidation", true);
            var sessions = new List<GroupConversationSession>();
            room.GroupConversationSessionChanged += sessions.Add;
            ConnectionAdapter(room).ConnectedGroupConversation = new GroupConversationConnectRequest();

            room.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-name", null, "session-1", "char-a", DateTime.UtcNow, null, null, null));

            GroupConversationSession group = room.GroupConversationSession;
            Assert.IsNotNull(group, "a group connect starts the session");
            Assert.That(sessions, Is.EqualTo(new[] { group }));
            Assert.IsTrue(room.IsGroupConversationRoom);
            Assert.IsFalse(elena.CancelOnUserSpeech);
            Assert.AreSame(group, context.Handler.GroupConversationGate);
            Assert.That(SentTypes(context), Does.Not.Contain("client-ready"), "not before every member is ready");

            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.EventHub.Publish(CharacterReady.Create("char-a", "participant-a"));
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));
            await Until(() => SentTypes(context).Contains("client-ready"));
            Assert.AreEqual(1, SentTypes(context).Count(type => type == "client-ready"));

            room.ConnectionRuntime.CompleteDisconnectionTracking(Convai.Runtime.Networking.Transport.DisconnectReason.ClientInitiated, false, "test");

            Assert.IsNull(room.GroupConversationSession);
            Assert.That(sessions, Is.EqualTo(new[] { group, null }));
            Assert.IsFalse(room.IsGroupConversationRoom);
            Assert.IsTrue(elena.CancelOnUserSpeech, "the session's change is undone");
            Assert.IsTrue(adrian.CancelOnUserSpeech);
            Assert.IsNull(context.Handler.GroupConversationGate);
        }

        [Test]
        public async Task GroupPttCommit_EndsThePlayersTurn_BeforeAnyPlayerUtterance()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);
            ConvaiManager manager = CreateTargetingManager(room, context.EventHub);
            PrepareGroupPushToTalk(context, room);
            string press = group.BeginPress("membership-a");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
            group.EndPress();
            Assert.IsTrue(IsPlayerMidUtterance(manager));
            Task<PttCommitResult> commit = context.Handler.PttCommits.CommitAsync(press, "participant-a", CancellationToken.None);

            context.Gateway.ProcessIncoming(ReleaseCommitted(press, "participant-a"));
            await AsyncTestDeadline.WithinAsync(commit, "The real acknowledgement must settle its press.");

            Assert.IsFalse(IsPlayerMidUtterance(manager), "a missing user-stopped-speaking must not hold target switches");
        }

        [Test]
        public void GroupStart_TurnsOffCancelOnUserSpeech_WarningOncePerCharacter()
        {
            RtviTestContext context = CreateContext();
            ConvaiActionDispatcher elena = CreateMemberWithDispatcher("char-a", "Elena", cancelOnUserSpeech: true);
            ConvaiActionDispatcher adrian = CreateMemberWithDispatcher("char-b", "Adrian", cancelOnUserSpeech: false);
            context.Registry.RegisterCharacter(elena.GetComponent<ConvaiCharacter>());
            context.Registry.RegisterCharacter(adrian.GetComponent<ConvaiCharacter>());
            context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            ConvaiRoomManager room = CreateGroupRoom(context, out GroupConversationSession group);

            Assert.That(group.Members.Select(m => m.Character), Has.Member(elena.GetComponent<ConvaiCharacter>()));
            Assert.IsFalse(elena.CancelOnUserSpeech, "push-to-talk stops speech only; Elena's walk must go on");
            Assert.IsFalse(adrian.CancelOnUserSpeech);
            Assert.AreEqual(1, context.Logger.Entries.Count(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Cancel On User Speech")));
            Assert.That(context.Logger.Entries.Single(entry => entry.Message.Contains("Cancel On User Speech")).Message,
                Does.Contain("Elena"));

            // A later room without the group conversation gets the author's setting back.
            EndGroupConversation(room);
            Assert.IsTrue(elena.CancelOnUserSpeech);
            Assert.IsFalse(adrian.CancelOnUserSpeech);
        }

        // A room manager over the context's handler, as after a group-mode connect.
        private ConvaiRoomManager CreateGroupRoom(RtviTestContext context, out GroupConversationSession group)
        {
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            group = StartGroupConversation(room);
            // Ready members bring client-ready; these tests start after it.
            ClearSent(context);
            return room;
        }

        // What RecordConnectionSuccess does for a group-mode connect. GroupConnect_RecordedSuccessStartsTheSession
        // covers that wiring itself.
        private static GroupConversationSession StartGroupConversation(ConvaiRoomManager room)
        {
            SetActiveGroupConversationRequest(room, new GroupConversationConnectRequest());
            room.StartGroupConversationSession();
            Assert.IsNotNull(room.GroupConversationSession);
            return room.GroupConversationSession;
        }

        // What the disconnect's bookkeeping does: the room stops being a group conversation as its session ends.
        private static void EndGroupConversation(ConvaiRoomManager room)
        {
            SetActiveGroupConversationRequest(room, null);
            room.EndGroupConversationSession();
        }

        private static void SetActiveGroupConversationRequest(ConvaiRoomManager room,
            GroupConversationConnectRequest request) => room.ConnectionRuntime.ActiveGroupConversationRequest = request;

        private static RoomConnectionRuntimeAdapter ConnectionAdapter(ConvaiRoomManager room) => room.ConnectionRuntime;

        // The room's session state as a connect leaves it. The room hears each change, as it does in production.
        private static RoomConnectionRuntimeAdapter SetRoomSessionState(ConvaiRoomManager room, SessionState state)
        {
            room.ConnectionRuntime.UpdateSessionState(SessionState.Connecting);
            Assert.That(room.ConnectionRuntime.CurrentState, Is.EqualTo(SessionState.Connecting));
            if (state == SessionState.Connecting) return room.ConnectionRuntime;
            room.ConnectionRuntime.UpdateSessionState(state);
            Assert.That(room.ConnectionRuntime.CurrentState, Is.EqualTo(state));
            return room.ConnectionRuntime;
        }

        // Correlated push-to-talk in the room, with the seats' participants reachable for stt-toggle.
        private static void PrepareGroupPushToTalk(RtviTestContext context, ConvaiRoomManager room)
        {
            context.Transport.Room = new TestRoomFacade("room",
                new TestRemoteParticipant("participant-a", "character:membership-a"),
                new TestRemoteParticipant("participant-b", "character:membership-b"));
            room.SetCurrentResolvedTurnTakingOptions(
                TurnTakingOptionsResolver.ResolveFromSource(TurnTakingOptions.CreatePushToTalkDefault()));
            SetRoomField(room, "_microphoneSourceFactory", new TestMicrophoneSourceFactory<IMicrophoneSource> { SupportsCaptureDrain = true, Devices = Array.Empty<string>() });
        }

        // The room's correlated push-to-talk with the microphone left out: stt-toggle and the commit go through the
        // handler exactly as the room sends them.
        private static RoomPushToTalk WireGroupPushToTalk(RtviTestContext context, ConvaiRoomManager room)
        {
            PrepareGroupPushToTalk(context, room);
            return room.ComposePushToTalk(new RecordingRoomPttHost(room),
                (ms, ct) => new TaskCompletionSource<bool>().Task);
        }

        // A registered controller driving the same group press as production.
        private ConvaiPushToTalkController CreatePttController(ConvaiRoomManager room)
        {
            var host = new GameObject("PushToTalk");
            _roomManagerHosts.Add(host);
            var controller = host.AddComponent<ConvaiPushToTalkController>();
            controller.InjectForTests(room.GetComponent<ConvaiManager>() ?? CreateTargetingManager(room), new FakeEventHub(),
                () => room.CurrentResolvedTurnTakingOptions);
            controller.SetTargetCharacterIdForTests("char-a");
            return controller;
        }

        private static ConvaiManager CreateTargetingManager(ConvaiRoomManager room, IEventHub events = null)
        {
            ConvaiManager manager = room.gameObject.AddComponent<ConvaiManager>();
            SetManagerField(manager, "_roomManager", room);
            if (events != null)
            {
                // Only the event facade is needed; avoid bootstrapping unrelated scene services in Edit Mode.
                var host = (ConvaiRuntimeHost)FormatterServices.GetUninitializedObject(typeof(ConvaiRuntimeHost));
                typeof(ConvaiRuntimeHost).GetProperty(nameof(ConvaiRuntimeHost.Events))!
                    .GetSetMethod(true)!.Invoke(host, new object[] { new ConvaiEvents(events) });
                SetManagerField(manager, "_host", host);
            }
            typeof(ConvaiManager).GetMethod("SubscribeConversationTargetingEvents",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);
            return manager;
        }

        // The release a failed press sends: same press id, no hold, no dwell.
        private static void AssertAbortedPress(RtviTestContext context, string pressId)
        {
            JObject end = JObject.Parse(context.Transport.SentPayloads.Last());
            Assert.AreEqual("player-speech-end", end.Value<string>("type"));
            Assert.AreEqual(pressId, end["data"].Value<string>("press_id"));
            Assert.AreEqual(0, end["data"].Value<int>("held_ms"));
            Assert.That(end["data"]["gaze_dwell"], Is.Empty);
        }

        private ConvaiActionDispatcher CreateMemberWithDispatcher(string characterId, string characterName,
            bool cancelOnUserSpeech)
        {
            var host = new GameObject(characterName);
            _roomManagerHosts.Add(host);
            var character = host.AddComponent<ConvaiCharacter>();
            SetCharacterField(character, "_characterId", characterId);
            SetCharacterField(character, "_characterName", characterName);
            var dispatcher = host.AddComponent<ConvaiActionDispatcher>();
            dispatcher.CancelOnUserSpeech = cancelOnUserSpeech;
            return dispatcher;
        }

        private static void SendLeftovers(RtviTestContext context, string participantId)
        {
            context.Gateway.ProcessIncoming(CreateDirectActionResponsePacket(
                new JArray(new JObject { ["name"] = "Wave" }), participantId));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("bot-emotion",
                new JObject { ["emotion"] = "joy", ["scale"] = 2 }, participantId));
        }

        // The server's resolution of a press (contract §2.4), relayed by membership-b's actor.
        private static ProtocolPacket PlayerUtteranceEvent(string pressId) =>
            RoomEvent(Bare, "player-utterance", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 1, ["generation"] = 1, ["press_id"] = pressId,
                ["mode"] = "tagged", ["addressed_membership_ids"] = new JArray("membership-b"),
                ["queue"] = new JArray("membership-b"), ["reason"] = "name"
            }, "participant-b");

        // The server resolving a press to nobody (contract §3.5).
        private static ProtocolPacket NobodyAnswersEvent(string pressId) =>
            RoomEvent(Bare, "player-utterance", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = 1, ["generation"] = 1, ["press_id"] = pressId,
                ["mode"] = "none", ["addressed_membership_ids"] = new JArray(), ["queue"] = new JArray(),
                ["reason"] = "nobody-in-range"
            }, "participant-b");

        private static void PublishFinalTranscript(RtviTestContext context) =>
            context.EventHub.Publish(FinalUserTranscriptionReceived.Create("Where is valve 2?", SpeakerInfo.Empty));

        private static void InvokeRoom(ConvaiRoomManager room, string method, params object[] arguments) =>
            typeof(ConvaiRoomManager)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(room, arguments);

        // core-service's answer to a release it committed (handlers/rtvi_client_msg_handler.py).
        private static ProtocolPacket ReleaseCommitted(string releaseId, string participantId) =>
            CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "force-user-stopped-speaking",
                ["status"] = "success",
                ["extras"] = new JObject { ["stop_id"] = releaseId, ["status"] = "committed" }
            }, participantId);

        private static List<string> SentTypes(RtviTestContext context) =>
            context.Transport.SentPayloads.Select(payload => JObject.Parse(payload).Value<string>("type")).ToList();

        private static void ClearSent(RtviTestContext context)
        {
            context.Transport.SentPayloads.Clear();
            context.Transport.SentDestinations.Clear();
        }

        private static bool IsPlayerMidUtterance(ConvaiManager manager) =>
            (bool)typeof(ConvaiManager)
                .GetProperty("IsPlayerMidUtterance", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(manager);

        private static void SetManagerField(ConvaiManager manager, string fieldName, object value) =>
            typeof(ConvaiManager)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(manager, value);

        private static void SetCharacterField(ConvaiCharacter character, string fieldName, object value) =>
            typeof(ConvaiCharacter)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(character, value);
    }
}
