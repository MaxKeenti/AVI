using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Spoken lines and character captions, replayed in the server's order: <c>bot-llm-text</c> deltas and a
    ///     <c>bot-transcription</c> at each sentence end, then <c>bot-started-speaking</c>, word-timing
    ///     <c>bot-output</c> for voices that report it, and the reply's completion. All text is synthetic.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void VoiceWithoutWordTimings_CaptionFillsWhenTheCharacterSpeaks_AndCompletesWithTheReply()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(captions.Add);
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there. How"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hello there. How"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" are you?"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription(" are you?"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            Assert.That(lines, Is.Empty, "Nothing is spoken before bot-started-speaking.");

            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Hello there.", "How are you?" }));
            Assert.That(lines.Select(line => line.LineIndex), Is.EqualTo(new int?[] { 0, 1 }));
            Assert.That(captions.Last().Text, Is.EqualTo("Hello there. How are you?"));
            Assert.That(captions.Last().IsFinal, Is.False);
            Assert.That(captions.Last().Timing, Is.EqualTo(TranscriptCaptionTiming.SpeechActivity));

            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            Assert.That(captions.Last().State, Is.EqualTo(TranscriptCaptionState.Completed));
            Assert.That(captions.Last().Speaker.Id, Is.EqualTo("char-1"));
            string turnId = completions.Single().TurnId;
            Assert.That(turnId, Is.Not.Empty);
            Assert.That(lines.Select(line => line.TurnId), Is.EqualTo(new[] { turnId, turnId }));
        }

        [Test]
        public void VoiceWithoutWordTimings_CompletedReply_EndsWithTheTextAfterItsLastSentenceEnd()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(captions.Add);
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Sure. Here is the list"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Sure. Here is the list"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Sure.", "Here is the list" }));
            // CloseReply publishes the reply's tail line before CharacterTurnCompleted finalizes the caption, so
            // the completed caption already carries the whole reply instead of missing its last line.
            TranscriptCaption caption = transcripts.CurrentCaptions.Captions.Single();
            Assert.That(caption.Text, Is.EqualTo("Sure. Here is the list"));
            Assert.That(caption.State, Is.EqualTo(TranscriptCaptionState.Completed));
        }

        [Test]
        public void ReplyWithAnExplicitTurnIdOnItsText_StillPublishesItsLines()
        {
            // Character text can carry its own turn_id (an explicit field on bot-llm-text),
            // which CharacterTranscriptReceived.TurnId prefers over the reply slot's own id. The projector must
            // still be fed the slot's id, the same one StartSpeech/CloseReply use, or it sees a turn id mismatch
            // on every call and never publishes anything.
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(captions.Add);
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-llm-text", "Sure. Here is the list", "participant-1", turnId: "explicit-turn-1"));
            context.Gateway.ProcessIncoming(CreateBotTranscriptionPacket(
                "bot-transcription", "Sure. Here is the list", "participant-1", turnId: "explicit-turn-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Sure.", "Here is the list" }));
            TranscriptCaption caption = transcripts.CurrentCaptions.Captions.Single();
            Assert.That(caption.Text, Is.EqualTo("Sure. Here is the list"));
            Assert.That(caption.State, Is.EqualTo(TranscriptCaptionState.Completed));
        }

        [Test]
        public void VoiceWithoutWordTimings_InterruptedReply_PublishesNoLinePastTheInterruption()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(captions.Add);
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("First line. And then"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("First line. And then"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(ReplyLlmText(" the rest."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription(" And then the rest."));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "First line." }));
            Assert.That(captions.Last().State, Is.EqualTo(TranscriptCaptionState.Interrupted));
        }

        [Test]
        public void VoiceWithWordTimings_PublishesALineAsEachSentenceStartsPlaying()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            // The first reply shows that this voice sends word timings.
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hi."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hi."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            context.Gateway.ProcessIncoming(ReplyBotOutput("Hi.", segmentId: 1, spokenStatus: "completed",
                accumulatedText: "Hi.", remainingText: ""));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Hello there. How are you?"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Hello there. How are you?"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r2"));
            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Hi." }),
                "This voice's lines follow its word timings, not its generated text.");

            context.Gateway.ProcessIncoming(ReplyBotOutput("Hello there.", segmentId: 2,
                spokenStatus: "in-progress", accumulatedText: "Hello", remainingText: " there."));
            context.Gateway.ProcessIncoming(ReplyBotOutput("Hello there.", segmentId: 2,
                spokenStatus: "completed", accumulatedText: "Hello there.", remainingText: ""));
            context.Gateway.ProcessIncoming(ReplyBotOutput("How are you?", segmentId: 3,
                spokenStatus: "in-progress", accumulatedText: "How", remainingText: " are you?"));
            context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r2"));
            context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r2"));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Hi.", "Hello there.", "How are you?" }));
            Assert.That(lines.Select(line => line.LineIndex), Is.EqualTo(new int?[] { 0, 0, 1 }));
            Assert.That(lines.Select(line => line.Timing), Is.EqualTo(new[]
            {
                TranscriptCaptionTiming.SpeechActivity, TranscriptCaptionTiming.ServerProgress,
                TranscriptCaptionTiming.ServerProgress
            }), "The first reply started speaking before its voice reported word timings.");
        }

        [Test]
        public void TwoCharacters_EachGetTheirOwnLinesAndCaption()
        {
            RtviTestContext context = CreateSlotContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-2", "Ravi"));
            context.Registry.SetParticipantId("char-2", "participant-2");
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            using IDisposable subscription = transcripts.SubscribeCaptions(_ => { });
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-2"));
            context.Gateway.ProcessIncoming(ReplyLlmText("From one.", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("From two.", "participant-2"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("From two.", "participant-2"));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("From one.", "participant-1"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-2:r1", "participant-2"));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1", "participant-1"));

            Assert.That(lines.Select(line => (line.CharacterId, line.Text)), Is.EqualTo(new[]
            {
                ("char-2", "From two."), ("char-1", "From one.")
            }));
            Assert.That(transcripts.CurrentCaptions.Captions.Select(caption => (caption.Speaker.Id, caption.Text)),
                Is.EquivalentTo(new[] { ("char-1", "From one."), ("char-2", "From two.") }));
        }

        // A push-to-talk press silenced the character's audio, so the lines it would have spoken get no caption.
        [Test]
        public void SilencedCharacter_GetsNoSpokenLines_UntilItsMuteLifts()
        {
            RtviTestContext context = CreateSlotContext();
            bool silenced = true;
            context.Handler.GroupConversationGate =
                new SuppressingGroupGate(characterId => silenced && characterId == "char-1");
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Nobody hears this."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Nobody hears this."));
            context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
            Assert.That(lines, Is.Empty);
            Assert.IsTrue(context.Logger.Contains("a push-to-talk press silenced"));
            Assert.IsFalse(context.Logger.Contains("Nobody hears"), "spoken text is never logged");

            silenced = false;
            context.Gateway.ProcessIncoming(ReplyLlmText(" This one is heard."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription(" This one is heard."));

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "This one is heard." }));
        }

        [Test]
        public void TextOnlyReply_HasHistoryButNoLinesOrCaption()
        {
            RtviTestContext context = CreateSlotContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = transcripts.SubscribeCaptions(captions.Add);
            List<CharacterSpokenLine> lines = Collect<CharacterSpokenLine>(context);
            context.Handler.SendData(new RTVITtsToggle(false));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyLlmText("Just text."));
            context.Gateway.ProcessIncoming(ReplyBotTranscription("Just text."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));

            Assert.That(lines, Is.Empty, "A reply with character speech off is never spoken.");
            Assert.That(captions, Is.Empty, "No caption without speech.");
            Assert.That(transcripts.CurrentCaptions.Captions, Is.Empty);
            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.Text, entry.IsFinal), Is.EqualTo(("Just text.", true)));
        }

        private sealed class SuppressingGroupGate : IGroupConversationGate
        {
            private readonly Func<string, bool> _isSuppressed;

            public SuppressingGroupGate(Func<string, bool> isSuppressed) => _isSuppressed = isSuppressed;

            public bool IsSuppressed(string characterId) => _isSuppressed(characterId);
            public bool IsPressWindowOpen() => false;
            public bool IsNewestPress(string pressId) => false;
            public void CloseSpeechWindow(string pressId) { }
        }
    }
}
