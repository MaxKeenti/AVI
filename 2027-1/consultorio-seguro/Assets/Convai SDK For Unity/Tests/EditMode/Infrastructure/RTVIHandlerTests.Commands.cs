using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>The room manager's senders over a real handler in a roster room where membership-a is the target.</summary>
    public partial class RTVIHandlerTests
    {
        private readonly List<GameObject> _roomManagerHosts = new();

        [TearDown]
        public void DestroyRoomManagers()
        {
            foreach (GameObject host in _roomManagerHosts) Object.DestroyImmediate(host);
            _roomManagerHosts.Clear();
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task VisionOperation_RoutesToTargetAndWaitsForItsOwnAcknowledgement(bool trigger)
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            string type = trigger ? "vision-trigger" : "vision-status";
            var operation = trigger
                ? room.TriggerVisionAsync(new ConvaiVisionTriggerRequest("my-vision"))
                : room.RequestVisionStatusAsync("my-vision");
            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-a" }));
            Assert.IsFalse(operation.IsCompleted);
            context.Gateway.ProcessIncoming(CommandAnswer(type, "participant-a",
                new JObject { ["update_id"] = "another-client" }));
            Assert.IsFalse(operation.IsCompleted);
            context.Gateway.ProcessIncoming(CommandAnswer(type, "participant-b",
                new JObject { ["update_id"] = "my-vision" }));
            Assert.IsFalse(operation.IsCompleted);
            context.Gateway.ProcessIncoming(CommandAnswer(type, "participant-a",
                new JObject { ["update_id"] = "my-vision", ["downgraded"] = true,
                    ["downgrade_reason"] = "vision_not_enabled", ["llm_triggered"] = false }));
            await AsyncTestDeadline.WithinAsync(operation.AsTask(), "The matching Vision acknowledgement must complete its operation.");
            Assert.AreEqual(ServerCommandStatus.Succeeded, operation.AsTask().Result.Status);
            Assert.IsFalse(operation.AsTask().Result.Extras["llm_triggered"].Value<bool>());
            Assert.AreEqual("vision_not_enabled", operation.AsTask().Result.Extras["downgrade_reason"].Value<string>());
        }

        [Test]
        public void VisionOperation_RegistersBeforeAnImmediateTransportReply()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            context.Transport.SendCompletion = () =>
            {
                context.Gateway.ProcessIncoming(CommandAnswer("vision-status", "participant-a",
                    new JObject { ["update_id"] = "immediate" }));
                return Task.CompletedTask;
            };
            var operation = room.RequestVisionStatusAsync("immediate");
            Assert.IsTrue(operation.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Succeeded, operation.AsTask().Result.Status);
        }

        [Test]
        public void VisionOperation_WhenNotConnectedOrTargetChanging_ReportsWhyWithoutSending()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out TestRoomController controller);
            controller.IsConnectedToRoom = false;
            Assert.AreEqual(ServerCommandStatus.NotConnected, StatusOf(room.RequestVisionStatusAsync()));
            Assert.AreEqual(ServerCommandStatus.NotConnected, StatusOf(room.TriggerVisionAsync(null)));
            controller.IsConnectedToRoom = true;
            _ = context.Registry.CurrentMultiCharacterSession.RegisterTargetCommand("move-to-b", default);
            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.RequestVisionStatusAsync()));
            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.TriggerVisionAsync(null)));
            Assert.IsEmpty(context.Transport.SentPayloads);
        }

        // Core echoes the lane as extras.modality on success; its error answers carry no extras.
        [Test]
        public async Task RespondModeUpdate_CompletesWithTheAnswerForItsLane()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            var vision = room.UpdateRespondModeAsync(ConvaiRespondModeLane.Vision, ConvaiRespondMode.Auto);
            var trigger = room.UpdateRespondModeAsync(ConvaiRespondModeLane.Trigger, ConvaiRespondMode.Silent);

            context.Gateway.ProcessIncoming(CommandAnswer("respond-mode-update", "participant-a",
                new JObject { ["modality"] = "trigger", ["mode"] = "silent" }));
            await AsyncTestDeadline.WithinAsync(trigger.AsTask(), "The trigger lane's answer must complete its update.");
            Assert.IsFalse(vision.IsCompleted, "another lane's answer must not complete the vision update");

            context.Gateway.ProcessIncoming(CommandAnswer("respond-mode-update", "participant-a", new JObject()));
            await AsyncTestDeadline.WithinAsync(vision.AsTask(), "An answer without a lane completes the oldest update.");
            Assert.AreEqual(ServerCommandStatus.Succeeded, vision.AsTask().Result.Status);
        }

        [Test]
        public async Task CharacterCommand_GoesToItsSeatAndCompletesWithItsAnswer()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);

            IConvaiOperation<ServerCommandResult> sent =
                room.SendNarrativeTrigger(Seat(context, "membership-a"), ConvaiNarrativeTriggerRequest.SavedTrigger("open_gate"));

            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-a" }));
            Assert.IsFalse(sent.IsCompleted, "a sent command waits for its answer");

            context.Gateway.ProcessIncoming(CommandAnswer("trigger-message", "participant-a",
                new JObject { ["trigger_name"] = "open_gate" }));

            await AsyncTestDeadline.WithinAsync(sent.AsTask(), "The matching character acknowledgement must complete its operation.");
            Assert.AreEqual(ServerCommandStatus.Succeeded, sent.AsTask().Result.Status);
            Assert.AreEqual("char-a", sent.AsTask().Result.CharacterId);
        }

        [Test]
        public void CharacterCommand_ThatCannotGoOut_CompletesAtOnceWithWhy()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out TestRoomController controller);
            IConvaiCharacterAgent target = Seat(context, "membership-a");
            IConvaiCharacterAgent other = Seat(context, "membership-b");
            ConvaiNarrativeTriggerRequest trigger = ConvaiNarrativeTriggerRequest.SavedTrigger("open_gate");

            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.SendNarrativeTrigger(other, trigger)));
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.UpdateTemplateKeys(target,
                new Dictionary<string, string> { ["Notes"] = new string('x', RTVIHandler.MaxDataMessageBytes) })));
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.SendNarrativeTrigger(target, default)));
            Assert.AreEqual(ServerCommandStatus.Refused, StatusOf(room.UpdateTemplateKeys(target, null)));

            controller.IsConnectedToRoom = false;
            Assert.AreEqual(ServerCommandStatus.NotConnected, StatusOf(room.SendNarrativeTrigger(target, trigger)));
            Assert.AreEqual(ServerCommandStatus.NotConnected, StatusOf(room.SendNarrativeTrigger(other, trigger)),
                "not connected is reported before not the target");

            Assert.IsEmpty(context.Transport.SentPayloads);
        }

        [Test]
        public void SavedTrigger_IsMatchedByItsName_AndAnInlineEventByNothingItSays()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            IConvaiCharacterAgent target = Seat(context, "membership-a");

            // An inline event whose text is a trigger's name, sent first: it must not be taken for that trigger.
            IConvaiOperation<ServerCommandResult> inline =
                room.SendNarrativeTrigger(target, ConvaiNarrativeTriggerRequest.InlineEvent("open_gate"));
            IConvaiOperation<ServerCommandResult> saved =
                room.SendNarrativeTrigger(target, ConvaiNarrativeTriggerRequest.SavedTrigger("open_gate"));

            context.Gateway.ProcessIncoming(CommandAnswer("trigger-message", "participant-a",
                new JObject { ["trigger_name"] = "open_gate" }));

            Assert.IsTrue(saved.IsCompleted);
            Assert.IsFalse(inline.IsCompleted);
        }

        [Test]
        public async Task UnansweredCommands_OnlyThoseSafeToApplyTwiceAreSentAgain_AsTheSameBytes()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            var ticks = new Queue<TaskCompletionSource<bool>>();
            context.Handler.CommandAnswerDelay = Tick(ticks);
            IConvaiCharacterAgent target = Seat(context, "membership-a");
            var dynamicContext = (IConvaiDynamicContextTransport)room;
            var keys = new Dictionary<string, string> { ["PlayerName"] = "Rishav" };

            room.SendNarrativeTrigger(target, ConvaiNarrativeTriggerRequest.SavedTrigger("open_gate"));
            room.UpdateSceneMetadata(target, new List<RtviSceneMetadata>());
            dynamicContext.SendDynamicContext(target, new ConvaiDynamicContextUpdate("Door opened"));
            room.UpdateTemplateKeys(target, keys);
            dynamicContext.SendDynamicContext(target, new ConvaiDynamicContextUpdate("Door opened", updateId: "update-1"));
            string[] firstSends = context.Transport.SentPayloads.ToArray();
            Assert.AreEqual(5, firstSends.Length);

            keys["PlayerName"] = "Changed after sending";
            await Until(() => ticks.Count == 5);
            while (ticks.Count > 0) ticks.Dequeue().SetResult(true);
            await Until(() => context.Transport.SentPayloads.Count == 7);

            CollectionAssert.AreEquivalent(new[] { firstSends[3], firstSends[4] },
                context.Transport.SentPayloads.Skip(5).ToArray());
            Assert.That(context.Transport.SentDestinations.Skip(5), Has.All.EqualTo(new[] { "character:membership-a" }));
        }

        [Test]
        public async Task UnansweredCommand_IsNotSentAgainOnceTheRoomDisconnected()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out TestRoomController controller);
            var ticks = new Queue<TaskCompletionSource<bool>>();
            context.Handler.CommandAnswerDelay = Tick(ticks);

            IConvaiOperation<ServerCommandResult> sent = room.UpdateTemplateKeys(Seat(context, "membership-a"),
                new Dictionary<string, string> { ["PlayerName"] = "Rishav" });
            controller.IsConnectedToRoom = false;
            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);

            Assert.AreEqual(ServerCommandStatus.Unanswered, (await sent.AsTask()).Status);
            Assert.AreEqual(1, context.Transport.SentPayloads.Count);
        }

        [Test]
        public void RoomCommands_GoOnlyToTheTargetsSeat()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);

            Assert.IsNull(ServerCommandResult.UnsentStatus(room.SetTtsEnabled(false)));
            Assert.IsNull(ServerCommandResult.UnsentStatus(room.ResetIdleTimer()));
            Assert.IsNull(ServerCommandResult.UnsentStatus(room.InterruptBot()));
            Assert.IsTrue(room.TrySendText("Hello there.", out _));

            Assert.AreEqual(4, context.Transport.SentDestinations.Count);
            Assert.That(context.Transport.SentDestinations, Has.All.EqualTo(new[] { "character:membership-a" }));
        }

        [Test]
        public void RoomCommands_WhileTheTargetIsChanging_SendNothing_AndAnInterruptLeavesNoTrace()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            // Probes: the collector checks whether it is enabled for every marker, and Commit reads the options first.
            int markers = 0;
            int commits = 0;
            SetRoomField(room, "_clientLatencyMetricsCollector",
                new ClientLatencyMetricsCollector(context.EventHub, () => ++markers < 0));
            using var bargeIn = new BargeInCoordinator(() => null, () =>
            {
                commits++;
                return ResolvedTurnTakingOptions.DefaultHandsFree;
            });
            SetRoomField(room, "_bargeInCoordinator", bargeIn);

            Assert.IsNull(ServerCommandResult.UnsentStatus(room.InterruptBot()));
            Assert.AreEqual(2, markers, "requested and sent");
            Assert.AreEqual(1, commits);
            context.Transport.SentPayloads.Clear();

            _ = context.Registry.CurrentMultiCharacterSession.RegisterTargetCommand("move-to-b", default);

            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.InterruptBot()));
            Assert.AreEqual(ServerCommandStatus.NotTarget, StatusOf(room.SetTtsEnabled(false)));
            Assert.IsFalse(room.TrySendText("Hello there.", out string refusal));
            StringAssert.Contains("target is changing", refusal);
            Assert.IsEmpty(context.Transport.SentPayloads);
            Assert.AreEqual(2, markers, "an interrupt that cannot go out records no marker");
            Assert.AreEqual(1, commits, "and fades nothing");
        }

        private ConvaiRoomManager CreateRoomManager(RtviTestContext context, out TestRoomController controller,
            Convai.Runtime.Configuration.ICredentialProvider credentials = null)
        {
            var host = new GameObject("RoomManager");
            _roomManagerHosts.Add(host);
            var room = host.AddComponent<ConvaiRoomManager>();
            room.InjectDependencies(credentials == null
                ? TestRoomManagerDependencies.Create(context.EventHub, context.Logger, context.Registry)
                : RoomConnectionTestServices.Create(hub: context.EventHub, logger: context.Logger,
                    registry: context.Registry, credentials: credentials, persistence: new Convai.Runtime.Persistence.KeyValueStoreSessionPersistence(new Convai.Runtime.Persistence.PlayerPrefsKeyValueStore())));
            controller = new TestRoomController(context.Handler);
            room.BindConnection(controller);
            return room;
        }

        private static IConvaiCharacterAgent Seat(RtviTestContext context, string membershipId) =>
            context.Registry.CurrentMultiCharacterSession.FindByMembershipId(membershipId).Character;

        private static ServerCommandStatus StatusOf(IConvaiOperation<ServerCommandResult> send)
        {
            Assert.IsTrue(send.IsCompleted, "a command that cannot go out completes at once");
            return send.AsTask().Result.Status;
        }

        private static void SetRoomField(ConvaiRoomManager room, string fieldName, object value) =>
            typeof(ConvaiRoomManager)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(room, value);

        private static Convai.Runtime.Protocol.ProtocolPacket CommandAnswer(string commandType,
            string participantId, JObject extras) =>
            CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = commandType,
                ["status"] = "success",
                ["extras"] = extras
            }, participantId);
    }
}
