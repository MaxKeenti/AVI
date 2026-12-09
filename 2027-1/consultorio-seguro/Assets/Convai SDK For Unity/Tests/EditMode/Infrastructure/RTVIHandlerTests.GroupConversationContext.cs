using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Shared.Actions;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     The room's side of silent context in a group conversation (contract §2.7, U-5, U-6), in the two-character
    ///     roster room where membership-a is the target: context goes to any member as a broadcast
    ///     character-context-update, its relayed answer completes it by envelope id, and the speaking triggers are
    ///     refused.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void GroupContext_ForAMemberThatIsNotTheTarget_GoesOutBroadcast_Silent_AndKeyed()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            var transport = (IConvaiDynamicContextTransport)room;

            IConvaiOperation<ServerCommandResult> sent = transport.SendDynamicContext(Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("The motor housing is warm.", updateId: "update-1"));
            transport.SendDynamicContext(Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("It is getting warmer.", reaction: ConvaiRespondMode.MustRespond));
            transport.SendDynamicContext(Seat(context, "membership-a"),
                new ConvaiDynamicContextUpdate("Quiet note.", reaction: ConvaiRespondMode.Silent));

            Assert.IsFalse(sent.IsCompleted, "not refused as not the target: it waits for its answer");
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "character-context-update", "character-context-update", "character-context-update" }));
            Assert.That(context.Transport.SentDestinations, Has.All.Null.Or.Empty, "every one is broadcast");
            JObject data = (JObject)JObject.Parse(context.Transport.SentPayloads[0])["data"];
            Assert.That(JToken.DeepEquals(data, new JObject
            {
                ["room_session_id"] = "room-1", ["membership_id"] = "membership-b",
                ["text"] = "The motor housing is warm.", ["mode"] = "append", ["update_id"] = "update-1"
            }), Is.True, data.ToString(Formatting.None));
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                    entry.Message.Contains("silent in group conversation; use SendSceneEventAsync")),
                "a context update that asked for a reply is warned of once per character");
        }

        [Test]
        public void GroupContext_AnswerRelayedByAnotherMember_CompletesTheUpdate_AndNamesItsMember()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            List<ServerCommandResultReceived> answers = Collect<ServerCommandResultReceived>(context);

            IConvaiOperation<ServerCommandResult> sent = ((IConvaiDynamicContextTransport)room).SendDynamicContext(
                Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("The motor housing is warm.", reaction: ConvaiRespondMode.Silent,
                    updateId: "update-1"));
            // membership-a's actor answers for membership-b.
            context.Gateway.ProcessIncoming(ContextAnswer(SentContextIds(context)[0], "participant-a",
                "membership-b", contextRevision: 3));

            Assert.IsTrue(sent.IsCompleted, "the relayed answer completes the update");
            ServerCommandResult result = sent.AsTask().Result;
            Assert.AreEqual(ServerCommandStatus.Succeeded, result.Status);
            Assert.AreEqual("char-b", result.CharacterId);
            Assert.AreEqual("char-b", answers.Single().CharacterId,
                "the public answer names the member sent to, not the relaying actor");
            Assert.AreEqual(1, context.Transport.SentPayloads.Count);
        }

        [Test]
        public void GroupContext_AnswersInReverseOrder_EachCompleteItsOwnUpdate()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            var transport = (IConvaiDynamicContextTransport)room;
            List<ServerCommandResultReceived> answers = Collect<ServerCommandResultReceived>(context);

            IConvaiOperation<ServerCommandResult> first = transport.SendDynamicContext(Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("The motor housing is warm.", updateId: "update-1"));
            IConvaiOperation<ServerCommandResult> second = transport.SendDynamicContext(Seat(context, "membership-a"),
                new ConvaiDynamicContextUpdate("The gate is open.", updateId: "update-2"));
            string[] ids = SentContextIds(context);

            // The newer update is answered first, each answer relayed by the other member's actor.
            context.Gateway.ProcessIncoming(ContextAnswer(ids[1], "participant-b", "membership-a"));

            Assert.IsFalse(first.IsCompleted, "not completed oldest-first by another update's answer");
            // Checked first: .Result on a pending update would block the main thread its answer completes on.
            Assert.IsTrue(second.IsCompleted, "its own answer completes the newer update");
            Assert.AreEqual("char-a", second.AsTask().Result.CharacterId);

            context.Gateway.ProcessIncoming(ContextAnswer(ids[0], "participant-a", "membership-b"));

            Assert.IsTrue(first.IsCompleted, "its own answer completes the older update");
            Assert.AreEqual(ServerCommandStatus.Succeeded, first.AsTask().Result.Status);
            Assert.AreEqual("char-b", first.AsTask().Result.CharacterId);
            Assert.That(answers.Select(r => r.CharacterId), Is.EqualTo(new[] { "char-a", "char-b" }));
        }

        [Test]
        public void GroupContext_RepeatedAnswer_DoesNotCompleteALaterUpdate()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            var transport = (IConvaiDynamicContextTransport)room;

            transport.SendDynamicContext(Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("The motor housing is warm.", updateId: "update-1"));
            string firstId = SentContextIds(context)[0];
            context.Gateway.ProcessIncoming(ContextAnswer(firstId, "participant-a", "membership-b"));
            IConvaiOperation<ServerCommandResult> later = transport.SendDynamicContext(Seat(context, "membership-b"),
                new ConvaiDynamicContextUpdate("It is getting warmer.", updateId: "update-2"));

            // The server answers a re-sent id again.
            context.Gateway.ProcessIncoming(ContextAnswer(firstId, "participant-b", "membership-b"));

            Assert.IsFalse(later.IsCompleted, "the repeat is still the first update's answer");
        }

        [Test]
        public async Task GroupContext_Answer_CommitsTheMembersRuntimeActionChange()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            ConvaiCharacter ryan = CreateRoomCharacter(context, room, "char-b", "Ryan");
            ConfigureActionObjects(ryan, "Cube");
            MultiCharacterRoomSession roster = context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));
            StartGroupConversation(room);
            // The character finds the room's session through the scene's manager.
            using var scene = new ActiveRoomScope(room);

            Assert.IsTrue(ryan.DynamicContext.Apply(new ConvaiDynamicContextUpdate(null, updateId: "update-1",
                actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition> { new() { Name = "Lever" } }
                })));
            Assert.AreEqual("Cube", ryan.ActionConfig.Objects[0].Name, "not before the server applied it");

            // membership-a's actor relays the answer, without the counts.
            context.Gateway.ProcessIncoming(ContextAnswer(SentContextIds(context).Last(), "participant-a",
                "membership-b"));
            // The character's wait for its update's answer resumes on the main thread.
            for (int i = 0; i < 20 && ryan.ActionConfig.Objects[0].Name != "Lever"; i++) await Task.Yield();

            Assert.AreEqual("Lever", ryan.ActionConfig.Objects[0].Name);
            Assert.That(ryan.GetPendingRuntimeActionUpdateDebugInfo(), Is.Empty, "nothing left to time out");
            Assert.IsFalse(context.Logger.Entries.Any(entry => entry.Message.Contains("mutation discarded")));
        }

        [Test]
        public void ContextUpdateAnswer_OutsideAGroupConversation_IsUnchanged()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            List<ServerCommandResultReceived> answers = Collect<ServerCommandResultReceived>(context);

            IConvaiOperation<ServerCommandResult> sent = ((IConvaiDynamicContextTransport)room).SendDynamicContext(
                Seat(context, "membership-a"), new ConvaiDynamicContextUpdate("Quiet note.", updateId: "update-1"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "context-update", ["status"] = "success",
                ["extras"] = new JObject { ["update_id"] = "update-1", ["command_id"] = "not-a-group-id" }
            }, "participant-a"));

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "context-update" }));
            Assert.AreEqual(ServerCommandStatus.Succeeded, sent.AsTask().Result.Status);
            Assert.AreEqual("char-a", sent.AsTask().Result.CharacterId);
            Assert.That(JToken.DeepEquals(answers.Single().RawExtras,
                    new JObject { ["update_id"] = "update-1", ["command_id"] = "not-a-group-id" }), Is.True,
                answers.Single().RawExtras.ToString(Formatting.None));
            Assert.AreEqual("update-1", answers.Single().UpdateId);
            Assert.AreEqual("not-a-group-id", answers.Single().CommandId);
            Assert.AreEqual("char-a", answers.Single().CharacterId);
        }

        [Test]
        public void GroupConversation_RefusesTheSpeakingTriggers_WhichGoOutAgainOnceItEnds()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            IConvaiCharacterAgent target = Seat(context, "membership-a");
            ConvaiNarrativeTriggerRequest trigger = ConvaiNarrativeTriggerRequest.SavedTrigger("open_gate");

            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.SendNarrativeTrigger(target, trigger)));
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.TriggerVisionAsync(new ConvaiVisionTriggerRequest())));
            Assert.IsFalse(room.TrySendText("Hello there.", out string refusal));
            Assert.AreEqual("typed text is not available in a group conversation; use push-to-talk.", refusal);
            Assert.IsFalse(room.TrySendText("Anyone?", out _));

            Assert.IsEmpty(context.Transport.SentPayloads);
            Assert.AreEqual(2, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("is not sent in a group conversation")),
                "one warning for each command kind; typed text returns its refusal to the sender instead");

            EndGroupConversation(room);

            Assert.IsFalse(room.SendNarrativeTrigger(target, trigger).IsCompleted);
            Assert.IsFalse(room.TriggerVisionAsync(new ConvaiVisionTriggerRequest()).IsCompleted);
            Assert.IsTrue(room.TrySendText("Hello there.", out _));
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "trigger-message", "vision-trigger", "user_text_message" }));
            Assert.That(context.Transport.SentDestinations, Has.All.EqualTo(new[] { "character:membership-a" }));
        }

        // A member announced before the session existed kept its context: never tried while the room was still
        // connecting, or held as not the target once it was connected. The session's start sends it.
        [TestCase(SessionState.Connecting)]
        [TestCase(SessionState.Connected)]
        public void GroupContext_KeptByAMemberReadyBeforeTheSession_GoesOutWhenTheSessionStarts(SessionState readyWhile)
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            RoomConnectionRuntimeAdapter states = SetRoomSessionState(room, readyWhile);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            ConvaiCharacter ryan = CreateRoomCharacter(context, room, "char-b", "Ryan");
            MultiCharacterRoomSession roster = context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            ryan.DynamicContext.AddEvent("You operate line 2.", ConvaiRespondMode.Silent);

            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));
            if (readyWhile == SessionState.Connecting)
            {
                states.UpdateSessionState(SessionState.Connected);
                Assert.IsTrue(states.CurrentState == SessionState.Connected);
            }
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            Assert.IsTrue(ryan.IsInConversation);
            Assert.IsEmpty(context.Transport.SentPayloads, "nothing went out before the session");

            StartGroupConversation(room);

            JObject[] updates = context.Transport.SentPayloads.Select(JObject.Parse)
                .Where(payload => payload.Value<string>("type") == "character-context-update").ToArray();
            Assert.AreEqual(1, updates.Length);
            Assert.AreEqual("membership-b", updates[0]["data"].Value<string>("membership_id"));
            Assert.That(updates[0]["data"].Value<string>("text"), Does.Contain("line 2"));
        }

        // The service has one top-level copy of these, or applies them to the target's seat only.
        [Test]
        public void GroupConversation_RefusesTheTargetOnlyRoomCommands_WarningOnceEach()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);

            for (int attempt = 0; attempt < 2; attempt++)
            {
                Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.SetTtsEnabled(false)));
                Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.SetSttMuted(false)));
                Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.ForceUserStoppedSpeaking()));
                Assert.AreEqual(ServerCommandStatus.Refused,
                    StatusOf(room.UpdateRespondModeAsync(ConvaiRespondModeLane.Vision, ConvaiRespondMode.Silent)));
            }

            Assert.IsEmpty(context.Transport.SentPayloads);
            foreach (string command in new[]
                     {
                         "tts-toggle", "stt-toggle", "force-user-stopped-speaking", "respond-mode-update"
                     })
                Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                    entry.Message.StartsWith($"{command} is not sent in a group conversation")), command);
        }

        // A member that is not the target keeps them until it is, which in a group conversation it seldom becomes.
        [Test]
        public void GroupConversation_TemplateKeysAndSceneMetadataForAMemberThatIsNotTheTarget_AreHeld_WithOneWarning()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            var keys = new Dictionary<string, string> { ["player_name"] = "Alex" };

            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.UpdateTemplateKeys(Seat(context, "membership-b"), keys)));
            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.UpdateTemplateKeys(Seat(context, "membership-b"), keys)));
            Assert.AreEqual(ServerCommandStatus.NotTarget,
                StatusOf(room.UpdateSceneMetadata(Seat(context, "membership-b"), new List<RtviSceneMetadata>())));
            room.UpdateTemplateKeys(Seat(context, "membership-a"), keys);

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "update-template-keys" }), "the target gets them");
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("template keys reach only the conversation target")));
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("scene metadata updates reach only the conversation target")));
        }

        // A group connect sends no top-level initial info, which the service would copy to every member. Each member
        // gets its own, once it is ready.
        [Test]
        public void GroupStart_SendsEachMemberItsOwnInitialInfo_OnceItIsReady()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            ConvaiCharacter ryan = CreateRoomCharacter(context, room, "char-b", "Ryan");
            SetCharacterField(elena, "_initialDynamicInfoText", "Elena supervises the shift.");
            SetCharacterField(elena, "_initialDynamicInfoKeepInContext", true);
            SetCharacterField(ryan, "_initialDynamicInfoText", "Ryan secretly closed valve 2.");
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");

            StartGroupConversation(room);

            Assert.That(SentContextTexts(context), Is.EqualTo(new[] { ("membership-a", "Elena supervises the shift.", "append") }),
                "Ryan is not ready yet");

            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));
            context.EventHub.Publish(CharacterReady.Create("char-b", "participant-b"));

            Assert.That(SentContextTexts(context), Is.EqualTo(new[]
            {
                ("membership-a", "Elena supervises the shift.", "append"),
                ("membership-b", "Ryan secretly closed valve 2.", "append")
            }), "each member's own info, sent once");
            string[] types = context.Transport.SentPayloads
                .Select(payload => JObject.Parse(payload).Value<string>("type")).ToArray();
            Assert.That(Array.LastIndexOf(types, "character-context-update"),
                Is.LessThan(Array.IndexOf(types, "client-ready")),
                "all ready members receive their initial context before client-ready starts the conversation");
        }

        // Outside a group conversation the server keeps it as static text, which no replacement drops.
        [Test]
        public void InitialMemberContext_RetriesATemporarySendFailureWithTheSameIdentityBeforeClientReady()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            CreateRoomCharacter(context, room, "char-b", "Ryan");
            SetCharacterField(elena, "_initialDynamicInfoText", "Elena supervises the shift.");
            SetCharacterField(elena, "_initialDynamicInfoKeepInContext", false);
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            context.Transport.SendFailure = new InvalidOperationException("transport unavailable");

            GroupConversationSession group = StartGroupConversation(room);
            Assert.IsFalse(group.IsStarted, "initial context must be sent before this member counts ready");
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "character-context-update" }));
            JObject first = JObject.Parse(context.Transport.SentPayloads[0]);
            context.Transport.SendFailure = null;
            room.RetryGroupContextSeeds(double.MaxValue);
            room.RetryGroupContextSeeds(double.MaxValue);

            Assert.IsTrue(group.IsStarted);
            Assert.That(SentTypes(context), Is.EqualTo(new[]
                { "character-context-update", "character-context-update", "client-ready" }));
            JObject retry = JObject.Parse(context.Transport.SentPayloads[1]);
            Assert.AreEqual(first.Value<string>("id"), retry.Value<string>("id"));
            Assert.AreEqual(first["data"].Value<string>("update_id"), retry["data"].Value<string>("update_id"));
            Assert.AreEqual("membership-a", retry["data"].Value<string>("membership_id"));
        }

        [Test]
        public void GroupContext_KeptInitialInfo_StaysInFrontOfEveryReplacement_UntilAResetRemovesStaticText()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            ConvaiCharacter ryan = CreateRoomCharacter(context, room, "char-b", "Ryan");
            SetCharacterField(elena, "_initialDynamicInfoText", "Elena supervises the shift.");
            SetCharacterField(elena, "_initialDynamicInfoKeepInContext", true);
            SetCharacterField(ryan, "_initialDynamicInfoText", "Ryan is new on the crew.");
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            StartGroupConversation(room);
            ClearSent(context);
            var transport = (IConvaiDynamicContextTransport)room;

            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate("The gate is open.",
                ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent, updateId: "update-1"));
            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate(string.Empty,
                ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent));
            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate("Later.", reaction: ConvaiRespondMode.Silent));
            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate(null, ConvaiContextUpdateMode.Reset,
                ConvaiRespondMode.Silent));
            transport.SendDynamicContext(ryan, new ConvaiDynamicContextUpdate("The gate is open.",
                ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent));
            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate(null, ConvaiContextUpdateMode.Reset,
                ConvaiRespondMode.Silent, removeStatic: true));
            transport.SendDynamicContext(elena, new ConvaiDynamicContextUpdate("The gate is shut.",
                ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent));

            Assert.That(SentContextTexts(context), Is.EqualTo(new[]
            {
                ("membership-a", "Elena supervises the shift.\nThe gate is open.", "replace"),
                ("membership-a", "Elena supervises the shift.", "replace"),
                ("membership-a", "Later.", "append"),
                ("membership-a", "Elena supervises the shift.", "replace"),
                ("membership-b", "The gate is open.", "replace"),
                ("membership-a", string.Empty, "reset"),
                ("membership-a", "The gate is shut.", "replace")
            }));
            Assert.AreEqual("update-1",
                JObject.Parse(context.Transport.SentPayloads[0])["data"].Value<string>("update_id"),
                "the update keeps its id, so its answer still completes it");
        }

        // core-service's answer to a character-context-update (_send_group_voice_ack): the envelope id in
        // extras.command_id with ok, the membership_id, update_id (the envelope id), on a refusal code, and when applied
        // context_revision.
        private static ProtocolPacket ContextAnswer(string commandId, string participantId, string membershipId,
            string code = null, int? contextRevision = null)
        {
            var extras = new JObject
            {
                ["command_id"] = commandId, ["ok"] = code == null, ["membership_id"] = membershipId,
                ["update_id"] = commandId
            };
            if (contextRevision != null) extras["context_revision"] = contextRevision.Value;
            var payload = new JObject
            {
                ["event_type"] = "character-context-update", ["status"] = code == null ? "success" : "error",
                ["extras"] = extras
            };
            if (code != null)
            {
                extras["code"] = code;
                payload["message"] = "character-context-update rejected";
            }

            return CreateServerMessagePacket("server-response", payload, participantId);
        }

        // Each character-context-update sent, in order: its member, text and mode.
        private static (string, string, string)[] SentContextTexts(RtviTestContext context) =>
            context.Transport.SentPayloads.Select(JObject.Parse)
                .Where(payload => payload.Value<string>("type") == "character-context-update")
                .Select(payload => (payload["data"].Value<string>("membership_id"), payload["data"].Value<string>("text"),
                    payload["data"].Value<string>("mode")))
                .ToArray();

        // membership-a (char-a, the target) and membership-b (char-b), with the characters already registered.
        private static MultiCharacterRoomSession ConfigureTwoSeats(RtviTestContext context) =>
            context.Registry.Configure(
                new RoomDetails("token", "room-name", "session-1", "wss://room", roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);

        // The envelope ids of the character-context-updates sent, in order.
        private static string[] SentContextIds(RtviTestContext context) =>
            context.Transport.SentPayloads.Select(JObject.Parse)
                .Where(payload => payload.Value<string>("type") == "character-context-update")
                .Select(payload => payload.Value<string>("id")).ToArray();

        // An action config source with one executable action and the given objects.
        private static void ConfigureActionObjects(ConvaiCharacter character, params string[] objectNames)
        {
            ConvaiActionConfigSource source = character.gameObject.AddComponent<ConvaiActionConfigSource>();
            ConvaiUnityEventActionExecutor executor =
                character.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            SetSourceField(source, "_definitions", new List<ConvaiActionDefinition>
            {
                new() { ActionName = "Move To", Executor = executor }
            });
            SetSourceField(source, "_objects",
                objectNames.Select(name => new ConvaiActionObjectDefinition { Name = name }).ToList());
        }

        private static void SetSourceField(ConvaiActionConfigSource source, string fieldName, object value) =>
            typeof(ConvaiActionConfigSource)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(source, value);

        // A ConvaiCharacter whose context goes through the room, as the room manager injects it.
        private ConvaiCharacter CreateRoomCharacter(RtviTestContext context, ConvaiRoomManager room,
            string characterId, string characterName)
        {
            var host = new GameObject(characterName);
            _roomManagerHosts.Add(host);
            var character = host.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(context.EventHub, room,
                new MockRoomAudioService(), context.Registry, context.Logger));
            context.Registry.RegisterCharacter(character);
            return character;
        }
    }
}
