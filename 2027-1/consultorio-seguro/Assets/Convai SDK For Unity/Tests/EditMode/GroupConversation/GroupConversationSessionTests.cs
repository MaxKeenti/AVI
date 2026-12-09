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
using Convai.Runtime.Core.Async;
using Convai.Runtime.Protocol;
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
    ///     The client side of a group conversation against contract v0.1: when <c>client-ready</c> goes out, how room
    ///     events are ordered, what the commands send, and how lines and refusals surface, including when room events
    ///     are lost or late.
    /// </summary>
    public class GroupConversationSessionTests
    {
        private const string RoomId = "room-1";

        private EventHub _hub;
        private RecordingGroupSender _sender;
        private RecordingGroupAudio _audio;
        private TestLogger _logger;
        private static readonly int RefusalWindowMs = (int)(GroupConversationSession.PressRefusalWindowSeconds * 1000);

        private double _now;
        private List<(int Ms, TaskCompletionSource<bool> Elapsed)> _commandWaits;
        private GroupConversationSession _session;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _sender = new RecordingGroupSender();
            _audio = new RecordingGroupAudio();
            _logger = new TestLogger();
            _now = 100d;
            _commandWaits = new List<(int, TaskCompletionSource<bool>)>();
            _session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", null),
                new GroupMember("m-adrian", "char-adrian", null),
                new GroupMember("m-ryan", "char-ryan", null)
            }, _sender, _audio, _hub, _logger, () => _now, commandDelay: CommandDelay);
        }

        [TearDown]
        public void TearDown() => _session.Dispose();

        [Test]
        public void ClientReady_IsSentOnce_WhenTheLastMemberIsReady()
        {
            int started = 0;
            _session.Started += () => started++;

            _session.NotifyMemberReady("m-elena");
            _session.NotifyMemberReady("m-adrian");
            _session.NotifyMemberReady("m-stranger");
            // The room reports readiness; the event alone does not count a member.
            _hub.Publish(CharacterReady.Create("char-ryan", "participant-c", "m-ryan", "", ""));
            Assert.That(_sender.Types, Is.Empty, "a member is still starting");
            Assert.IsFalse(_session.IsStarted);

            _session.NotifyMemberReady("m-ryan");
            _session.NotifyMemberReady("m-elena");
            _now += 60d;
            _session.Tick();

            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready" }));
            Assert.IsTrue(_session.IsStarted);
            Assert.AreEqual(1, started);
        }

        [Test]
        public void ClientReady_IsSentOnce_WhenTheTimeoutPassesWithMembersStillStarting()
        {
            _session.NotifyMemberReady("m-elena");

            _now = 114.5d;
            _session.Tick();
            Assert.That(_sender.Types, Is.Empty);

            _now = 100d + GroupConversationSession.ClientReadyTimeoutSeconds;
            _session.Tick();
            _session.NotifyMemberReady("m-adrian");
            _session.NotifyMemberReady("m-ryan");
            _session.Tick();

            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready" }));
            Assert.IsTrue(_session.IsStarted);
            Assert.That(_logger.Entries.Count(e => e.Level == LogLevel.Warning), Is.EqualTo(1),
                "sending before every member is ready is worth a warning");
        }

        [Test]
        public void ClientReady_ThatFailsIsResentWithTheSameId_AndStartsOnlyOnceSent()
        {
            int started = 0;
            _session.Started += () => started++;
            _sender.FailuresLeft = 1;

            _session.NotifyMemberReady("m-elena");
            _session.NotifyMemberReady("m-adrian");
            _session.NotifyMemberReady("m-ryan");
            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready" }));
            Assert.IsFalse(_session.IsStarted, "the send failed");
            Assert.AreEqual(0, started);

            _now += GroupConversationSession.ClientReadyRetrySeconds / 2d;
            _session.Tick();
            Assert.AreEqual(1, _sender.Messages.Count, "the retry waits");

            _now += GroupConversationSession.ClientReadyRetrySeconds;
            _session.Tick();
            _session.Tick();

            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready", "client-ready" }));
            Assert.AreEqual(_sender.Messages[0].Id, _sender.Messages[1].Id, "a retry reuses the envelope id");
            Assert.IsTrue(_session.IsStarted);
            Assert.AreEqual(1, started);
        }

        [Test]
        public void RoomEvents_DuplicateSeqIsDropped_AndAnOlderStateNeverReplacesANewerOne()
        {
            var states = new List<ConversationStatePayload>();
            _session.StateChanged += states.Add;

            Publish("conversation-state", State(10, 4, "running"));
            Publish("conversation-state", State(10, 4, "idle"));
            Publish("conversation-state", State(9, 4, "idle"));
            Publish("conversation-state", State(11, 4, "lull"), "room-other");

            Assert.AreEqual(1, states.Count);
            Assert.AreEqual(GroupConversationState.Running, _session.State);
            Assert.AreEqual(10, _session.LastState.Seq);

            // Line events are not snapshots: one older than the newest state still applies.
            var lines = new List<ConversationLine>();
            _session.LineStarted += lines.Add;
            Publish("conversation-line-started", LineStarted(8, 4, "line-1", "m-elena"));
            Publish("conversation-line-started", LineStarted(8, 4, "line-1", "m-elena"));
            Assert.AreEqual(1, lines.Count);

            Publish("conversation-state", State(12, 5, "paused"));
            Assert.AreEqual(GroupConversationState.Paused, _session.State);
            Assert.AreEqual(2, states.Count);

            // A generation seen in player-utterance advances the session's generation too.
            PlayerUtterancePayload heard = null;
            _session.PlayerUtterance += utterance => heard = utterance;
            Publish("player-utterance", new PlayerUtterancePayload { Seq = 13, Generation = 6, PressId = "press-1", Mode = "none" });
            Assert.IsNotNull(heard);
            Assert.AreEqual("press-1", heard.PressId);
            Assert.AreSame(heard, _session.LastPlayerUtterance);
            Assert.AreEqual(6, _session.Generation);
        }

        [Test]
        public void TopicChanges_BeforeClientReady_FailWithoutSending()
        {
            Assert.AreEqual(ServerCommandStatus.Refused, _session.NextTopicAsync().AsTask().Result.Status);
            Assert.AreEqual("conversation_not_started", _session.SetTopicAsync("topic", "A topic").AsTask().Result.Reason);
            Assert.That(_sender.Messages, Is.Empty);
            Assert.That(_logger.Entries.Count(e => e.Level == LogLevel.Warning), Is.EqualTo(2));
        }

        [Test]
        public void NewerLine_MarksThePreviousLineSupersededBeforeItsEndGraceElapses()
        {
            ConversationLine lateAddressed = null;
            _session.LineAddressee += line => lateAddressed = line;
            Publish("conversation-line-started", LineStarted(1, 4, "old", "m-elena"));
            Publish("conversation-line-started", LineStarted(2, 4, "new", "m-adrian"));
            Publish("conversation-line-addressee", Addressee(3, "old", "player"));

            Assert.IsNotNull(lateAddressed);
            Assert.IsFalse(lateAddressed.HasEnded, "its real end still gets a chance to arrive");
            Assert.IsTrue(lateAddressed.IsSuperseded, "gaze must not react to a late addressee of the former speaker");
            Assert.IsTrue(_session.TryGetLine("new", out ConversationLine current));
            Assert.IsFalse(current.IsSuperseded);
        }

        [Test]
        public void FloorWithoutLineEvents_InfersItsStart_ThenClosesItWhenTheFloorMoves()
        {
            var events = new List<string>();
            _session.LineStarted += line => events.Add("start:" + line.LineId);
            _session.LineEnded += line => events.Add("end:" + line.LineId);
            ConversationStatePayload state = State(1, 4, "running");
            state.Floor = new ConversationFloorPayload { LineId = "lost", MembershipId = "m-elena" };
            Publish("conversation-state", state);
            _now += GroupConversationSession.LineStartGraceSeconds;
            _session.Tick();

            Assert.That(events, Is.EqualTo(new[] { "start:lost" }));
            Assert.IsTrue(_session.TryGetLine("lost", out ConversationLine line));
            Assert.IsTrue(line.IsInferred);
            Assert.AreEqual("m-elena", line.SpeakerMembershipId);
            Publish("conversation-state", State(2, 4, "lull"));
            _now += GroupConversationSession.LineEndGraceSeconds;
            _session.Tick();

            Assert.That(events, Is.EqualTo(new[] { "start:lost", "end:lost" }));
            Assert.AreEqual(ConversationLineStatus.Unknown, line.Status);
        }

        [Test]
        public void EvictedAndDisposedLines_EndOnce_AndLateEventsDoNotRestartAnEvictedLine()
        {
            var starts = new List<string>();
            var ends = new List<string>();
            _session.LineStarted += line => starts.Add(line.LineId);
            _session.LineEnded += line => ends.Add(line.LineId);
            for (int i = 1; i <= 40; i++)
                Publish("conversation-line-started", LineStarted(i, 1, "line-" + i, "m-elena"));

            Assert.That(ends, Has.Count.EqualTo(8), "capacity eviction closes an open line");
            Publish("conversation-line-ended", new ConversationLineEndedPayload
            {
                Seq = 41, LineId = "line-1", MembershipId = "m-elena", Status = "completed"
            });
            Publish("conversation-line-started", LineStarted(42, 1, "line-1", "m-elena"));
            _session.Dispose();
            _session.Dispose();

            Assert.That(starts, Has.Count.EqualTo(40));
            Assert.That(ends, Is.EquivalentTo(starts));
            Assert.That(ends.Distinct().Count(), Is.EqualTo(40));
        }

        [Test]
        public async Task ConversationControl_SendsContractJsonWithTheRoomSession()
        {
            StartSession();
            _sender.Messages.Clear();

            await AcknowledgeLatest(_session.PauseAsync());
            await AcknowledgeLatest(_session.SetTopicAsync("alarm", "The alarm near line 2", "m-adrian"));
            await AcknowledgeLatest(_session.NextTopicAsync());

            AssertData(_sender.Messages[0], "conversation-control",
                new JObject { ["room_session_id"] = RoomId, ["action"] = "pause" });
            AssertData(_sender.Messages[1], "conversation-control", new JObject
            {
                ["room_session_id"] = RoomId,
                ["action"] = "set-topic",
                ["topic"] = new JObject
                {
                    ["id"] = "alarm", ["text"] = "The alarm near line 2", ["starter_character_id"] = "m-adrian"
                }
            });
            AssertData(_sender.Messages[2], "conversation-control",
                new JObject { ["room_session_id"] = RoomId, ["action"] = "next-topic" });
            Assert.That(_sender.Messages.Select(m => m.Id).Distinct().Count(), Is.EqualTo(3), "every command has a fresh id");
        }

        [Test]
        public async Task SpatialUpdates_NumberTheirOwnSeqFromOne()
        {
            var snapshot = new SpatialSnapshot("m-adrian", new[] { new SpatialCharacter("m-adrian", 2f, 1f, true) });

            await _session.SendSpatialUpdateAsync(snapshot);
            await _session.SendSpatialUpdateAsync(snapshot);

            Assert.That(_sender.Messages.Select(m => DataOf(m).Value<long>("seq")), Is.EqualTo(new[] { 1L, 2L }));
            Assert.That(_sender.Messages.Select(m => DataOf(m).Value<string>("room_session_id")),
                Is.All.EqualTo(RoomId));
        }

        [Test]
        public void Line_StartedAddresseeAndEnded_UpdateOneLineInPlace()
        {
            ConversationLine started = null, addressed = null, ended = null;
            _session.LineStarted += line => started = line;
            _session.LineAddressee += line => addressed = line;
            _session.LineEnded += line => ended = line;

            var startedPayload = LineStarted(1, 4, "line-1", "m-adrian");
            startedPayload.Reason = "handoff";
            startedPayload.InReplyTo = new ConversationReplyRefPayload { Kind = "line", LineId = "line-0" };
            Publish("conversation-line-started", startedPayload);
            Assert.AreEqual(ConversationAddresseeKind.Unknown, started.AddresseeKind);
            Assert.IsFalse(started.HasEnded);

            Publish("conversation-line-addressee", new ConversationLineAddresseePayload
            {
                Seq = 2, LineId = "line-1",
                Addressee = new ConversationAddresseePayload { Kind = "character", MembershipId = "m-ryan" }
            });
            Publish("conversation-line-ended", new ConversationLineEndedPayload
            {
                Seq = 3, LineId = "line-1", MembershipId = "m-adrian", Status = "completed", Text = "Ryan, the valve?"
            });
            Publish("conversation-line-ended", new ConversationLineEndedPayload
                { Seq = 4, LineId = "line-unknown", Status = "completed" });

            Assert.AreSame(started, addressed);
            Assert.AreSame(started, ended);
            Assert.AreEqual("line-1", ended.LineId);
            Assert.AreEqual("m-adrian", ended.SpeakerMembershipId);
            Assert.AreEqual(ConversationLineReason.Handoff, ended.Reason);
            Assert.AreEqual(4, ended.Generation);
            Assert.AreEqual(ConversationReplyToKind.Line, ended.InReplyToKind);
            Assert.AreEqual("line-0", ended.InReplyToLineId);
            Assert.AreEqual(ConversationAddresseeKind.Character, ended.AddresseeKind);
            Assert.AreEqual("m-ryan", ended.AddresseeMembershipId);
            Assert.AreEqual(ConversationLineStatus.Completed, ended.Status);
            Assert.AreEqual("Ryan, the valve?", ended.Text);
            Assert.IsTrue(ended.HasEnded);
            Assert.That(_audio.Calls, Is.Empty, "nobody was muted, so nobody is unmuted");
        }

        [Test]
        public void Line_AddresseeAndEndedThatOvertakeLineStarted_ApplyOnceItArrives()
        {
            var raised = new List<string>();
            ConversationLine line = null;
            _session.LineStarted += l => { raised.Add("started"); line = l; };
            _session.LineAddressee += _ => raised.Add("addressee");
            _session.LineEnded += _ => raised.Add("ended");

            // Sent through different participants, the ended and addressee events both beat their line-started.
            Publish("conversation-line-ended", new ConversationLineEndedPayload
                { Seq = 3, LineId = "line-1", MembershipId = "m-adrian", Status = "completed", Text = "Ryan?" });
            Publish("conversation-line-addressee", new ConversationLineAddresseePayload
            {
                Seq = 2, LineId = "line-1",
                Addressee = new ConversationAddresseePayload { Kind = "character", MembershipId = "m-ryan" }
            });
            Assert.That(raised, Is.Empty);

            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-adrian"));

            Assert.That(raised, Is.EqualTo(new[] { "started", "addressee", "ended" }));
            Assert.AreEqual("m-ryan", line.AddresseeMembershipId);
            Assert.AreEqual(ConversationLineStatus.Completed, line.Status);
            Assert.IsTrue(line.HasEnded);
        }

        [Test]
        public void RefusedGroupCommand_RaisesCommandFailedWithItsCode()
        {
            var failures = new List<(string Type, string Code, string Message)>();
            _session.CommandFailed += (type, code, message) => failures.Add((type, code, message));

            // How the room reports a refusal (status error, extras.code), relayed by another member's actor.
            _hub.Publish(ServerCommandResultReceived.Create("conversation-control", "error", "No conversation yet.",
                new JObject { ["code"] = "conversation_not_running" }, "", "participant-b"));
            _hub.Publish(ServerCommandResultReceived.Create("scene-event", "success", "", null, "", "participant-a"));
            _hub.Publish(ServerCommandResultReceived.Create("interrupt-bot", "error", "", null, "", "participant-a"));

            Assert.That(failures, Is.EqualTo(new[]
                { ("conversation-control", "conversation_not_running", "No conversation yet.") }));
        }

        [Test]
        public async Task Command_RequiresItsEnvelopeIdAndType_AndAcceptsAnotherParticipantsSuccessAfterARefusal()
        {
            StartSession();
            IConvaiOperation<ServerCommandResult> command = _session.NextTopicAsync();
            RTVISendMessageBase message = _sender.Messages.Last();
            AnswerCommand(message, true, commandId: "another-clients-command");
            AnswerCommand(message, true, commandType: "scene-event");
            Assert.IsFalse(command.IsCompleted);
            AnswerCommand(message, false, "coordinator_unavailable");
            Assert.That(PendingCommandWaits(), Is.EqualTo(new[] { RefusalWindowMs }),
                "the refusal leaves a window for another participant's answer");
            Assert.IsFalse(command.IsCompleted, "another participant may still report acceptance");
            AnswerCommand(message, true);
            Assert.IsTrue(command.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Succeeded, command.AsTask().Result.Status);

            var failures = new List<string>();
            _session.CommandFailed += (type, code, text) => failures.Add(code);
            AnswerCommand(message, false, "late_refusal");
            await ElapseCommandWaits(RefusalWindowMs);
            Assert.That(failures, Is.Empty, "late echoes cannot reverse the command result");
        }

        [Test]
        public async Task Command_RefusalTimeoutSendFailureAndDisconnectHaveDistinctResults()
        {
            StartSession();
            IConvaiOperation<ServerCommandResult> refused = _session.PauseAsync();
            AnswerCommand(_sender.Messages.Last(), false, "invalid_state");
            await ElapseCommandWaits(RefusalWindowMs);
            Assert.IsTrue(refused.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Failed, refused.AsTask().Result.Status);
            Assert.AreEqual("invalid_state", refused.AsTask().Result.Reason);

            IConvaiOperation<ServerCommandResult> unanswered = _session.NextTopicAsync();
            await ElapseCommandWaits(ServerCommandTracker.GroupAnswerTimeoutMs);
            Assert.IsTrue(unanswered.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Unanswered, unanswered.AsTask().Result.Status);

            _sender.FailuresLeft = 1;
            IConvaiOperation<ServerCommandResult> failedSend = _session.NextTopicAsync();
            Assert.IsTrue(failedSend.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.NotConnected, failedSend.AsTask().Result.Status,
                "a transport failure can go through after a reconnect");
            Assert.AreEqual("send_failed", failedSend.AsTask().Result.Reason);

            IConvaiOperation<ServerCommandResult> disconnected = _session.SendSceneEventAsync("The alarm rings.", true);
            _session.Dispose();
            Assert.IsTrue(disconnected.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.Unanswered, disconnected.AsTask().Result.Status);
            Assert.IsTrue(disconnected.AsTask().Result.WasSent,
                "disconnect cannot establish whether the server applied a command already sent");
            Assert.AreEqual("session_closed", disconnected.AsTask().Result.Reason);
        }

        [TestCase(typeof(ArgumentException), ServerCommandStatus.Refused, "payload_too_large")]
        [TestCase(typeof(ObjectDisposedException), ServerCommandStatus.NotConnected, "session_closed")]
        [TestCase(typeof(InvalidOperationException), ServerCommandStatus.NotConnected, "send_failed")]
        public void CommandSendFailure_SaysWhetherSendingAgainCanHelp(Type exceptionType, ServerCommandStatus status,
            string reason)
        {
            var exception = (Exception)Activator.CreateInstance(exceptionType, "not sent");
            var tracker = new GroupConversationCommandTracker(_ => Task.FromException(exception), _logger, CommandDelay);

            ServerCommandResult result = tracker
                .Track(new RTVIConversationControl(RoomId, "next-topic"), sendImmediately: true).AsTask().Result;

            Assert.AreEqual((status, reason), (result.Status, result.Reason));
            Assert.IsFalse(result.WasSent);
        }

        [Test]
        public async Task UnawaitedCommand_ThatIsRefusedOrUnanswered_LogsOneWarningWithItsCode()
        {
            StartSession();
            _session.PauseAsync();
            RTVISendMessageBase pause = _sender.Messages.Last();
            // Every member forwards the command, so the refusal can come twice.
            AnswerCommand(pause, false, "conversation_not_running");
            AnswerCommand(pause, false, "conversation_not_running");
            await ElapseCommandWaits(RefusalWindowMs);
            _session.SendSceneEventAsync("The alarm rings.", true);
            await ElapseCommandWaits(ServerCommandTracker.GroupAnswerTimeoutMs);

            string[] warnings = _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)
                .ToArray();
            Assert.AreEqual(2, warnings.Length);
            StringAssert.Contains("conversation-control", warnings[0]);
            StringAssert.Contains("code=conversation_not_running", warnings[0]);
            StringAssert.Contains("scene-event", warnings[1]);
            StringAssert.Contains("code=command_timeout", warnings[1]);
            Assert.That(warnings, Has.None.Contains("alarm"), "what the command said is never logged");
        }

        [Test]
        public void CommandCancellation_DropsAHeldCommand_AndIgnoresAnAlreadySentCommandsAnswer()
        {
            IConvaiOperation<ServerCommandResult> held = _session.PauseAsync();
            held.Cancel();
            StartSession();
            Assert.IsTrue(held.IsCanceled);
            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready" }));

            IConvaiOperation<ServerCommandResult> sent = _session.NextTopicAsync();
            RTVISendMessageBase message = _sender.Messages.Last();
            sent.Cancel();
            AnswerCommand(message, true);
            Assert.IsTrue(sent.IsCanceled, "cancellation stops waiting; it cannot revoke a command already sent");
            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready", "conversation-control" }));
        }

        [Test]
        public void PauseOrResume_BeforeClientReady_IsHeld_AndOnlyTheNewestIsSentRightAfterIt()
        {
            var sentAtStart = new List<string>();
            _session.Started += () => sentAtStart.AddRange(_sender.Types);

            IConvaiOperation<ServerCommandResult> pause = _session.PauseAsync();
            IConvaiOperation<ServerCommandResult> resume = _session.ResumeAsync();
            IConvaiOperation<ServerCommandResult> pauseAgain = _session.PauseAsync();
            Assert.That(_sender.Types, Is.Empty, "the server refuses conversation-control before client-ready");
            Assert.AreEqual("superseded", pause.AsTask().Result.Reason);
            Assert.AreEqual("superseded", resume.AsTask().Result.Reason);
            Assert.IsFalse(pauseAgain.IsCompleted);

            StartSession();

            Assert.That(_sender.Types, Is.EqualTo(new[] { "client-ready", "conversation-control" }));
            Assert.AreEqual("pause", DataOf(_sender.Messages[1]).Value<string>("action"));
            Assert.That(sentAtStart, Is.EqualTo(new[] { "client-ready", "conversation-control" }),
                "it goes out before Started is raised");
            Assert.IsFalse(pauseAgain.IsCompleted, "sending alone is not the server's acceptance");
            AcknowledgeLatest(pauseAgain);
            Assert.AreEqual(ServerCommandStatus.Succeeded, pauseAgain.AsTask().Result.Status);
        }

        [Test]
        public void PauseHeldBeforeClientReady_ReturnsNotConnected_WhenTheSessionEndsFirst()
        {
            IConvaiOperation<ServerCommandResult> pause = _session.PauseAsync();

            _session.Dispose();

            Assert.IsTrue(pause.IsCompleted);
            Assert.AreEqual(ServerCommandStatus.NotConnected, pause.AsTask().Result.Status);
            Assert.IsFalse(pause.AsTask().Result.WasSent);
            Assert.That(_sender.Types, Is.Empty);
        }

        [Test]
        public void ThrowingListener_StillLetsTheParkedAddresseeAndEndReachTheOthers()
        {
            var raised = new List<string>();
            _session.LineStarted += _ => throw new InvalidOperationException("listener bug");
            _session.LineStarted += _ => raised.Add("started");
            _session.LineAddressee += _ => raised.Add("addressee");
            _session.LineEnded += _ => raised.Add("ended");

            Publish("conversation-line-ended", Ended(3, "line-1", "m-adrian"));
            Publish("conversation-line-addressee", Addressee(2, "line-1", "player"));
            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-adrian"));

            Assert.That(raised, Is.EqualTo(new[] { "started", "addressee", "ended" }));
            LogEntry error = _logger.Entries.Single(e => e.Level == LogLevel.Error);
            Assert.AreEqual("listener bug", error.Exception?.Message);
        }

        [Test]
        public void Line_WhoseLineStartedIsLost_IsReportedFromItsLaterEvents_OnceTheGracePasses()
        {
            var raised = new List<string>();
            ConversationLine line = null;
            _session.LineStarted += l =>
            {
                raised.Add("started");
                line = l;
            };
            _session.LineAddressee += _ => raised.Add("addressee");
            _session.LineEnded += _ => raised.Add("ended");

            Publish("conversation-line-addressee", Addressee(2, "line-1", "player"));
            Publish("conversation-line-ended", Ended(3, "line-1", "m-adrian"));
            _now += GroupConversationSession.LineStartGraceSeconds - 0.25d;
            _session.Tick();
            Assert.That(raised, Is.Empty, "the line-started may still be on its way");

            _now += 0.25d;
            _session.Tick();
            Assert.That(raised, Is.EqualTo(new[] { "started", "addressee", "ended" }));
            Assert.IsTrue(line.IsInferred);
            Assert.AreEqual(("line-1", "m-adrian", ConversationAddresseeKind.Player, ConversationLineStatus.Completed),
                (line.LineId, line.SpeakerMembershipId, line.AddresseeKind, line.Status));
            Assert.AreEqual(ConversationLineReason.Unknown, line.Reason);

            // The late line-started fills in what was missing and raises nothing.
            ConversationLineStartedPayload late = LineStarted(1, 4, "line-1", "m-adrian");
            late.Reason = "addressed";
            late.InReplyTo = new ConversationReplyRefPayload { Kind = "player", PressId = "press-1" };
            Publish("conversation-line-started", late);
            _now += 60d;
            _session.Tick();

            Assert.That(raised, Has.Count.EqualTo(3));
            Assert.AreEqual((ConversationLineReason.Addressed, ConversationReplyToKind.Player, "press-1"), (line.Reason, line.InReplyToKind, line.InReplyToPressId));
            Assert.AreEqual(ConversationLineStatus.Completed, line.Status);
        }

        [Test]
        public void Line_WhoseLineStartedIsLost_TakesItsSpeakerFromTheFloor_AndAnUnnamedOneIsDropped()
        {
            var started = new List<ConversationLine>();
            _session.LineStarted += started.Add;

            Publish("conversation-state", RunningState(5, 4, "line-1", "m-ryan"));
            Publish("conversation-line-addressee", Addressee(7, "line-1", "character", "m-elena"));
            Publish("conversation-line-addressee", Addressee(8, "line-other", "everyone"));
            _now += GroupConversationSession.LineStartGraceSeconds;
            _session.Tick();

            ConversationLine line = started.Single();
            Assert.AreEqual(("line-1", "m-ryan", 4, "m-elena"),
                (line.LineId, line.SpeakerMembershipId, line.Generation, line.AddresseeMembershipId));
            Assert.IsTrue(line.IsInferred);
            Assert.IsFalse(line.HasEnded);
        }

        [Test]
        public void Line_WhoseStateArrivesBeforeItsLineStarted_IsReportedOnce_WithItsReason()
        {
            var started = new List<ConversationLine>();
            _session.LineStarted += started.Add;

            Publish("conversation-state", RunningState(1, 4, "line-1", "m-ryan"));
            _now += 1d;
            _session.Tick();
            Publish("conversation-line-started", LineStarted(2, 4, "line-1", "m-ryan"));
            _now += 10d;
            _session.Tick();

            Assert.AreEqual(ConversationLineReason.Volunteered, started.Single().Reason);
            Assert.IsFalse(started.Single().IsInferred);
        }

        [Test]
        public void Line_WhoseLineEndedIsLost_ClosesOnceANewerLineStarts_AndItsGracePasses()
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;

            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-elena"));
            Publish("conversation-line-started", LineStarted(3, 4, "line-2", "m-adrian"));
            _now += GroupConversationSession.LineEndGraceSeconds - 0.25d;
            _session.Tick();
            Assert.That(ended, Is.Empty, "its line-ended may still be on its way");

            _now += 0.25d;
            _session.Tick();
            ConversationLine line = ended.Single();
            Assert.AreEqual(("line-1", ConversationLineStatus.Unknown), (line.LineId, line.Status));
            Assert.IsNull(line.Text);
            Assert.IsTrue(line.HasEnded);

            // The lost end turns up after all: it fills in the outcome without a second LineEnded.
            Publish("conversation-line-ended", Ended(2, "line-1", "m-elena", "Hello."));
            Assert.That(ended, Has.Count.EqualTo(1));
            Assert.AreEqual((ConversationLineStatus.Completed, "Hello."), (line.Status, line.Text));
        }

        [Test]
        public void Line_WhoseEndArrivesAfterTheNextLineStarted_WithinTheGrace_EndsWithIt()
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;

            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-elena"));
            Publish("conversation-line-started", LineStarted(3, 4, "line-2", "m-adrian"));
            _now += 1d;
            Publish("conversation-line-ended", Ended(2, "line-1", "m-elena"));
            _now += 10d;
            _session.Tick();

            Assert.AreEqual(("line-1", ConversationLineStatus.Completed), (ended.Single().LineId, ended.Single().Status));
        }

        [TestCase("lull", null)]
        [TestCase("running", null)]
        [TestCase("running", "line-2")]
        public void Line_ClosesWhenANewerStateShowsItIsOver(string state, string floorLineId)
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;
            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-elena"));

            Publish("conversation-state", RunningState(3, 4, "line-1", "m-elena"));
            Publish("conversation-state", new ConversationStatePayload
            {
                Seq = 5, Generation = 4, State = state,
                Floor = floorLineId != null ? new ConversationFloorPayload { LineId = floorLineId, MembershipId = "m-ryan" } : null
            });
            _now += GroupConversationSession.LineEndGraceSeconds;
            _session.Tick();

            Assert.AreEqual(("line-1", ConversationLineStatus.Unknown), (ended.Single().LineId, ended.Single().Status));
        }

        [Test]
        public void Line_StillOnTheFloor_StaysOpen()
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;
            Publish("conversation-line-started", LineStarted(2, 4, "line-1", "m-elena"));

            // A state older than the line says nothing about it, and a newer one names it as the floor.
            Publish("conversation-state", new ConversationStatePayload { Seq = 1, Generation = 4, State = "lull" });
            Publish("conversation-state", RunningState(3, 4, "line-1", "m-elena"));
            _now += 10d;
            _session.Tick();

            Assert.That(ended, Is.Empty);
        }

        [Test]
        public void Line_APlayerTurnStillNamesAsTheFloor_StaysOpenForItsInterruptedEnd()
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;
            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-elena"));

            // A press cut the line; the service names it as the floor until its interrupt lands.
            Publish("conversation-state", new ConversationStatePayload
            {
                Seq = 2, Generation = 5, State = "player_turn",
                Floor = new ConversationFloorPayload { LineId = "line-1", MembershipId = "m-elena" }
            });
            _now += GroupConversationSession.LineEndGraceSeconds + 0.5d;
            _session.Tick();
            Assert.That(ended, Is.Empty, "its interrupted end may still be on its way");

            Publish("conversation-line-ended", new ConversationLineEndedPayload
            {
                Seq = 3, LineId = "line-1", MembershipId = "m-elena", Status = "interrupted", Text = "Well, I"
            });

            ConversationLine line = ended.Single();
            Assert.AreEqual(("line-1", ConversationLineStatus.Interrupted, "Well, I"), (line.LineId, line.Status, line.Text));
        }

        [Test]
        public void Line_InARoomThatStallsMidLine_ClosesAfterTheServiceLineCapAndAWarning()
        {
            var ended = new List<ConversationLine>();
            _session.LineEnded += ended.Add;
            _session.LineTimeoutSeconds = 5d;
            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-elena"));

            // Since round 5 a line whose audio keeps playing runs past Line Timeout, up to the service's cap.
            _now += 5d + GroupConversationSession.LineTimeoutMarginSeconds;
            _session.Tick();
            Assert.That(ended, Is.Empty, "a long line still playing stays open past Line Timeout");

            _now += GroupConversationSession.ServiceLineHardCapSeconds - 5d - 0.25d;
            _session.Tick();
            Assert.That(ended, Is.Empty);

            _now += 0.25d;
            _session.Tick();
            _session.Tick();
            Assert.AreEqual(ConversationLineStatus.Unknown, ended.Single().Status);
            Assert.That(_logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("line-1")),
                Is.EqualTo(1));
        }

        [Test]
        public void LateLineStarted_IsSuperseded_AndStartsAlreadyEnded_WhenItsEndOvertookIt()
        {
            var started = new List<(ConversationLine Line, bool EndedAtStart)>();
            _session.LineStarted += line => started.Add((line, line.HasEnded));

            Publish("conversation-line-started", LineStarted(62, 4, "line-2", "m-adrian"));
            Publish("conversation-line-ended", Ended(61, "line-1", "m-elena"));
            Publish("conversation-line-started", LineStarted(58, 4, "line-1", "m-elena"));

            Assert.That(started.Select(s => s.Line.LineId), Is.EqualTo(new[] { "line-2", "line-1" }));
            Assert.IsFalse(started[0].Line.IsSuperseded);
            Assert.IsTrue(started[1].Line.IsSuperseded, "line-2 had already started");
            Assert.IsTrue(started[1].EndedAtStart, "its end arrived first");
        }

        [Test]
        public void Addressee_OlderThanTheOneApplied_IsIgnored()
        {
            var addressees = new List<string>();
            _session.LineAddressee += line => addressees.Add(line.AddresseeMembershipId);
            Publish("conversation-line-started", LineStarted(1, 4, "line-1", "m-adrian"));

            // A vocative correction re-aims the line; the first addressee arrives last.
            Publish("conversation-line-addressee", Addressee(3, "line-1", "character", "m-ryan"));
            Publish("conversation-line-addressee", Addressee(2, "line-1", "character", "m-elena"));

            Assert.That(addressees, Is.EqualTo(new[] { "m-ryan" }));
        }

        [Test]
        public void PlayerUtterance_FromAnEarlierPress_ArrivingLate_StillFires_ButDoesNotReplaceTheNewest()
        {
            var heard = new List<string>();
            _session.PlayerUtterance += utterance => heard.Add(utterance.PressId);

            Publish("player-utterance", new PlayerUtterancePayload { Seq = 5, Generation = 6, PressId = "press-2" });
            Publish("player-utterance", new PlayerUtterancePayload { Seq = 3, Generation = 5, PressId = "press-1" });

            Assert.That(heard, Is.EqualTo(new[] { "press-2", "press-1" }));
            Assert.AreEqual("press-2", _session.LastPlayerUtterance.PressId);
        }

        [Test]
        public void RefusedGroupCommand_IsReportedOncePerCommand_AndNeverForACharacterContextUpdate()
        {
            var failures = new List<string>();
            _session.CommandFailed += (type, code, message) => failures.Add(type + ":" + code);

            Refuse("scene-event", "cmd-1", "participant-a");
            // Every member forwards the command, and the server answers a late forward again.
            Refuse("scene-event", "cmd-1", "participant-b");
            Refuse("scene-event", "cmd-2", "participant-a");
            // Its own operation reports this refusal.
            Refuse("character-context-update", "cmd-3", "participant-a");

            Assert.That(failures, Is.EqualTo(new[] { "scene-event:invalid_message", "scene-event:invalid_message" }));
        }

        [Test]
        public void SeqGaps_CountLateEvents_AndMissedOnes_OnceTheyHaveStayedMissing()
        {
            StartSession();
            Publish("conversation-state", State(1, 4, "running"));
            Publish("conversation-state", State(2, 4, "running"));
            Publish("conversation-state", State(6, 4, "running"));
            Publish("player-utterance", new PlayerUtterancePayload { Seq = 4, Generation = 4, PressId = "press-1" });
            Assert.AreEqual(1, _session.LateEventCount);

            _now += GroupConversationSession.MissedSeqSeconds - 0.25d;
            _session.Tick();
            Assert.AreEqual(0, _session.MissedEventCount, "they may still arrive");
            Assert.IsNull(_session.LastMissedSeqs);

            _now += 0.25d;
            _session.Tick();
            Assert.AreEqual(2, _session.MissedEventCount);
            Assert.AreEqual((5L, 5L), _session.LastMissedSeqs);
            string[] warnings = _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)
                .ToArray();
            Assert.AreEqual(2, warnings.Length, "one per run of missing seqs");
            StringAssert.Contains("seq 3 ", warnings[0]);
            StringAssert.Contains("seq 5 ", warnings[1]);
            StringAssert.Contains("conversation-state", warnings[1]);

            // A seq that arrives after it was counted missed changes nothing.
            Publish("conversation-state", State(3, 4, "running"));
            Assert.AreEqual((1, 2), (_session.LateEventCount, _session.MissedEventCount));
        }

        private void StartSession()
        {
            foreach (GroupMember member in _session.Members) _session.NotifyMemberReady(member.MembershipId);
        }

        private void Refuse(string type, string commandId, string participantId) =>
            _hub.Publish(ServerCommandResultReceived.Create(type, "error", "Refused.",
                new JObject { ["code"] = "invalid_message", ["command_id"] = commandId }, "", participantId));

        private void Publish(string type, GroupConversationEventPayload payload, string roomSessionId = RoomId)
        {
            payload.RoomSessionId = roomSessionId;
            _hub.Publish(GroupConversationEventReceived.Create(type, payload.Seq, roomSessionId, "participant-a",
                payload));
        }

        private static ConversationStatePayload State(long seq, int generation, string state) =>
            new() { Seq = seq, Generation = generation, State = state, ContractVersion = "0.1" };

        private static ConversationLineStartedPayload LineStarted(long seq, int generation, string lineId,
            string membershipId) =>
            new() { Seq = seq, Generation = generation, LineId = lineId, MembershipId = membershipId, Reason = "volunteered" };

        private static ConversationStatePayload RunningState(long seq, int generation, string lineId, string speaker) =>
            new()
            {
                Seq = seq, Generation = generation, State = "running",
                Floor = new ConversationFloorPayload { LineId = lineId, MembershipId = speaker }
            };

        private static ConversationLineAddresseePayload Addressee(long seq, string lineId, string kind,
            string membershipId = null) =>
            new()
            {
                Seq = seq, LineId = lineId,
                Addressee = new ConversationAddresseePayload { Kind = kind, MembershipId = membershipId }
            };

        private static ConversationLineEndedPayload Ended(long seq, string lineId, string membershipId,
            string text = "Done.") =>
            new() { Seq = seq, LineId = lineId, MembershipId = membershipId, Status = "completed", Text = text };

        private static JObject DataOf(RTVISendMessageBase message) =>
            (JObject)JObject.Parse(JsonConvert.SerializeObject(message))["data"];

        private IConvaiOperation<ServerCommandResult> AcknowledgeLatest(IConvaiOperation<ServerCommandResult> operation)
        {
            AnswerCommand(_sender.Messages.Last(), true);
            return operation;
        }

        private void AnswerCommand(RTVISendMessageBase message, bool succeeded, string code = null,
            string commandId = null, string commandType = null) =>
            _hub.Publish(ServerCommandResultReceived.Create(commandType ?? message.Type,
                succeeded ? "success" : "error", "", new JObject
                {
                    ["command_id"] = commandId ?? message.Id, ["code"] = code
                }, "char-elena", "participant-a"));

        private Task CommandDelay(int milliseconds, CancellationToken cancellationToken)
        {
            var elapsed = new TaskCompletionSource<bool>();
            cancellationToken.Register(() => elapsed.TrySetCanceled());
            _commandWaits.Add((milliseconds, elapsed));
            return elapsed.Task;
        }

        private int[] PendingCommandWaits() =>
            _commandWaits.Where(wait => !wait.Elapsed.Task.IsCompleted).Select(wait => wait.Ms).ToArray();

        // Ends every command wait of that length still running, then lets the timed-out commands settle.
        private async Task ElapseCommandWaits(int milliseconds)
        {
            foreach ((int ms, TaskCompletionSource<bool> elapsed) in _commandWaits.ToArray())
                if (ms == milliseconds) elapsed.TrySetResult(true);
            for (int attempt = 0; attempt < 20; attempt++) await Task.Yield();
        }

        private static void AssertData(RTVISendMessageBase message, string type, JObject expected)
        {
            Assert.AreEqual(type, message.Type);
            JObject actual = DataOf(message);
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"{type} was {actual.ToString(Formatting.None)}, expected {expected.ToString(Formatting.None)}");
        }
    }
}
