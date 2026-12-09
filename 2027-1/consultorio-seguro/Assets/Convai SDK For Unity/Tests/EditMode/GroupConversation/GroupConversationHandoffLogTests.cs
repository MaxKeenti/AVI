using System.Linq;
using System.Reflection;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     The per-handoff log: the silence between one line's audible end and the next line's audible start, split at
    ///     the next line-started's arrival into wait and start, the client's share from bot-started to audio, and the
    ///     bounded summary of each. Native playback reports a stop <see cref="StopDelay" /> after the last audible
    ///     sample, so the tests publish each stop that much after the silence starts. Also the per-line record: when a
    ///     line-started arrived against when its speaker was first heard, so audio lost at the start of a line can be
    ///     told from late room events, and that lines before the first press are never muted (U-1).
    /// </summary>
    public class GroupConversationHandoffLogTests
    {
        private const string RoomId = "room-1";
        private const double StopDelay = GroupConversationHandoffLog.PlaybackStopDelaySeconds;

        private EventHub _hub;
        private RecordingGroupAudio _audio;
        private TestLogger _logger;
        private double _now;
        private long _seq;
        private GroupConversationSession _session;

        private GroupConversationHandoffLog Handoffs => _session.Handoffs;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _audio = new RecordingGroupAudio();
            _logger = new TestLogger();
            _now = 100d;
            _seq = 0;
            _session = new GroupConversationSession(RoomId, new[]
            {
                new GroupMember("m-elena", "char-elena", null),
                new GroupMember("m-adrian", "char-adrian", null),
                new GroupMember("m-ryan", "char-ryan", null)
            }, new RecordingGroupSender(), _audio, _hub, _logger, () => _now);
        }

        [TearDown]
        public void TearDown() => _session.Dispose();

        [Test]
        public void NormalHandoff_SplitsTheSilenceAtTheLineStarted_AndTimesEachLineFromThePreviousAudibleEnd()
        {
            At(100d, () => StartLine("line-1", "m-elena"));
            At(100.2d, () => _hub.Publish(CharacterSpeechStateChanged.Create("char-elena", true)));
            At(100.3d, () => _hub.Publish(LipSync("char-elena")));
            At(100.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));
            At(103d, () => _hub.Publish(CharacterSpeechStateChanged.Create("char-elena", false)));
            At(103.2d, () => EndLine("line-1", "m-elena", "completed"));
            At(103.3d + StopDelay, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-elena")));
            At(105.3d, () => StartLine("line-2", "m-adrian"));
            At(105.5d, () => _hub.Publish(CharacterSpeechStateChanged.Create("char-adrian", true)));
            At(105.6d, () => _hub.Publish(LipSync("char-adrian")));
            At(105.8d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));

            Assert.That(HandoffEntries(), Is.EqualTo(new[]
            {
                "[Convai Group Conversation] Handoff: from='m-elena' to='m-adrian' silence_ms=2500 wait_ms=2000 " +
                "start_ms=500 client_ms=300 prevBotStopped_ms=-300 prevLineEnded_ms=-100 botStarted_ms=2200 " +
                "lipSync_ms=2300 line=line-2 prevLine=line-1"
            }));
            AssertStats(Handoffs.Silence, 1, 2500d);
            AssertStats(Handoffs.Wait, 1, 2000d);
            AssertStats(Handoffs.Start, 1, 500d);
            AssertStats(Handoffs.Client, 1, 300d);
            Assert.That(Handoffs.ExcludedCount, Is.Zero);
        }

        [Test]
        public void SameSpeakerTwice_TheFirstLinesTailIsNotTheSecondLinesAudio()
        {
            At(100d, () => StartLine("line-1", "m-elena"));
            At(100.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));
            At(103d, () => EndLine("line-1", "m-elena", "completed"));
            // The next line-started arrives while the first line's tail is still playing.
            At(103.1d, () => StartLine("line-2", "m-elena"));
            At(103.3d + StopDelay, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-elena")));
            Assert.That(HandoffEntries(), Is.Empty, "the second line has not been heard yet");

            At(105.3d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));

            string entry = HandoffEntries().Single();
            StringAssert.Contains("from='m-elena' to='m-elena' silence_ms=2000 wait_ms=-200 start_ms=2200 " +
                                  "prevLineEnded_ms=-300 line=line-2 prevLine=line-1 sameSpeaker", entry);
            AssertStats(Handoffs.Silence, 1, 2000d);
        }

        [Test]
        public void ShortGap_StopReportedAfterTheNextSpeakerIsHeard_IsMeasuredFromTheLastAudibleSample()
        {
            At(100d, () => StartLine("line-1", "m-elena"));
            At(100.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));
            At(102d, () => EndLine("line-1", "m-elena", "completed"));
            // Elena's last audible sample plays at 102.2; Adrian is heard 0.3 s later, before her stop is reported.
            At(102.3d, () => StartLine("line-2", "m-adrian"));
            At(102.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));
            Assert.That(HandoffEntries(), Is.Empty, "the previous line's end is not known yet");

            At(102.2d + StopDelay, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-elena")));

            StringAssert.Contains("from='m-elena' to='m-adrian' silence_ms=300 wait_ms=100 start_ms=200 " +
                                  "prevLineEnded_ms=-200 line=line-2 prevLine=line-1", HandoffEntries().Single());
            AssertStats(Handoffs.Silence, 1, 300d);
        }

        [Test]
        public void PlaybackStopDelay_MatchesTheNativeStreamStopTimeout()
        {
            FieldInfo timeout = typeof(LiveKit.AudioStream).GetField("StopTimeoutSeconds",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.That(timeout, Is.Not.Null, "the native stream's stop timeout moved; update the handoff log");
            Assert.That(timeout.GetRawConstantValue(), Is.EqualTo(StopDelay));
        }

        [Test]
        public void PressWhileALineIsAudible_ItsAnswerIsNoHandoff()
        {
            At(100d, () => StartLine("line-1", "m-elena"));
            At(100.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));
            At(101d, () => _session.BeginPress("m-elena"));
            // The press silences Elena at once.
            At(101.1d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-elena")));
            At(102d, () => _session.EndPress());
            HeardLine("line-2", "m-ryan", "char-ryan", 103d, 103.5d, 105d, generation: 1);
            Assert.That(HandoffEntries(), Is.Empty, "the answer to the press is a player turn");

            At(106d, () => StartLine("line-3", "m-elena", 1));
            At(106.4d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));

            StringAssert.Contains("from='m-ryan' to='m-elena' silence_ms=1400 wait_ms=1000 start_ms=400",
                HandoffEntries().Single());
            AssertStats(Handoffs.Silence, 1, 1400d);
        }

        [Test]
        public void Press_EndsTheChain_SoItsAnswerIsNoHandoff_AndTheNextHandoffIsMeasuredAgain()
        {
            HeardLine("line-1", "m-elena", "char-elena", 100d, 100.5d, 102d);
            At(103d, () => StartLine("line-2", "m-adrian"));
            At(103.5d, () => _session.BeginPress("m-elena"));
            At(104d, () => _session.EndPress());
            // The answer to the press, then a handoff from it.
            HeardLine("line-3", "m-ryan", "char-ryan", 106d, 106.5d, 108d, generation: 1);
            At(109d, () => StartLine("line-4", "m-elena", 1));
            At(109.4d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-elena")));

            string entry = HandoffEntries().Single();
            StringAssert.Contains("from='m-ryan' to='m-elena' silence_ms=1400 wait_ms=1000 start_ms=400", entry);
            AssertStats(Handoffs.Silence, 1, 1400d);
            Assert.That(Handoffs.ExcludedCount, Is.Zero);
        }

        [Test]
        public void DeclinedLine_IsLoggedAsExcluded_AndLeftOutOfTheSummary()
        {
            HeardLine("line-1", "m-elena", "char-elena", 100d, 100.5d, 102d);
            At(102.5d, () => StartLine("line-2", "m-adrian"));
            At(103d, () => EndLine("line-2", "m-adrian", "declined"));
            At(110d, () => StartLine("line-3", "m-ryan"));
            At(110.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-ryan")));

            string entry = HandoffEntries().Single();
            StringAssert.Contains("from='m-elena' to='m-ryan' silence_ms=8500 wait_ms=8000 start_ms=500", entry);
            StringAssert.EndsWith(" excluded=declined", entry);
            Assert.That(Handoffs.Silence.Count, Is.Zero);
            Assert.That(Handoffs.ExcludedCount, Is.EqualTo(1));
        }

        [Test]
        public void InferredLine_CountsTowardsTheSilenceOnly()
        {
            HeardLine("line-1", "m-elena", "char-elena", 100d, 100.5d, 102d);
            // Adrian is heard, but the line-started never arrives; only the line-ended does.
            At(102.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));
            At(103.9d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-adrian")));
            At(104d, () => EndLine("line-2", "m-adrian", "completed"));
            Assert.That(HandoffEntries(), Is.Empty, "the line is held for its line-started");

            At(104d + GroupConversationSession.LineStartGraceSeconds, () => _session.Tick());

            string entry = HandoffEntries().Single();
            StringAssert.Contains("from='m-elena' to='m-adrian' silence_ms=500 wait_ms=4000 start_ms=-3500", entry);
            StringAssert.EndsWith(" inferred", entry);
            AssertStats(Handoffs.Silence, 1, 500d);
            Assert.That(Handoffs.Wait.Count, Is.Zero, "an inferred line-started time is not when it arrived");
            Assert.That(Handoffs.Start.Count, Is.Zero);
        }

        [Test]
        public void AudioHeardBeforeItsLineStarted_GivesANegativeStart()
        {
            HeardLine("line-1", "m-elena", "char-elena", 100d, 100.5d, 102d);
            At(103d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));
            At(103.4d, () => StartLine("line-2", "m-adrian"));

            StringAssert.Contains("silence_ms=1000 wait_ms=1400 start_ms=-400", HandoffEntries().Single());
            AssertStats(Handoffs.Start, 1, -400d);
        }

        [Test]
        public void LineBeforeAnyPress_IsNeverMuted_AndLogsItsStartToItsFirstAudio()
        {
            StartLine("line-1", "m-ryan");
            At(101.25d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-ryan")));

            Assert.That(_audio.Calls, Is.Empty, "nothing silences or needs to unsilence a line before the first press");
            Assert.IsFalse(_session.IsSuppressed("char-ryan"));
            Assert.That(LineEntries(), Is.EqualTo(new[]
            {
                "[Convai Group Conversation] Line: line=line-1 speaker='m-ryan' gen=0 start_ms=1250 " +
                "mutedAtLineStart=no mutedAtAudio=no"
            }));
        }

        [Test]
        public void SpeakerAudibleBeforeItsLineStarted_LogsANegativeStart_OncePerLine()
        {
            _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian"));
            At(102.5d, () => StartLine("line-1", "m-adrian"));
            At(103d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped("char-adrian")));
            At(103.1d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));
            At(104d, () => EndLine("line-1", "m-adrian", "completed"));

            StringAssert.Contains(" start_ms=-2500 ", LineEntries().Single(),
                "audio heard before its line-started means the room event was late, not the audio");
        }

        [Test]
        public void LineEndingUnheard_LogsItsStatus_ButADeclinedLineLogsNothing()
        {
            StartLine("line-1", "m-elena");
            At(103d, () => EndLine("line-1", "m-elena", "completed"));
            At(103.5d, () => StartLine("line-2", "m-adrian"));
            At(104d, () => EndLine("line-2", "m-adrian", "declined"));

            string entry = LineEntries().Single();
            StringAssert.Contains("line=line-1 speaker='m-elena' gen=0 unheard=completed after_ms=3000 " +
                                  "mutedAtLineStart=no mutedAtEnd=no", entry);
            StringAssert.DoesNotContain("Line text", entry, "what was said is never logged");
        }

        [Test]
        public void AnswerToAPress_ReportsItsSpeakerMutedWhenTheLineStartedArrived()
        {
            _session.BeginPress("m-elena");
            _session.EndPress();
            StartLine("line-1", "m-adrian", 1);
            At(100.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));

            StringAssert.Contains(" start_ms=500 mutedAtLineStart=yes mutedAtAudio=no", LineEntries().Single(),
                "the line-started lifted the press mute, so audio sent before it arrived was dropped");
        }

        [Test]
        public void Summary_ReportsOrderStatistics_OfTheNewestSamplesOnly()
        {
            double[] silences = { 3d, 1d, 5d, 2d, 4d };
            double t = 100d;
            HeardLine("line-0", "m-elena", "char-elena", t, t, t + 1d);
            t += 1d;
            for (int i = 0; i < silences.Length; i++)
            {
                t += silences[i];
                string member = i % 2 == 0 ? "adrian" : "elena";
                HeardLine($"line-{i + 1}", "m-" + member, "char-" + member, t, t, t + 1d);
                t += 1d;
            }

            GroupConversationHandoffLog.LatencyStats stats = Handoffs.Silence;
            Assert.That(stats.Count, Is.EqualTo(5));
            Assert.That(stats.Median, Is.EqualTo(3000d).Within(1e-6));
            Assert.That(stats.Percentile10, Is.EqualTo(1400d).Within(1e-6));
            Assert.That(stats.Percentile90, Is.EqualTo(4600d).Within(1e-6));
            Assert.That(stats.Min, Is.EqualTo(1000d).Within(1e-6));
            Assert.That(stats.Max, Is.EqualTo(5000d).Within(1e-6));

            for (int i = 0; i < GroupConversationHandoffLog.SampleCapacity; i++)
            {
                t += 0.75d;
                string member = i % 2 == 0 ? "ryan" : "elena";
                HeardLine($"line-late-{i}", "m-" + member, "char-" + member, t, t, t + 1d);
                t += 1d;
            }

            stats = Handoffs.Silence;
            Assert.That(stats.Count, Is.EqualTo(GroupConversationHandoffLog.SampleCapacity));
            Assert.That(stats.Max, Is.EqualTo(750d).Within(1e-6), "the oldest samples were dropped");
        }

        [Test]
        public void Dispose_UnsubscribesAndStopsRecording()
        {
            HeardLine("line-1", "m-elena", "char-elena", 100d, 100.5d, 102d);
            At(103d, () => StartLine("line-2", "m-adrian"));

            _session.Dispose();
            At(103.5d, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started("char-adrian")));

            Assert.That(HandoffEntries(), Is.Empty);
            StringAssert.Contains("line=line-1 ", LineEntries().Single(),
                "disposing closes line-2 without reporting it unheard");
            Assert.That(Handoffs.Silence.Count, Is.Zero);
            Assert.That(_hub.GetSubscriptionCount<CharacterAudioPlaybackStateChanged>(), Is.Zero);
            Assert.That(_hub.GetSubscriptionCount<CharacterSpeechStateChanged>(), Is.Zero);
            Assert.That(_hub.GetSubscriptionCount<LipSyncPackedDataReceived>(), Is.Zero);
        }

        private void At(double now, System.Action action)
        {
            _now = now;
            action();
        }

        // A line whose audio is heard from audibleAt to silentAt, where its line-ended also arrives. The stop is
        // reported StopDelay later.
        private void HeardLine(string lineId, string membershipId, string characterId, double startedAt,
            double audibleAt, double silentAt, int generation = 0)
        {
            At(startedAt, () => StartLine(lineId, membershipId, generation));
            At(audibleAt, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Started(characterId)));
            At(silentAt, () => EndLine(lineId, membershipId, "completed"));
            At(silentAt + StopDelay, () => _hub.Publish(CharacterAudioPlaybackStateChanged.Stopped(characterId)));
        }

        private static void AssertStats(GroupConversationHandoffLog.LatencyStats stats, int count, double only)
        {
            Assert.That(stats.Count, Is.EqualTo(count));
            Assert.That(stats.Median, Is.EqualTo(only).Within(1e-6));
            Assert.That(stats.Min, Is.EqualTo(only).Within(1e-6));
            Assert.That(stats.Max, Is.EqualTo(only).Within(1e-6));
        }

        private string[] HandoffEntries() =>
            _logger.Entries.Where(e => e.Level == LogLevel.Info && e.Message.Contains("Handoff:"))
                .Select(e => e.Message).ToArray();

        private string[] LineEntries() =>
            _logger.Entries.Where(e => e.Level == LogLevel.Info && e.Message.Contains("] Line:"))
                .Select(e => e.Message).ToArray();

        private void StartLine(string lineId, string membershipId, int generation = 0) =>
            Publish("conversation-line-started", new ConversationLineStartedPayload
            {
                Generation = generation, LineId = lineId, MembershipId = membershipId, Reason = "topic"
            });

        private void EndLine(string lineId, string membershipId, string status) =>
            Publish("conversation-line-ended", new ConversationLineEndedPayload
            {
                LineId = lineId, MembershipId = membershipId, Status = status, Text = "Line text"
            });

        private void Publish(string type, GroupConversationEventPayload payload)
        {
            payload.Seq = ++_seq;
            payload.RoomSessionId = RoomId;
            _hub.Publish(GroupConversationEventReceived.Create(type, payload.Seq, RoomId, "participant-a", payload));
        }

        private static LipSyncPackedDataReceived LipSync(string characterId) =>
            LipSyncPackedDataReceived.Create(characterId, "participant-a",
                new LipSyncPackedChunk(LipSyncProfileId.ARKit, 60f, new[] { "jawOpen" }, new[] { new[] { 0.5f } }));
    }
}
