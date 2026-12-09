using System;
using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.EventSystem;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.GroupConversation.Simulation;
using Convai.Runtime.Protocol.Messages;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     The stand-in server the Play Mode simulator runs: it starts and goes idle on the spatial thresholds, a press
    ///     interrupts the floor, a release resolves by gaze dwell, a tell report gets a line, and a lull opens the next
    ///     topic. A real session sends the commands and ingests the events, so both wire directions are exercised.
    ///     Its loss harness drops and delays room events, so the session's recovery runs against the same flow.
    /// </summary>
    public class SimulatedGroupConversationServerTests
    {
        private const string RoomId = "simulated-room";
        private const string Ann = "char-ann";
        private const string Ben = "char-ben";
        private const string Cat = "char-cat";
        private const double FrameSeconds = 0.05d;

        private EventHub _hub;
        private RecordingGroupSender _sender;
        private GroupConversationSession _session;
        private SimulatedGroupConversationServer _server;
        private List<GroupConversationEventReceived> _events;
        private double _now;
        private int _delivered;

        private ConversationStatePayload LastState => Payloads<ConversationStatePayload>().Last();
        private List<ConversationLineStartedPayload> LinesStarted => Payloads<ConversationLineStartedPayload>().ToList();
        private List<ConversationLineEndedPayload> LinesEnded => Payloads<ConversationLineEndedPayload>().ToList();

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _sender = new RecordingGroupSender();
            _events = new List<GroupConversationEventReceived>();
            _now = 100d;
            _delivered = 0;
            // The simulator seats each character under its own id.
            _session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember(Ann, Ann, null), new GroupMember(Ben, Ben, null), new GroupMember(Cat, Cat, null)
            }, _sender, new RecordingGroupAudio(), _hub, null, () => _now);
        }

        [TearDown]
        public void TearDown() => _session.Dispose();

        [Test]
        public void ConversationCommands_CompleteFromTheSimulatedServerAcknowledgement()
        {
            StartRunning();
            var pause = _session.PauseAsync();
            Assert.IsFalse(pause.IsCompleted, "the queued transport has not delivered it yet");
            Pump();
            Assert.IsTrue(pause.IsCompleted);
            Assert.AreEqual(Convai.Runtime.Room.ServerCommandStatus.Succeeded, pause.AsTask().Result.Status);
            RunUntil(() => _session.State == GroupConversationState.Paused);
            Assert.AreEqual(GroupConversationState.Paused, _session.State);

            var resume = _session.ResumeAsync();
            Pump();
            Assert.IsTrue(resume.IsCompleted);
            Assert.AreEqual(Convai.Runtime.Room.ServerCommandStatus.Succeeded, resume.AsTask().Result.Status);
        }

        [Test]
        public void Conversation_RunsWithinHearingRangeOfAGroup_AndGoesIdleBeyondTheHysteresisAfterTheLine()
        {
            CreateServer(30f, Topic("t1", "Why did line 2 stop?"));
            Assert.That(_events, Is.Empty, "nothing happens before the first spatial-update");

            Spatial(18f, 18.5f, 19f);
            Assert.AreEqual("idle", LastState.State);
            Assert.IsFalse(LastState.Player.InRange);

            Spatial(10.5f, 11f, 11.5f);
            Spatial(9f, 9.5f, 9.8f, othersToGroupM: 5f);
            Assert.AreEqual("idle", LastState.State, "in range, but only one member stands with the group");
            Assert.That(LinesStarted, Is.Empty);

            Spatial(9f, 9.5f, 9.8f);
            ConversationLineStartedPayload opening = LinesStarted.Single();
            Assert.AreEqual((Ann, "topic"), (opening.MembershipId, opening.Reason), "the closest member opens");
            Assert.AreEqual(("running", "t1", opening.LineId),
                (LastState.State, LastState.Topic.Id, LastState.Floor.LineId));
            Assert.AreEqual(GroupConversationState.Running, _session.State);

            Spatial(11.5f, 12f, 12f);
            RunUntil(() => LinesStarted.Count == 2);
            ConversationLineStartedPayload second = LinesStarted[1];
            Assert.AreEqual((Ben, "volunteered"), (second.MembershipId, second.Reason),
                "inside the hysteresis band the conversation carries on");
            Assert.AreEqual(("running", true), (LastState.State, LastState.Player.InRange));

            Spatial(12.5f, 13f, 13f);
            Assert.AreEqual(("running", false), (LastState.State, LastState.Player.InRange),
                "past 12 m the line on the floor still finishes");
            Assert.AreEqual(opening.LineId, LinesEnded.Single().LineId);

            Run(10d);
            Assert.AreEqual((second.LineId, "completed"), (LinesEnded.Last().LineId, LinesEnded.Last().Status));
            Assert.AreEqual("idle", LastState.State);
            Assert.IsNull(LastState.Floor);
            Assert.AreEqual(2, LinesStarted.Count, "nobody speaks while the player is away");

            Spatial(9.8f, 9f, 9.5f);
            Assert.AreEqual("running", LastState.State);
            Assert.AreEqual((Cat, "volunteered"), (LinesStarted.Last().MembershipId, LinesStarted.Last().Reason),
                "it picks up where it left off");
        }

        [Test]
        public void Press_InterruptsTheFloor_BumpsTheGeneration_AndHoldsTheFloorUntilRelease()
        {
            StartRunning();
            ConversationLineStartedPayload opening = LinesStarted.Single();
            Assert.AreEqual(0, opening.Generation);

            _session.BeginPress(Ann);
            Pump();

            Assert.AreEqual((opening.LineId, "interrupted"), (LinesEnded.Single().LineId, LinesEnded.Single().Status));
            Assert.AreEqual(("player_turn", 1), (LastState.State, LastState.Generation));
            Assert.IsNull(LastState.Floor);
            Assert.AreEqual((GroupConversationState.PlayerTurn, 1), (_session.State, _session.Generation));
            Assert.That(_session.MutedMembershipIds, Is.EquivalentTo(new[] { Ann, Ben, Cat }));

            Run(10d);
            Assert.AreEqual(1, LinesStarted.Count, "nobody takes the floor while the player holds it");
        }

        [TestCase(0.8f, "tagged", Ben, "gaze")]
        [TestCase(0.5f, "open", Ann, "default")]
        public void Release_GoesToTheMemberLookedAtForTheDwellThreshold_ElseToTheClosest(float dwellOnBen,
            string mode, string answerer, string reason)
        {
            StartRunning();
            string pressId = _session.BeginPress(Ann);
            Pump();
            _session.ObserveGaze(Ben, dwellOnBen);
            _session.ObserveGaze(null, 1f - dwellOnBen);
            _now += 1d;
            _session.EndPress();
            Pump();

            PlayerUtterancePayload utterance = Payloads<PlayerUtterancePayload>().Single();
            Assert.AreEqual((pressId, mode, reason, 1),
                (utterance.PressId, utterance.Mode, utterance.Reason, utterance.Generation));
            Assert.That(utterance.Queue, Is.EqualTo(new[] { answerer }));
            Assert.That(utterance.AddressedMembershipIds,
                Is.EqualTo(mode == "tagged" ? new[] { answerer } : Array.Empty<string>()));
            Assert.AreSame(utterance, _session.LastPlayerUtterance);

            RunUntil(() => LinesStarted.Count == 2);
            ConversationLineStartedPayload answer = LinesStarted[1];
            Assert.AreEqual((answerer, "addressed", 1), (answer.MembershipId, answer.Reason, answer.Generation));
            Assert.AreEqual(("player", pressId), (answer.InReplyTo.Kind, answer.InReplyTo.PressId));
            Assert.AreEqual("running", LastState.State);
            Assert.That(_session.MutedMembershipIds,
                Is.EquivalentTo(new[] { Ann, Ben, Cat }.Where(id => id != answerer)),
                "the answer's new generation unmutes its speaker only");
        }

        [Test]
        public void Release_WhileThePlayerIsAway_AddressesNobody_AndNoAnswerWaitsForTheirReturn()
        {
            StartRunning();
            Spatial(13f, 13.5f, 14f);
            RunUntil(() => LastState.State == "idle");

            string pressId = _session.BeginPress(Ann);
            Pump();
            _session.ObserveGaze(Ben, 1f);
            _now += 1d;
            _session.EndPress();
            Pump();

            PlayerUtterancePayload utterance = Payloads<PlayerUtterancePayload>().Single();
            Assert.AreEqual((pressId, "none", "nobody-in-range"),
                (utterance.PressId, utterance.Mode, utterance.Reason));
            Assert.That(utterance.Queue, Is.Empty);
            Assert.AreEqual("idle", LastState.State);

            Spatial(3f, 4f, 5f);
            Assert.AreEqual((Ben, "volunteered"), (LinesStarted.Last().MembershipId, LinesStarted.Last().Reason),
                "no answer to the old press waits for the player's return");
        }

        [Test]
        public void ActivityFinishedWithTell_MarksBusyThenReportsAtTheNextFreeMoment()
        {
            StartRunning();
            _ = _session.SendCharacterEventAsync(CharacterEventPayload.Started(Cat, "walk-1", "walking to valve 2"));
            Pump();
            ConversationBusyPayload busy = LastState.Busy.Single();
            Assert.AreEqual((Cat, "walking to valve 2"), (busy.MembershipId, busy.Description));

            _ = _session.SendCharacterEventAsync(CharacterEventPayload.Finished(Cat, "walk-1", "succeeded",
                "You completed: Walk To (Valve 2).", "140 psi", "tell"));
            Pump();
            Assert.That(LastState.Busy, Is.Empty);
            Assert.AreEqual(1, LinesStarted.Count, "a report never interrupts the line on the floor");

            RunUntil(() => LinesEnded.Count == 2);
            Assert.AreEqual((Cat, "report"), (LinesStarted[1].MembershipId, LinesStarted[1].Reason),
                "the report goes before Ben, whose turn it was");
            StringAssert.Contains("140 psi", LinesEnded[1].Text);
        }

        [Test]
        public void AfterSixLines_TheConversationLulls_ThroughAWalkAway_ThenOpensTheNextTopic()
        {
            CreateServer(5f, Topic("t1", "Why did line 2 stop?"), Topic("t2", "Is it safe to restart?", Cat));
            Spatial(3f, 4f, 5f);

            RunUntil(() => LinesEnded.Count == SimulatedGroupConversationServer.LinesPerTopic);
            Assert.AreEqual(SimulatedGroupConversationServer.LinesPerTopic, LinesStarted.Count);
            Assert.AreEqual(("lull", "t1"), (LastState.State, LastState.Topic.Id));
            Assert.IsNull(LastState.Floor);
            Assert.That(LinesStarted.Select(line => line.MembershipId),
                Is.EqualTo(new[] { Ann, Ben, Cat, Ann, Ben, Cat }));
            Assert.AreEqual("handoff", LinesStarted[3].Reason, "every third line is addressed to the next member");

            Spatial(13f, 13.5f, 14f);
            Assert.AreEqual("idle", LastState.State);
            Spatial(3f, 4f, 5f);
            Assert.AreEqual("lull", LastState.State, "coming back resumes the lull, not the finished topic");

            Run(4.9d);
            Assert.AreEqual(SimulatedGroupConversationServer.LinesPerTopic, LinesStarted.Count,
                "nobody speaks during the lull");

            Run(0.2d);
            ConversationLineStartedPayload opening = LinesStarted.Last();
            Assert.AreEqual((Cat, "topic"), (opening.MembershipId, opening.Reason), "the topic's starter opens it");
            var announced = (ConversationStatePayload)_events[
                _events.FindIndex(evt => ReferenceEquals(evt.Payload, opening)) - 1].Payload;
            Assert.AreEqual(("running", "t2", opening.LineId),
                (announced.State, announced.Topic.Id, announced.Floor.LineId),
                "the state announcing a line goes out just before it");
            Assert.That(_events.Select(evt => evt.Seq), Is.Ordered.Ascending.And.Unique);
        }

        [Test]
        public void LossHarness_ADelayedEventIsOvertaken_AndADroppedOneLeavesAGapInTheSeqs()
        {
            CreateServer(30f, Topic("t1", "Why did line 2 stop?"));
            var raised = new List<string>();
            _session.LineStarted += _ => raised.Add("started");
            _session.LineAddressee += _ => raised.Add("addressee");
            _server.DelayTicks = payload => payload is ConversationLineStartedPayload ? 2 : 0;

            Spatial(3f, 4f, 5f);
            Assert.That(_events.Select(evt => evt.Type),
                Is.EqualTo(new[] { "conversation-state", "conversation-line-addressee" }),
                "the line-started is held back");
            Assert.That(raised, Is.Empty, "the addressee waits for its line");

            Pump();
            Assert.AreEqual("conversation-line-started", _events.Last().Type);
            Assert.That(raised, Is.EqualTo(new[] { "started", "addressee" }));
            Assert.AreEqual(1, _session.LateEventCount);

            _server.DelayTicks = null;
            _server.DropFilter = payload => payload is ConversationLineEndedPayload;
            RunUntil(() => LinesStarted.Count == 2);
            Assert.That(LinesEnded, Is.Empty);
            _server.DropFilter = null;
            Run(GroupConversationSession.MissedSeqSeconds);
            Assert.AreEqual(1, _session.MissedEventCount, "the first line's line-ended");
        }

        [Test]
        public void LostLineStarted_TheLineIsStillReported_ThenEnded()
        {
            CreateServer(30f, Topic("t1", "Why did line 2 stop?"));
            var started = new List<ConversationLine>();
            var ended = new List<ConversationLine>();
            _session.LineStarted += started.Add;
            _session.LineEnded += ended.Add;
            _server.DropFilter = payload => payload is ConversationLineStartedPayload { Reason: "topic" };

            Spatial(3f, 4f, 5f);
            RunUntil(() => LinesEnded.Count == 1);
            Run(GroupConversationSession.LineStartGraceSeconds);

            ConversationLine opening = started.First();
            Assert.AreEqual((LinesEnded[0].LineId, Ann), (opening.LineId, opening.SpeakerMembershipId));
            Assert.IsTrue(opening.IsInferred);
            Assert.AreSame(opening, ended.First());
            Assert.AreEqual(ConversationLineStatus.Completed, opening.Status);
        }

        [Test]
        public void LostLineEnded_TheLineClosesOnceTheNextOneHasTheFloor()
        {
            CreateServer(30f, Topic("t1", "Why did line 2 stop?"));
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;
            _server.DropFilter = payload => payload is ConversationLineEndedPayload;

            Spatial(3f, 4f, 5f);
            RunUntil(() => LinesStarted.Count == 2);
            Run(GroupConversationSession.LineEndGraceSeconds);

            Assert.AreEqual((LinesStarted[0].LineId, ConversationLineStatus.Unknown), (ended.Single().LineId, ended.Single().Status));
        }

        [Test]
        public void LongLine_EndsWithinTheLineTimeout_BeforeTheSessionsStallCap()
        {
            CreateServer(30f, Topic("t1", new string('x', 480)));
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;

            Spatial(3f, 4f, 5f);
            double startedAt = _now;
            RunUntil(() => LinesEnded.Count == 1);

            Assert.That(_now - startedAt, Is.LessThanOrEqualTo(20d + FrameSeconds),
                "the server ends every line within line_timeout_seconds (20 s by default)");
            Assert.AreEqual(ConversationLineStatus.Completed, ended.Single().Status, "the session did not have to close it as stalled");
        }

        [Test]
        public void AnswerWhoseLineStartedAndStateAreLost_StaysMutedUntilThePressMuteBound()
        {
            StartRunning();
            _session.BeginPress(Ann);
            Pump();
            _session.ObserveGaze(Ben, 1f);
            _now += 1d;
            _session.EndPress();
            double releasedAt = _now;
            _server.DropFilter = payload => payload is ConversationLineStartedPayload or ConversationStatePayload;
            Pump();
            RunUntil(() => Payloads<ConversationLineAddresseePayload>().Count() == 2);

            Assert.AreEqual(Ben, Payloads<PlayerUtterancePayload>().Single().Queue.Single());
            Assert.IsTrue(_session.IsSuppressed(Ben), "queueing an answer does not prove the interrupted audio stopped");
            Assert.IsTrue(_session.IsSuppressed(Cat));

            Assert.That(_now, Is.LessThan(releasedAt + GroupConversationSession.PressMuteBoundSeconds - 0.25d));
            _now = releasedAt + GroupConversationSession.PressMuteBoundSeconds - 0.25d;
            Pump();
            Assert.IsTrue(_session.IsSuppressed(Ben), "missing replacement evidence keeps the answer muted until the bound");

            _now = releasedAt + GroupConversationSession.PressMuteBoundSeconds;
            Pump();
            Assert.That(_session.MutedMembershipIds, Is.Empty, "lost line and floor events cannot leave playback muted");
        }

        private void CreateServer(float lullSeconds, params GroupConversationTopic[] topics)
        {
            var request = new GroupConversationConnectRequest
            {
                Scene = new GroupConversationScene { Brief = "Factory floor, line 2.", Topics = topics.ToList() },
                Timing = new GroupConversationTimingOverrides { LullSeconds = lullSeconds }
            };
            _server = new SimulatedGroupConversationServer(RoomId, new[] { (Ann, "Ann"), (Ben, "Ben"), (Cat, "Cat") },
                request, evt =>
                {
                    _events.Add(evt);
                    _hub.Publish(evt);
                }, () => _now, answer => _hub.Publish(answer));
            foreach (GroupMember member in _session.Members) _session.NotifyMemberReady(member.MembershipId);
            Pump();
        }

        private void StartRunning()
        {
            CreateServer(30f, Topic("t1", "Why did line 2 stop?"));
            Spatial(3f, 4f, 5f);
        }

        private static GroupConversationTopic Topic(string id, string text, string starter = null) =>
            new() { Id = id, Text = text, StarterCharacterId = starter };

        private void Spatial(float annM, float benM, float catM, float othersToGroupM = 1f)
        {
            _ = _session.SendSpatialUpdateAsync(new SpatialSnapshot(null, new[]
            {
                new SpatialCharacter(Ann, annM, 1f, true),
                new SpatialCharacter(Ben, benM, othersToGroupM, true),
                new SpatialCharacter(Cat, catM, othersToGroupM, true)
            }));
            Pump();
        }

        // Hands the server what the session sent since the last pump, then lets both clocks catch up, as the room
        // ticks its session every frame.
        private void Pump()
        {
            while (_delivered < _sender.Messages.Count) _server.Receive(_sender.Messages[_delivered++]);
            _server.Tick();
            _session.Tick();
        }

        private void Run(double seconds)
        {
            double end = _now + seconds;
            while (_now < end - 1e-9)
            {
                _now += FrameSeconds;
                Pump();
            }
        }

        private void RunUntil(Func<bool> done, double maxSeconds = 60d)
        {
            double end = _now + maxSeconds;
            while (!done())
            {
                Assert.That(_now, Is.LessThan(end), "the conversation never got there");
                _now += FrameSeconds;
                Pump();
            }
        }

        private IEnumerable<T> Payloads<T>() => _events.Select(evt => evt.Payload).OfType<T>();
    }
}
