using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.EditMode.Runtime;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public class PlayerConversationInputTests
    {
        [Test]
        public void Interim_Stop_Without_Final_Does_Not_Emit_Completed()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub);

            coordinator.HandleStart();
            coordinator.HandleInterim("Hello");
            coordinator.HandleStop();

            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.Completed);
        }

        [Test]
        public void AsrFinal_Stop_Completes_After_Grace_Window()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub);

            coordinator.HandleStart();
            coordinator.HandleInterim("Tell me");
            coordinator.HandleAsrFinal("Tell me if");
            coordinator.HandleStop();

            Assert.IsFalse(transcripts.Phases.Contains(TranscriptionPhase.Completed));

            Assert.That(transcripts.Completed.Wait(TimeSpan.FromSeconds(1)), Is.True,
                "The ASR-final grace window did not complete the session.");

            CollectionAssert.AreEqual(
                new[]
                {
                    TranscriptionPhase.Listening,
                    TranscriptionPhase.Interim,
                    TranscriptionPhase.AsrFinal,
                    TranscriptionPhase.Completed
                },
                transcripts.Phases);
        }

        [Test]
        public void AsrFinal_Stop_InAWebGLPlayer_CompletesOnThePlayerLoop()
        {
            using var loop = new PlayerLoopScope();
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub);

            coordinator.HandleStart();
            coordinator.HandleAsrFinal("Tell me if");
            coordinator.HandleStop();

            Assert.That(transcripts.Completed.Wait(TimeSpan.FromMilliseconds(500)), Is.False,
                "The grace window elapsed on a framework timer, which never fires in a WebGL player.");

            loop.Advance(0.2);

            Assert.That(transcripts.Completed.Wait(TimeSpan.FromSeconds(1)), Is.True,
                "The grace window did not complete the session on the player loop.");
        }

        [Test]
        public void ProcessedFinal_Within_Grace_Window_Completes_Once_With_Its_Speaker()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub);
            var speakerInfo = new SpeakerInfo("speaker-1", "Rishav", "PA_1");

            coordinator.HandleStart();
            coordinator.HandleAsrFinal("tell me if");
            coordinator.HandleStop();

            coordinator.HandleProcessedFinal("tell me if you can hear me", speakerInfo);

            Assert.AreEqual(1, transcripts.Phases.Count(phase => phase == TranscriptionPhase.Completed));
            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.ProcessedFinal,
                "The processed text reaches the transcript as FinalUserTranscriptionReceived only.");
            Assert.AreEqual(speakerInfo, transcripts.Transcripts.Last().SpeakerInfo);
        }

        [Test]
        public void LateProcessedFinal_PublishesNothingAndStartsNoSession()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub);
            var speakerInfo = new SpeakerInfo("speaker-1", "Player", "PA_1");

            coordinator.HandleStart();
            coordinator.HandleProcessedFinal("Hello", speakerInfo);
            coordinator.HandleStop();
            int eventCountAfterCompletion = transcripts.Transcripts.Length;

            coordinator.HandleProcessedFinal("Hello", speakerInfo);

            Assert.AreEqual(eventCountAfterCompletion, transcripts.Transcripts.Length);
            Assert.AreEqual(1, transcripts.Phases.Count(phase => phase == TranscriptionPhase.Completed));
            Assert.That(coordinator.CurrentSessionId, Is.Empty);
        }

        [Test]
        public void VoiceTurn_IsPublishedUnderItsSessionId_ForThePlayer()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub, session: new TestPlayerSession("Kaan"));

            coordinator.HandleStart();
            string sessionId = coordinator.CurrentSessionId;
            coordinator.HandleInterim("Hello");
            coordinator.HandleProcessedFinal("Hello.", new SpeakerInfo("speaker-1", "John", "PA_1"));
            coordinator.HandleStop();

            Assert.That(sessionId, Is.Not.Empty);
            Assert.That(transcripts.Transcripts.Select(e => e.TurnId), Is.All.EqualTo(sessionId));
            Assert.That(transcripts.Transcripts.Select(e => e.MessageId), Is.All.EqualTo(sessionId));
            Assert.That(transcripts.Transcripts.Select(e => e.PlayerId),
                Is.All.EqualTo(TestPlayerSession.Id),
                "The local player keeps its configured id; the speaker directory id rides on SpeakerInfo.");
            Assert.That(transcripts.Transcripts.Select(e => e.Text),
                Is.EqualTo(new[] { string.Empty, "Hello", string.Empty }));
        }

        // A configured name is authoritative; the "You" placeholder is not a name anyone chose and yields to the
        // backend's speaker name, so a second human in a multi-user room is not labelled "You".
        [TestCase("Kaan", "John", "Kaan")]
        [TestCase("You", "John", "John")]
        [TestCase("", "John", "John")]
        [TestCase("", "", "You")]
        [TestCase("  Kaan  ", "", "Kaan")]
        public void VoiceTurn_DisplayName_FollowsThePlayerNameRule(string playerName, string speakerName,
            string expected)
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput coordinator = NewCoordinator(hub, session: new TestPlayerSession(playerName));

            coordinator.HandleStart();
            coordinator.HandleProcessedFinal("Hello.", new SpeakerInfo("speaker-1", speakerName, "PA_1"));
            coordinator.HandleStop();

            Assert.AreEqual(expected, transcripts.Transcripts.Last().PlayerName);
        }

        [Test]
        public void VoiceTurn_ReadsThePlayerNameAtPublishTime()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            var session = new TestPlayerSession("Risha");
            PlayerConversationInput coordinator = NewCoordinator(hub, session: session);

            coordinator.HandleStart();
            session.PlayerName = "Updated";
            coordinator.HandleInterim("Hello");

            Assert.That(transcripts.Transcripts.Select(e => e.PlayerName),
                Is.EqualTo(new[] { "Risha", "Updated" }));
        }

        [Test]
        public void WithoutAnEventHub_TheSpeechCycleStillRuns()
        {
            var coordinator = new PlayerConversationInput(new TestPlayerSession(), new RecordingUnityScheduler(), null,
                TestLogger.Silent, () => Start);

            coordinator.HandleStart();
            coordinator.HandleInterim("Hello");
            coordinator.HandleProcessedFinal("Hello.", SpeakerInfo.Empty);
            coordinator.HandleStop();

            Assert.That(coordinator.CurrentSessionId, Is.Empty);
        }

        [Test]
        public void TypedEcho_IsPublishedOnlyAsTheProcessedFinal_UnderItsSubmissionId()
        {
            var hub = new FakeEventHub();
            var transcripts = new List<PlayerTranscriptReceived>();
            var finals = new List<FinalUserTranscriptionReceived>();
            hub.Subscribe<PlayerTranscriptReceived>(transcripts.Add);
            hub.Subscribe<FinalUserTranscriptionReceived>(finals.Add);
            var session = new PlayerSessionAdapter(new TestPlayerAgent("Rishav"), hub);
            PlayerConversationInput input = NewCoordinator(hub, session: session);

            input.HandleProcessedFinal(new FinalUserTranscriptionPayload
            {
                Text = "hello", MessageId = "typed-1", SpeakerId = "srv-id", SpeakerName = "Server Name",
                ParticipantId = "p1"
            });

            FinalUserTranscriptionReceived echo = finals.Single();
            Assert.AreEqual("typed-1", echo.MessageId);
            Assert.AreEqual("hello", echo.Text);
            Assert.AreEqual(TranscriptCorrelationQuality.Explicit, echo.MessageIdQuality);
            Assert.That(transcripts, Is.Empty, "The echo is not published a second time as a typed line.");
        }

        [Test]
        public void PlayerSessionAdapter_WithAHub_RequiresAPlayerId()
        {
            Assert.Throws<ArgumentException>(() =>
                _ = new PlayerSessionAdapter(new TestPlayerAgent("Rishav", playerId: ""), new FakeEventHub()));
            Assert.DoesNotThrow(() => _ = new PlayerSessionAdapter(new TestPlayerAgent("Rishav", playerId: ""), null));
        }

        private static readonly DateTime Start = new(2026, 9, 25, 12, 0, 0, DateTimeKind.Utc);

        [Test]
        public void TwoQuickTypedLines_BothEchoesAreRecognised()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            Func<int> starts = CountStarts(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.RegisterTypedText("msg-1", "hello");
            input.RegisterTypedText("msg-2", "how are you");
            ReplayTypedEcho(input, "hello");
            ReplayTypedEcho(input, "how are you");

            Assert.That(starts(), Is.Zero);
            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.AsrFinal,
                "An unrecognised echo becomes a second, voice-style row.");
        }

        [Test]
        public void EchoLaterThanThreeSeconds_IsStillRecognised()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            Func<int> starts = CountStarts(hub);
            DateTime now = Start;
            PlayerConversationInput input = NewCoordinator(hub, () => now);

            input.RegisterTypedText("msg-1", "hello");
            now = now.AddSeconds(5);
            ReplayTypedEcho(input, "hello");

            Assert.That(starts(), Is.Zero);
            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.AsrFinal);
        }

        [Test]
        public void EchoAtExactlyTenSeconds_IsStillRecognised()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            Func<int> starts = CountStarts(hub);
            DateTime now = Start;
            PlayerConversationInput input = NewCoordinator(hub, () => now);

            input.RegisterTypedText("msg-1", "hello");
            now = now.AddSeconds(10);
            ReplayTypedEcho(input, "hello");

            Assert.That(starts(), Is.Zero);
            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.AsrFinal);
        }

        [Test]
        public void EchoLaterThanTenSeconds_IsTreatedAsSpeech()
        {
            var hub = new FakeEventHub();
            Func<int> starts = CountStarts(hub);
            DateTime now = Start;
            PlayerConversationInput input = NewCoordinator(hub, () => now);

            input.RegisterTypedText("msg-1", "hello");
            now = now.AddSeconds(11);
            ReplayTypedEcho(input, "hello");

            Assert.That(starts(), Is.EqualTo(1));
        }

        [Test]
        public void FifthTypedLine_RetiresTheOldest()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            string[] lines = { "line one", "line two", "line three", "line four", "line five" };
            for (int i = 0; i < lines.Length; i++)
                input.RegisterTypedText($"msg-{i + 1}", lines[i]);
            ReplayTypedEcho(input, "line one");

            CollectionAssert.Contains(transcripts.Phases, TranscriptionPhase.AsrFinal);
        }

        [Test]
        public void EchoWithASingleStop_DoesNotHoldBackTheNextRealStart()
        {
            var hub = new FakeEventHub();
            Func<int> starts = CountStarts(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.RegisterTypedText("msg-1", "hello");
            ReplayTypedEcho(input, "hello", secondStop: false);
            input.HandleStartedSpeaking();

            Assert.That(starts(), Is.EqualTo(1),
                "The echo must not leave the player marked as speaking, or the real start is taken for a duplicate.");
        }

        [Test]
        public void AnUnrelatedAcknowledgement_KeepsTheLinePending()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            Func<int> starts = CountStarts(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.RegisterTypedText("msg-1", "hey");
            input.HandleProcessedFinal(new FinalUserTranscriptionPayload
            {
                Text = "something else",
                MessageId = "msg-2"
            });
            ReplayTypedEcho(input, "hey");

            Assert.That(starts(), Is.Zero);
            CollectionAssert.DoesNotContain(transcripts.Phases, TranscriptionPhase.AsrFinal);
        }

        // A service that sends recognition without voice-activity packets: the SDK infers the start from the
        // first interim, so it also has to end that speech at its final. No stop packet is coming.
        [Test]
        public void InterimThenFinal_WithoutVoiceActivityPackets_EndsTheSpeechAndCompletesTheTranscript()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });

            Assert.That(speaking, Is.EqualTo(new[] { true, false }),
                "A start the SDK inferred must be followed by a stop, or the player is speaking forever.");
            Assert.That(transcripts.Completed.Wait(TimeSpan.FromSeconds(1)), Is.True,
                "The transcript of an inferred speech must complete like any other.");
            Assert.AreEqual(1, transcripts.Phases.Count(phase => phase == TranscriptionPhase.Completed));
        }

        [Test]
        public void InferredSpeech_EndedByAProcessedFinalAlone_Completes()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleProcessedFinal(new FinalUserTranscriptionPayload { Text = "Tell me a story." });

            Assert.That(speaking, Is.EqualTo(new[] { true, false }));
            CollectionAssert.Contains(transcripts.Phases, TranscriptionPhase.Completed);
        }

        [Test]
        public void InferredSpeech_PromotedByAVoiceActivityStart_StaysOpenUntilItsStop()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleStartedSpeaking();
            // Hands Free sends a final for each segment while the player is still talking.
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });

            Assert.That(speaking, Is.EqualTo(new[] { true, true }),
                "Voice activity owns this speech now; only its stop ends it.");

            input.HandleStoppedSpeaking();
            Assert.That(speaking, Is.EqualTo(new[] { true, true, false }));
        }

        [Test]
        public void SpeechStartedByVoiceActivity_IsNotEndedByItsFinals()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });

            Assert.That(speaking, Is.EqualTo(new[] { true }));

            input.HandleStoppedSpeaking();
            Assert.That(speaking, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void AVoiceActivityStopAfterAnInferredEnd_IsNotASecondStop()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });
            // A service that sends stops but not starts: the stop for the speech the final already ended.
            input.HandleStoppedSpeaking();

            Assert.That(speaking, Is.EqualTo(new[] { true, false }));
            Assert.That(transcripts.Completed.Wait(TimeSpan.FromSeconds(1)), Is.True);
            Assert.AreEqual(1, transcripts.Phases.Count(phase => phase == TranscriptionPhase.Completed));
        }

        [Test]
        public void AnInterimAfterAnInferredEnd_OpensTheNextSpeech()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "And", IsFinal = false });

            Assert.That(speaking, Is.EqualTo(new[] { true, false, true }));
        }

        // The live room dropped the speech's user-stopped-speaking; a character's reply showed the turn was over.
        [Test]
        public void ServerTurnEvidence_EndsAVoiceActivitySpeechWithAFinal_AndItsLateStopIsIgnored()
        {
            var hub = new FakeEventHub();
            TranscriptRecorder transcripts = Record(hub);
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });
            input.EndSpeechOnServerTurnEvidence(requireFinal: true);

            Assert.That(speaking, Is.EqualTo(new[] { true, false }));
            Assert.That(transcripts.Completed.Wait(TimeSpan.FromSeconds(1)), Is.True,
                "The transcript completes as it would at the stop.");
            Assert.AreEqual(1, transcripts.Phases.Count(phase => phase == TranscriptionPhase.Completed));

            input.HandleStoppedSpeaking();
            Assert.That(speaking, Is.EqualTo(new[] { true, false }));

            input.HandleStartedSpeaking();
            Assert.That(speaking, Is.EqualTo(new[] { true, false, true }),
                "The next speech is not dropped as a duplicate start.");
        }

        [Test]
        public void ServerTurnEvidence_ThatNeedsAFinal_LeavesASpeechWithoutOne()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me", IsFinal = false });
            input.EndSpeechOnServerTurnEvidence(requireFinal: true);
            Assert.That(speaking, Is.EqualTo(new[] { true }));

            // A group conversation resolved the press, which ends the speech whether or not a final came.
            input.EndSpeechOnServerTurnEvidence(requireFinal: false);
            Assert.That(speaking, Is.EqualTo(new[] { true, false }));
        }

        // Hands Free sends a final for each segment; an interim after it shows the player is still talking.
        [Test]
        public void ServerTurnEvidence_ThatNeedsAFinal_LeavesASpeechThatGoesOnAfterItsFinal()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me about", IsFinal = true });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "the alarm", IsFinal = false });
            input.EndSpeechOnServerTurnEvidence(requireFinal: true);
            Assert.That(speaking, Is.EqualTo(new[] { true }), "The player is still speaking.");

            input.HandleProcessedFinal(new FinalUserTranscriptionPayload { Text = "Tell me about the alarm." });
            input.EndSpeechOnServerTurnEvidence(requireFinal: true);
            Assert.That(speaking, Is.EqualTo(new[] { true, false }), "A final with nothing after it ends the speech.");
        }

        [Test]
        public void ServerTurnEvidence_ThatNeedsAFinal_DoesNotCountAFinalOfAnEarlierSpeech()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "Tell me a story", IsFinal = true });
            input.HandleStoppedSpeaking();
            input.HandleStartedSpeaking();
            input.EndSpeechOnServerTurnEvidence(requireFinal: true);

            Assert.That(speaking, Is.EqualTo(new[] { true, false, true }));
        }

        [Test]
        public void ServerTurnEvidence_LeavesATypedLinesEchoToItsOwnHandling()
        {
            var hub = new FakeEventHub();
            List<bool> speaking = RecordSpeaking(hub);
            PlayerConversationInput input = NewCoordinator(hub, () => Start);

            input.RegisterTypedText("typed-1", "Hello there");
            input.HandleStartedSpeaking();
            input.EndSpeechOnServerTurnEvidence(requireFinal: false);

            Assert.That(speaking, Is.Empty);
        }

        private static List<bool> RecordSpeaking(FakeEventHub hub)
        {
            var speaking = new List<bool>();
            hub.Subscribe<PlayerSpeakingStateChanged>(e => speaking.Add(e.IsSpeaking));
            return speaking;
        }

        // The server's echo of a typed line on its default path.
        private static void ReplayTypedEcho(PlayerConversationInput input, string text, bool secondStop = true)
        {
            input.HandleStartedSpeaking();
            input.HandleStoppedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = text, IsFinal = true });
            if (secondStop) input.HandleStoppedSpeaking();
            input.HandleProcessedFinal(new FinalUserTranscriptionPayload { Text = text });
        }

        private static Func<int> CountStarts(FakeEventHub hub)
        {
            int starts = 0;
            hub.Subscribe<PlayerSpeakingStateChanged>(e =>
            {
                if (e.IsSpeaking) starts++;
            });
            return () => starts;
        }

        /// <summary>
        ///     Built the way the SDK builds it. The logger is optional on the constructor but the
        ///     paths under test log, and a coordinator without one throws rather than staying quiet.
        /// </summary>
        private static PlayerConversationInput NewCoordinator(
            FakeEventHub hub, Func<DateTime> clock = null, IPlayerSession session = null) =>
            new(session ?? new TestPlayerSession(), new RecordingUnityScheduler(), hub, TestLogger.Silent,
                clock ?? (() => Start));

        private static TranscriptRecorder Record(FakeEventHub hub) => new(hub);

        /// <summary>
        ///     The player's transcript events. The grace window completes a turn on a timer thread, so the list is
        ///     locked and read as a snapshot.
        /// </summary>
        private sealed class TranscriptRecorder
        {
            private readonly List<PlayerTranscriptReceived> _transcripts = new();

            /// <summary>Signalled at the Completed phase, the last event of a voice turn.</summary>
            public readonly ManualResetEventSlim Completed = new(false);

            public TranscriptRecorder(FakeEventHub hub) =>
                hub.Subscribe<PlayerTranscriptReceived>(e =>
                {
                    lock (_transcripts) _transcripts.Add(e);
                    if (e.Phase == TranscriptionPhase.Completed) Completed.Set();
                });

            public PlayerTranscriptReceived[] Transcripts
            {
                get
                {
                    lock (_transcripts) return _transcripts.ToArray();
                }
            }

            public TranscriptionPhase[] Phases => Transcripts.Select(e => e.Phase).ToArray();
        }

        private sealed class TestPlayerSession : IPlayerSession
        {
            public const string Id = "player-1";

            public TestPlayerSession(string playerName = "Player") => PlayerName = playerName;

            public string PlayerId => Id;
            public string PlayerName { get; set; }
        }

        private sealed class TestPlayerAgent : IConvaiPlayerAgent
        {
            public const string Id = "player-1";

            public TestPlayerAgent(string playerName, string playerId = Id)
            {
                PlayerName = playerName;
                PlayerId = playerId;
            }

            public string PlayerName { get; }
            public string PlayerId { get; }
            public UnityEngine.Color NameTagColor => UnityEngine.Color.white;
        }
    }
}
