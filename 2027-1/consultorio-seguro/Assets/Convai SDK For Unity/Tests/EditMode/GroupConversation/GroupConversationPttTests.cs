using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     Push-to-talk in a group conversation (contract §2.3, §2.4, U-1): what a press silences and sends, the hold
    ///     and gaze dwell a release reports, and a coordinator that commits under the press id without waiting for
    ///     the target's answer.
    /// </summary>
    public class GroupConversationPttTests
    {
        private const string RoomId = "room-1";

        private EventHub _hub;
        private List<string> _log;
        private RecordingGroupSender _sender;
        private double _now;
        private GroupConversationSession _session;
        private GroupConversationSession _additionalSession;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _log = new List<string>();
            _sender = new RecordingGroupSender(_log);
            _now = 100d;
            _session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", null),
                new GroupMember("m-adrian", "char-adrian", null),
                new GroupMember("m-ryan", "char-ryan", null)
            }, _sender, new RecordingGroupAudio(_log), _hub, null, () => _now);
        }

        [TearDown]
        public void TearDown()
        {
            _additionalSession?.Dispose();
            _additionalSession = null;
            _session.Dispose();
        }

        [Test]
        public void Press_SilencesEveryMemberThenSendsPlayerSpeechStart()
        {
            string pressId = _session.BeginPress("m-elena");

            Assert.That(_log, Is.EqualTo(new[]
            {
                "silence:char-elena", "silence:char-adrian", "silence:char-ryan", "send:player-speech-start"
            }), "non-targets are silenced too, all before the server hears of the press");
            Assert.That(Guid.TryParse(pressId, out _), Is.True);
            Assert.AreEqual(pressId, _session.ActivePressId);
            AssertData(_sender.Messages.Single(), new JObject
            {
                ["room_session_id"] = RoomId, ["press_id"] = pressId, ["input_membership_id"] = "m-elena"
            });
            Assert.That(_session.MutedMembershipIds, Is.EquivalentTo(new[] { "m-elena", "m-adrian", "m-ryan" }));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"));
        }

        [Test]
        public void Release_ReportsTheHoldAndTheShareOfItTheGazeRestedOnEachMember()
        {
            _session.ObserveGaze("m-adrian", 5f);
            string pressId = _session.BeginPress("m-elena");

            // 1.0 s on Adrian and 0.25 s on nobody during a 1.25 s hold.
            _session.ObserveGaze("m-adrian", 0.5f);
            _session.ObserveGaze(null, 0.25f);
            _session.ObserveGaze("m-adrian", 0.5f);
            _now += 1.25d;
            _session.EndPress();
            _session.ObserveGaze("m-adrian", 5f);

            RTVISendMessageBase end = _sender.Messages.Last();
            Assert.AreEqual("player-speech-end", end.Type);
            JObject data = DataOf(end);
            Assert.AreEqual(RoomId, data.Value<string>("room_session_id"));
            Assert.AreEqual(pressId, data.Value<string>("press_id"));
            Assert.AreEqual(1250, data.Value<int>("held_ms"));
            JArray dwell = (JArray)data["gaze_dwell"];
            Assert.AreEqual(1, dwell.Count, "nobody is not reported, and only frames of the hold count");
            Assert.AreEqual("m-adrian", dwell[0].Value<string>("membership_id"));
            Assert.AreEqual(0.8f, dwell[0].Value<float>("ratio"), 1e-4f);
            Assert.AreEqual("m-adrian", _session.LastPressDwell.Single().MembershipId);
            Assert.IsNull(_session.ActivePressId);
        }

        [Test]
        public void Release_ListsDwellHighestFirst_AndLeavesOutMembersNeverLookedAt()
        {
            _session.BeginPress("m-elena");
            _session.ObserveGaze("m-elena", 0.1f);
            _session.ObserveGaze("m-ryan", 0.3f);
            _session.ObserveGaze("m-elena", 0.1f);
            _now += 0.5d;
            _session.EndPress();

            Assert.That(_session.LastPressDwell.Select(d => d.MembershipId), Is.EqualTo(new[] { "m-ryan", "m-elena" }));
            Assert.That(_session.LastPressDwell.Select(d => d.Ratio), Is.EqualTo(new[] { 0.6f, 0.4f }).Within(1e-4f));
            Assert.That(_session.LastPressDwell.Sum(d => d.Ratio), Is.LessThanOrEqualTo(1f));
        }

        [Test]
        public void Release_CountsFramesMissedDuringTheHoldAsNobody()
        {
            _session.BeginPress("m-elena");
            // Only 0.5 s of a 2 s hold was observed, all of it on Adrian.
            _session.ObserveGaze("m-adrian", 0.5f);
            _now += 2d;
            _session.EndPress();

            Assert.AreEqual("m-adrian", _session.LastPressDwell.Single().MembershipId);
            Assert.AreEqual(0.25f, _session.LastPressDwell.Single().Ratio, 1e-4f);
        }

        [Test]
        public void Release_FramesRunningAheadOfTheHold_StillSumToAtMostOne()
        {
            _session.BeginPress("m-elena");
            _session.ObserveGaze("m-adrian", 0.6f);
            _session.ObserveGaze("m-ryan", 0.5f);
            _now += 1d;
            _session.EndPress();

            Assert.That(_session.LastPressDwell.Sum(d => d.Ratio), Is.EqualTo(1f).Within(1e-4f));
            Assert.AreEqual(0.6f / 1.1f, _session.LastPressDwell[0].Ratio, 1e-4f);
        }

        [Test]
        public void AbortPress_EndsThePressWithNoHoldAndNoDwell()
        {
            string pressId = _session.BeginPress("m-elena");
            _session.ObserveGaze("m-adrian", 0.5f);
            _now += 0.5d;

            _session.AbortPress();
            _session.AbortPress();
            _session.EndPress();

            Assert.That(_sender.Messages.Select(m => m.Type), Is.EqualTo(new[] { "player-speech-start", "player-speech-end" }));
            AssertData(_sender.Messages[1], new JObject
            {
                ["room_session_id"] = RoomId, ["press_id"] = pressId, ["held_ms"] = 0, ["gaze_dwell"] = new JArray()
            });
            Assert.That(_session.LastPressDwell, Is.Empty);
            Assert.IsNull(_session.ActivePressId);
        }

        [Test]
        public void PressWhileAnotherIsHeld_AbortsTheFirst()
        {
            string first = _session.BeginPress("m-elena");
            string second = _session.BeginPress("m-adrian");

            Assert.AreNotEqual(first, second);
            Assert.That(_sender.Messages.Select(m => m.Type),
                Is.EqualTo(new[] { "player-speech-start", "player-speech-end", "player-speech-start" }));
            Assert.AreEqual(first, DataOf(_sender.Messages[1]).Value<string>("press_id"));
            Assert.AreEqual(0, DataOf(_sender.Messages[1]).Value<int>("held_ms"));
            Assert.AreEqual(second, _session.ActivePressId);
        }

        [Test]
        public void Press_KeepsEveryMemberSuppressedUntilItsLineOfTheNewGeneration()
        {
            Publish("conversation-state", new ConversationStatePayload { Seq = 1, Generation = 4, State = "running" });
            _session.BeginPress("m-elena");

            _session.EndPress();

            Publish("conversation-line-started", LineStarted(2, 4, "line-old", "m-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-adrian"), "a line of the cut-off generation stays muted");

            Publish("conversation-line-started", LineStarted(3, 5, "line-new", "m-adrian"));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-elena"));
            Assert.That(_log.Last(), Is.EqualTo("unsilence:char-adrian"));
        }

        [Test]
        public void Press_ARunningStateNamingANewLine_UnmutesItsSpeaker_WhenItsLineStartedWasLost()
        {
            Publish("conversation-state", RunningState(1, 4, "line-old", "m-ryan"));
            _session.BeginPress("m-elena");

            // The service keeps naming the cut line as the floor until its interrupt lands, at the new generation.
            Publish("conversation-state", new ConversationStatePayload
            {
                Seq = 2, Generation = 5, State = "player_turn",
                Floor = new ConversationFloorPayload { LineId = "line-old", MembershipId = "m-ryan" }
            });
            Publish("conversation-state", RunningState(3, 5, "line-old", "m-ryan"));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"), "the line the press cut stays muted");

            _session.EndPress();
            Publish("conversation-state", RunningState(6, 5, "line-new", "m-adrian"));

            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"));
            Assert.That(_log.Last(), Is.EqualTo("unsilence:char-adrian"));
        }

        [Test]
        public void Press_ALineOpenAtThePress_StaysMuted_EvenIfNoStateNamedIt()
        {
            Publish("conversation-line-started", LineStarted(1, 4, "line-old", "m-ryan"));
            _session.BeginPress("m-elena");

            Publish("conversation-state", RunningState(5, 5, "line-old", "m-ryan"));

            Assert.IsTrue(_session.IsSuppressed("char-ryan"));
        }

        private static ConversationStatePayload RunningState(long seq, int generation, string lineId, string speaker) =>
            new()
            {
                Seq = seq, Generation = generation, State = "running",
                Floor = new ConversationFloorPayload { LineId = lineId, MembershipId = speaker }
            };

        [Test]
        public void SendFailure_OfAPressEdge_IsLogged_AndTheReleaseStillGoesOut()
        {
            var logger = new TestLogger();
            var session = _additionalSession = new GroupConversationSession(RoomId,
                new[] { new GroupMember("m-elena", "char-elena", null) }, _sender, new RecordingGroupAudio(_log), _hub,
                logger, () => _now);
            _sender.FailuresLeft = 2;

            session.BeginPress("m-elena");
            session.EndPress();

            Assert.That(_sender.Messages.Select(m => m.Type), Is.EqualTo(new[] { "player-speech-start", "player-speech-end" }));
            string[] warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToArray();
            Assert.AreEqual(2, warnings.Length);
            StringAssert.Contains("player-speech-start", warnings[0]);
            StringAssert.Contains("player-speech-end", warnings[1]);
            Assert.IsNull(session.ActivePressId);
        }

        [Test]
        public void PressStartNotSent_LetsGoOnlyTheMembersThatPressMuted_AndRestoresTheEarlierBar()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            _session.EndPress();
            // The server stepped the first press to generation 5; only Adrian has had a line of it so far.
            Publish("conversation-line-started", LineStarted(2, 5, "line-1", "m-adrian"));
            _log.Clear();
            _sender.FailuresLeft = 1;

            _session.BeginPress("m-elena");

            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3), "a held press stays muted even when its send failed");
            _session.EndPress();

            Assert.That(_log, Is.EqualTo(new[]
            {
                "silence:char-elena", "silence:char-adrian", "silence:char-ryan", "send:player-speech-start",
                "send:player-speech-end", "unsilence:char-adrian"
            }), "Elena and Ryan were already muted by the first press");
            Assert.That(_session.MutedMembershipIds, Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
            Assert.IsNull(_session.ActivePressId);

            Publish("conversation-line-started", LineStarted(3, 5, "line-2", "m-elena"));
            Assert.IsFalse(_session.IsSuppressed("char-elena"), "lines of the first press's generation unmute again");
            Assert.IsTrue(_session.IsSuppressed("char-ryan"));
        }

        [Test]
        public void PressRefused_WithNoAcceptanceWithinTheWindow_LetsEveryoneGo()
        {
            var failures = new List<string>();
            _session.CommandFailed += (type, code, message) => failures.Add(type + ":" + code);
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _session.EndPress();
            _log.Clear();

            Answer(startId, false, code: "coordinator_unavailable");
            _now = 101.25d;
            _session.Tick();
            Assert.That(_log, Is.Empty, "another member's forward may still be accepted");
            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3));
            Assert.That(failures, Is.Empty, "nor is the refusal reported yet");

            _now = 101.5d;
            _session.Tick();
            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-elena", "unsilence:char-adrian", "unsilence:char-ryan" }));
            Assert.That(_session.MutedMembershipIds, Is.Empty);
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
            Assert.That(failures, Is.EqualTo(new[] { "player-speech-start:coordinator_unavailable" }));

            // The server re-answers a late forward; the press is already settled.
            Answer(startId, false, code: "coordinator_unavailable");
            _now += 5d;
            _session.Tick();
            Assert.That(_log, Has.Count.EqualTo(3));
            Assert.That(failures, Has.Count.EqualTo(1));
        }

        [Test]
        public void PressRefused_ThenAcceptedWithinTheWindow_KeepsItsMute()
        {
            var failures = new List<string>();
            _session.CommandFailed += (type, code, message) => failures.Add(type + ":" + code);
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _session.EndPress();
            _log.Clear();

            Answer(startId, false, code: "coordinator_unavailable");
            _now += 1d;
            Answer(startId, true, generation: 5);
            _now += 1d;
            _session.Tick();

            Assert.That(_log, Is.Empty);
            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3));
            Assert.That(failures, Is.Empty, "another member's forward was accepted");
            Publish("conversation-line-started", LineStarted(2, 5, "line-1", "m-adrian"));
            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-adrian" }));
        }

        [Test]
        public void RefusalOfAnEarlierPress_LeavesTheNewerPressMuted()
        {
            var failures = new List<string>();
            _session.CommandFailed += (type, code, message) => failures.Add(type + ":" + code);
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string firstStartId = _sender.Messages.Last().Id;
            // The newer press carries the first one's mute, so undoing it on the first one's answer would let all go.
            _session.BeginPress("m-adrian");
            _log.Clear();

            Answer(firstStartId, false, code: "internal_error");
            _now += 5d;
            _session.Tick();

            Assert.That(_log, Is.Empty);
            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3));
            Assert.That(failures, Is.Empty, "only the newest press's refusal is reported");
        }

        [Test]
        public void TwoPressesRefusedInARow_LetEveryoneGo()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            Answer(_sender.Messages.Last().Id, false, code: "coordinator_unavailable");
            _session.EndPress();
            _now += 1d;
            _session.BeginPress("m-elena");
            _log.Clear();

            Answer(_sender.Messages.Last().Id, false, code: "coordinator_unavailable");
            _session.EndPress();
            _log.Clear();
            _now += 1.5d;
            _session.Tick();

            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-elena", "unsilence:char-adrian", "unsilence:char-ryan" }),
                "the second press is undone together with the first, which it found still unanswered");
            Assert.That(_session.MutedMembershipIds, Is.Empty);
            Publish("conversation-line-started", LineStarted(2, 4, "line-1", "m-adrian"));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
        }

        [Test]
        public void EarlierPressAccepted_AfterARePress_KeepsALineOfItsGenerationMuted()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string firstStartId = _sender.Messages.Last().Id;
            _session.EndPress();
            // Pressed again before the first press was answered: the server cuts generation 5 off for this press.
            _session.BeginPress("m-elena");

            Answer(firstStartId, true, generation: 5);

            _session.EndPress();

            Publish("conversation-line-started", LineStarted(2, 5, "line-1", "m-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-adrian"));
            Publish("conversation-line-started", LineStarted(3, 6, "line-2", "m-adrian"));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
        }

        [Test]
        public void EarlierPressAccepted_ThenTheNewestRefused_LetsEveryoneGo()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string firstStartId = _sender.Messages.Last().Id;
            _session.EndPress();
            _session.BeginPress("m-elena");
            string secondStartId = _sender.Messages.Last().Id;
            Answer(firstStartId, true, generation: 5);
            _session.EndPress();
            _log.Clear();

            Answer(secondStartId, false, code: "coordinator_unavailable");
            _now += 1.5d;
            _session.Tick();

            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-elena", "unsilence:char-adrian", "unsilence:char-ryan" }));
            Assert.That(_session.MutedMembershipIds, Is.Empty);
        }

        [Test]
        public void PressRefused_AfterALineOfItsGeneration_KeepsTheMuteOfTheOthers()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _session.EndPress();
            // A line of generation 5 proves the server stepped the press, whatever one member answers.
            Publish("conversation-line-started", LineStarted(2, 5, "line-1", "m-adrian"));
            _log.Clear();

            Answer(startId, false, code: "coordinator_unavailable");
            _now += 1.5d;
            _session.Tick();

            Assert.That(_log, Is.Empty);
            Assert.That(_session.MutedMembershipIds, Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
            Publish("conversation-line-started", LineStarted(3, 5, "line-2", "m-elena"));
            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-elena" }));
        }

        [Test]
        public void PressAccepted_MutesUntilTheGenerationTheServerSteppedTo()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");

            Answer(_sender.Messages.Last().Id, true, generation: 7);

            Assert.AreEqual(7, _session.Generation);
            _session.EndPress();

            Publish("conversation-line-started", LineStarted(2, 6, "line-1", "m-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-adrian"), "generation 6 was opened before this press");
            Publish("conversation-line-started", LineStarted(3, 7, "line-2", "m-adrian"));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
        }

        [Test]
        public void RapidRePress_KeepsALineOfTheEarlierPressMuted()
        {
            Publish("conversation-state", State(1, 4));
            _session.BeginPress("m-elena");
            Answer(_sender.Messages.Last().Id, true, generation: 5);
            _session.EndPress();
            // Pressed again before any line of generation 5 arrived: the server cuts that line off.
            _session.BeginPress("m-elena");

            _session.EndPress();

            Publish("conversation-line-started", LineStarted(2, 5, "line-1", "m-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-adrian"));
            Publish("conversation-line-started", LineStarted(3, 6, "line-2", "m-adrian"));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
        }

        [Test]
        public void RePress_AnAnswerToTheEarlierPress_StaysMuted_WhileTheNewerPressIsUnsettled()
        {
            Publish("conversation-state", State(1, 4));
            string first = _session.BeginPress("m-elena");
            _session.EndPress();
            // Pressed again before anything of the first press arrived: the server will cut its answer off.
            _session.BeginPress("m-elena");
            _session.EndPress();

            Publish("conversation-line-started", Reply(2, 5, "line-1", "m-ryan", first));
            Publish("conversation-state", RunningState(3, 5, "line-2", "m-adrian"));

            Assert.IsTrue(_session.IsSuppressed("char-ryan"), "it answers the first press");
            Assert.IsTrue(_session.IsSuppressed("char-adrian"), "which generation the second press opened is unknown");
        }

        [Test]
        public void RePress_AfterAnAcceptanceWithNoGeneration_KeepsTheEarlierPressAnswerMuted()
        {
            Publish("conversation-state", State(1, 4));
            string first = _session.BeginPress("m-elena");
            Answer(_sender.Messages.Last().Id, true);
            _session.EndPress();
            string second = _session.BeginPress("m-elena");
            string secondStartId = _sender.Messages.Last().Id;
            _session.EndPress();

            Publish("conversation-line-started", Reply(2, 5, "line-1", "m-ryan", first));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"), "it answers the first press, which the second cut off");

            Answer(secondStartId, true, generation: 6);
            Publish("conversation-line-started", Reply(3, 6, "line-2", "m-ryan", second));
            Assert.IsFalse(_session.IsSuppressed("char-ryan"));
        }

        [Test]
        public void PressWithNoAnswer_LetsEveryMemberPlayAgain_SoonAfterItsRelease()
        {
            var hub = new EventHub(new ImmediateUnityScheduler());
            var logger = new TestLogger();
            var session = _additionalSession = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", null), new GroupMember("m-adrian", "char-adrian", null)
            }, _sender, new RecordingGroupAudio(_log), hub, logger, () => _now);
            var failures = new List<string>();
            session.CommandFailed += (type, code, message) => failures.Add(type);
            session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _now += 1d;
            session.EndPress();
            _log.Clear();

            // The refusal was lost on its way, so nothing settles the press.
            _now += GroupConversationSession.PressMuteBoundSeconds - 0.25d;
            session.Tick();
            Assert.That(_log, Is.Empty);
            Assert.That(session.MutedMembershipIds, Has.Count.EqualTo(2));

            _now += 0.25d;
            session.Tick();
            Assert.That(_log, Is.EquivalentTo(new[] { "unsilence:char-elena", "unsilence:char-adrian" }));
            Assert.That(session.MutedMembershipIds, Is.Empty);
            Assert.AreEqual(1, logger.Entries.Count(e => e.Level == LogLevel.Info && e.Message.Contains("2 members")));

            // Its refusal turning up after all changes nothing.
            hub.Publish(ServerCommandResultReceived.Create("player-speech-start", "error", "", new JObject
                { ["command_id"] = startId, ["ok"] = false, ["code"] = "coordinator_unavailable" }, "", "participant-b"));
            _now += 5d;
            session.Tick();
            Assert.That(_log, Has.Count.EqualTo(2));
            Assert.That(failures, Is.Empty);
        }

        [Test]
        public void HeldPress_StaysMutedThroughNewLinesFloorsUtterancesAndRefusal()
        {
            Publish("conversation-state", State(1, 4));
            string pressId = _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _log.Clear();
            Answer(startId, false, code: "coordinator_unavailable");
            _now += GroupConversationSession.PressRefusalWindowSeconds;
            _session.Tick();
            Publish("conversation-line-started", LineStarted(2, 5, "line-new", "m-adrian"));
            Publish("conversation-state", RunningState(3, 5, "floor-new", "m-ryan"));
            Publish("player-utterance", Utterance(4, 5, pressId, "m-elena"));
            _now += GroupConversationSession.PressMuteBoundSeconds;
            _session.Tick();

            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3));
            Assert.That(_log, Is.Empty, "no inbound event may play member audio over a held press");
            Assert.AreEqual(pressId, _session.ActivePressId);
            _session.EndPress();
            _now += GroupConversationSession.PressMuteBoundSeconds;
            _session.Tick();
            Assert.That(_session.MutedMembershipIds, Is.Empty);
        }

        [Test]
        public void PressMute_IsNotCutShortWhileTheMemberIsHoldingThePress()
        {
            _session.BeginPress("m-elena");
            _now += 30d;
            _session.Tick();

            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PlayerUtterance_KeepsInterruptedAudioSuppressed_UntilANewLineOrFloor(bool lostLineStarted)
        {
            Publish("conversation-state", State(1, 4));
            Publish("conversation-line-started", LineStarted(2, 4, "line-interrupted", "m-adrian"));
            string pressId = _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _now += 0.1d;
            _session.EndPress();
            _log.Clear();

            PlayerUtterancePayload utterance = Utterance(3, 5, pressId, "m-adrian");
            utterance.Queue = new List<string> { "m-ryan" };
            Publish("player-utterance", utterance);

            Assert.That(_log, Is.Empty, "addressing can arrive before the interrupted line has stopped");
            Assert.That(_session.MutedMembershipIds, Has.Count.EqualTo(3), "queued members stay suppressed too");
            Assert.IsFalse(_session.IsPressWindowOpen(), "the utterance still settles the press's speech window");

            // The utterance proves acceptance even when the press acknowledgement was lost.
            Answer(startId, false, code: "coordinator_unavailable");
            _now += GroupConversationSession.PressRefusalWindowSeconds;
            _session.Tick();
            Assert.That(_log, Is.Empty, "a stale refusal must not undo an accepted press");

            if (lostLineStarted)
                Publish("conversation-state", RunningState(4, 5, "line-replacement", "m-adrian"));
            else
                Publish("conversation-line-started", Reply(4, 5, "line-replacement", "m-adrian", pressId));

            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-adrian" }));
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"));
        }

        [TestCase("line-and-floor", false)]
        [TestCase("floor", false)]
        [TestCase("inferred-floor", false)]
        [TestCase("line", false)]
        [TestCase("line-and-floor", true)]
        [TestCase("floor", true)]
        public void NewestPressConfirmation_RestoresReplacementReceivedBeforeIt(string evidence,
            bool startAcknowledgement)
        {
            Publish("conversation-state", State(1, 4));
            string first = _session.BeginPress("m-elena");
            _session.EndPress();
            string newest = _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            _session.EndPress();
            _log.Clear();

            if (evidence == "line" || evidence == "line-and-floor")
                Publish("conversation-line-started", Reply(4, 6, "replacement", "m-adrian", newest));
            if (evidence != "line")
                Publish("conversation-state", RunningState(5, 6, "replacement", "m-adrian"));
            if (evidence == "inferred-floor")
            {
                _now += GroupConversationSession.LineStartGraceSeconds;
                _session.Tick();
            }

            Publish("player-utterance", Utterance(2, 5, first, "m-adrian"));
            Assert.That(_log, Is.Empty, "an earlier press cannot confirm the replacement's generation");
            Assert.IsTrue(_session.IsSuppressed("char-adrian"));

            if (startAcknowledgement)
                Answer(startId, true, generation: 6);
            else
            {
                PlayerUtterancePayload utterance = Utterance(3, 6, newest, "m-adrian");
                utterance.Queue.Add("m-ryan");
                Publish("player-utterance", utterance);
            }

            Assert.That(_log, Is.EqualTo(new[] { "unsilence:char-adrian" }),
                "the known replacement resumes immediately, before the four-second fallback");
            Assert.IsFalse(_session.IsSuppressed("char-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-elena"));
            Assert.IsTrue(_session.IsSuppressed("char-ryan"), "addressing or queueing alone is insufficient");
        }

        [TestCase("earlier-press")]
        [TestCase("cut-floor")]
        [TestCase("ended-line")]
        [TestCase("ended-floor")]
        [TestCase("superseded-line")]
        [TestCase("superseded-floor")]
        public void NewestPressConfirmation_KeepsObsoletePlaybackSuppressed(string evidence)
        {
            Publish("conversation-state", evidence == "cut-floor"
                ? RunningState(1, 4, "replacement", "m-adrian")
                : State(1, 4));
            string first = _session.BeginPress("m-elena");
            _session.EndPress();
            string newest = _session.BeginPress("m-elena");
            _session.EndPress();
            _log.Clear();

            if (evidence == "earlier-press" || evidence.EndsWith("-line"))
                Publish("conversation-line-started", Reply(4, 6, "replacement", "m-adrian",
                    evidence == "earlier-press" ? first : newest));
            Publish("conversation-state", RunningState(5, 6, "replacement", "m-adrian"));
            if (evidence.StartsWith("ended-"))
                Publish("conversation-line-ended", new ConversationLineEndedPayload
                {
                    Seq = 6, LineId = "replacement", MembershipId = "m-adrian", Status = "completed"
                });
            if (evidence.StartsWith("superseded-"))
                Publish("conversation-line-started", Reply(6, 6, "current", "m-ryan", newest));

            Publish("player-utterance", Utterance(3, 6, newest, "m-adrian"));

            Assert.IsTrue(_session.IsSuppressed("char-adrian"));
            Assert.IsTrue(_session.IsSuppressed("char-elena"));
            Assert.That(_log, Is.EqualTo(evidence.StartsWith("superseded-")
                ? new[] { "unsilence:char-ryan" }
                : Array.Empty<string>()));
        }

        [Test]
        public void PlayerUtterance_WithLostReplacementLineAndFloor_RecoversAtThePressMuteBound()
        {
            Publish("conversation-line-started", LineStarted(1, 4, "line-interrupted", "m-adrian"));
            string pressId = _session.BeginPress("m-elena");
            _session.EndPress();
            _log.Clear();
            Publish("player-utterance", Utterance(2, 5, pressId, "m-adrian"));

            _now += GroupConversationSession.PressMuteBoundSeconds - 0.25d;
            _session.Tick();
            Assert.That(_log, Is.Empty);
            Assert.IsTrue(_session.IsSuppressed("char-adrian"));

            _now += 0.25d;
            _session.Tick();
            Assert.That(_session.MutedMembershipIds, Is.Empty);
            Assert.That(_log, Is.EquivalentTo(new[]
                { "unsilence:char-elena", "unsilence:char-adrian", "unsilence:char-ryan" }));
        }

        [Test]
        public void PlayerUtterance_OfAnEarlierPress_UnmutesNobody_WhileTheNewerPressIsUnsettled()
        {
            Publish("conversation-state", State(1, 4));
            string first = _session.BeginPress("m-elena");
            _session.EndPress();
            _session.BeginPress("m-elena");
            _session.EndPress();
            _log.Clear();

            Publish("player-utterance", Utterance(2, 5, first, "m-adrian"));

            Assert.That(_log, Is.Empty);
            Assert.IsTrue(_session.IsSuppressed("char-adrian"));
        }

        [Test]
        public void IsCutOff_MarksTheLinesAPressSilences_AndIsClearedWhenThePressIsUndone()
        {
            var lines = new Dictionary<string, ConversationLine>();
            _session.LineStarted += line => lines[line.LineId] = line;
            Publish("conversation-state", State(1, 4));
            Publish("conversation-line-started", LineStarted(2, 4, "line-playing", "m-ryan"));
            Assert.IsFalse(lines["line-playing"].IsCutOff);

            _session.BeginPress("m-elena");
            string startId = _sender.Messages.Last().Id;
            Assert.IsTrue(lines["line-playing"].IsCutOff, "a press during a line cuts it off");

            Publish("conversation-line-started", LineStarted(3, 4, "line-crossing", "m-adrian"));
            Assert.IsTrue(lines["line-crossing"].IsCutOff, "already on its way when the player pressed");

            _session.EndPress();
            Answer(startId, false, code: "coordinator_unavailable");
            _now += GroupConversationSession.PressRefusalWindowSeconds;
            _session.Tick();

            Assert.IsFalse(lines["line-playing"].IsCutOff, "the server never took the press, so both lines play on");
            Assert.IsFalse(lines["line-crossing"].IsCutOff);
        }

        [Test]
        public void IsCutOff_StaysOnALineAPressCut_AfterTheMuteLapses()
        {
            var lines = new Dictionary<string, ConversationLine>();
            _session.LineStarted += line => lines[line.LineId] = line;
            Publish("conversation-state", State(1, 4));
            Publish("conversation-line-started", LineStarted(2, 4, "line-playing", "m-ryan"));
            _session.BeginPress("m-elena");
            Answer(_sender.Messages.Last().Id, true, generation: 5);
            _session.EndPress();

            _now += GroupConversationSession.PressMuteBoundSeconds;
            _session.Tick();
            Publish("conversation-line-started", LineStarted(3, 5, "line-answer", "m-adrian"));

            Assert.That(_session.MutedMembershipIds, Is.Empty);
            Assert.IsTrue(lines["line-playing"].IsCutOff, "generation 5 passed it by");
            Assert.IsFalse(lines["line-answer"].IsCutOff);
        }

        [Test]
        public void Press_OnADisposedSession_SilencesAndSendsNothing()
        {
            _session.Dispose();

            Assert.IsNull(_session.BeginPress("m-elena"));
            Assert.That(_log, Is.Empty);
            Assert.That(_session.MutedMembershipIds, Is.Empty);
        }

        [Test]
        public void PressWindow_OpensAtThePress_AndClosesTheGraceAfterTheRelease()
        {
            Assert.IsFalse(_session.IsPressWindowOpen(), "with no press, no speech is the player's");

            _session.BeginPress("m-elena");
            _now += 30d;
            Assert.IsTrue(_session.IsPressWindowOpen(), "however long the press is held");

            _session.EndPress();
            double releasedAt = _now;
            Assert.IsNull(_session.ActivePressId);
            _now = releasedAt + 0.8d;
            Assert.IsTrue(_session.IsPressWindowOpen(), "on dev8 the press's stop came 0.76 s after the release");
            _now = releasedAt + GroupConversationSession.PressSpeechGraceSeconds;
            Assert.IsFalse(_session.IsPressWindowOpen());
        }

        [Test]
        public void PressWindow_ClosesAtThePressCommit_NotAtAPendingAnswerOrAnotherPressCommit()
        {
            string pressId = _session.BeginPress("m-elena");
            _session.EndPress();

            AnswerRelease("press-other", "success", new JObject { ["status"] = "committed" });
            AnswerRelease(pressId, "error", new JObject { ["reason"] = "stt_finalization_pending" });
            Assert.IsTrue(_session.IsPressWindowOpen());

            AnswerRelease(pressId, "success", new JObject { ["status"] = "empty" });
            Assert.IsFalse(_session.IsPressWindowOpen());
        }

        [Test]
        public void PressWindow_ClosesAtThePressPlayerUtterance_NotAnotherPressUtterance()
        {
            string pressId = _session.BeginPress("m-elena");
            _session.EndPress();

            Publish("player-utterance", new PlayerUtterancePayload { Seq = 1, Generation = 1, PressId = "press-other" });
            Assert.IsTrue(_session.IsPressWindowOpen());

            Publish("player-utterance", new PlayerUtterancePayload { Seq = 2, Generation = 1, PressId = pressId });
            Assert.IsFalse(_session.IsPressWindowOpen());
        }

        [Test]
        public void PressWindow_OfARePress_StaysOpenThroughTheEarlierPressCommitAndUtterance()
        {
            string first = _session.BeginPress("m-elena");
            _session.EndPress();
            _session.BeginPress("m-elena");

            AnswerRelease(first, "success", new JObject { ["status"] = "committed" });
            Publish("player-utterance", new PlayerUtterancePayload { Seq = 1, Generation = 1, PressId = first });
            _now += 10d;

            Assert.IsTrue(_session.IsPressWindowOpen());
        }

        [Test]
        public async Task Coordinator_CommitsUnderTheGivenReleaseId_AndGoesIdleWithoutAwaitingAnAnswer()
        {
            var commits = new List<string>();
            using var ptt = new PttReleaseCoordinator(
                (participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) =>
                {
                    commits.Add(id);
                    return Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed));
                },
                delay: (ms, ct) => new TaskCompletionSource<bool>().Task);

            Assert.IsTrue(ptt.TryPress("participant-a", false, null, 0, releaseId: "press-1", awaitAnswer: false));
            Assert.AreEqual("press-1", ptt.ReleaseId);
            await ptt.ReleaseAsync();

            Assert.That(commits, Is.EqualTo(new[] { "press-1" }));
            Assert.AreEqual(PttState.Idle, ptt.State, "the server chooses who answers, so nothing waits for the target");
            Assert.IsFalse(ptt.IsBusy);

            // Even under the default policy (interrupt on press, wait for the turn) the next press is accepted at once,
            // whoever is speaking, and interrupts nobody.
            Assert.IsTrue(ptt.TryPress("participant-a", true, () => Assert.Fail("must not interrupt"), 0,
                requireTurnCompletion: true, releaseId: "press-2", awaitAnswer: false));
            Assert.AreEqual("press-2", ptt.ReleaseId);
        }

        [Test]
        public async Task Coordinator_WithTheDefaults_StillMintsAReleaseIdAndAwaitsTheAnswer()
        {
            using var ptt = new PttReleaseCoordinator(
                (participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)),
                delay: (ms, ct) => new TaskCompletionSource<bool>().Task);

            Assert.IsTrue(ptt.TryPress("participant-a", false, null, 0));
            Assert.That(Guid.TryParse(ptt.ReleaseId, out _), Is.True);
            await ptt.ReleaseAsync();

            Assert.AreEqual(PttState.AwaitingBotTurn, ptt.State);
        }

        private void Publish(string type, GroupConversationEventPayload payload)
        {
            payload.RoomSessionId = RoomId;
            _hub.Publish(GroupConversationEventReceived.Create(type, payload.Seq, RoomId, "participant-a", payload));
        }

        // The dev8 answer shape: status, with the command id, ok, code and generation in extras.
        private void Answer(string commandId, bool ok, string code = null, int? generation = null)
        {
            var extras = new JObject { ["command_id"] = commandId, ["ok"] = ok };
            if (code != null) extras["code"] = code;
            if (generation.HasValue) extras["generation"] = generation.Value;
            _hub.Publish(ServerCommandResultReceived.Create("player-speech-start", ok ? "success" : "error",
                ok ? "" : "player-speech-start rejected", extras, "char-adrian", "participant-b"));
        }

        // core-service's answer to a release's force-user-stopped-speaking, which carries the press id as stop_id.
        private void AnswerRelease(string pressId, string status, JObject extras)
        {
            extras["stop_id"] = pressId;
            _hub.Publish(ServerCommandResultReceived.Create("force-user-stopped-speaking", status, "", extras,
                "char-elena", "participant-a"));
        }

        private static ConversationStatePayload State(long seq, int generation) =>
            new() { Seq = seq, Generation = generation, State = "running" };

        private static ConversationLineStartedPayload LineStarted(long seq, int generation, string lineId,
            string membershipId) =>
            new() { Seq = seq, Generation = generation, LineId = lineId, MembershipId = membershipId, Reason = "addressed" };

        private static ConversationLineStartedPayload Reply(long seq, int generation, string lineId,
            string membershipId, string pressId)
        {
            ConversationLineStartedPayload line = LineStarted(seq, generation, lineId, membershipId);
            line.InReplyTo = new ConversationReplyRefPayload { Kind = "player", PressId = pressId };
            return line;
        }

        private static PlayerUtterancePayload Utterance(long seq, int generation, string pressId, string answerer) =>
            new()
            {
                Seq = seq, Generation = generation, PressId = pressId, Mode = "tagged", Reason = "gaze",
                AddressedMembershipIds = new List<string> { answerer }, Queue = new List<string> { answerer }
            };

        private static JObject DataOf(RTVISendMessageBase message) =>
            (JObject)JObject.Parse(JsonConvert.SerializeObject(message))["data"];

        private static void AssertData(RTVISendMessageBase message, JObject expected)
        {
            JObject actual = DataOf(message);
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"{message.Type} was {actual.ToString(Formatting.None)}, expected {expected.ToString(Formatting.None)}");
        }
    }
}
