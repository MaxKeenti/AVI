using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     core-service announces every line it invites in a group conversation as a user-started-speaking and
    ///     user-stopped-speaking pair from the invited member, with the player's microphone muted. Only a press
    ///     window lets that pair through as the player's speech, in the two-character roster room.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void GroupConversation_InvitedLinePairWithNoPress_IsNotThePlayer_AndLeavesTheReplyOpen()
        {
            RtviTestContext context = CreateRosterContext();
            ConvaiRoomManager room = CreateGroupRoom(context, out _);
            List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            OpenReplyOf(context, "participant-b");

            SpeechPair(context, "participant-b");

            Assert.That(speaking, Is.Empty, "no gaze nod, awaited reply or action cancel for a muted microphone");
            Assert.That(completions, Is.Empty, "the invited member's reply was not interrupted");
            Assert.IsTrue(context.Logger.Entries.Any(entry =>
                entry.Level == LogLevel.Debug && entry.Message.Contains("Dropped user-started-speaking")));

            // A room after the group conversation is back to one-to-one rules.
            room.EndGroupConversationSession();
            Assert.IsNull(context.Handler.GroupConversationGate);
            SpeechPair(context, "participant-b");
            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));
            Assert.IsTrue(completions.Single().WasInterrupted);
        }

        [Test]
        public void NonGroupRoom_UserSpeakingPair_IsThePlayer_AndInterruptsTheReply()
        {
            RtviTestContext context = CreateRosterContext();
            List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            OpenReplyOf(context, "participant-b");

            SpeechPair(context, "participant-b");

            Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));
            Assert.IsTrue(completions.Single().WasInterrupted);
        }

        [Test]
        public void GroupPress_StopShortlyAfterTheRelease_IsThePlayer_AndAnInvitedPairAfterTheGraceIsNot()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
                List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

                group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                now += 3d;
                group.EndPress();
                // On dev8 the press's stop came 0.76 s after the release.
                now += 0.8d;
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-a"));
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));

                // Five seconds after the release, Marcus is invited to answer.
                now += 4.2d;
                OpenReplyOf(context, "participant-b");
                SpeechPair(context, "participant-b");

                Assert.That(speaking, Has.Count.EqualTo(2));
                Assert.That(completions, Is.Empty);
            }
            finally
            {
                group.Dispose();
            }
        }

        [Test]
        public void GroupPress_ItsPlayerUtterance_EndsThePlayersSpeech_AndItsLateStopDoesNotEndItAgain()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
                List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

                string pressId = group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                // The server timed the transcript out to mode none before the stop of a late final arrived, and the
                // characters carried on with an invite.
                context.Gateway.ProcessIncoming(PlayerUtteranceFor(pressId));
                Assert.IsFalse(group.IsPressWindowOpen());
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }),
                    "the server resolved the press, so its speech is over even if its stop never comes");
                OpenReplyOf(context, "participant-b");
                SpeechPair(context, "participant-b");

                context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-a"));
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));
                Assert.That(completions, Is.Empty);
            }
            finally
            {
                group.Dispose();
            }
        }

        [Test]
        public void GroupPress_WhoseStopWasLost_DoesNotSwallowTheNextPressStart()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);

                string pressId = group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                context.Gateway.ProcessIncoming(PlayerUtteranceFor(pressId));
                now += 10d;
                group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));

                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, true }));
            }
            finally
            {
                group.Dispose();
            }
        }

        [Test]
        public void OlderPressUtterance_AfterNewerReleaseCommit_DoesNotEndTheNewerPlayerSpeech()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
                string older = group.BeginPress("membership-a");
                SpeechPair(context, "participant-a");
                group.EndPress();
                now += 10d;
                string newer = group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                context.Gateway.ProcessIncoming(ReleaseCommitted(newer, "participant-a"));
                Assert.IsFalse(group.IsPressWindowOpen());

                context.Gateway.ProcessIncoming(PlayerUtteranceFor(older));
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, true }));

                context.Gateway.ProcessIncoming(PlayerUtteranceFor(newer, 2));
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false, true, false }));
            }
            finally
            {
                group.Dispose();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task GroupPress_CommitEndsSpeechWhenBothStopAndUtteranceWereLost(bool idless)
        {
            RtviTestContext context = CreateRosterContext();
            context.Transport.Room = new TestRoomFacade("room",
                new TestRemoteParticipant("participant-a", "character:membership-a"));
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);
                string press = group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                Task<PttCommitResult> commit = context.Handler.PttCommits.CommitAsync(press, "participant-a",
                    CancellationToken.None);
                ProtocolPacket answer = idless
                    ? CreateServerMessagePacket("server-response", new JObject
                    {
                        ["event_type"] = "force-user-stopped-speaking", ["status"] = "success",
                        ["extras"] = new JObject()
                    }, "participant-a")
                    : ReleaseCommitted(press, "participant-a");

                context.Gateway.ProcessIncoming(answer);
                await AsyncTestDeadline.WithinAsync(commit, "The release acknowledgement must settle its own press.");
                PttCommitResult result = await commit;
                Assert.AreEqual(press, result.ReleaseId);
                Assert.AreEqual(PttCommitStatus.Committed, result.Status);
                Assert.IsFalse(group.IsPressWindowOpen(), "The correlated commit also ends the idless grace.");
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }));

                context.Gateway.ProcessIncoming(answer);
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-a"));
                Assert.That(speaking.Select(e => e.IsSpeaking), Is.EqualTo(new[] { true, false }),
                    "Late duplicate evidence does not emit another stop.");
            }
            finally
            {
                group.Dispose();
            }
        }

        // Ryan was just invited when the player pressed. The server cancels his line and sends no completion for it.
        [Test]
        public async Task GroupPress_CutsTheRepliesItSilenced_SoTheAnswerIsANewReply()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));

            await context.Handler.SendDataAsync(new RTVIPlayerSpeechStart("room-1", "press-1", "membership-a"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Gateway.ProcessIncoming(ReplyLlmText("You pressed?", "participant-b"));

            CharacterTurnCompleted cut = completions.Single();
            Assert.IsTrue(cut.WasInterrupted);
            Assert.IsTrue(CharacterResponseState.TryGetTurnNumber(cut.TurnId, out long cutTurn));
            Assert.IsTrue(CharacterResponseState.IsTurnAfter(transcripts.Single().TurnId, cutTurn),
                "the answer is numbered after the press");
        }

        [Test]
        public void GroupPressNeverSent_LeavesTheRepliesAsTheyWere()
        {
            RtviTestContext context = CreateRosterContext();
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));
            context.Transport.SendFailure = new InvalidOperationException("data channel unavailable");

            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await context.Handler.SendDataAsync(new RTVIPlayerSpeechStart("room-1", "press-1", "membership-a")));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-b"));

            Assert.That(completions, Is.Empty, "a repeated start of a reply nothing cut off is the same reply");
        }

        [Test]
        public void GroupPress_SpeechInsideTheWindow_ClosesNoReply()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
                OpenReplyOf(context, "participant-a");
                OpenReplyOf(context, "participant-b");

                group.BeginPress("membership-a");
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-a"));
                group.EndPress();
                now += 0.8d;
                context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-a"));
                // The invited member's pair can beat the press's commit and player-utterance into the grace.
                now += 0.1d;
                Assert.IsTrue(group.IsPressWindowOpen());
                SpeechPair(context, "participant-b");

                Assert.That(completions, Is.Empty,
                    "the input owner's pair says nothing about which reply the press cut off");
            }
            finally
            {
                group.Dispose();
            }
        }

        [Test]
        public void GroupPress_TheInvitedPairAfterThePressCommit_IsNotThePlayer()
        {
            RtviTestContext context = CreateRosterContext();
            double now = 100d;
            GroupConversationSession group = CreateClockedGroupSession(context, () => now);
            try
            {
                List<PlayerSpeakingStateChanged> speaking = Collect<PlayerSpeakingStateChanged>(context);

                string pressId = group.BeginPress("membership-a");
                group.EndPress();
                context.Gateway.ProcessIncoming(ReleaseCommitted(pressId, "participant-a"));
                Assert.IsFalse(group.IsPressWindowOpen(), "well inside the grace, the commit already closed it");

                SpeechPair(context, "participant-b");
                Assert.That(speaking, Is.Empty);
            }
            finally
            {
                group.Dispose();
            }
        }

        // A session on the handler's hub, wired as the room wires it at a group-mode connect, on the given clock.
        private static GroupConversationSession CreateClockedGroupSession(RtviTestContext context,
            Func<double> clock)
        {
            var group = new GroupConversationSession("room-1", new[]
            {
                new GroupMember("membership-a", "char-a", null),
                new GroupMember("membership-b", "char-b", null)
            }, new RecordingGroupSender(), new RecordingGroupAudio(), context.EventHub, context.Logger, clock);
            context.Handler.GroupConversationGate = group;
            return group;
        }

        // A reply the participant's character has started thinking of and not yet spoken.
        private static void OpenReplyOf(RtviTestContext context, string participantId)
        {
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", participantId));
            context.Gateway.ProcessIncoming(ReplyLlmText("Let me think.", participantId));
        }

        private static void SpeechPair(RtviTestContext context, string participantId)
        {
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", participantId));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", participantId));
        }

        private static ProtocolPacket PlayerUtteranceFor(string pressId, long seq = 1) =>
            RoomEvent(Bare, "player-utterance", new JObject
            {
                ["room_session_id"] = "room-1", ["seq"] = seq, ["generation"] = 1, ["press_id"] = pressId,
                ["mode"] = "none", ["addressed_membership_ids"] = new JArray(), ["queue"] = new JArray(),
                ["reason"] = "empty-transcript"
            }, "participant-b");
    }
}
