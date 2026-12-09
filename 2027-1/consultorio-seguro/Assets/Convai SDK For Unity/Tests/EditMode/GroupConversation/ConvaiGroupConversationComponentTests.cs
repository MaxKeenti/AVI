using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     The scene component of a group conversation: what it puts in the connect, when it offers group mode,
    ///     and how its API maps scene characters to the session's memberships.
    /// </summary>
    public class ConvaiGroupConversationComponentTests
    {
        private const string RoomId = "room-1";

        private readonly List<GameObject> _spawned = new();
        private ConvaiCharacter _elena, _adrian, _ryan;
        private EventHub _hub;
        private readonly List<GroupConversationSession> _sessions = new();

        private IReadOnlyList<ConvaiCharacter> Roster => new[] { _elena, _adrian, _ryan };

        [SetUp]
        public void SetUp()
        {
            ConvaiGroupConversation.ResetStatics();
            _hub = new EventHub(new ImmediateUnityScheduler());
            _elena = NewCharacter("char-elena", "Elena");
            _adrian = NewCharacter("char-adrian", "Adrian");
            _ryan = NewCharacter("char-ryan", "Ryan");
        }

        [TearDown]
        public void TearDown()
        {
            // Edit Mode runs no lifecycle callbacks, so the statics are released by hand.
            foreach (GameObject go in _spawned)
            {
                if (go == null) continue;
                foreach (ConvaiGroupConversation group in go.GetComponents<ConvaiGroupConversation>())
                    Invoke(group, "OnDisable");
                Object.DestroyImmediate(go);
            }

            foreach (GroupConversationSession session in _sessions) session.Dispose();
            _sessions.Clear();
            _spawned.Clear();
        }

        [Test]
        public void NewComponent_EnablesOnlyTheEmptyTranscriptWorkaround()
        {
            ConvaiGroupConversation group = NewGroup();

            Assert.AreEqual(4f, group.EmptyTranscriptTimeoutSecondsOverride);
            Assert.IsNull(group.LineTimeoutSecondsOverride, "the service's line deadline follows the audio since round 5");
        }

        [Test]
        public void BuildConnectRequest_MapsTheAuthoredScene_AndSendsOnlyOverriddenSettings()
        {
            ConvaiGroupConversation group = NewGroup();
            group.EmptyTranscriptTimeoutSecondsOverride = null;
            group.PlayerDisplayName = "the visitor";
            SetField(group, "_sceneBrief", "  Factory floor, line 2. The conveyor stopped.\n");
            SetField(group, "_topics", new List<GroupConversationTopicSettings>
            {
                new() { Text = "Why did line 2 stop?", Starter = _elena },
                new() { Id = " safety ", Text = " Is it safe to restart the line? " },
                new() { Id = "  ", Text = "Who should check the pressure valves?" }
            });
            SetField(group, "_members", new List<ConvaiGroupConversation.MemberSettings>
            {
                new() { Character = _elena, Aliases = new List<string> { " boss ", "", "supervisor" } },
                new() { Character = null }
            });
            IGroupConversationConnectSource source = group;

            GroupConversationConnectRequest request = source.BuildConnectRequest(Roster, out string error);

            Assert.IsNull(error);
            var expected = new JObject
            {
                ["version"] = "0.1",
                ["player"] = new JObject { ["display_name"] = "the visitor" },
                ["scene"] = new JObject
                {
                    ["brief"] = "Factory floor, line 2. The conveyor stopped.",
                    ["topics"] = new JArray(
                        new JObject
                        {
                            ["id"] = "t1", ["text"] = "Why did line 2 stop?", ["starter_character_id"] = "char-elena"
                        },
                        new JObject { ["id"] = "safety", ["text"] = "Is it safe to restart the line?" },
                        new JObject { ["id"] = "t3", ["text"] = "Who should check the pressure valves?" })
                }
            };
            AssertJson(request, expected, "nothing overridden, so spatial and timing keep the server's defaults");
            Assert.That(source.GetAliases(_elena), Is.EqualTo(new[] { "boss", "supervisor" }));
            Assert.That(source.GetAliases(_ryan), Is.Empty);

            var spatial = GetField<ConvaiGroupConversation.SpatialOverrides>(group, "_spatial");
            spatial.HearingRangeM.Override = true;
            spatial.HearingRangeM.Value = 12f;
            spatial.AddressRadiusM.Override = true;
            GetField<ConvaiGroupConversation.TimingOverrides>(group, "_timing").LullSeconds.Override = true;
            SetField(group, "_playerDisplayName", "  ");
            SetField(group, "_topics", new List<GroupConversationTopicSettings>());

            request = source.BuildConnectRequest(Roster, out error);

            Assert.IsNull(error);
            expected.Remove("player");
            expected["scene"]["topics"] = new JArray();
            expected["spatial"] = new JObject { ["hearing_range_m"] = 12f, ["address_radius_m"] = 5f };
            expected["timing"] = new JObject { ["lull_seconds"] = 30f };
            AssertJson(request, expected, "an override goes out at its value, or at the default it started from");
            Assert.AreEqual(12f, group.HearingRange);
            Assert.AreEqual(4f, group.GroupRadius, "not overridden, so the contract default");

            SetField(group, "_topics", new List<GroupConversationTopicSettings>
            {
                new() { Id = "t2", Text = "Why did line 2 stop?" },
                new() { Text = "Is it safe to restart the line?" },
                new() { Text = "Who should check the pressure valves?" }
            });

            request = source.BuildConnectRequest(Roster, out error);

            Assert.IsNull(error);
            Assert.That(request.Scene.Topics.Select(t => t.Id), Is.EqualTo(new[] { "t2", "t3", "t4" }),
                "a default id skips one already taken");
        }

        [Test]
        public void BuildConnectRequest_RefusesWhatTheRosterCannotSeat_NamingTheField()
        {
            ConvaiCharacter mira = NewCharacter("char-mira", "Mira");
            ConvaiGroupConversation group = NewGroup();
            SetField(group, "_sceneBrief", "Factory floor.");
            IGroupConversationConnectSource source = group;

            SetField(group, "_topics", new List<GroupConversationTopicSettings>
            {
                new() { Text = "Why did line 2 stop?", Starter = _elena },
                new() { Text = "Who is Mira?", Starter = mira }
            });
            Assert.IsNull(source.BuildConnectRequest(Roster, out string error));
            Assert.That(error, Does.Contain("Topics[1].Starter").And.Contain("Mira"));

            SetField(group, "_topics", new List<GroupConversationTopicSettings> { new() { Id = "t1", Text = " " } });
            Assert.IsNull(source.BuildConnectRequest(Roster, out error));
            Assert.That(error, Does.Contain("Topics[0].Text"));

            SetField(group, "_topics", new List<GroupConversationTopicSettings>());
            SetField(group, "_members", new List<ConvaiGroupConversation.MemberSettings>
            {
                new() { Character = _adrian },
                new() { Character = mira, Aliases = new List<string> { "new hire" } }
            });
            Assert.IsNull(source.BuildConnectRequest(Roster, out error));
            Assert.That(error, Does.Contain("Members[1]").And.Contain("Mira"));

            SetField(group, "_members", new List<ConvaiGroupConversation.MemberSettings>
            {
                new() { Character = _adrian, Aliases = new List<string> { "boss" } },
                new() { Character = _adrian, Aliases = new List<string> { "chief" } }
            });
            Assert.IsNull(source.BuildConnectRequest(Roster, out error), "one of the alias lists would be lost");
            Assert.That(error, Does.Contain("Members[1]").And.Contain("Members[0]"));
        }

        [Test]
        public void ConnectSource_IsOnlyAnEnabledComponent_AndTheLastEnabledWins()
        {
            using var scene = new ActiveRoomScope();
            ConvaiRoomManager room = scene.Room;
            var services = new ConvaiSceneServices(scene.Manager);
            ConvaiSceneComponents.Attach(services);
            try
            {
                ConvaiGroupConversation first = NewGroup();
                ConvaiGroupConversation second = NewGroup();
                Assert.IsNull(room.GroupConversationConnectSource, "a component that is not enabled offers no group mode");
                Assert.IsNull(ConvaiGroupConversation.Active);

                Invoke(first, "OnEnable");
                Assert.AreSame(first, room.GroupConversationConnectSource);
                Assert.AreSame(first, ConvaiGroupConversation.Active);

                Invoke(second, "OnEnable");
                Assert.AreSame(second, room.GroupConversationConnectSource);
                Assert.AreSame(second, ConvaiGroupConversation.Active);

                Invoke(first, "OnDisable");
                Assert.AreSame(second, room.GroupConversationConnectSource, "disabling another component changes nothing");
                Assert.AreSame(second, ConvaiGroupConversation.Active);

                Invoke(second, "OnDisable");
                Assert.IsNull(room.GroupConversationConnectSource, "a disabled component means no group mode");
                Assert.IsNull(ConvaiGroupConversation.Active);

                Invoke(first, "OnEnable");
                first.AttachSession(NewSession(new RecordingGroupSender()));
                Invoke(second, "OnEnable");
                Assert.IsNull(first.Session, "only the newest component drives the conversation");

                Invoke(second, "OnDisable");
                Assert.AreSame(first, room.GroupConversationConnectSource, "the component still enabled takes over");
                Assert.AreSame(first, ConvaiGroupConversation.Active);
            }
            finally
            {
                ConvaiSceneComponents.Detach(services);
            }
        }

        [Test]
        public void ConnectSource_IsRegisteredWithAManagerThatWakesAfterTheComponent()
        {
            using var scene = new ActiveRoomScope();
            ConvaiGroupConversation group = NewGroup();
            Invoke(group, "OnEnable");
            Assert.IsNull(scene.Room.GroupConversationConnectSource, "no manager, no room to register with");

            var services = new ConvaiSceneServices(scene.Manager);
            ConvaiSceneComponents.Attach(services);
            try
            {
                Assert.AreSame(group, scene.Room.GroupConversationConnectSource,
                    "registered at injection, before a connect in the manager's Start");
            }
            finally
            {
                ConvaiSceneComponents.Detach(services);
            }

            Assert.IsNull(scene.Room.GroupConversationConnectSource, "a departing manager takes its room's source along");
        }

        [Test]
        public async Task Commands_MapSceneCharactersToTheirMemberships()
        {
            ConvaiGroupConversation group = NewGroup();
            var sender = new RecordingGroupSender();
            GroupConversationSession session = NewSession(sender);
            group.AttachSession(session);
            Ready(session);
            sender.Messages.Clear();

            await Acknowledge(group.SendSceneEventAsync("A loud alarm starts ringing near line 2.", SceneEventReaction.Volunteer), sender);
            await Acknowledge(group.SendSceneEventAsync("The valve is fixed.", SceneEventReaction.None, _elena, _ryan), sender);
            await Acknowledge(group.SetTopicAsync("alarm", "The alarm near line 2", _adrian), sender);

            Assert.That(sender.Types, Is.EqualTo(new[] { "scene-event", "scene-event", "conversation-control" }));
            JObject everyone = DataOf(sender.Messages[0]);
            Assert.AreEqual("all", everyone.Value<string>("audience"));
            Assert.AreEqual("volunteer", everyone.Value<string>("reaction"));
            JObject some = DataOf(sender.Messages[1]);
            Assert.That(JToken.DeepEquals(some["audience"], new JArray("m-elena", "m-ryan")), Is.True,
                $"audience was {some["audience"]}");
            Assert.AreEqual("none", some.Value<string>("reaction"));
            Assert.AreEqual("m-adrian", DataOf(sender.Messages[2])["topic"].Value<string>("starter_character_id"));

            // Dropping an outsider would leave an empty audience, which means everyone.
            ConvaiCharacter mira = NewCharacter("char-mira", "Mira");
            Assert.ThrowsAsync<ArgumentException>(() => group.SendSceneEventAsync("Psst.", SceneEventReaction.None, _elena, mira).AsTask());
            Assert.ThrowsAsync<ArgumentException>(() => group.SetTopicAsync("t9", "Mira's first day", mira).AsTask());
            Assert.AreEqual(3, sender.Messages.Count, "nothing is sent for a refused command");

            Assert.IsTrue(group.TryGetCharacter("m-ryan", out ConvaiCharacter ryan));
            Assert.AreSame(_ryan, ryan);
            Assert.IsFalse(group.TryGetCharacter("m-nobody", out _));
        }

        [Test]
        public void Events_FollowTheAttachedSessionOnly()
        {
            ConvaiGroupConversation group = NewGroup();
            GroupConversationSession session = NewSession(new RecordingGroupSender());
            var sessions = new List<GroupConversationSession>();
            var speakers = new List<string>();
            var states = new List<GroupConversationState>();
            group.SessionChanged += sessions.Add;
            group.LineStarted += line => speakers.Add(line.SpeakerMembershipId);
            group.StateChanged += _ => states.Add(group.State);

            group.AttachSession(session);
            Ingest(session, "conversation-state",
                new ConversationStatePayload { Seq = 1, Generation = 1, State = "running", ContractVersion = "0.1" });
            Ingest(session, "conversation-line-started", new ConversationLineStartedPayload
                { Seq = 2, Generation = 1, LineId = "line-1", MembershipId = "m-adrian", Reason = "topic" });
            group.AttachSession(null);
            Ingest(session, "conversation-line-started", new ConversationLineStartedPayload
                { Seq = 3, Generation = 1, LineId = "line-2", MembershipId = "m-ryan", Reason = "handoff" });

            Assert.That(sessions, Is.EqualTo(new[] { session, null }));
            Assert.That(states, Is.EqualTo(new[] { GroupConversationState.Running }));
            Assert.That(speakers, Is.EqualTo(new[] { "m-adrian" }), "a detached session's lines are not raised");
            Assert.AreEqual(GroupConversationState.Unknown, group.State);
            Assert.IsNull(group.Session);
            ServerCommandResult noSession = group.PauseAsync().AsTask().Result;
            Assert.That(noSession.Status, Is.EqualTo(ServerCommandStatus.NotConnected));
            Assert.That(noSession.Reason, Is.EqualTo("no_session"), "no session was ever closed here");
        }

        [Test]
        public void Stopped_IsRaisedOnceForEachSessionLeft_AfterTheStateIsReset()
        {
            ConvaiGroupConversation group = NewGroup();
            int stopped = 0;
            var resetBeforeStopped = new List<bool>();
            group.Stopped += () =>
            {
                stopped++;
                resetBeforeStopped.Add(group.Status == null && group.State == GroupConversationState.Unknown &&
                                       !group.IsStarted);
            };

            group.AttachSession(null);
            Assert.AreEqual(0, stopped, "detaching with no session raises nothing");

            GroupConversationSession first = NewSession(new RecordingGroupSender());
            group.AttachSession(first);
            Ingest(first, "conversation-state",
                new ConversationStatePayload { Seq = 1, Generation = 1, State = "running", ContractVersion = "0.1" });
            Ready(first);
            group.AttachSession(null);
            Assert.AreEqual(1, stopped, "detaching raises it once");
            group.AttachSession(null);
            Assert.AreEqual(1, stopped, "nothing is followed any more");

            group.AttachSession(first);
            group.AttachSession(NewSession(new RecordingGroupSender()));
            Assert.AreEqual(2, stopped, "replacing one session with another raises it once");
            Assert.That(resetBeforeStopped, Is.EqualTo(new[] { true, true }));
        }

        [Test]
        public void EventCounts_ComeFromTheAttachedSession()
        {
            ConvaiGroupConversation group = NewGroup();
            Assert.AreEqual((0, 0), (group.LateEventCount, group.MissedEventCount), "no session");

            GroupConversationSession session = NewSession(new RecordingGroupSender());
            group.AttachSession(session);
            foreach (long seq in new[] { 1L, 3L, 2L })
                Ingest(session, "conversation-state",
                    new ConversationStatePayload { Seq = seq, Generation = 1, State = "running", ContractVersion = "0.1" });

            Assert.AreEqual((1, 0), (group.LateEventCount, group.MissedEventCount), "seq 2 arrived after seq 3");
            group.AttachSession(null);
            Assert.AreEqual((0, 0), (group.LateEventCount, group.MissedEventCount));
        }

        [Test]
        public void ReattachingTheSameSession_KeepsTheAnchorAtTheMembersStartPositions()
        {
            ConvaiGroupConversation group = NewGroup();
            GroupConversationSession session = NewSession(new RecordingGroupSender());
            group.AttachSession(session);
            Vector3 start = GetField<GroupConversationSpatialSampler>(group, "_sampler").AnchorPosition;

            _ryan.transform.position += new Vector3(10f, 0f, 0f);
            group.AttachSession(null);
            group.AttachSession(session);

            Assert.AreEqual(start, GetField<GroupConversationSpatialSampler>(group, "_sampler").AnchorPosition,
                "a member who walked off does not move the anchor");

            group.AttachSession(NewSession(new RecordingGroupSender()));
            Assert.AreNotEqual(start, GetField<GroupConversationSpatialSampler>(group, "_sampler").AnchorPosition,
                "a new session measures from where its members start");
        }

        [Test]
        public void Update_ReusesRecentSamples_AndSendsSpatialUpdatesOnceTheSessionHasStarted()
        {
            NewMainCamera();
            ConvaiGroupConversation group = NewGroup();
            Invoke(group, "OnEnable");
            var sender = new RecordingGroupSender();
            GroupConversationSession session = NewSession(sender);
            group.AttachSession(session);

            Invoke(group, "Update");

            Assert.IsNotNull(group.LastSnapshot);
            Assert.That(group.LastSnapshot.Characters.Select(c => c.MembershipId),
                Is.EqualTo(new[] { "m-elena", "m-adrian", "m-ryan" }));
            Assert.That(sender.Types, Is.Empty, "nothing goes out before client-ready");

            SpatialSnapshot first = group.LastSnapshot;
            Ready(session);
            Invoke(group, "Update");

            Assert.AreSame(first, group.LastSnapshot, "physics sampling is bounded while not pressing");
            Assert.That(sender.Types, Is.EqualTo(new[] { "client-ready", "spatial-update" }));
            JObject update = DataOf(sender.Messages[1]);
            Assert.AreEqual(RoomId, update.Value<string>("room_session_id"));
            Assert.AreEqual(1L, update.Value<long>("seq"));
        }

        [Test]
        public void RuntimeConfiguration_UsesNextConnectOverrides_AndRejectsInvalidRanges()
        {
            ConvaiGroupConversation group = NewGroup();
            group.SceneBrief = "Factory floor.";
            group.PlayerDisplayName = "Pat";
            group.Topics = new[] { new GroupConversationTopicSettings { Id = "t1", Text = "Check the valve", Starter = _elena } };
            var aliases = new List<string> { " boss ", "" };
            group.SetAliases(_elena, aliases);
            aliases.Clear();
            group.HearingRangeOverride = 9f;
            group.LineTimeoutSecondsOverride = 25f;
            Assert.Throws<ArgumentOutOfRangeException>(() => group.GazeDwellThresholdOverride = 2f);
            Assert.Throws<ArgumentOutOfRangeException>(() => group.LullSecondsOverride = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => group.GroupRadiusOverride = 0f);
            group.PauseHysteresisOverride = 0f;

            var source = (IGroupConversationConnectSource)group;
            JObject request = JObject.FromObject(source.BuildConnectRequest(Roster, out string error));
            Assert.IsNull(error);
            Assert.AreEqual("Pat", request["player"]["display_name"]?.Value<string>());
            Assert.AreEqual(9f, request["spatial"]["hearing_range_m"]?.Value<float>());
            Assert.AreEqual(4f, request["timing"]["empty_transcript_timeout_seconds"]?.Value<float>(),
                "the native microphone drain allowance is enabled by default");
            Assert.That(group.GetAliases(_elena), Is.EqualTo(new[] { "boss" }));
            group.EmptyTranscriptTimeoutSecondsOverride = null;
            request = JObject.FromObject(source.BuildConnectRequest(Roster, out error));
            Assert.IsNull(request["timing"]["empty_transcript_timeout_seconds"]);

            GroupConversationSession session = NewSession(new RecordingGroupSender());
            int started = 0;
            group.Started += () => started++;
            group.AttachSession(session);
            Assert.AreEqual(25f, session.LineTimeoutSeconds);
            Assert.IsFalse(group.IsStarted);
            Ready(session);
            Ready(session);
            Assert.IsTrue(group.IsStarted);
            Assert.AreEqual(1, started);
        }

        [Test]
        public void SetAliases_WithNoAliases_RemovesTheEntry_SoTheCharacterCanLeaveTheRoster()
        {
            ConvaiGroupConversation group = NewGroup();
            group.SceneBrief = "Factory floor.";
            var source = (IGroupConversationConnectSource)group;
            ConvaiCharacter[] withoutRyan = { _elena, _adrian };

            group.SetAliases(_ryan, new[] { "new guy" });
            Assert.IsNull(source.BuildConnectRequest(withoutRyan, out string error));
            Assert.That(error, Does.Contain("Members[0]").And.Contain("Ryan"));

            group.SetAliases(_ryan, null);
            Assert.IsNotNull(source.BuildConnectRequest(withoutRyan, out error));
            Assert.IsNull(error);

            group.SetAliases(_ryan, new[] { "new guy" });
            group.SetAliases(_ryan, Array.Empty<string>());
            Assert.IsNotNull(source.BuildConnectRequest(withoutRyan, out error), "an empty list removes it too");
            Assert.That(group.GetAliases(_ryan), Is.Empty);
        }

        [Test]
        public void ActiveSession_KeepsConnectedRadiiAndTimeout_AcrossConfigurationChangesAndReattach()
        {
            ConvaiGroupConversation group = NewGroup();
            group.GroupRadiusOverride = 4f;
            group.HearingRangeOverride = 10f;
            GroupConversationSession first = NewSession(new RecordingGroupSender());
            group.AttachSession(first);
            group.GroupRadiusOverride = 8f;
            group.HearingRangeOverride = 20f;
            group.LineTimeoutSecondsOverride = 40f;
            Assert.AreEqual(4f, group.GroupRadius);
            Assert.AreEqual(10f, group.HearingRange);
            Assert.AreEqual(20f, first.LineTimeoutSeconds);
            group.AttachSession(null);
            group.AttachSession(first);
            Assert.AreEqual(4f, group.GroupRadius);
            Assert.AreEqual(20f, first.LineTimeoutSeconds);
            GroupConversationSession next = NewSession(new RecordingGroupSender());
            group.AttachSession(next);
            Assert.AreEqual(8f, group.GroupRadius);
            Assert.AreEqual(20f, group.HearingRange);
            Assert.AreEqual(40f, next.LineTimeoutSeconds);
        }

        [Test]
        public void PublicEvents_AreImmutableSnapshots_WithUnknownValuesAndReadOnlyLists()
        {
            ConvaiGroupConversation group = NewGroup();
            GroupConversationSession session = NewSession(new RecordingGroupSender());
            group.AttachSession(session);
            GroupConversationLine start = null, end = null;
            group.LineStarted += value => start = value;
            group.LineEnded += value => end = value;
            var state = new ConversationStatePayload
            {
                Seq = 1, Generation = 1, State = "running",
                Topic = new ConversationTopicPayload { Id = "t1", Text = "Original topic" },
                Busy = new List<ConversationBusyPayload> { new() { MembershipId = "m-ryan", Description = "Checking" } }
            };
            Ingest(session, "conversation-state", state);
            GroupConversationStatus captured = group.Status;
            state.Topic.Text = "Mutated";
            state.Busy[0].Description = "Mutated";
            state.Busy.Clear();
            Assert.AreEqual("Original topic", captured.Topic.Text);
            Assert.AreEqual("Checking", captured.Busy[0].Description);
            Assert.Throws<NotSupportedException>(() => ((IList<GroupConversationActivity>)captured.Busy).Clear());

            Ingest(session, "conversation-line-started", new ConversationLineStartedPayload
                { Seq = 2, Generation = 1, LineId = "line-1", MembershipId = "m-elena", Reason = "future-reason" });
            Ingest(session, "conversation-line-ended", new ConversationLineEndedPayload
                { Seq = 3, LineId = "line-1", MembershipId = "m-elena", Status = "completed", Text = "Complete." });
            Assert.IsFalse(start.HasEnded);
            Assert.IsNull(start.Text);
            Assert.AreEqual(ConversationLineReason.Unknown, start.Reason);
            Assert.AreEqual(ConversationLineStatus.Completed, end.Status);
            Assert.AreEqual("Complete.", end.Text);
            Assert.AreNotSame(start, end);

            var utterance = new PlayerUtterancePayload
            {
                Seq = 4, Generation = 1, PressId = "press-1", Mode = "future-mode", Reason = "future-reason",
                AddressedMembershipIds = new List<string> { "m-elena" }, Queue = new List<string> { "m-ryan" }
            };
            Ingest(session, "player-utterance", utterance);
            GroupConversationPlayerUtterance decision = group.LastPlayerUtterance;
            utterance.AddressedMembershipIds.Clear();
            utterance.Queue.Clear();
            Assert.That(decision.AddressedMembershipIds, Is.EqualTo(new[] { "m-elena" }));
            Assert.That(decision.Queue, Is.EqualTo(new[] { "m-ryan" }));
            Assert.AreEqual(PlayerUtteranceMode.Unknown, decision.Mode);
            Assert.AreEqual(PlayerUtteranceReason.Unknown, decision.Reason);
        }

        private GroupConversationSession NewSession(RecordingGroupSender sender)
        {
            var session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", _elena),
                new GroupMember("m-adrian", "char-adrian", _adrian),
                new GroupMember("m-ryan", "char-ryan", _ryan)
            }, sender, new RecordingGroupAudio(), _hub);
            _sessions.Add(session);
            return session;
        }

        private static void Ready(GroupConversationSession session)
        {
            session.NotifyMemberReady("m-elena");
            session.NotifyMemberReady("m-adrian");
            session.NotifyMemberReady("m-ryan");
        }

        private IConvaiOperation<ServerCommandResult> Acknowledge(IConvaiOperation<ServerCommandResult> operation,
            RecordingGroupSender sender)
        {
            Assert.IsFalse(operation.IsCompleted, "transport delivery is not a server acknowledgement");
            RTVISendMessageBase message = sender.Messages.Last();
            _hub.Publish(ServerCommandResultReceived.Create(message.Type, "success", "", new JObject
            {
                ["command_id"] = message.Id
            }, "char-elena", "participant-a"));
            return operation;
        }

        private static void Ingest(GroupConversationSession session, string type, GroupConversationEventPayload payload)
        {
            payload.RoomSessionId = RoomId;
            session.Ingest(GroupConversationEventReceived.Create(type, payload.Seq, RoomId, "participant-a", payload));
        }

        private ConvaiGroupConversation NewGroup()
        {
            var go = new GameObject("GroupComponentTests_Group");
            _spawned.Add(go);
            return go.AddComponent<ConvaiGroupConversation>();
        }

        private ConvaiCharacter NewCharacter(string characterId, string characterName)
        {
            var go = new GameObject($"GroupComponentTests_{characterName}");
            go.transform.position = new Vector3(_spawned.Count, 0f, 5f);
            _spawned.Add(go);
            var character = go.AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", characterId);
            SetField(character, "_characterName", characterName);
            return character;
        }

        private void NewMainCamera()
        {
            var go = new GameObject("GroupComponentTests_Camera") { tag = "MainCamera" };
            go.AddComponent<Camera>();
            _spawned.Add(go);
        }

        private static void Invoke(object target, string method)
        {
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(info, $"expected {method} on {target.GetType().Name}");
            info.Invoke(target, null);
        }

        private static void SetField(object target, string name, object value) =>
            FieldOf(target, name).SetValue(target, value);

        private static T GetField<T>(object target, string name) => (T)FieldOf(target, name).GetValue(target);

        private static FieldInfo FieldOf(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            return field;
        }

        private static JObject DataOf(RTVISendMessageBase message) =>
            (JObject)JObject.Parse(JsonConvert.SerializeObject(message))["data"];

        private static void AssertJson(object value, JObject expected, string because)
        {
            JObject actual = JObject.Parse(JsonConvert.SerializeObject(value));
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"{because}: was {actual.ToString(Formatting.None)}, expected {expected.ToString(Formatting.None)}");
        }
    }
}
