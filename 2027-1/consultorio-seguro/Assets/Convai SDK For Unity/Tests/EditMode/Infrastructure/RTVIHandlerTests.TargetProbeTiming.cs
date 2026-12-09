using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        [Test]
        public async Task TargetAdapter_ProbesAtThreeSeconds_AndProbeAnswerReopensInput()
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out ConvaiRoomManager room);
            var clock = new RoutingDelayClock();
            room.CanonicalRoutingDelay = clock.Delay;
            Task<InteractionTargetResult> operation = manager.TalkToAsync((ConvaiCharacter)Seat(context, "membership-b")).AsTask();
            JObject original = TargetPackets(context).Single();
            var probeSent = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => { probeSent.TrySetResult(true); return Task.CompletedTask; };

            clock.AdvanceTo(2.999);
            Assert.That(TargetPackets(context), Has.Length.EqualTo(1));
            Assert.That(room.IsConversationTargetRoutingInFlight, Is.True);
            clock.AdvanceTo(3);
            await AsyncTestDeadline.WithinAsync(probeSent.Task, "The adapter must ask again at three seconds.");
            JObject probe = TargetPackets(context).Last();

            Assert.That(probe.Value<string>("id"), Is.Not.EqualTo(original.Value<string>("id")));
            Assert.That(probe["data"].Value<string>("target_membership_id"), Is.EqualTo("membership-b"));
            Assert.That(TargetPackets(context), Has.Length.EqualTo(2));
            context.Gateway.ProcessIncoming(TargetAnswer(probe.Value<string>("id"), "membership-b", 1));
            await AsyncTestDeadline.WithinAsync(operation, "The probe answer must settle the original TalkTo.");
            Assert.That(room.IsConversationTargetRoutingInFlight, Is.False);
            Assert.That(context.Registry.CurrentMultiCharacterSession.ActiveMembershipId, Is.EqualTo("membership-b"));
        }

        [Test]
        public async Task TargetAdapter_StalledProbeSendCannotMoveTheOriginalThirtySecondDeadline()
        {
            RtviTestContext context = CreateContext();
            CreateGroupTargetingScene(context, false, out ConvaiRoomManager room);
            var clock = new RoutingDelayClock();
            room.CanonicalRoutingDelay = clock.Delay;
            Task<InteractionTargetResult> canonical = null;
            Task<InteractionTargetResult> operation = room.SetInteractionTargetTrackedAsync(
                "membership-b", (_, completion) => canonical = completion);
            var probeSent = new TaskCompletionSource<bool>();
            var stalledSend = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => { probeSent.TrySetResult(true); return stalledSend.Task; };

            try
            {
                clock.AdvanceTo(3);
                await AsyncTestDeadline.WithinAsync(probeSent.Task, "The probe send must start before its transport stalls.");
                clock.AdvanceTo(29.999);
                Assert.That(canonical.IsCompleted, Is.False);
                Assert.That(room.IsConversationTargetRoutingInFlight, Is.True);
                Assert.That(context.Registry.CurrentMultiCharacterSession, Is.Not.Null);

                clock.AdvanceTo(30);
                TimeoutException timeout = await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(canonical,
                    "The original thirty-second deadline must recover even while sending the probe is blocked.");
                await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(operation,
                    "The caller must also finish when the ambiguous room is retired.");
                Assert.That(timeout.Message, Does.Contain("retired and disconnected"));
                Assert.That(context.Registry.CurrentMultiCharacterSession, Is.Null);
                Assert.That(room.IsConversationTargetRoutingInFlight, Is.False);
                Assert.That(stalledSend.Task.IsCompleted, Is.False, "Recovery must not wait for the send.");
                Assert.That(TargetPackets(context), Has.Length.EqualTo(2));
            }
            finally
            {
                stalledSend.TrySetResult(true);
            }
        }

        [TestCase("probe succeeds")]
        [TestCase("newer route")]
        [TestCase("probe lost")]
        public async Task TargetAdapter_OriginalRefusalKeepsProbeInputClosedUntilResolved(string outcome)
        {
            RtviTestContext context = CreateContext();
            ConvaiManager manager = CreateGroupTargetingScene(context, false, out ConvaiRoomManager room);
            SetRoomSessionState(room, SessionState.Connected);
            foreach (CharacterRoomMembership seat in room.CurrentMultiCharacterSession.Characters)
                ((ConvaiCharacter)seat.Character).InjectDependencies(new ConvaiCharacterDependencies(
                    context.EventHub, room, new MockRoomAudioService(), context.Registry, context.Logger));
            TurnTakingOptions handsFree = TurnTakingOptions.CreateHandsFreeDefault();
            room.UpdateConnectedSessionTurnTakingState(handsFree, TurnTakingOptionsResolver.ResolveFromSource(handsFree));
            var transport = new RecordingAudioRuntimeAdapter();
            SetRoomField(room, "_audioRuntime", transport);
            Assert.IsFalse(room.IsMicMuted);
            Assert.AreEqual(ConvaiConversationAvailability.Ready, manager.ConversationAvailability);

            var clock = new RoutingDelayClock();
            room.CanonicalRoutingDelay = clock.Delay;
            Task<InteractionTargetResult> canonical = null;
            Task<InteractionTargetResult> operation = room.SetInteractionTargetTrackedAsync(
                "membership-b", (_, completion) => canonical = completion);
            JObject original = TargetPackets(context).Single();
            var probeSent = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => { probeSent.TrySetResult(true); return Task.CompletedTask; };
            clock.AdvanceTo(3);
            await AsyncTestDeadline.WithinAsync(probeSent.Task, "The retry must be issued at three seconds.");
            JObject probe = TargetPackets(context).Last();
            Assert.That(TargetPackets(context), Has.Length.EqualTo(2));

            context.Gateway.ProcessIncoming(TargetAnswer(original.Value<string>("id"), "membership-a", 0, "error"));
            await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(canonical,
                "The original canonical command must finish while its probe is outstanding.");
            await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(operation,
                "The original caller must receive the refusal.");

            Assert.IsTrue(room.IsMicMuted, "a refused original must not release the probe's microphone hold");
            Assert.That(transport.Calls, Has.None.EqualTo("mute:False"));
            Assert.IsTrue(room.IsConversationTargetRoutingInFlight);
            Assert.AreEqual(ConvaiConversationAvailability.Preparing, manager.ConversationAvailability);
            Assert.IsFalse(room.CurrentMultiCharacterSession.TryGetRoutedIdentity(null, out _));

            var probeSettled = new TaskCompletionSource<bool>();
            transport.MuteApplied = muted =>
            {
                if (muted == (outcome == "probe lost")) probeSettled.TrySetResult(true);
            };
            if (outcome == "probe lost")
            {
                clock.AdvanceTo(32.999);
                Assert.IsTrue(room.IsConversationTargetRoutingInFlight);
                Assert.IsTrue(room.IsMicMuted);
                Assert.IsNotNull(context.Registry.CurrentMultiCharacterSession);
                clock.AdvanceTo(33);
            }
            else
                context.Gateway.ProcessIncoming(TargetAnswer(
                    outcome == "probe succeeds" ? probe.Value<string>("id") : "another-players-command",
                    "membership-b", 1));

            await AsyncTestDeadline.WithinAsync(probeSettled.Task,
                "The probe's response, a newer route, or its own deadline must release its hold.");
            Assert.IsFalse(room.IsConversationTargetRoutingInFlight);
            if (outcome == "probe lost")
            {
                Assert.IsNull(context.Registry.CurrentMultiCharacterSession);
                Assert.IsTrue(room.IsMicMuted, "the abandoned room stays muted during disconnection");
                Assert.That(transport.Calls, Has.None.EqualTo("mute:False"));
            }
            else
            {
                Assert.AreEqual("membership-b", room.CurrentMultiCharacterSession.ActiveMembershipId);
                Assert.IsFalse(room.IsMicMuted, "restore the player's hands-free input only after reconciliation");
                Assert.AreEqual(ConvaiConversationAvailability.Ready, manager.ConversationAvailability);
                clock.AdvanceTo(33);
                Assert.IsNotNull(context.Registry.CurrentMultiCharacterSession,
                    "settled command deadlines cannot retire the reconciled room");
            }
        }

        private static JObject[] TargetPackets(RtviTestContext context) => context.Transport.SentPayloads
            .Select(JObject.Parse).Where(packet => packet.Value<string>("type") == "interaction-target").ToArray();

        private sealed class RoutingDelayClock
        {
            private readonly List<(double Due, TaskCompletionSource<bool> Completion)> _pending = new();
            private double _now;

            public Task Delay(int milliseconds, CancellationToken _)
            {
                var completion = new TaskCompletionSource<bool>();
                _pending.Add((_now + milliseconds / 1000d, completion));
                return completion.Task;
            }

            public void AdvanceTo(double seconds)
            {
                _now = seconds;
                var elapsed = _pending.Where(wait => wait.Due <= _now).ToArray();
                foreach (var wait in elapsed) _pending.Remove(wait);
                foreach (var wait in elapsed) wait.Completion.TrySetResult(true);
            }
        }
    }
}
