using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Replays what core-service sends in a room with two characters: every message carries the roster attribution
    ///     of the actor that sent it (transport/services/livekit.py), and every message reaches every client.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task SpeechChoiceReplaysTargetOrReadyChangesDuringFirstSend(bool ready)
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: !ready);
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Transport.SendCompletion = () => delayed.Task;
            Task send = context.Handler.SendDataAsync(new RTVITtsToggle(false),
                destinationIdentities: new[] { "character:membership-a" });

            string membership = ready ? "membership-a" : "membership-b";
            string participant = ready ? "participant-a" : "participant-b";
            if (ready)
                context.Gateway.ProcessIncoming(Attributed("bot-ready", new JObject(), membership, participant));
            else
                context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", membership, 1));
            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(1));

            delayed.SetResult(true);
            await send;

            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(2));
            Assert.That(context.Transport.SentDestinations.Last(), Is.EqualTo(new[] { "character:" + membership }));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Last())["data"]["enabled"].Value<bool>(), Is.False);
            var completed = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), membership, participant));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), membership, participant));
            Assert.That(completed.Count, Is.EqualTo(1), "The reconciled seat completes its text-only reply.");
        }

        [Test]
        public async Task DelayedAutomaticSpeechReplayCannotReplaceANewerExplicitChoice()
        {
            RtviTestContext context = CreateRosterContext();
            context.Handler.SendData(new RTVITtsToggle(false), new[] { "character:membership-a" });
            var replayCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completedSends = 0;
            context.EventHub.Subscribe<OutboundRtviMessageSent>(_ =>
            {
                if (++completedSends == 2) replayCompleted.TrySetResult(true);
            });
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Transport.SendCompletion = () => delayed.Task;
            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));
            context.Transport.SendCompletion = null;
            await context.Handler.SendDataAsync(new RTVITtsToggle(true),
                destinationIdentities: new[] { "character:membership-b" });

            delayed.SetResult(true);
            Assert.That(await Task.WhenAny(replayCompleted.Task, Task.Delay(TimeSpan.FromSeconds(5))),
                Is.SameAs(replayCompleted.Task), "The delayed replay must publish its accepted-send event.");
            await replayCompleted.Task;

            var completed = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b", "participant-b"));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), "membership-b", "participant-b"));
            Assert.That(completed, Is.Empty, "A stale replay completion cannot mark B's spoken reply text-only.");
            context.Gateway.ProcessIncoming(TargetAnswer("next-command", "membership-a", 2));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Last())["data"]["enabled"].Value<bool>(), Is.True,
                "The next target receives the latest explicit choice.");
        }

        [Test]
        public async Task NewerSuccessfulSpeechChoiceWinsOutOfOrderExplicitCompletions()
        {
            RtviTestContext context = CreateRosterContext();
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completions = new Queue<Task>(new[] { first.Task, second.Task });
            context.Transport.SendCompletion = () => completions.Count == 0 ? Task.CompletedTask : completions.Dequeue();
            Task speechOff = context.Handler.SendDataAsync(new RTVITtsToggle(false),
                destinationIdentities: new[] { "character:membership-a" });
            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));
            Task speechOn = context.Handler.SendDataAsync(new RTVITtsToggle(true),
                destinationIdentities: new[] { "character:membership-b" });

            second.SetResult(true);
            await speechOn;
            first.SetResult(true);
            await speechOff;

            Assert.That(context.Transport.SentDestinations.Last(), Is.EqualTo(new[] { "character:membership-b" }));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Last())["data"]["enabled"].Value<bool>(), Is.True);
            context.Gateway.ProcessIncoming(TargetAnswer("next-command", "membership-a", 2));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Last())["data"]["enabled"].Value<bool>(), Is.True,
                "An older explicit completion cannot overwrite the newer successful room choice.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task FailedDelayedSpeechChoicePreservesOnlyThePreviousSuccessfulChoice(bool previousChoice)
        {
            RtviTestContext context = CreateRosterContext();
            if (previousChoice)
                context.Handler.SendData(new RTVITtsToggle(false), new[] { "character:membership-a" });
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completions = new Queue<Task>(new[] { delayed.Task });
            context.Transport.SendCompletion = () => completions.Count == 0 ? Task.CompletedTask : completions.Dequeue();
            Task send = context.Handler.SendDataAsync(new RTVITtsToggle(true),
                destinationIdentities: new[] { "character:membership-a" });
            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));
            delayed.SetException(new InvalidOperationException("transport refused"));

            Exception failure = null;
            try { await send; }
            catch (Exception error) { failure = error; }
            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(previousChoice ? 3 : 1));
            if (previousChoice)
            {
                Assert.That(context.Transport.SentDestinations.Last(), Is.EqualTo(new[] { "character:membership-b" }));
                Assert.That(JObject.Parse(context.Transport.SentPayloads.Last())["data"]["enabled"].Value<bool>(), Is.False);
            }
            context.Gateway.ProcessIncoming(TargetAnswer("next-command", "membership-a", 2));
            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(previousChoice ? 4 : 1),
                "A failed first choice is never saved; a previous successful choice remains available.");
        }

        [Test]
        public async Task DelayedSpeechChoiceDoesNotReplayAfterHandlerDetaches()
        {
            RtviTestContext context = CreateRosterContext();
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Transport.SendCompletion = () => delayed.Task;
            Task send = context.Handler.SendDataAsync(new RTVITtsToggle(false),
                destinationIdentities: new[] { "character:membership-a" });
            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));
            context.Handler.DetachFromTransport();

            delayed.SetResult(true);
            await send;

            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(1),
                "A completed send from a detached handler cannot replay into the replacement connection.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SpeechChoiceFollowsAuthoritativeTarget(bool enabled)
        {
            RtviTestContext context = CreateRosterContext();
            context.Handler.SendData(new RTVITtsToggle(enabled), new[] { "character:membership-a" });
            context.Transport.SentPayloads.Clear();
            context.Transport.SentDestinations.Clear();

            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));

            Assert.That(context.Transport.SentPayloads.Count, Is.EqualTo(1));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Single())["data"]["enabled"].Value<bool>(), Is.EqualTo(enabled));
            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-b" }));
        }

        [Test]
        public void SpeechOffDoesNotCloseAnotherCharactersSpokenReply()
        {
            RtviTestContext context = CreateRosterContext();
            var completed = Collect<CharacterTurnCompleted>(context);
            context.Handler.SendData(new RTVITtsToggle(false), new[] { "character:membership-a" });
            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b", "participant-b"));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), "membership-b", "participant-b"));
            Assert.That(completed, Is.Empty, "Speech remains enabled for B until its own toggle is sent.");
            context.Gateway.ProcessIncoming(Attributed("bot-turn-completed", new JObject(), "membership-b", "participant-b"));
            Assert.That(completed.Count, Is.EqualTo(1));
        }

        [Test]
        public void ReadyRosterCharacterReceivesSavedSpeechChoiceAndCompletesTextReply()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            context.Handler.SendData(new RTVITtsToggle(false), new[] { "character:membership-a" });
            context.Gateway.ProcessIncoming(TargetAnswer("another-client-command", "membership-b", 1));
            context.Transport.SentPayloads.Clear();
            context.Transport.SentDestinations.Clear();
            context.Gateway.ProcessIncoming(Attributed("bot-ready", new JObject(), "membership-b", "participant-b"));
            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-b" }));
            var completed = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b", "participant-b"));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), "membership-b", "participant-b"));
            Assert.That(completed.Count, Is.EqualTo(1));
            Assert.That(completed.Single().CharacterId, Is.EqualTo("char-b"));
        }

        [Test]
        public void RosterText_FromASenderTheTransportHasNotIdentified_ReachesItsCharacter()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(Attributed("bot-llm-text", new JObject { ["text"] = "Hello there." },
                "membership-b", sender: string.Empty));

            Assert.AreEqual("char-b", transcripts.Single().CharacterId);
        }

        [Test]
        public void RosterMessage_BindsItsSenderToTheAttributedCharacter()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b",
                "participant-b"));

            Assert.AreEqual("participant-b", session.FindByMembershipId("membership-b").ParticipantId);
            Assert.IsTrue(context.Registry.TryGetCharacterByParticipantId("participant-b",
                out IConvaiCharacterAgent agent));
            Assert.AreEqual("char-b", agent.CharacterId);
        }

        [Test]
        public void RosterMessage_WithAMalformedAttribution_StillReachesItsSender()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            Assert.DoesNotThrow(() => context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-text",
                "participant-b", new JObject
                {
                    ["text"] = "Hello there.",
                    ["membership_id"] = new JObject { ["id"] = "membership-a" },
                    ["participant_identity"] = new JArray("character:membership-a")
                })));

            Assert.AreEqual("char-b", transcripts.Single().CharacterId,
                "an attribution of the wrong type is no attribution");
        }

        [Test]
        public void MessageFromAPlayer_DoesNotBindThePlayerToTheCharacterItNames()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            context.Transport.Room = new TestRoomFacade("room-sid",
                new TestRemoteParticipant("participant-player", "human:player-2"));

            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b",
                "participant-player"));

            Assert.That(session.FindByMembershipId("membership-b").ParticipantId, Is.Null.Or.Empty);
            Assert.IsFalse(context.Registry.TryGetCharacterByParticipantId("participant-player", out _));
        }

        [Test]
        public void RosterMessage_RebindsARegistryThatLagsBehindTheSession()
        {
            // A room controller bound the session to the transport id; the registry still holds the seat identity.
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.BindParticipant(session.FindByMembershipId("membership-b"), "participant-b");
            context.Registry.SetParticipantId("char-b", "character:membership-b");

            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-b",
                "participant-b"));

            Assert.IsTrue(context.Registry.TryGetParticipantId("char-b", out string registered));
            Assert.AreEqual("participant-b", registered);
        }

        [Test]
        public void RosterText_WithNoSender_FromABoundCharacter_ReachesItUnderItsParticipantId()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(Attributed("bot-llm-text", new JObject { ["text"] = "Hello there." },
                "membership-b", sender: string.Empty));

            Assert.AreEqual("char-b", transcripts.Single().CharacterId);
            Assert.AreEqual("participant-b", transcripts.Single().ParticipantId);
        }

        [Test]
        public void BotReady_WithNoSender_ReadiesTheSeatWithoutBindingItsIdentity()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            List<CharacterReadySignalled> ready = Collect<CharacterReadySignalled>(context);

            context.Gateway.ProcessIncoming(Attributed("bot-ready", BotReadyData("1.0.0"), "membership-b",
                sender: string.Empty));

            CharacterRoomMembership membership = session.FindByMembershipId("membership-b");
            Assert.AreEqual(CharacterRoomStatus.Ready, membership.Status);
            Assert.That(membership.ParticipantId, Is.Null.Or.Empty, "a seat identity is not a participant id");
            Assert.IsFalse(context.Registry.TryGetParticipantId("char-b", out _));
            Assert.AreEqual("char-b", ready.Single().Ready.CharacterId);
            Assert.AreEqual(string.Empty, ready.Single().Ready.ParticipantId);
        }

        [Test]
        public void BindParticipant_TakesTheIdOffTheSeatThatHeldIt()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            session.BindParticipant(session.FindByMembershipId("membership-b"), "participant-a");

            Assert.That(session.FindByMembershipId("membership-a").ParticipantId, Is.Null.Or.Empty);
            Assert.AreSame(session.FindByMembershipId("membership-b"), session.Resolve(null, null, "participant-a"));
        }

        [Test]
        public void RosterCommandAnswer_NamesTheCharacterFromItsAttribution()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            List<ServerCommandResultReceived> results = Collect<ServerCommandResultReceived>(context);

            // The answer's fields sit beside its type; its data holds only the actor's attribution.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "update-template-keys",
                ["status"] = "success",
                ["data"] = new JObject
                {
                    ["membership_id"] = "membership-b",
                    ["participant_identity"] = "character:membership-b"
                }
            }, "participant-b"));

            Assert.AreEqual("char-b", results.Single().CharacterId);
            Assert.AreEqual("participant-b", results.Single().ParticipantId);
        }

        [TestCase("participant-unknown")]
        [TestCase("")]
        public void RosterCommandAnswer_FromAnUnplacedSender_NamesNoCharacter(string sender)
        {
            RtviTestContext context = CreateRosterContext();
            List<ServerCommandResultReceived> results = Collect<ServerCommandResultReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "interrupt-bot",
                ["status"] = "error",
                ["extras"] = new JObject { ["outcome"] = "no_target" }
            }, sender));

            Assert.AreEqual(string.Empty, results.Single().CharacterId,
                "neither the transport id nor the first character is a character this answer came from");
        }

        [TestCase("char-b", "char-b")]
        [TestCase(null, "")]
        public void RosterlessSessionEnding_FromAnUnplacedSender_NamesOnlyTheConnectedCharacter(string connected,
            string expected)
        {
            // Both characters registered, but a connection selection narrowed the room to char-b; with no connected
            // character, the first registered one is no guess for the sender.
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            context.Registry.ConnectedCharacterId = connected;
            List<SessionEndingReceived> endings = Collect<SessionEndingReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("session-ending",
                new JObject { ["reason"] = "idle_timeout" }, string.Empty));

            Assert.AreEqual(expected, endings.Single().CharacterId);
        }

        [Test]
        public void RosterlessText_FromAnUnplacedSender_IsUnattributedWithoutAPlaceholderName()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-text", "participant-unknown",
                new JObject { ["text"] = "Hello there." }));

            Assert.AreEqual(string.Empty, transcripts.Single().CharacterId, "a participant id is not a Character ID");
            Assert.AreEqual(string.Empty, transcripts.Single().CharacterName);
        }

        [TestCase("participant-b")]
        [TestCase("")]
        public void RosterText_FromACharacterThisSceneLacks_IsNotCreditedToTheSceneOnlyCharacter(string sender)
        {
            // Only char-a is in this scene; membership-b's character belongs to another player's scene.
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            session.MarkReady(session.FindByMembershipId("membership-a"), "participant-a");
            context.Registry.SetParticipantId("char-a", "participant-a");
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(Attributed("bot-llm-text", new JObject { ["text"] = "Hello there." },
                "membership-b", sender));

            Assert.That(transcripts.Select(transcript => transcript.CharacterId), Has.None.EqualTo("char-a"));
        }

        [Test]
        public void CharacterStatus_RelayedByAnotherActor_DoesNotBindTheRelayToItsSubject()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            // A coordinator event relayed by membership-a's actor: the event names membership-b and its seat identity,
            // and the relay's own attribution fills only the keys the event lacks, such as is_initial.
            context.Gateway.ProcessIncoming(CreateInboundPacket("character-status", "participant-a", new JObject
            {
                ["status"] = "starting",
                ["membership_id"] = "membership-b",
                ["character_id"] = "char-b",
                ["participant_identity"] = "character:membership-b",
                ["is_initial"] = true,
                ["roster_epoch"] = 1
            }));

            Assert.That(session.FindByMembershipId("membership-b").ParticipantId, Is.Null.Or.Empty);
        }

        [Test]
        public void CharacterStatus_InAServerMessage_RelayedByAnotherActor_DoesNotBindTheRelayToItsSubject()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            // core-service sends a coordinator event as a server-message whose data.data holds the event's fields, and
            // merges the relaying actor's attribution into that same object; the event's own keys win there.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("character-status", new JObject
            {
                ["data"] = new JObject
                {
                    ["status"] = "starting",
                    ["membership_id"] = "membership-b",
                    ["character_id"] = "char-b",
                    ["participant_identity"] = "character:membership-b",
                    ["is_initial"] = true
                }
            }, "participant-a"));

            Assert.That(session.FindByMembershipId("membership-b").ParticipantId, Is.Null.Or.Empty);
        }

        [Test]
        public void CharacterStatusReady_InAServerMessage_ReadiesTheCharacterItNames()
        {
            RtviTestContext context = CreateRosterContext(bindParticipants: false);
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            List<CharacterReadySignalled> ready = Collect<CharacterReadySignalled>(context);

            // The status sits beside the attribution in data.data, as core-service relays it through membership-a.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("character-status", new JObject
            {
                ["data"] = new JObject
                {
                    ["status"] = "ready",
                    ["room_session_id"] = "room-1",
                    ["membership_id"] = "membership-b",
                    ["character_id"] = "char-b",
                    ["character_session_id"] = "character-session-membership-b",
                    ["participant_identity"] = "character:membership-b",
                    ["roster_epoch"] = 1,
                    ["is_initial"] = true
                }
            }, "participant-a"));

            Assert.AreEqual(CharacterRoomStatus.Ready, session.FindByMembershipId("membership-b").Status);
            Assert.AreEqual("char-b", ready.Single().Ready.CharacterId);
            Assert.AreEqual("membership-b", ready.Single().Ready.MembershipId);
        }

        [Test]
        public void CharacterStatus_RelayedByTheInitialCharacter_AddsTheNewCharacterNotInitial()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-c", "Nora"));

            // The starting event names its subject but has no is_initial; the relaying initial actor's attribution
            // supplies true.
            context.Gateway.ProcessIncoming(CreateInboundPacket("character-status", "participant-a", new JObject
            {
                ["status"] = "starting",
                ["membership_id"] = "membership-c",
                ["character_id"] = "char-c",
                ["participant_identity"] = "character:membership-c",
                ["is_initial"] = true,
                ["roster_epoch"] = 2
            }));

            CharacterRoomMembership added = session.FindByMembershipId("membership-c");
            Assert.IsNotNull(added, "the event is about membership-c, not about the character that relayed it");
            Assert.IsFalse(added.IsInitial);
            Assert.AreSame(session.FindByMembershipId("membership-a"), session.InitialCharacter);
        }

        [Test]
        public void CharacterStatusFailed_RelayedForANewCharacter_DoesNotFailTheRelay()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            context.Gateway.ProcessIncoming(CreateInboundPacket("character-status", "participant-a", new JObject
            {
                ["status"] = "dispatch_failed",
                ["membership_id"] = "membership-c",
                ["character_id"] = "char-c",
                ["participant_identity"] = "character:membership-c",
                ["failure_code"] = "dispatch_timeout",
                ["roster_epoch"] = 2
            }));

            Assert.AreNotEqual(CharacterRoomStatus.Failed, session.FindByMembershipId("membership-a").Status);
        }

        [Test]
        public void TargetChangedByAnotherPlayer_MovesThisClientsRoute()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            var moves = new List<string>();
            session.InteractionTargetChanged += (_, current) => moves.Add(current?.MembershipId);

            context.Gateway.ProcessIncoming(TargetAnswer("another-players-command", "membership-b", routeEpoch: 1));

            Assert.AreEqual("membership-b", session.ActiveMembershipId);
            Assert.AreEqual(1, session.RouteEpoch);
            Assert.That(moves, Is.EqualTo(new[] { "membership-b" }));
        }

        [Test]
        public void StaleTargetAnswerForAnotherPlayer_LeavesTheRoute()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            context.Gateway.ProcessIncoming(TargetAnswer("newer", "membership-b", routeEpoch: 2));

            context.Gateway.ProcessIncoming(TargetAnswer("older", "membership-a", routeEpoch: 1));

            Assert.AreEqual("membership-b", session.ActiveMembershipId);
            Assert.AreEqual(2, session.RouteEpoch);
        }

        [Test]
        public void TargetChangedByAnotherPlayer_SendsNothing()
        {
            RtviTestContext context = CreateRosterContext();

            context.Gateway.ProcessIncoming(TargetAnswer("another-players-command", "membership-b", routeEpoch: 1));

            Assert.That(context.Transport.SentPayloads, Is.Empty,
                "following the room's target is not a request of this client's");
        }

        [Test]
        public void TargetRefusedForAnotherPlayer_LeavesTheRoute()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            context.Gateway.ProcessIncoming(TargetAnswer("another-players-command", "membership-b", routeEpoch: 1,
                status: "error"));

            Assert.AreEqual("membership-a", session.ActiveMembershipId);
            Assert.AreEqual(0, session.RouteEpoch);
        }

        [Test]
        public async Task TargetChangedByAnotherPlayer_SupersedesThisClientsOlderCommandImmediately()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            Task<InteractionTargetResult> mine =
                session.RegisterTrackedTargetCommand("this-clients-command", default).CanonicalCompletion;

            context.Gateway.ProcessIncoming(TargetAnswer("another-players-command", "membership-b", routeEpoch: 1));

            Assert.AreEqual("membership-b", session.ActiveMembershipId);
            Assert.IsTrue(session.IsRouteSetByAnotherPlayer);
            Assert.IsTrue(mine.IsCompleted);
            Assert.AreEqual(0, session.PendingTargetCommandCount);
            await Convai.Tests.EditMode.Fixtures.AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(
                mine, "A newer route settles pending commands without a timeout or probe.");

            context.Gateway.ProcessIncoming(TargetAnswer("this-clients-command", "membership-a", routeEpoch: 0));
            Assert.AreEqual("membership-b", session.ActiveMembershipId);
            Assert.IsTrue(session.IsRouteSetByAnotherPlayer);
        }

        [Test]
        public void TargetRemovedByAnotherPlayer_MovesThisClientsRouteWhereTheirAnswerSays()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            context.Handler.SendData(new RTVITtsToggle(false), new[] { "character:membership-a" });
            context.Transport.SentPayloads.Clear();
            context.Transport.SentDestinations.Clear();

            // Another player removed membership-a, the conversation target; the coordinator moved it to membership-b.
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "character-roster-update",
                ["status"] = "success",
                ["extras"] = new JObject
                {
                    ["command_id"] = "another-players-command",
                    ["removed_membership_ids"] = new JArray("membership-a"),
                    ["active_membership_id"] = "membership-b",
                    ["route_epoch"] = 1,
                    ["roster_epoch"] = 2
                }
            }, "participant-a"));

            Assert.AreEqual("membership-b", session.ActiveMembershipId);
            Assert.AreEqual(1, session.RouteEpoch);
            Assert.IsTrue(session.IsRouteSetByAnotherPlayer);
            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-b" }));
            Assert.That(JObject.Parse(context.Transport.SentPayloads.Single())["data"]["enabled"].Value<bool>(), Is.False);
        }

        [Test]
        public void SendData_WithDestinations_AddressesOnlyThem()
        {
            RtviTestContext context = CreateContext();

            Assert.IsTrue(context.Handler.SendData(new RTVIResetIdleTimer(), new[] { "character:membership-b" }));

            Assert.That(context.Transport.SentDestinations.Single(), Is.EqualTo(new[] { "character:membership-b" }));
        }

        [Test]
        public void RoomCommand_WithoutARoster_IsBroadcast()
        {
            Assert.IsTrue(ConvaiRoomManager.TryRouteCommand(null, null, out string[] destinations));
            Assert.IsNull(destinations);
        }

        [Test]
        public void RoomCommand_InARosterRoom_GoesToTheTargetsSeatOnly()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            IConvaiCharacterAgent characterA = session.FindByMembershipId("membership-a").Character;
            IConvaiCharacterAgent characterB = session.FindByMembershipId("membership-b").Character;

            Assert.IsTrue(ConvaiRoomManager.TryRouteCommand(session, null, out string[] toTarget));
            Assert.That(toTarget, Is.EqualTo(new[] { "character:membership-a" }));
            Assert.IsTrue(ConvaiRoomManager.TryRouteCommand(session, characterA, out string[] toA));
            Assert.That(toA, Is.EqualTo(new[] { "character:membership-a" }));
            Assert.IsFalse(ConvaiRoomManager.TryRouteCommand(session, characterB, out _),
                "a closed seat drops a command without answering");
        }

        [Test]
        public void RoomCommand_WhileTheTargetIsChanging_HasNowhereToGo()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            _ = session.RegisterTargetCommand("move-to-b", default);

            Assert.IsFalse(ConvaiRoomManager.TryRouteCommand(session, null, out _),
                "the server drops commands while it moves the target");
        }

        [Test]
        public void RoomCommand_WithNoTarget_HasNowhereToGo()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.ApplyInteractionTarget(string.Empty, 1);

            Assert.IsFalse(ConvaiRoomManager.TryRouteCommand(session, null, out _));
        }

        [Test]
        public void CommandAnswer_CompletesTheTrackedCommand()
        {
            RtviTestContext context = CreateRosterContext();
            Task<ServerCommandResult> tracked = context.Handler.TrackCommand(
                "update-template-keys", "participant-a", "char-a", null, null);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "update-template-keys",
                ["status"] = "success"
            }, "participant-a"));

            Assert.IsTrue(tracked.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Succeeded, tracked.Result.Status);
            Assert.AreEqual("char-a", tracked.Result.CharacterId);
        }

        [Test]
        public void Disconnect_ReportsTrackedCommandsUnanswered()
        {
            RtviTestContext context = CreateRosterContext();
            Task<ServerCommandResult> tracked = context.Handler.TrackCommand(
                "update-template-keys", "participant-a", "char-a", null, null);

            context.Transport.RaiseStateChanged(TransportState.Disconnected);

            Assert.IsTrue(tracked.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Unanswered, tracked.Result.Status);
        }

        [Test]
        public async Task UnansweredCommand_IsSentAgainThroughTheMainThreadScheduler()
        {
            RtviTestContext context = CreateRosterContext();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            context.Handler.CommandAnswerDelay = Tick(ticks);
            int attemptsBefore = context.Scheduler.ScheduleAttempts;
            int resends = 0;
            Task<ServerCommandResult> tracked = context.Handler.TrackCommand(
                "update-template-keys", "participant-a", "char-a", null, () => ++resends > 0);

            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);
            await Until(() => ticks.Count == 1);

            Assert.AreEqual(1, resends);
            Assert.AreEqual(attemptsBefore + 1, context.Scheduler.ScheduleAttempts);
            ticks.Dequeue().SetResult(true);
            Assert.AreEqual(ServerCommandStatus.Unanswered, (await tracked).Status);
        }

        [Test]
        public async Task UnansweredCommand_IsNotSentAgainWhenTheMainThreadCannotRunIt()
        {
            RtviTestContext context = CreateRosterContext();
            var ticks = new Queue<TaskCompletionSource<bool>>();
            context.Handler.CommandAnswerDelay = Tick(ticks);
            context.Scheduler.AcceptsWork = false;
            int resends = 0;
            Task<ServerCommandResult> tracked = context.Handler.TrackCommand(
                "update-template-keys", "participant-a", "char-a", null, () => ++resends > 0);

            await Until(() => ticks.Count == 1);
            ticks.Dequeue().SetResult(true);

            Assert.AreEqual(ServerCommandStatus.Unanswered, (await tracked).Status);
            Assert.AreEqual(0, resends);
            Assert.AreEqual(0, ticks.Count, "nothing went out, so no second answer is awaited");
        }

        [Test]
        public void ConversationTarget_IsTheTargetInARosterRoomAndAnyCharacterWithoutOne()
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;

            Assert.IsTrue(ConvaiRoomManager.IsConversationTarget(session, "char-a"));
            Assert.IsFalse(ConvaiRoomManager.IsConversationTarget(session, "char-b"));
            Assert.IsTrue(ConvaiRoomManager.IsConversationTarget(null, "char-b"));
        }

        [TestCase("")]
        [TestCase("membership-gone")]
        public void ConversationTarget_InARosterRoomWithNoTargetOrASeatThisClientLacks_IsNoCharacter(
            string activeMembershipId)
        {
            RtviTestContext context = CreateRosterContext();
            MultiCharacterRoomSession session = context.Registry.CurrentMultiCharacterSession;
            session.ApplyInteractionTarget(activeMembershipId, 1);

            Assert.IsFalse(ConvaiRoomManager.IsConversationTarget(session, "char-a"));
            Assert.IsFalse(ConvaiRoomManager.IsConversationTarget(session, "char-b"));
        }

        [TestCase("")]
        [TestCase("membership-gone")]
        public void RosterInterrupt_WithNoTargetOrASeatThisClientLacks_ClosesNoReply(string activeMembershipId)
        {
            RtviTestContext context = CreateRosterContext();
            context.Registry.CurrentMultiCharacterSession.ApplyInteractionTarget(activeMembershipId, 1);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            string[] participants = { "participant-a", "participant-b" };
            foreach (string participant in participants)
            {
                context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", participant));
                context.Gateway.ProcessIncoming(Speaking(true, participantId: participant));
            }

            context.Handler.SendData(new RTVIInterruptBot());
            foreach (string participant in participants)
                context.Gateway.ProcessIncoming(Speaking(false, participantId: participant));

            Assert.That(completions, Is.Empty, "the server stops no one, so every reply carries on after its pause");
        }

        // A tool-calling reply of the conversation target. Its tool-call messages carry the roster attribution in
        // data and its completion one level down, in data.data; the speech events come from the transport's sender
        // only. All of them are one reply of the target, which the server completes once, after its last round.
        [Test]
        public void RosterToolReply_ToolMessagesAndCompletionsLandOnOneReply()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterToolCallChanged> toolCalls = Collect<CharacterToolCallChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-a", ""));
            context.Gateway.ProcessIncoming(Attributed("llm-function-call-started", new JObject(), "membership-a", ""));
            context.Gateway.ProcessIncoming(Attributed("llm-function-call-in-progress",
                new JObject { ["tool_call_id"] = "call-1" }, "membership-a", ""));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), "membership-a", ""));
            context.Gateway.ProcessIncoming(Speaking(true, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(Speaking(false, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(AttributedServerMessage("mcp-tool-heartbeat",
                new JObject { ["tool_call_id"] = "call-1", ["elapsed_ms"] = 5000 }, "membership-a"));
            context.Gateway.ProcessIncoming(Attributed("llm-function-call-stopped",
                new JObject { ["tool_call_id"] = "call-1", ["cancelled"] = false }, "membership-a", ""));
            Assert.That(completions, Is.Empty, "the model's next round follows the tool call");

            context.Gateway.ProcessIncoming(Attributed("bot-llm-started", new JObject(), "membership-a", ""));
            context.Gateway.ProcessIncoming(Attributed("bot-llm-stopped", new JObject(), "membership-a", ""));
            context.Gateway.ProcessIncoming(Speaking(true, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(Speaking(false, participantId: "participant-a"));
            context.Gateway.ProcessIncoming(AttributedServerMessage("bot-turn-completed",
                new JObject { ["data"] = new JObject { ["was_interrupted"] = false } }, "membership-a"));

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual("char-a", completion.CharacterId);
            Assert.AreEqual("participant-a", completion.ParticipantId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsFalse(completion.IsSynthesized);
            Assert.That(toolCalls.Select(e => e.Stage), Is.EqualTo(new[]
            {
                CharacterToolCallStage.Started, CharacterToolCallStage.InProgress, CharacterToolCallStage.Heartbeat,
                CharacterToolCallStage.Stopped
            }));
            Assert.That(toolCalls.Select(e => e.CharacterId), Is.All.EqualTo("char-a"));
            Assert.That(toolCalls.Select(e => e.TurnId), Is.All.EqualTo(completion.TurnId));
        }

        [Test]
        public void UserTranscription_FromAnotherPlayer_IsTheirsNotTheLocalPlayers()
        {
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the gate.", final: true, userId: "PA_other"));

            RemotePlayerTranscriptReceived received = remote.Single();
            Assert.AreEqual("PA_other", received.ParticipantId);
            Assert.AreEqual("Open the gate.", received.Text);
            Assert.AreEqual(TranscriptionPhase.AsrFinal, received.Phase);
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
        }

        [Test]
        public void UserTranscription_InterimFromAnotherPlayer_IsTheirs()
        {
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the", final: false, userId: "PA_other"));

            Assert.AreEqual(TranscriptionPhase.Interim, remote.Single().Phase);
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
        }

        [Test]
        public void UserTranscription_FromAnIdThisClientDoesNotKnow_StaysTheLocalPlayers()
        {
            // After a reconnect the server can name this player's new id before this client has caught up with it.
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the gate.", final: true, userId: "PA_new"));

            Assert.That(remote, Is.Empty);
            Assert.That(context.PlayerSession.Transcriptions, Is.Not.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        public void UserTranscription_WithoutAUserId_StaysTheLocalPlayers(string userId)
        {
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the gate.", final: true, userId: userId));

            Assert.That(remote, Is.Empty);
            Assert.That(context.PlayerSession.Transcriptions, Is.Not.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        public void UserTranscription_BeforeThisClientKnowsItsOwnId_IsAnotherPlayersOnlyForAParticipantItKnows(
            string localSid)
        {
            RtviTestContext context = CreatePlayersContext(localSid);
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the gate.", final: true, userId: "PA_local"));

            Assert.That(remote, Is.Empty);
            Assert.That(context.PlayerSession.Transcriptions, Is.Not.Empty);

            context.Gateway.ProcessIncoming(UserTranscription("Close it.", final: true, userId: "PA_other"));

            Assert.AreEqual("PA_other", remote.Single().ParticipantId);
        }

        [Test]
        public void AnotherPlayersTranscript_NeverReachesTheLogs()
        {
            const string interim = "<remote-interim-placeholder>";
            const string asrFinal = "<remote-asr-final-placeholder>";
            const string processed = "<remote-processed-placeholder>";
            const string speakerName = "<remote-speaker-name>";
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription(interim, final: false, userId: "PA_other"));
            context.Gateway.ProcessIncoming(UserTranscription(asrFinal, final: true, userId: "PA_other"));
            context.Gateway.ProcessIncoming(CreateServerMessagePacket("final-user-transcription", new JObject
            {
                ["text"] = processed,
                ["speaker_id"] = "speaker-7",
                ["speaker_name"] = speakerName,
                ["participant_id"] = "PA_other"
            }, "participant-1"));

            Assert.AreEqual(3, remote.Count);
            Assert.That(context.Logger.Entries.Any(entry => entry.Message.Contains("Another player's transcription")),
                Is.True, "the transcript is logged by phase and length");
            string[] privateTexts = { interim, asrFinal, processed, speakerName };
            foreach (Convai.Domain.Logging.LogEntry log in context.Logger.Entries)
                Assert.That(privateTexts.Any(text => log.Message.Contains(text)), Is.False,
                    "Another player's transcript must never reach diagnostics.");
        }

        [Test]
        public void UserTranscription_FromThisPlayer_StaysTheLocalPlayers()
        {
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);

            context.Gateway.ProcessIncoming(UserTranscription("Open the gate.", final: true, userId: "PA_local"));

            Assert.That(remote, Is.Empty);
            Assert.That(context.PlayerSession.Transcriptions, Is.Not.Empty);
        }

        [Test]
        public void ProcessedFinal_FromAnotherPlayer_CarriesTheirSpeakerAndSkipsTheLocalPlayer()
        {
            RtviTestContext context = CreatePlayersContext();
            List<RemotePlayerTranscriptReceived> remote = Collect<RemotePlayerTranscriptReceived>(context);
            List<FinalUserTranscriptionReceived> localFinals = Collect<FinalUserTranscriptionReceived>(context);

            context.Gateway.ProcessIncoming(CreateServerMessagePacket("final-user-transcription", new JObject
            {
                ["text"] = "Open the gate.",
                ["speaker_id"] = "speaker-7",
                ["speaker_name"] = "Ana",
                ["participant_id"] = "PA_other"
            }, "participant-1"));

            RemotePlayerTranscriptReceived received = remote.Single();
            Assert.AreEqual("speaker-7", received.SpeakerId);
            Assert.AreEqual("Ana", received.SpeakerName);
            Assert.AreEqual(TranscriptionPhase.ProcessedFinal, received.Phase);
            Assert.That(localFinals, Is.Empty);
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
        }

        // A clock for the answer timeout that elapses only when the test says so.
        private static Func<int, CancellationToken, Task> Tick(Queue<TaskCompletionSource<bool>> ticks) =>
            (milliseconds, cancellationToken) =>
            {
                var tick = new TaskCompletionSource<bool>();
                ticks.Enqueue(tick);
                return tick.Task;
            };

        private static async Task Until(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Yield();
            Assert.That(condition(), Is.True);
        }

        // The coordinator's broadcast answer to an interaction-target command (actors/room_session_coordinator.py).
        private static ProtocolPacket TargetAnswer(string commandId, string activeMembershipId, int routeEpoch,
            string status = "success") =>
            CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "interaction-target",
                ["status"] = status,
                ["extras"] = new JObject
                {
                    ["command_id"] = commandId,
                    ["active_membership_id"] = activeMembershipId,
                    ["previous_membership_id"] = "membership-a",
                    ["route_epoch"] = routeEpoch,
                    ["changed"] = true
                }
            }, "participant-a");

        // Two characters in a roster room; membership-a is the conversation target. With bindParticipants both seats
        // are ready on known participant ids.
        private static RtviTestContext CreateRosterContext(bool bindParticipants = true, ManualDelay delay = null)
        {
            RtviTestContext context = CreateContext(
                delay: delay == null ? null : (Func<int, CancellationToken, Task>)delay.Delay);
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-a", "Camila"));
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Marcus"));
            MultiCharacterRoomSession session = context.Registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    activeMembershipId: "membership-a",
                    characters: new List<RoomCharacterDetails>
                    {
                        RosterMembership("membership-a", "char-a"),
                        RosterMembership("membership-b", "char-b")
                    }),
                context.Registry.Characters);
            if (!bindParticipants) return context;

            session.MarkReady(session.FindByMembershipId("membership-a"), "participant-a");
            session.MarkReady(session.FindByMembershipId("membership-b"), "participant-b");
            context.Registry.SetParticipantId("char-a", "participant-a");
            context.Registry.SetParticipantId("char-b", "participant-b");
            return context;
        }

        // A roster actor's message: core-service merges the actor's attribution into data.
        private static ProtocolPacket Attributed(string type, JObject data, string membershipId, string sender)
        {
            data["membership_id"] = membershipId;
            data["participant_identity"] = "character:" + membershipId;
            return CreateInboundPacket(type, sender, data);
        }

        // A roster actor's server-message, sent before the transport identified the actor: core-service merges the
        // attribution into data.data, beside the fields an event keeps there.
        private static ProtocolPacket AttributedServerMessage(string innerType, JObject payload, string membershipId)
        {
            JObject data = payload["data"] as JObject ?? new JObject();
            data["membership_id"] = membershipId;
            data["participant_identity"] = "character:" + membershipId;
            payload["data"] = data;
            return CreateServerMessagePacket(innerType, payload, string.Empty);
        }

        // A client whose own transport participant is localSid (none when null), in a room with another player,
        // PA_other.
        private static RtviTestContext CreatePlayersContext(string localSid = "PA_local")
        {
            RtviTestContext context = CreateSlotContext();
            var otherPlayer = new TestRemoteParticipant("PA_other", "human:speaker-7");
            context.Transport.Room = new TestRoomFacade("room", otherPlayer)
            {
                LocalParticipant = localSid == null ? null : new TestLocalParticipant(localSid)
            };
            return context;
        }

        // core-service's user-transcription: user_id is the speaking player's transport participant
        // (observers/rtvi_observer.py).
        private static ProtocolPacket UserTranscription(string text, bool final, string userId) =>
            CreateInboundPacket("user-transcription", "participant-1", new JObject
            {
                ["text"] = text,
                ["user_id"] = userId,
                ["timestamp"] = "2026-09-25T12:00:00.000Z",
                ["final"] = final
            });
    }
}
