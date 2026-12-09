using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     A group connect sends each member its Initial Dynamic Info once it is ready, in the two-seat room where
    ///     membership-a (Elena) is the target: a seed that cannot go out never holds the conversation's start, and the
    ///     context a member keeps before the session starts is no connection problem.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        // LiveKit refuses a data packet over 15,360 bytes, and would refuse it again: one attempt, and the start goes on.
        [Test]
        public void InitialMemberContext_OverTheDataLimit_IsTriedOnce_AndDoesNotHoldTheStart()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateSeededGroupRoom(context, new string('x', RTVIHandler.MaxDataMessageBytes),
                keepInContext: true, out ConvaiCharacter elena);

            GroupConversationSession group = StartGroupConversation(room);
            room.RetryGroupContextSeeds(double.MaxValue);
            room.RetryGroupContextSeeds(double.MaxValue);

            Assert.IsTrue(group.IsStarted, "client-ready does not wait for its timeout");
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "client-ready" }));
            Assert.AreEqual(1, context.Logger.Entries.Count(entry =>
                entry.Message.StartsWith("Refused to send RTVI data over LiveKit's")), "one attempt");
            LogEntry warning = context.Logger.Entries.Single(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("Initial Dynamic Info"));
            StringAssert.Contains("'Elena': Initial Dynamic Info is over the group data limit", warning.Message);
            StringAssert.Contains($"({RTVIHandler.MaxDataMessageBytes} bytes)", warning.Message);
            StringAssert.DoesNotContain("xxx", warning.Message, "the text itself is never logged");

            // The kept text would make every replacement too large as well, so it is no longer put in front.
            ClearSent(context);
            ((IConvaiDynamicContextTransport)room).SendDynamicContext(elena, new ConvaiDynamicContextUpdate(
                "The gate is open.", ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent));
            Assert.That(SentContextTexts(context), Is.EqualTo(new[] { ("membership-a", "The gate is open.", "replace") }));
        }

        [Test]
        public void InitialMemberContext_StillUnsentAfterThreeAttempts_IsGivenUp_AndDoesNotHoldTheStart()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                keepInContext: false, out _);
            context.Transport.SendFailure = new InvalidOperationException("transport unavailable");

            StartGroupConversation(room);
            room.RetryGroupContextSeeds(double.MaxValue);
            Assert.That(SentTypes(context), Has.None.EqualTo("client-ready"), "a lost send is tried again");
            room.RetryGroupContextSeeds(double.MaxValue);
            room.RetryGroupContextSeeds(double.MaxValue);

            Assert.That(SentTypes(context), Is.EqualTo(new[]
            {
                "character-context-update", "character-context-update", "character-context-update", "client-ready"
            }), "after the third attempt the member no longer holds the start");
            Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                entry.Message.Contains("'Elena': Initial Dynamic Info was not sent: the room was not connected")));
        }

        // The transport takes the seed after the member's readiness was reported. The member counts as ready only once
        // the send completes, so client-ready never starts the conversation ahead of the member's context.
        [Test]
        public void InitialMemberContext_SentLater_HoldsTheStartUntilItsSendCompletes() => WithoutSynchronizationContext(() =>
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                keepInContext: false, out _);
            List<TaskCompletionSource<bool>> sends = HoldContextSends(context);

            GroupConversationSession group = StartGroupConversation(room);
            room.RetryGroupContextSeeds(double.MaxValue);

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "character-context-update" }),
                "one attempt, still in flight");
            Assert.IsFalse(group.IsStarted);

            sends.Single().SetResult(true);

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "character-context-update", "client-ready" }));
            Assert.IsTrue(group.IsStarted);
        });

        // LiveKit can fail the send after its first await. The member stays unready and the seed goes out again with
        // the same envelope id, so the server applies it once.
        [Test]
        public void InitialMemberContext_FailingLater_IsSentAgain_AndOnlyThenStartsTheConversation() =>
            WithoutSynchronizationContext(() =>
            {
                RtviTestContext context = CreateContext();
                ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                    keepInContext: false, out _);
                List<TaskCompletionSource<bool>> sends = HoldContextSends(context);
                GroupConversationSession group = StartGroupConversation(room);

                sends[0].SetException(new InvalidOperationException("data channel closed"));
                Assert.That(SentTypes(context), Has.None.EqualTo("client-ready"), "the member is not ready");
                room.RetryGroupContextSeeds(double.MaxValue);
                room.RetryGroupContextSeeds(double.MaxValue);
                Assert.AreEqual(2, sends.Count, "a send still in flight is not repeated");

                sends[1].SetResult(true);

                Assert.That(SentTypes(context), Is.EqualTo(new[]
                {
                    "character-context-update", "character-context-update", "client-ready"
                }));
                Assert.That(SentContextIds(context).Distinct().Count(), Is.EqualTo(1));
                Assert.IsTrue(group.IsStarted);
            });

        [Test]
        public void InitialMemberContext_FailingLaterThreeTimes_IsGivenUp_AndThenNoLongerHoldsTheStart() =>
            WithoutSynchronizationContext(() =>
            {
                RtviTestContext context = CreateContext();
                ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                    keepInContext: false, out _);
                List<TaskCompletionSource<bool>> sends = HoldContextSends(context);
                GroupConversationSession group = StartGroupConversation(room);

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    Assert.IsFalse(group.IsStarted, $"attempt {attempt + 1} still holds the start");
                    sends[attempt].SetException(new InvalidOperationException("data channel closed"));
                    room.RetryGroupContextSeeds(double.MaxValue);
                }

                Assert.AreEqual(3, sends.Count, "three attempts");
                Assert.AreEqual("client-ready", SentTypes(context).Last());
                Assert.IsTrue(group.IsStarted);
                Assert.AreEqual(1, context.Logger.Entries.Count(entry => entry.Level == LogLevel.Warning &&
                    entry.Message.Contains("'Elena': Initial Dynamic Info was not sent")));
            });

        // The room is the session's only readiness feed: a member ready after the start, whose seed goes out at once,
        // is reported once its context is sent, and an event without a membership id is matched by character id.
        [Test]
        public void MemberReadyAfterTheStart_WithInitialInfoSentAtOnce_StartsTheConversation()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            CreateRoomCharacter(context, room, "char-b", "Ryan");
            SetCharacterField(elena, "_initialDynamicInfoText", "Elena supervises the shift.");
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            GroupConversationSession group = StartGroupConversation(room);
            Assert.IsFalse(group.IsStarted, "Elena is still starting");

            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            context.EventHub.Publish(CharacterReady.Create("char-a", "participant-a"));

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "character-context-update", "client-ready" }));
            Assert.IsTrue(group.IsStarted);
        }

        // A reconnect replaces the session and its roster while the old seed is still in flight. That send's late
        // success is not the new member's: only the new session's own seed makes it ready.
        [Test]
        public void InitialMemberContext_SentLaterForAReplacedSession_DoesNotMakeTheNewMemberReady() =>
            WithoutSynchronizationContext(() =>
            {
                RtviTestContext context = CreateContext();
                ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                    keepInContext: false, out _);
                List<TaskCompletionSource<bool>> sends = HoldContextSends(context);
                GroupConversationSession first = StartGroupConversation(room);

                EndGroupConversation(room);
                MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
                roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
                roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
                GroupConversationSession second = StartGroupConversation(room);
                Assert.AreEqual(2, sends.Count, "the new session seeds its member again");

                sends[0].SetResult(true);
                Assert.IsFalse(second.IsStarted, "the old session's send does not make the new member ready");
                Assert.That(SentTypes(context), Has.None.EqualTo("client-ready"));

                sends[1].SetResult(true);
                Assert.IsTrue(second.IsStarted);
                Assert.IsFalse(first.IsStarted);
            });

        // A replacement without text carries no kept initial info, so the seed waiting for its retry still goes out.
        [Test]
        public void InitialMemberContext_WaitingForItsRetry_StillGoesOut_AfterAReplacementWithoutText()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateSeededGroupRoom(context, "Elena supervises the shift.",
                keepInContext: true, out ConvaiCharacter elena);
            context.Transport.SendFailure = new InvalidOperationException("transport unavailable");
            GroupConversationSession group = StartGroupConversation(room);
            context.Transport.SendFailure = null;
            ClearSent(context);

            ((IConvaiDynamicContextTransport)room).SendDynamicContext(elena, new ConvaiDynamicContextUpdate(null,
                ConvaiContextUpdateMode.Replace, ConvaiRespondMode.Silent, actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition> { new() { Name = "Lever" } }
                }));
            room.RetryGroupContextSeeds(double.MaxValue);

            Assert.That(SentContextTexts(context), Is.EqualTo(new[]
            {
                // An action-config-only update omits its mode, so the service treats it as a patch.
                ("membership-a", (string)null, (string)null),
                ("membership-a", "Elena supervises the shift.", "append")
            }));
            Assert.IsTrue(group.IsStarted);
        }

        // The room holds a member's context until the session starts, whose start sends it.
        [Test]
        public void GroupConnect_ContextHeldBeforeTheSessionStarts_IsNotReportedAsAConnectionProblem()
        {
            RtviTestContext context = CreateContext();
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            ConvaiCharacter elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-b", "Ryan"));
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            ConnectionAdapter(room).ConnectingGroupConversation = new GroupConversationConnectRequest();
            elena.DynamicContext.AddEvent("The alarm is ringing.", ConvaiRespondMode.Silent);

            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            context.EventHub.Publish(CharacterReady.Create("char-a", "participant-a"));

            Assert.IsTrue(elena.IsInConversation);
            Assert.That(SentContextTexts(context), Is.Empty);
            Assert.That(context.Logger.Entries.Where(entry => entry.Level == LogLevel.Warning)
                .Select(entry => entry.Message), Has.None.Contains("Connection not ready"));
            Assert.IsTrue(context.Logger.Entries.Any(entry => entry.Level == LogLevel.Debug &&
                entry.Message.Contains("until the group conversation starts")));

            StartGroupConversation(room);

            Assert.That(SentContextTexts(context).Single().Item2, Does.Contain("The alarm is ringing."));
        }

        // Elena (char-a) with the given Initial Dynamic Info and Ryan (char-b) with none, both ready, in a connected
        // room the session has not started in yet.
        private ConvaiRoomManager CreateSeededGroupRoom(RtviTestContext context, string initialInfo, bool keepInContext,
            out ConvaiCharacter elena)
        {
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            SetRoomSessionState(room, SessionState.Connected);
            elena = CreateRoomCharacter(context, room, "char-a", "Elena");
            CreateRoomCharacter(context, room, "char-b", "Ryan");
            SetCharacterField(elena, "_initialDynamicInfoText", initialInfo);
            SetCharacterField(elena, "_initialDynamicInfoKeepInContext", keepInContext);
            MultiCharacterRoomSession roster = ConfigureTwoSeats(context);
            roster.MarkReady(roster.FindByMembershipId("membership-a"), "participant-a");
            roster.MarkReady(roster.FindByMembershipId("membership-b"), "participant-b");
            return room;
        }

        // Holds each character-context-update send open until the test completes it; every other send completes at once.
        private static List<TaskCompletionSource<bool>> HoldContextSends(RtviTestContext context)
        {
            var sends = new List<TaskCompletionSource<bool>>();
            context.Transport.SendCompletion = () =>
            {
                if (SentTypes(context).Last() != "character-context-update") return Task.CompletedTask;
                var send = new TaskCompletionSource<bool>();
                sends.Add(send);
                return send.Task;
            };
            return sends;
        }
    }
}
