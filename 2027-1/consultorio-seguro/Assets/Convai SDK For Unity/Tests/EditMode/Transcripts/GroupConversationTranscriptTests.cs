using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     Group conversation line ids on character replies (contract rule U-9), driven through the real
    ///     <see cref="GroupConversationSession" /> and <see cref="RoomTranscriptEngine" /> and read from
    ///     <see cref="ConvaiTranscripts" />: a
    ///     <c>conversation-line-started</c> tags the first reply its character opens afterwards, and a lost or late
    ///     line event leaves a reply untagged rather than tagged with another line.
    /// </summary>
    public sealed class GroupConversationTranscriptTests
    {
        private const string RoomSessionId = "room-1";

        // Membership id -> the character id and transport participant its replies arrive with. "member-twin" seats
        // the same character as "member-a" on another participant.
        private static readonly Dictionary<string, (string CharacterId, string ParticipantId)> Seats = new()
        {
            ["member-a"] = ("npc-a", "agent-a"),
            ["member-b"] = ("npc-b", "agent-b"),
            ["member-twin"] = ("npc-a", "agent-twin")
        };

        private EventHub _hub;
        private GroupConversationSession _session;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;
        private long _seq;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _session = new GroupConversationSession(RoomSessionId,
                Seats.Select(seat => new GroupMember(seat.Key, seat.Value.CharacterId, null)).ToArray(),
                new RecordingGroupSender(), new RecordingGroupAudio(), _hub);
            _engine = new RoomTranscriptEngine(_hub, null,
                membershipId => Seats.TryGetValue(membershipId, out var seat) ? seat : default);
            _transcripts = new ConvaiTranscripts(_engine);
            _seq = 0;
        }

        [TearDown]
        public void TearDown()
        {
            _transcripts.Dispose();
            _engine.Dispose();
            _session.Dispose();
        }

        [Test]
        public void LineStarted_TagsTheCharactersNextReply_AndOnlyThatOne()
        {
            var finalized = new List<TranscriptChange>();
            using IDisposable finals = _transcripts.SubscribeFinalized(finalized.Add);

            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(Reply("npc-b", "agent-b", "Not my line.", "reply-b1"));
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha speaks.", "reply-a1"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: "reply-a1"));
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha again.", "reply-a2"));

            Assert.That(LineIdOf("reply-a1"), Is.EqualTo("line-1"));
            Assert.That(LineIdOf("reply-b1"), Is.Null, "Another character's reply is not part of the line.");
            Assert.That(LineIdOf("reply-a2"), Is.Null, "A line tags one reply; the next one is not stamped by it.");
            TranscriptChange final = finalized.Single(change => change.EntryId == "reply-a1");
            Assert.That(final.Entry.Correlation.ConversationLineId, Is.EqualTo("line-1"),
                "The finalized entry carries the line id.");
            Assert.That(final.Entry.Correlation.Quality, Is.EqualTo(TranscriptCorrelationQuality.Inferred),
                "The line was matched by speaker and order, not by an id.");
        }

        [Test]
        public void ReplyAlreadyOpenAtLineStart_IsNotTagged_TheCharactersNextReplyIs()
        {
            _hub.Publish(Reply("npc-a", "agent-a", "Already talking", "reply-a1"));
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(Reply("npc-a", "agent-a", ".", "reply-a1"));
            _hub.Publish(Reply("npc-a", "agent-a", "The new line.", "reply-a2"));

            Assert.That(LineIdOf("reply-a1"), Is.Null);
            Assert.That(LineIdOf("reply-a2"), Is.EqualTo("line-1"));
        }

        [Test]
        public void OutsideGroupMode_RepliesCarryNoLineId()
        {
            _hub.Publish(Reply("npc-a", "agent-a", "A plain reply.", "reply-a1"));

            Assert.That(_transcripts.TryGetEntry("reply-a1", out TranscriptEntry entry), Is.True);
            Assert.That(entry.Correlation.ConversationLineId, Is.Null);
            Assert.That(entry.Correlation, Is.SameAs(TranscriptCorrelation.Empty));
        }

        [Test]
        public void LineThatEndedOrIsRelayedAgain_DoesNotTagALaterReply()
        {
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(LineEnded("member-a", "line-1"));
            _hub.Publish(Reply("npc-a", "agent-a", "Unrelated.", "reply-a1"));

            _hub.Publish(LineStarted("member-a", "line-2"));
            _hub.Publish(Reply("npc-a", "agent-a", "Line two.", "reply-a2"));
            _hub.Publish(LineStarted("member-a", "line-2"));
            _hub.Publish(Reply("npc-a", "agent-a", "Later.", "reply-a3"));

            Assert.That(LineIdOf("reply-a1"), Is.Null, "A line that ended before any reply tags nothing.");
            Assert.That(LineIdOf("reply-a2"), Is.EqualTo("line-2"));
            Assert.That(LineIdOf("reply-a3"), Is.Null, "A relayed copy of a line already used tags nothing.");
        }

        [Test]
        public void LateLineStartWithItsEndLost_IsDroppedByTheNextLine_AndTagsNoLaterReply()
        {
            // line-1's start trails its reply, and its end is lost: the line waits with nothing left to tag.
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha's line one", "reply-a1"));
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: "reply-a1"));

            _hub.Publish(LineStarted("member-b", "line-2"));
            _hub.Publish(Reply("npc-b", "agent-b", "Bravo's line two.", "reply-b2"));
            _hub.Publish(LineEnded("member-b", "line-2"));

            // line-3's start trails its reply too.
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha's line three.", "reply-a3"));

            Assert.That(LineIdOf("reply-a1"), Is.Null);
            Assert.That(LineIdOf("reply-b2"), Is.EqualTo("line-2"));
            Assert.That(LineIdOf("reply-a3"), Is.Null, "The next line dropped line-1, so it tags nothing later.");
        }

        [Test]
        public void SameMemberAgain_NewerStateWithAnotherFloor_DropsTheWaitingLine()
        {
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha's line one", "reply-a1"));
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: "reply-a1"));

            // line-1's end is lost; the state for line-2 arrives before line-2's own start and reply.
            _hub.Publish(State("line-2", "member-a"));
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha's line two.", "reply-a2"));

            Assert.That(LineIdOf("reply-a2"), Is.Null, "A state naming another floor means line-1 has ended.");
        }

        [Test]
        public void StateOlderThanTheLine_OrNamingIt_KeepsTheWaitingLine()
        {
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(State("line-0", "member-b", seq: 0));
            _hub.Publish(State("line-1", "member-a"));
            _hub.Publish(Reply("npc-a", "agent-a", "Alpha speaks.", "reply-a1"));

            Assert.That(LineIdOf("reply-a1"), Is.EqualTo("line-1"));
        }

        [Test]
        public void LineEndedBeforeItsLateStart_TagsNothing()
        {
            // Relayed by two characters, the end overtakes the start.
            _hub.Publish(LineEnded("member-a", "line-1"));
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(Reply("npc-a", "agent-a", "A later reply.", "reply-a1"));

            Assert.That(LineIdOf("reply-a1"), Is.Null);
        }

        [Test]
        public void OlderUnseenLineStart_CannotReplaceTheNewerPendingLine()
        {
            GroupConversationEventReceived earlier = LineStarted("member-a", "line-1");
            _hub.Publish(LineStarted("member-b", "line-2"));
            _hub.Publish(earlier);
            _hub.Publish(Reply("npc-b", "agent-b", "Newer line.", "reply-b2"));
            _hub.Publish(Reply("npc-a", "agent-a", "Unrelated later reply.", "reply-a3"));

            Assert.That(LineIdOf("reply-b2"), Is.EqualTo("line-2"));
            Assert.That(LineIdOf("reply-a3"), Is.Null);
        }

        [Test]
        public void NewerStateWithNoFloor_RejectsAnOlderUnseenLineStart()
        {
            GroupConversationEventReceived earlier = LineStarted("member-a", "line-1");
            _hub.Publish(State(null, null));
            _hub.Publish(earlier);
            _hub.Publish(Reply("npc-a", "agent-a", "Unrelated reply.", "reply-a2"));

            Assert.That(LineIdOf("reply-a2"), Is.Null);
        }

        [Test]
        public void LateLineStart_OvertakenByARunningStateNamingItsLine_TagsTheReply_AndTheLineTextRepairsIt()
        {
            // An action changed the busy list, so the state for line-2 (seq 59) overtook line-2's own start (seq 58).
            _seq = 59;
            _hub.Publish(State("line-2", "member-a", seq: 59));
            _hub.Publish(LineStarted("member-a", "line-2", seq: 58));
            _hub.Publish(Reply("npc-a", "agent-a", "did you hear the pressure alarm?", "reply-a2"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: "reply-a2"));
            _hub.Publish(LineEnded("member-a", "line-2", "completed", "Ryan, did you hear the pressure alarm?"));

            Assert.That(LineIdOf("reply-a2"), Is.EqualTo("line-2"));
            Assert.That(_transcripts.TryGetEntry("reply-a2", out TranscriptEntry entry), Is.True);
            Assert.That(entry.Text, Is.EqualTo("Ryan, did you hear the pressure alarm?"),
                "The completed line finds its reply by the tag and repairs the lost opening.");
        }

        [Test]
        public void LateLineStart_OvertakenByAStateThatNoLongerRuns_TagsNothing()
        {
            // The player's press cut line-2: the newer state still names it, but nobody is speaking it now.
            _seq = 59;
            _hub.Publish(State("line-2", "member-a", seq: 59, state: "player_turn"));
            _hub.Publish(LineStarted("member-a", "line-2", seq: 58));
            _hub.Publish(Reply("npc-a", "agent-a", "A later reply.", "reply-a3"));

            Assert.That(LineIdOf("reply-a3"), Is.Null);
        }

        [Test]
        public void Disconnect_DropsTheWaitingLine()
        {
            _hub.Publish(LineStarted("member-a", "line-1"));
            _hub.Publish(SessionStateChanged.Create(SessionState.Connected, SessionState.Disconnected, "session-1"));
            _hub.Publish(Reply("npc-a", "agent-a", "After reconnecting.", "reply-a1"));

            Assert.That(LineIdOf("reply-a1"), Is.Null);
        }

        [Test]
        public void SameCharacterInTwoSeats_TagsTheReplyOfTheLinesSeat()
        {
            _hub.Publish(LineStarted("member-twin", "line-1"));
            _hub.Publish(Reply("npc-a", "agent-a", "Other seat.", "reply-a1"));
            _hub.Publish(Reply("npc-a", "agent-twin", "Twin seat.", "reply-twin1"));

            Assert.That(LineIdOf("reply-a1"), Is.Null);
            Assert.That(LineIdOf("reply-twin1"), Is.EqualTo("line-1"));
        }

        private string LineIdOf(string entryId)
        {
            Assert.That(_transcripts.TryGetEntry(entryId, out TranscriptEntry entry), Is.True, entryId);
            return entry.Correlation.ConversationLineId;
        }

        // A conversation-line-started; seq defaults to the next one.
        private GroupConversationEventReceived LineStarted(string membershipId, string lineId, long? seq = null)
        {
            long lineSeq = seq ?? ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.ConversationLineStarted, lineSeq,
                RoomSessionId, "agent-b", new ConversationLineStartedPayload
                {
                    RoomSessionId = RoomSessionId, Seq = lineSeq, Generation = 1, LineId = lineId,
                    MembershipId = membershipId, Reason = "volunteered"
                });
        }

        private GroupConversationEventReceived LineEnded(
            string membershipId,
            string lineId,
            string status = "declined",
            string text = null)
        {
            long seq = ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.ConversationLineEnded, seq,
                RoomSessionId, "agent-b", new ConversationLineEndedPayload
                {
                    RoomSessionId = RoomSessionId, Seq = seq, LineId = lineId, MembershipId = membershipId,
                    Status = status, Text = text
                });
        }

        // A conversation-state whose floor is the given line; seq defaults to the next one.
        private GroupConversationEventReceived State(
            string floorLineId,
            string floorMembershipId,
            long? seq = null,
            string state = "running")
        {
            long stateSeq = seq ?? ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.ConversationState, stateSeq,
                RoomSessionId, "agent-b", new ConversationStatePayload
                {
                    RoomSessionId = RoomSessionId, Seq = stateSeq, Generation = 1, State = state,
                    Floor = new ConversationFloorPayload { LineId = floorLineId, MembershipId = floorMembershipId }
                });
        }

        // A piece of a character's reply text (bot-llm-text), which the transcript appends to the reply.
        private static CharacterTranscriptReceived Reply(
            string characterId,
            string participantId,
            string text,
            string turnId) =>
            new(
                characterId,
                "Npc",
                text,
                TranscriptLifecycle.Streaming,
                participantId: participantId,
                turnId: turnId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);
    }
}
