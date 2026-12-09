using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime.MultiCharacter
{
    /// <summary>
    ///     The room's answers to target and roster commands can be lost. These cover what settles a command whose
    ///     answer never came, short of retiring a room whose state is already known, and the late events that must
    ///     not bring a removed seat back.
    /// </summary>
    public sealed partial class MultiCharacterRoomSessionTests
    {
        [Test]
        public async Task LostTargetAnswer_TheProbesAnswerSettlesTheCommandAndReopensRouting()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration lost = session.RegisterTrackedTargetCommand(
                "command-lost",
                CancellationToken.None,
                "membership-2");

            bool probing = session.TryRegisterTargetProbe(
                "command-lost",
                "command-probe",
                out Task<InteractionTargetResult> probe,
                out int probeRouteEpoch);

            Assert.That(probing, Is.True);
            Assert.That(probeRouteEpoch, Is.Zero, "The probe asks against the route the lost command was sent on.");
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.False,
                "Input stays closed while the answer is missing.");

            session.CompleteTargetCommand("command-probe", "success", null, "membership-2", "membership-1", 1, true);

            await AsyncTestDeadline.WithinAsync(lost.CanonicalCompletion,
                "The probe's answer settles the command whose own answer was lost.");
            InteractionTargetResult settled = await lost.CanonicalCompletion;
            Assert.That(settled.ActiveMembershipId, Is.EqualTo("membership-2"));
            Assert.That(settled.RouteEpoch, Is.EqualTo(1));
            Assert.That((await probe).ActiveMembershipId, Is.EqualTo("membership-2"));
            Assert.That(session.PendingTargetCommandCount, Is.Zero);
            Assert.That(session.TryGetRoutedIdentity(null, out string identity), Is.True, "Player input reopens.");
            Assert.That(identity, Is.EqualTo("character:membership-2"));
        }

        [Test]
        public async Task LostTargetAnswer_AProbeRefusedAsStaleBecauseTheCommandApplied_SettlesItAsAnswered()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration lost = session.RegisterTrackedTargetCommand(
                "command-lost",
                CancellationToken.None,
                "membership-2");
            session.TryRegisterTargetProbe("command-lost", "command-probe", out Task<InteractionTargetResult> probe, out _);

            // The lost command reached the service, so the probe's epoch is stale; the refusal names the route.
            session.CompleteTargetCommand(
                "command-probe",
                "error",
                "stale_route_epoch",
                "membership-2",
                null,
                1,
                false);

            await AsyncTestDeadline.WithinAsync(lost.CanonicalCompletion,
                "A refusal that carries the route the command asked for answers it.");
            Assert.That((await lost.CanonicalCompletion).ActiveMembershipId, Is.EqualTo("membership-2"));
            await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(probe,
                "The probe itself was refused.");
            Assert.That(session.PendingTargetCommandCount, Is.Zero);
        }

        [Test]
        public async Task LostTargetAnswer_AProbeAnsweredAtTheSameEpoch_LeavesTheCommandToItsDeadline()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration lost = session.RegisterTrackedTargetCommand(
                "command-lost",
                CancellationToken.None,
                "membership-2");
            session.TryRegisterTargetProbe("command-lost", "command-probe", out Task<InteractionTargetResult> probe, out _);

            session.CompleteTargetCommand(
                "command-probe",
                "error",
                "turn_in_progress",
                "membership-1",
                null,
                0,
                false);

            await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(probe,
                "The probe was refused.");
            Assert.That(lost.CanonicalCompletion.IsCompleted, Is.False,
                "An answer that moved nothing cannot say what the lost command did.");
            Assert.That(
                session.ClaimTargetCommandTimeout("command-lost", 0, new TimeoutException("deadline")),
                Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery));
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(lost.CanonicalCompletion,
                "The deadline still ends the ambiguous command.");
        }

        [Test]
        public async Task LostTargetAnswer_WithTheProbeLostToo_TheDeadlineStillRecoversTheRoom()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration lost = session.RegisterTrackedTargetCommand(
                "command-lost",
                CancellationToken.None,
                "membership-2");
            session.TryRegisterTargetProbe("command-lost", "command-probe", out Task<InteractionTargetResult> probe, out _);

            CanonicalRoutingTimeoutDisposition disposition = session.ClaimTargetCommandTimeout(
                "command-lost",
                0,
                new TimeoutException("deadline"));
            session.Retire();

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery));
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(lost.CanonicalCompletion,
                "The unanswered command is claimed for recovery.");
            await AssertRetiredAsync(probe);
        }

        [Test]
        public async Task ANewerAnswer_SettlesAnOlderUnansweredCommandForAnotherSeatAsSuperseded()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration older = session.RegisterTrackedTargetCommand(
                "command-older",
                CancellationToken.None,
                "membership-2");
            Task<InteractionTargetResult> newer = session.RegisterTrackedTargetCommand(
                "command-newer",
                CancellationToken.None,
                "membership-1").CanonicalCompletion;

            session.CompleteTargetCommand("command-newer", "success", null, "membership-1", "membership-1", 1, false);

            InteractionTargetCommandException superseded =
                await AsyncTestDeadline.ThrowsWithinAsync<InteractionTargetCommandException>(
                    older.CanonicalCompletion,
                    "A command sent against an older route is settled by the newer answer, not its deadline.");
            Assert.That(superseded.ActiveMembershipId, Is.EqualTo("membership-1"));
            Assert.That(superseded.CanonicalChanged, Is.False,
                "The newer command's own outcome announces the route.");
            Assert.That((await newer).ActiveMembershipId, Is.EqualTo("membership-1"));
            Assert.That(session.PendingTargetCommandCount, Is.Zero);
        }

        [Test]
        public async Task ASuccessForTheSameSeat_AnswersAnEarlierUnansweredRequestForItToo()
        {
            MultiCharacterRoomSession session = CreateSession();
            Task<InteractionTargetResult> earlier = session.RegisterTrackedTargetCommand(
                "command-earlier",
                CancellationToken.None,
                "membership-1").CanonicalCompletion;
            session.RegisterTrackedTargetCommand("command-later", CancellationToken.None, "membership-1");

            // Asking for the seat that already holds the conversation succeeds without moving the route.
            session.CompleteTargetCommand("command-later", "success", null, "membership-1", "membership-1", 0, false);

            await AsyncTestDeadline.WithinAsync(earlier,
                "An earlier request for the same seat could only repeat what this answer did.");
            Assert.That((await earlier).ActiveMembershipId, Is.EqualTo("membership-1"));
            Assert.That(session.PendingTargetCommandCount, Is.Zero);
        }

        [Test]
        public async Task AnotherPlayersNewerRoute_ImmediatelySettlesTheCommandWithoutAProbe()
        {
            MultiCharacterRoomSession session = CreateSession();
            InteractionTargetCommandRegistration mine = session.RegisterTrackedTargetCommand(
                "command-lost",
                CancellationToken.None,
                "membership-2");
            session.CompleteTargetCommand(
                "another-players-command",
                "success",
                null,
                "membership-2",
                "membership-1",
                1,
                true);
            Assert.That(mine.CanonicalCompletion.IsCompleted, Is.True,
                "A newer authoritative route immediately settles older pending target commands.");
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True);

            bool probing = session.TryRegisterTargetProbe("command-lost", "command-probe", out _, out _);

            Assert.That(probing, Is.False, "A newer route already answers it; there is nothing to ask.");
            await AsyncTestDeadline.WithinAsync(mine.CanonicalCompletion, "The command settles from the newer route.");
            Assert.That((await mine.CanonicalCompletion).ActiveMembershipId, Is.EqualTo("membership-2"));
            Assert.That(session.PendingTargetCommandCount, Is.Zero);
        }

        [Test]
        public void ARemovedSeat_IsNotSeatedAgainByALateStatus()
        {
            MultiCharacterRoomSession session = CreateSession();
            int addedEvents = 0;
            session.CharacterAdded += _ => addedEvents++;

            session.RemoveMembership("membership-2", 1);
            CharacterRoomMembership ghost = session.UpsertMembership(CreateMembershipDetails(
                "membership-2",
                "character-2",
                "character-session-2",
                "character:membership-2",
                "ready"));

            Assert.That(ghost, Is.Null);
            Assert.That(session.FindByMembershipId("membership-2"), Is.Null);
            Assert.That(session.Characters, Has.Count.EqualTo(1));
            Assert.That(addedEvents, Is.Zero);
        }

        [Test]
        public async Task ARemovalThatOvertookItsSeat_KeepsALateAddAnswerFromSeatingIt()
        {
            MultiCharacterRoomSession session = CreateSession();
            Task<CharacterRosterUpdateResult> pending = session.RegisterRosterCommand(
                "command-add",
                null,
                null,
                CancellationToken.None);

            session.RemoveMembership("membership-3", 2);
            session.CompleteRosterCommand(
                "command-add",
                "success",
                null,
                null,
                new[]
                {
                    CreateMembershipDetails(
                        "membership-3",
                        "character-3",
                        "character-session-3",
                        "character:membership-3",
                        "starting")
                },
                null,
                null,
                "membership-1",
                0,
                1);

            CharacterRosterUpdateException refused =
                await AsyncTestDeadline.ThrowsWithinAsync<CharacterRosterUpdateException>(pending,
                    "An add whose seat left first did not join the room, so it cannot report success.");
            Assert.That(refused.Code, Is.EqualTo("removed_before_seated"));
            Assert.That(session.FindByMembershipId("membership-3"), Is.Null);
            Assert.That(session.Characters, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task LostRosterAnswer_ARemovalOfABackgroundSeatAlreadySeen_CompletesWithoutRecovery()
        {
            MultiCharacterRoomSession session = CreateSession();
            CharacterRoomMembership leaving = session.FindByMembershipId("membership-2");
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove",
                null,
                "membership-2",
                CancellationToken.None);

            session.RemoveMembership("membership-2", 1);
            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.ProvenWithoutAnswer));
            CharacterRosterUpdateResult result = await removal.CanonicalCompletion;
            Assert.That(result.Removed, Has.Count.EqualTo(1));
            Assert.That(result.Removed[0], Is.SameAs(leaving));
            Assert.That(result.ActiveMembershipId, Is.EqualTo("membership-1"));
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True, "The room stays usable.");
        }

        [Test]
        public async Task LostRosterAnswer_ABackgroundRemovalOfferingTheTargetAsHandover_CompletesWithoutRecovery()
        {
            MultiCharacterRoomSession session = CreateSession();
            CharacterRoomMembership leaving = session.FindByMembershipId("membership-2");
            // The handover the SDK offers for a seat that is not the target is the target itself.
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove",
                null,
                "membership-2",
                CancellationToken.None,
                "membership-1");

            session.RemoveMembership("membership-2", 1);
            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.ProvenWithoutAnswer),
                "Whichever seat the service thought was the target, the route ends on the one it is on now.");
            CharacterRosterUpdateResult result = await removal.CanonicalCompletion;
            Assert.That(result.Removed, Is.EqualTo(new[] { leaving }));
            Assert.That(result.ActiveMembershipId, Is.EqualTo("membership-1"));
            Assert.That(session.TryGetRoutedIdentity(null, out _), Is.True, "The room stays usable.");
        }

        [Test]
        public async Task LostRosterAnswer_ABackgroundRemovalWhoseRouteMovedWhileItWaited_StillRecovers()
        {
            MultiCharacterRoomSession session = CreateSession();
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove",
                null,
                "membership-2",
                CancellationToken.None,
                "membership-1");

            session.ApplyInteractionTarget("membership-1", 1);
            session.RemoveMembership("membership-2", 1);
            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery),
                "A route that moved since the removal was sent leaves only its answer to say where it went.");
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(removal.CanonicalCompletion,
                "The ambiguous removal is claimed for recovery.");
        }

        [Test]
        public async Task LostRosterAnswer_AHandoverOfferedWhileATargetChangeWasUnanswered_StillRecovers()
        {
            MultiCharacterRoomSession session = CreateSession();
            session.RegisterTrackedTargetCommand("command-target", CancellationToken.None, "membership-2");
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove",
                null,
                "membership-2",
                CancellationToken.None,
                "membership-1");

            session.RemoveMembership("membership-2", 1);
            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery),
                "With a target change unresolved, the service may have been routing to the removed seat.");
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(removal.CanonicalCompletion,
                "The ambiguous removal is claimed for recovery.");
        }

        [Test]
        public async Task LostRosterAnswer_RemovingTheTarget_StillRecovers()
        {
            MultiCharacterRoomSession session = CreateSession();
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove-target",
                null,
                "membership-1",
                CancellationToken.None,
                "membership-2");

            session.RemoveMembership("membership-1", 1);
            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove-target",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery),
                "Only the answer says where the conversation went.");
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(removal.CanonicalCompletion,
                "The ambiguous removal is claimed for recovery.");
        }

        [Test]
        public async Task LostRosterAnswer_ARemovalNotYetSeen_StillRecovers()
        {
            MultiCharacterRoomSession session = CreateSession();
            CharacterRosterCommandRegistration removal = session.RegisterTrackedRosterCommand(
                "command-remove",
                null,
                "membership-2",
                CancellationToken.None);

            CanonicalRoutingTimeoutDisposition disposition = session.ClaimRosterCommandTimeout(
                "command-remove",
                new TimeoutException("deadline"));

            Assert.That(disposition, Is.EqualTo(CanonicalRoutingTimeoutDisposition.RequiresRecovery));
            await AsyncTestDeadline.ThrowsWithinAsync<TimeoutException>(removal.CanonicalCompletion,
                "Nothing proved the removal happened.");
        }

        [Test]
        public void AnotherPlayersRosterAnswer_RefreshesTheRosterEpoch()
        {
            MultiCharacterRoomSession session = CreateSession();

            session.CompleteRosterCommand(
                "another-players-edit",
                "success",
                null,
                null,
                null,
                null,
                new[] { "membership-2" },
                "membership-1",
                0,
                4);

            Assert.That(session.RosterEpoch, Is.EqualTo(4),
                "This client's next edit is sent against the epoch the room is at, not refused as stale.");
        }
    }
}
