using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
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
    ///     Transcripts when room messages are lost, driven through the real <see cref="GroupConversationSession" /> and
    ///     <see cref="RoomTranscriptEngine" /> and read from <see cref="ConvaiTranscripts" />: a reply that lost chunks of its text is repaired from its
    ///     completed line's text or from what the voice reported speaking, a player turn that lost its processed final
    ///     takes the press's transcript, and text arriving for a closed reply is counted.
    /// </summary>
    public sealed class RoomTranscriptEngineLossTests
    {
        private const string RoomSessionId = "room-1";
        private const string FullLine = "I think it's the motor. Ryan, did you hear the pressure alarm?";

        private EventHub _hub;
        private TestLogger _logger;
        private GroupConversationSession _session;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;
        private List<TranscriptChange> _changes;
        private long _seq;
        private string _firstPress;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _logger = new TestLogger();
            _session = new GroupConversationSession(RoomSessionId, new[] { new GroupMember("member-a", "npc-a", null) },
                new RecordingGroupSender(), new RecordingGroupAudio(), _hub);
            _engine = new RoomTranscriptEngine(_hub, _logger,
                membershipId => membershipId == "member-a" ? ("npc-a", "agent-a") : default);
            _transcripts = new ConvaiTranscripts(_engine);
            _changes = new List<TranscriptChange>();
            _transcripts.Subscribe(batch => _changes.AddRange(batch.Changes),
                new TranscriptSubscriptionOptions { Replay = false });
            _seq = 0;
            _firstPress = _session.BeginPress("member-a");
        }

        [TearDown]
        public void TearDown()
        {
            _transcripts.Dispose();
            _engine.Dispose();
            _session.Dispose();
        }

        [Test]
        public void CompletedLineText_RepairsAFinalReplyThatLostItsOpening_AsOneCorrection()
        {
            _hub.Publish(LineStarted("line-1"));
            // The first deltas were lost.
            _hub.Publish(Delta(" the motor. Ryan, did you hear"));
            _hub.Publish(Delta(" the pressure alarm?"));
            _hub.Publish(Completed());

            _hub.Publish(LineEnded("line-1", "completed", FullLine));
            _hub.Publish(LineEnded("line-1", "completed", FullLine));

            TranscriptEntry entry = Entry();
            Assert.That(entry.Text, Is.EqualTo(FullLine));
            Assert.That(entry.IsFinal, Is.True);
            Assert.That(entry.Source, Is.EqualTo(TranscriptEntrySource.CharacterText));
            Assert.That(entry.SpokenText, Is.EqualTo(FullLine), "A reply heard whole was heard with its lost text.");
            Assert.That(_changes.Count(change => change.Kind == TranscriptChangeKind.Corrected), Is.EqualTo(1),
                "A relayed copy of the line's end changes nothing.");
        }

        [Test]
        public void CompletedLineText_RepairsAFinalReplyThatLostChunksInTheMiddle()
        {
            _hub.Publish(LineStarted("line-1"));
            _hub.Publish(Delta("I think it's"));
            // " the motor." and " the pressure" were lost.
            _hub.Publish(Delta(" Ryan, did you hear"));
            _hub.Publish(Delta(" alarm?"));
            _hub.Publish(Completed());
            Assert.That(Entry().Text, Is.EqualTo("I think it's Ryan, did you hear alarm?"));

            _hub.Publish(LineEnded("line-1", "completed", FullLine));

            Assert.That(Entry().Text, Is.EqualTo(FullLine));
            Assert.That(_changes.Count(change => change.Kind == TranscriptChangeKind.Corrected), Is.EqualTo(1));
        }

        [Test]
        public void CompletedLineText_ForAnOpenReply_IsAppliedWhenTheReplyCloses()
        {
            var finalized = new List<TranscriptChange>();
            using IDisposable finals = _transcripts.SubscribeFinalized(finalized.Add);

            _hub.Publish(LineStarted("line-1"));
            _hub.Publish(Delta(" the motor. Ryan, did you hear"));
            _hub.Publish(LineEnded("line-1", "completed", FullLine));

            Assert.That(Entry().Text, Is.EqualTo(" the motor. Ryan, did you hear"), "The open reply keeps streaming.");

            _hub.Publish(Delta(" the pressure alarm?"));
            _hub.Publish(Completed());

            Assert.That(finalized.Single().Entry.Text, Is.EqualTo(FullLine));
            Assert.That(_changes.Any(change => change.Kind == TranscriptChangeKind.Corrected), Is.False);
        }

        [TestCase("completed", "I think it's the motor. Ryan, did you hear the pressure…",
            TestName = "LineText_CutWithAnEllipsis_ChangesNothing")]
        [TestCase("completed", "I think it's the motor. Ryan, did you hear the pressure...",
            TestName = "LineText_CutWithThreeDots_ChangesNothing")]
        [TestCase("completed", "Ryan, did you hear the pressure alarm?",
            TestName = "LineText_ThatHoldsOnlyPartOfTheReply_ChangesNothing")]
        [TestCase("completed", " the  motor.\nRyan, did you hear the pressure alarm? ",
            TestName = "LineText_DifferingOnlyInWhitespace_ChangesNothing")]
        // The server sends the line the model's raw text and the client the text with markdown flattened and
        // performed audio tags removed.
        [TestCase("completed", " the **motor**. Ryan, did you hear the pressure alarm?",
            TestName = "LineText_DifferingOnlyInMarkdown_ChangesNothing")]
        [TestCase("completed", " the motor. [sighs] Ryan, did you hear the pressure alarm?",
            TestName = "LineText_DifferingOnlyInAnAudioTag_ChangesNothing")]
        [TestCase("completed", "I think it's the engine. Ryan, did you hear the pressure alarm?",
            TestName = "LineText_ThatRewordsTheReply_ChangesNothing")]
        [TestCase("interrupted", FullLine,
            TestName = "LineText_OfALineThatDidNotComplete_ChangesNothing")]
        public void LineText_ThatIsNotClearlyMoreComplete_LeavesTheReplyAlone(string status, string lineText)
        {
            _hub.Publish(LineStarted("line-1"));
            _hub.Publish(Delta(" the motor. Ryan, did you hear the pressure alarm?"));
            _hub.Publish(Completed());

            _hub.Publish(LineEnded("line-1", status, lineText));

            Assert.That(Entry().Text, Is.EqualTo(" the motor. Ryan, did you hear the pressure alarm?"));
            Assert.That(_changes.Any(change => change.Kind == TranscriptChangeKind.Corrected), Is.False);
        }

        [Test]
        public void LineText_RepairsOnlyTheReplyTaggedWithTheLine()
        {
            _hub.Publish(Delta("Untagged reply.", "reply-0"));
            _hub.Publish(Completed("reply-0"));

            _hub.Publish(LineEnded("line-9", "completed", "So: Untagged reply. And more."));

            Assert.That(Entry("reply-0").Text, Is.EqualTo("Untagged reply."));
        }

        [Test]
        public void VoiceReport_ThatHoldsTheWholeGeneratedTextAndMore_RepairsACompletedReply()
        {
            _hub.Publish(Delta(" the motor."));
            _hub.Publish(Spoken("I think it's the motor."));
            _hub.Publish(Completed());

            TranscriptEntry entry = Entry();
            Assert.That(entry.Text, Is.EqualTo("I think it's the motor."));
            Assert.That(entry.Source, Is.EqualTo(TranscriptEntrySource.CharacterText));
            Assert.That(entry.SpokenText, Is.EqualTo("I think it's the motor."));
            Assert.That(entry.SpokenExtent, Is.EqualTo(TranscriptSpokenExtent.Complete));
        }

        [Test]
        public void VoiceReport_WithRewordedText_LeavesTheGeneratedText()
        {
            _hub.Publish(Delta("It costs $5."));
            _hub.Publish(Spoken("It costs five dollars."));
            _hub.Publish(Completed());

            Assert.That(Entry().Text, Is.EqualTo("It costs $5."));
        }

        [Test]
        public void VoiceReport_OfAReplyCutShort_LeavesTheGeneratedText()
        {
            _hub.Publish(Delta(" the motor."));
            _hub.Publish(Spoken("I think it's the motor."));
            _hub.Publish(CharacterTurnCompleted.Create("npc-a", "agent-a", true, turnId: "reply-1"));

            Assert.That(Entry().Text, Is.EqualTo(" the motor."));
        }

        [Test]
        public void PlayerUtterance_CompletesAVoiceTurnWhoseProcessedFinalWasLost()
        {
            _hub.Publish(Voice("Ryan, what did the", "voice-1"));
            _hub.Publish(Utterance("Ryan, what did the alarm say?"));

            TranscriptEntry entry = Entry("voice-1");
            Assert.That(entry.Text, Is.EqualTo("Ryan, what did the alarm say?"));
            Assert.That(entry.IsFinal, Is.True);
            Assert.That(entry.Source, Is.EqualTo(TranscriptEntrySource.ProcessedVoice));
        }

        [TestCase("Ryan what did the", TestName = "PlayerUtterance_CompletesAnInterimWithoutItsPunctuation")]
        [TestCase("ryan, What did THE", TestName = "PlayerUtterance_CompletesAnInterimInAnotherCase")]
        public void PlayerUtterance_CompletesAnInterimThatDiffersOnlyInPunctuationOrCase(string interim)
        {
            _hub.Publish(Voice(interim, "voice-1"));
            _hub.Publish(Utterance("Ryan, what did the alarm say?"));

            TranscriptEntry entry = Entry("voice-1");
            Assert.That(entry.Text, Is.EqualTo("Ryan, what did the alarm say?"));
            Assert.That(entry.IsFinal, Is.True);
        }

        [Test]
        public void PlayerUtterance_AfterAnEarlierVoiceTurnCommittedWithoutItsFinal_IsApplied()
        {
            // Each reply opened before its press's processed final, so both voice turns closed without one.
            _hub.Publish(Voice("First question", "voice-1"));
            _hub.Publish(Delta("An answer.", "reply-1"));
            _hub.Publish(Completed("reply-1"));
            string secondPress = _session.BeginPress("member-a");
            _hub.Publish(Voice("Second question", "voice-2"));
            _hub.Publish(Delta("Another answer.", "reply-2"));

            _hub.Publish(Utterance("Second question, please?", secondPress));

            Assert.That(Entry("voice-2").Text, Is.EqualTo("Second question, please?"));
            Assert.That(Entry("voice-1").Text, Is.EqualTo("First question"));
            Assert.That(_logger.Entries.Where(entry => entry.Level == LogLevel.Warning), Is.Empty,
                "The press names the turn, so an older turn without its final does not make it ambiguous.");
        }

        [Test]
        public void PlayerUtterance_AfterTheProcessedFinal_ChangesNothing()
        {
            _hub.Publish(Voice("Ryan what did the", "voice-1"));
            _hub.Publish(ProcessedFinal("Ryan, what did the alarm say?"));
            _changes.Clear();

            _hub.Publish(Utterance("Ryan, what did the alarm say"));

            Assert.That(Entry("voice-1").Text, Is.EqualTo("Ryan, what did the alarm say?"));
            Assert.That(_changes, Is.Empty);
        }

        [Test]
        public void PlayerUtterance_LeavesAnOlderTurnWithoutItsProcessedFinalAlone()
        {
            // voice-1 closed without its processed final when a reply opened; voice-2 got its own.
            _hub.Publish(Voice("First question", "voice-1"));
            _hub.Publish(Delta("An answer.", "reply-1"));
            _hub.Publish(Voice("Second question", "voice-2"));
            _hub.Publish(ProcessedFinal("Second question?"));

            _hub.Publish(Utterance("Second question?"));

            Assert.That(Entry("voice-1").Text, Is.EqualTo("First question"));
            Assert.That(Entry("voice-2").Text, Is.EqualTo("Second question?"));
        }

        [Test]
        public void PlayerUtterance_CutWithAnEllipsis_IsNotUsed()
        {
            _hub.Publish(Voice("Ryan, what did the", "voice-1"));
            _hub.Publish(Utterance("Ryan, what did the alarm…"));

            TranscriptEntry entry = Entry("voice-1");
            Assert.That(entry.Text, Is.EqualTo("Ryan, what did the"));
            Assert.That(entry.IsFinal, Is.False);
        }

        [Test]
        public void PlayerUtterance_RelayedAfterANewerVoiceTurn_DoesNotCompleteThatTurn()
        {
            _hub.Publish(Voice("Repeat this", "voice-1"));
            GroupConversationEventReceived utterance = Utterance("Repeat this request.");
            _hub.Publish(utterance);
            _hub.Publish(Voice("Repeat this", "voice-2"));
            _changes.Clear();

            _hub.Publish(utterance);
            _hub.Publish(Utterance("Repeat this request."));

            Assert.That(Entry("voice-2").Text, Is.EqualTo("Repeat this"));
            Assert.IsFalse(Entry("voice-2").IsFinal);
            Assert.That(_changes, Is.Empty, "Relays of one press cannot be applied to another voice turn.");
        }

        [Test]
        public void PlayerUtterance_FirstDelayedOlderPressCannotCompleteANewerTurnWithTheSamePrefix()
        {
            _hub.Publish(Voice("Repeat this", "voice-1"));
            _hub.Publish(Delta("An answer.", "reply-1"));
            string secondPress = _session.BeginPress("member-a");
            _hub.Publish(Voice("Repeat this", "voice-2"));
            _changes.Clear();

            _hub.Publish(Utterance("Repeat this old request.", _firstPress));

            Assert.That(Entry("voice-2").Text, Is.EqualTo("Repeat this"));
            Assert.That(Entry("voice-2").IsFinal, Is.False);
            Assert.That(_changes, Is.Empty);
            _hub.Publish(Utterance("Repeat this new request.", secondPress));
            Assert.That(Entry("voice-2").Text, Is.EqualTo("Repeat this new request."));
            Assert.That(Entry("voice-2").IsFinal, Is.True);
        }

        [Test]
        public void PlayerUtterance_ForANewPressWithoutVoiceTextCannotRepairThePreviousPress()
        {
            _hub.Publish(Voice("Repeat this", "voice-1"));
            string secondPress = _session.BeginPress("member-a");
            _hub.Publish(Utterance("Repeat this new request.", secondPress));

            Assert.That(Entry("voice-1").Text, Is.EqualTo("Repeat this"));
            Assert.That(Entry("voice-1").IsFinal, Is.False);
        }

        [Test]
        public void PlayerUtterance_WithoutCorroboratingText_DoesNotReplaceANewerVoiceTurn()
        {
            _hub.Publish(Voice("Earlier question", "voice-1"));
            _hub.Publish(Delta("Earlier answer.", "reply-1"));
            _hub.Publish(Voice("Different current question", "voice-2"));

            _hub.Publish(Utterance("Earlier question?"));

            Assert.That(Entry("voice-2").Text, Is.EqualTo("Different current question"));
            Assert.IsFalse(Entry("voice-2").IsFinal);
        }

        [Test]
        public void TextForAClosedReply_IsDroppedAndCounted()
        {
            _hub.Publish(Delta("Done."));
            _hub.Publish(Completed());

            _hub.Publish(Delta(" Text of a reply whose start was lost."));
            _hub.Publish(Delta(" More of it."));

            Assert.That(Entry().Text, Is.EqualTo("Done."));
            Assert.That(_engine.DroppedLateTextCount, Is.EqualTo(2));
        }

        private TranscriptEntry Entry(string entryId = "reply-1")
        {
            Assert.That(_transcripts.TryGetEntry(entryId, out TranscriptEntry entry), Is.True, entryId);
            return entry;
        }

        // A bot-llm-text delta of npc-a's reply.
        private static CharacterTranscriptReceived Delta(string text, string turnId = "reply-1") =>
            new(
                "npc-a",
                "Npc",
                text,
                TranscriptLifecycle.Streaming,
                participantId: "agent-a",
                turnId: turnId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false);

        // bot-output for a voice without word timings: a sentence the voice spoke.
        private static CharacterTranscriptReceived Spoken(string text) =>
            new(
                "npc-a",
                "Npc",
                text,
                TranscriptLifecycle.Stable,
                participantId: "agent-a",
                turnId: "reply-1",
                sourceKind: TranscriptSegmentSourceKind.BotOutput,
                isSpoken: true);

        private static CharacterTurnCompleted Completed(string turnId = "reply-1") =>
            CharacterTurnCompleted.Create("npc-a", "agent-a", false, turnId: turnId);

        private static PlayerTranscriptReceived Voice(string text, string id) =>
            PlayerTranscriptReceived.Create("player-1", "You", text, TranscriptionPhase.Interim,
                turnId: id, messageId: id);

        private static FinalUserTranscriptionReceived ProcessedFinal(string text) =>
            FinalUserTranscriptionReceived.Create(text, SpeakerInfo.Empty);

        private GroupConversationEventReceived LineStarted(string lineId)
        {
            long seq = ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.ConversationLineStarted, seq,
                RoomSessionId, "agent-b", new ConversationLineStartedPayload
                {
                    RoomSessionId = RoomSessionId, Seq = seq, Generation = 1, LineId = lineId,
                    MembershipId = "member-a", Reason = "addressed"
                });
        }

        private GroupConversationEventReceived LineEnded(string lineId, string status, string text)
        {
            long seq = ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.ConversationLineEnded, seq,
                RoomSessionId, "agent-b", new ConversationLineEndedPayload
                {
                    RoomSessionId = RoomSessionId, Seq = seq, LineId = lineId, MembershipId = "member-a",
                    Status = status, Text = text
                });
        }

        private GroupConversationEventReceived Utterance(string transcript, string pressId = null)
        {
            pressId ??= _firstPress;
            long seq = ++_seq;
            return GroupConversationEventReceived.Create(GroupConversationMessageTypes.PlayerUtterance, seq,
                RoomSessionId, "agent-b", new PlayerUtterancePayload
                {
                    RoomSessionId = RoomSessionId, Seq = seq, Generation = 1, PressId = pressId,
                    Transcript = transcript, Mode = "tagged", Reason = "name"
                });
        }
    }
}
