using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Replays the messages core-service sends around a push-to-talk release through the handler.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public async Task PttRelease_AnsweredWithoutItsId_IsCommittedForTheCharacterItWentTo()
        {
            RtviTestContext context = CreateSlotContext();
            context.Transport.Room = new TestRoomFacade("room", new TestRemoteParticipant("participant-1", "agent-1"));
            Task<PttCommitResult> commit =
                context.Handler.PttCommits.CommitAsync("release-1", "participant-1", default);

            context.Gateway.ProcessIncoming(IdlessReleaseAnswer("participant-2"));
            Assert.That(await Task.WhenAny(commit, Task.Delay(200)), Is.Not.SameAs(commit),
                "another character's answer is not this release's");

            context.Gateway.ProcessIncoming(IdlessReleaseAnswer("participant-1"));

            Assert.That(await Task.WhenAny(commit, Task.Delay(1000)), Is.SameAs(commit),
                "the release is still pending");
            Assert.That(commit.Result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(commit.Result.ReleaseId, Is.EqualTo("release-1"));
            context.Handler.PttCommits.Dispose();
        }

        // core-service's answer to a release when its speech-to-text cannot finalize on request: the handler's
        // default success response, with no release id (handlers/rtvi_client_msg_handler.py).
        private static ProtocolPacket IdlessReleaseAnswer(string participantId) =>
            CreateServerMessagePacket("server-response", new JObject
            {
                ["event_type"] = "force-user-stopped-speaking",
                ["status"] = "success",
                ["message"] = "Manual user turn stop queued"
            }, participantId);

        // The answer's last stop turns stale when the next reply speaks first, so it is never published. The wait
        // still ends, when the answer's reply closes as the next reply starts.
        [Test]
        public async Task PushToTalk_AnswerWhoseStopTurnedStale_EndsTheWaitWhenTheAnswerCloses()
        {
            RtviTestContext context = CreateSlotContext();
            using PttReleaseCoordinator session = WirePushToTalk(context);
            session.TryPress("participant-1", false, null, 0, allowSpeechStoppedFallbackAfterSpeechStart: true);
            await session.ReleaseAsync();

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));

            Assert.That(session.State, Is.EqualTo(PttState.Idle));
        }

        // A microphone that cannot report its sent audio drained, as on WebGL, keeps capturing for the release tail,
        // then mutes and stays published, and the same correlated release goes out. The next press finds it
        // published and only unmutes it: rebuilding it would republish the track.
        [Test]
        public async Task NonDrainMicrophone_HoldsTheTail_ThenMutesUnpublished_AndTheNextPressDoesNotRepublish()
        {
            const int tail = PushToTalkPolicy.MaximumReleaseTailMs;
            RtviTestContext context = CreateSlotContext();
            context.Transport.Room = new TestRoomFacade("room", new TestRemoteParticipant("participant-1", "agent-1"));
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            TurnTakingOptions options = TurnTakingOptions.CreatePushToTalkDefault();
            options.PushToTalkPolicy.ReleaseTailMs = tail;
            room.SetCurrentResolvedTurnTakingOptions(TurnTakingOptionsResolver.ResolveFromSource(options));
            var audio = new RecordingAudioRuntimeAdapter();
            SetRoomField(room, "_audioRuntime", audio);
            RoomAudioRuntimeAdapter microphone = CreateMicrophoneTracker();
            SetRoomField(room, "_roomAudioRuntimeAdapter", microphone);
            var delays = new List<(int Ms, TaskCompletionSource<bool> Tick)>();
            room.ComposePushToTalk(delay: (ms, ct) =>
            {
                var tick = new TaskCompletionSource<bool>();
                delays.Add((ms, tick));
                return tick.Task;
            });

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
            await Until(() => room.PttState == PttState.Capturing);
            Assert.That(audio.StartRequests, Is.EqualTo(1), "no microphone was published, so the press opens one");
            TrackMicrophone(microphone, new NonDrainMicrophone());
            string releaseId = room.PttReleaseId;
            audio.Calls.Clear();
            ClearSent(context);

            Task<PttCommitResult> release = room.PushToTalk.ReleasePttCaptureAsync();
            Assert.That(delays.Select(delay => delay.Ms), Is.SupersetOf(new[] { tail, tail + 5000 }),
                "the tail waits on the press's clock, inside a drain timeout that leaves room for it");
            await Settle();
            Assert.That(room.PttState, Is.EqualTo(PttState.Draining));
            Assert.That(audio.Calls, Does.Not.Contain("mute:True"), "capture stays open for the tail");
            Assert.That(SentTypes(context), Is.Empty);

            delays.Single(delay => delay.Ms == tail).Tick.SetResult(true);
            await Until(() => SentTypes(context).Contains("force-user-stopped-speaking"));

            Assert.That(audio.Calls, Does.Contain("mute:True"));
            Assert.That(audio.StopRequests, Is.Zero, "the microphone stays published for the next press");
            Assert.That(SentTypes(context), Is.EqualTo(new[] { "stt-toggle", "force-user-stopped-speaking" }));
            Assert.That(JObject.Parse(context.Transport.SentPayloads[1]).Value<string>("id"), Is.EqualTo(releaseId));
            context.Gateway.ProcessIncoming(ReleaseCommitted(releaseId, "participant-1"));
            Assert.That((await release).Status, Is.EqualTo(PttCommitStatus.Committed));

            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
            await Until(() => room.PttState == PttState.Capturing);
            Assert.That(audio.StartRequests, Is.EqualTo(1), "the published microphone is only unmuted");
        }

        // core-service keeps its own end-of-turn detection on while the key is held. When it ended the turn and
        // opened the reply first, a force-user-stopped-speaking would finalize speech-to-text and push a stop
        // through the pipeline mid-reply, cutting it. The release only mutes, and the press waits for that reply.
        [Test]
        public async Task PushToTalk_ReleaseAfterTheServerEndedTheTurn_OnlyMutes_AndEndsWhenThatReplyCompletes()
        {
            RtviTestContext context = CreateSlotContext();
            ConvaiRoomManager room = OneToOnePushToTalkRoom(context);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
            await Until(() => room.PttState == PttState.Capturing);
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            ClearSent(context);

            PttCommitResult result = await room.PushToTalk.ReleasePttCaptureAsync();

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "stt-toggle" }), "no force-stop may cut the reply");
            Assert.IsTrue(JObject.Parse(context.Transport.SentPayloads[0])["data"].Value<bool>("muted"));
            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(result.ReleaseId, Is.EqualTo(room.PttReleaseId));
            Assert.That(room.PttState, Is.EqualTo(PttState.AwaitingBotTurn), "the reply opened before the release");
            Assert.IsFalse(room.PushToTalk.BeginPttCapture("char-1"), "the next press waits for the answer");

            context.Gateway.ProcessIncoming(Speaking(true));
            context.Gateway.ProcessIncoming(Speaking(false));
            Assert.That(room.PttState, Is.EqualTo(PttState.AwaitingBotTurn), "a stop may be a pause");
            context.Gateway.ProcessIncoming(TurnCompleted(false));

            Assert.That(room.PttState, Is.EqualTo(PttState.Idle));
            Assert.That(room.PttError, Is.Empty);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
        }

        // The press sees none of that reply's events while the key is held, so the release reads its running tool
        // calls here; otherwise the wait would time out while a tool runs.
        [Test]
        public void PttServerAnswer_ReportsTheRunningToolCallsOfTheReplyTheServerOpened()
        {
            RtviTestContext context = CreateSlotContext();
            context.Handler.BeginPttTurn("participant-1");
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-1"));
            context.Gateway.ProcessIncoming(ToolCallInProgress("call-2"));
            context.Gateway.ProcessIncoming(ToolCallStopped("call-1"));

            (string OpenTurnId, bool Speaking, string[] ToolCalls)? answer =
                context.Handler.PttServerAnswer("participant-1");

            Assert.That(answer, Is.Not.Null);
            Assert.That(answer.Value.OpenTurnId, Is.Not.Null);
            Assert.That(answer.Value.ToolCalls, Is.EqualTo(new[] { "call-2" }));
        }

        [Test]
        public async Task PushToTalk_ReleaseWhileTheTurnIsOpen_SendsTheForceStopUnderTheReleaseId()
        {
            RtviTestContext context = CreateSlotContext();
            ConvaiRoomManager room = OneToOnePushToTalkRoom(context);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
            await Until(() => room.PttState == PttState.Capturing);
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            ClearSent(context);

            await AssertReleaseSendsTheForceStop(context, room);
        }

        [Test]
        public async Task PushToTalk_PlayerSpeakingAgainAfterTheServersStop_SendsTheForceStop()
        {
            RtviTestContext context = CreateSlotContext();
            ConvaiRoomManager room = OneToOnePushToTalkRoom(context);
            Assert.IsTrue(room.PushToTalk.BeginPttCapture("char-1"));
            await Until(() => room.PttState == PttState.Capturing);
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-stopped-speaking", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("user-started-speaking", "participant-1"));
            ClearSent(context);

            await AssertReleaseSendsTheForceStop(context, room);
        }

        // A press whose turn is still open on the server: the release mutes, then commits under its id.
        private static async Task AssertReleaseSendsTheForceStop(RtviTestContext context, ConvaiRoomManager room)
        {
            string releaseId = room.PttReleaseId;
            Task<PttCommitResult> release = room.PushToTalk.ReleasePttCaptureAsync();
            await Until(() => SentTypes(context).Contains("force-user-stopped-speaking"));

            Assert.That(SentTypes(context), Is.EqualTo(new[] { "stt-toggle", "force-user-stopped-speaking" }));
            Assert.That(JObject.Parse(context.Transport.SentPayloads[1]).Value<string>("id"), Is.EqualTo(releaseId));
            context.Gateway.ProcessIncoming(ReleaseCommitted(releaseId, "participant-1"));
            Assert.That((await release).Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(room.PttState, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        // A one-to-one push-to-talk room with the room's own press coordinator. The press does not interrupt, so
        // the next press waits for the answer; no timer of the press ever fires.
        private ConvaiRoomManager OneToOnePushToTalkRoom(RtviTestContext context)
        {
            context.Transport.Room = new TestRoomFacade("room", new TestRemoteParticipant("participant-1", "agent-1"));
            ConvaiRoomManager room = CreateRoomManager(context, out _);
            TurnTakingOptions options = TurnTakingOptions.CreatePushToTalkDefault();
            options.PushToTalkPolicy.ReleaseTailMs = 0;
            options.PushToTalkPolicy.InterruptBotOnPress = false;
            room.SetCurrentResolvedTurnTakingOptions(TurnTakingOptionsResolver.ResolveFromSource(options));
            SetRoomField(room, "_audioRuntime", new RecordingAudioRuntimeAdapter());
            SetRoomField(room, "_roomAudioRuntimeAdapter", CreateMicrophoneTracker());
            room.ComposePushToTalk(delay: (ms, ct) => new TaskCompletionSource<bool>().Task);
            return room;
        }

        private static RoomAudioRuntimeAdapter CreateMicrophoneTracker() =>
            new(() => null, () => null, () => null, _ => { }, () => null, () => null, () => null, () => null,
                () => null, () => null, () => false);

        // What a publish leaves behind: the adapter tracks the source it opened.
        private static void TrackMicrophone(RoomAudioRuntimeAdapter adapter, IMicrophoneSource source)
        {
            typeof(RoomAudioRuntimeAdapter)
                .GetField("_trackedMicrophoneSource", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(adapter, source);
            Assert.That(adapter.CaptureDrain, Is.EqualTo(CaptureDrainMode.ReleaseTail));
        }

        private static async Task Settle()
        {
            for (int attempt = 0; attempt < 20; attempt++) await Task.Yield();
        }

        private sealed class NonDrainMicrophone : IMicrophoneSource
        {
            public string Name => "Browser microphone";
            public string DeviceName => Name;
            public int DeviceIndex => 0;
            public bool IsCapturing => true;
            public bool IsMuted { get; set; }
            public bool EnableAcousticEchoCancellation { get; set; }
            public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated { add { } remove { } }
            public void StartCapture() { }
            public void StopCapture() { }
            public void Dispose() { }
        }

        // Wired to the event hub the way the room manager wires its push-to-talk.
        private static PttReleaseCoordinator WirePushToTalk(RtviTestContext context)
        {
            var session = new PttReleaseCoordinator(
                (participant, ct) => Task.CompletedTask,
                ct => Task.CompletedTask,
                (participant, ct) => Task.CompletedTask,
                (id, participant, ct) => Task.FromResult(new PttCommitResult(id, PttCommitStatus.Committed)));
            context.EventHub.Subscribe<CharacterSpeechStateChanged>(speech =>
                session.ObserveSpeech("participant-1", speech.TurnId, speech.IsSpeaking));
            context.EventHub.Subscribe<CharacterTurnCompleted>(completion => session.ObserveCompletion(completion));
            return session;
        }
    }
}
