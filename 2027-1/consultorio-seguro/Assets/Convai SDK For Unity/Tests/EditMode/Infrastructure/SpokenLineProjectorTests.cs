using System.Collections.Generic;
using System.Linq;
using Convai.Runtime.Protocol;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Replies replayed in the order the server sends them: <c>bot-llm-text</c> deltas, a <c>bot-transcription</c>
    ///     each time the server's buffer holds a sentence end, <c>bot-started-speaking</c>, word-timing
    ///     <c>bot-output</c> for voices that report it, then the reply's close. All text is synthetic.
    /// </summary>
    public class SpokenLineProjectorTests
    {
        private const string Participant = "participant-1";

        [Test]
        public void Sentences_AreHeldUntilSpeechStarts_ThenReleasedInOrder()
        {
            var projector = new SpokenLineProjector();

            projector.AppendGeneratedText(Participant, "turn-1", "Hello there.");
            Assert.That(projector.EndSentence(Participant), Is.Empty);
            projector.AppendGeneratedText(Participant, "turn-1", " How are you?");
            Assert.That(projector.EndSentence(Participant), Is.Empty);

            IReadOnlyList<SpokenLine> lines = projector.StartSpeech(Participant, "turn-1");

            Assert.That(lines.Select(line => line.Text), Is.EqualTo(new[] { "Hello there.", "How are you?" }));
            Assert.That(lines.Select(line => line.Index), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(lines.All(line => line.TurnId == "turn-1" && line.ParticipantId == Participant), Is.True);
        }

        [Test]
        public void ALine_EndsAtTheLastSentenceEnd_AndTheRestStartsTheNextLine()
        {
            var projector = new SpokenLineProjector();
            var lines = new List<string>();
            lines.AddRange(Texts(projector.StartSpeech(Participant, "turn-1")));

            // The server sends its whole buffer once it holds a sentence end, so its pieces can end mid-word.
            projector.AppendGeneratedText(Participant, "turn-1", "Hello! I am Conv");
            lines.AddRange(Texts(projector.EndSentence(Participant)));
            projector.AppendGeneratedText(Participant, "turn-1", "ai. How");
            lines.AddRange(Texts(projector.EndSentence(Participant)));
            projector.AppendGeneratedText(Participant, "turn-1", " can I help?");
            lines.AddRange(Texts(projector.EndSentence(Participant)));

            Assert.That(lines, Is.EqualTo(new[] { "Hello!", "I am Convai.", "How can I help?" }));
        }

        [Test]
        public void DecimalsAndAbbreviations_DoNotEndALine()
        {
            var projector = new SpokenLineProjector();
            projector.StartSpeech(Participant, "turn-1");

            projector.AppendGeneratedText(Participant, "turn-1", "Hi. It costs 3.5");
            IReadOnlyList<SpokenLine> first = projector.EndSentence(Participant);
            projector.AppendGeneratedText(Participant, "turn-1", " dollars, said Dr.");
            projector.AppendGeneratedText(Participant, "turn-1", " Smith.");
            IReadOnlyList<SpokenLine> second = projector.EndSentence(Participant);

            Assert.That(Texts(first), Is.EqualTo(new[] { "Hi." }));
            Assert.That(Texts(second), Is.EqualTo(new[] { "It costs 3.5 dollars, said Dr. Smith." }));
        }

        [Test]
        public void NonLatinSentenceEnd_EndsALineWithoutAFollowingSpace()
        {
            var projector = new SpokenLineProjector();
            projector.StartSpeech(Participant, "turn-1");

            projector.AppendGeneratedText(Participant, "turn-1", "你好。我是");

            Assert.That(Texts(projector.EndSentence(Participant)), Is.EqualTo(new[] { "你好。" }));
        }

        [Test]
        public void CompletedReply_PublishesTheTextAfterItsLastSentenceEnd()
        {
            var projector = new SpokenLineProjector();
            projector.AppendGeneratedText(Participant, "turn-1", "First line. And the rest");
            projector.EndSentence(Participant);
            projector.StartSpeech(Participant, "turn-1");

            IReadOnlyList<SpokenLine> tail = projector.CloseReply(Participant, "turn-1", cutShort: false);

            Assert.That(Texts(tail), Is.EqualTo(new[] { "And the rest" }));
            Assert.That(tail[0].Index, Is.EqualTo(1));
        }

        [Test]
        public void ReplyThatNeverSpoke_PublishesNothing()
        {
            var projector = new SpokenLineProjector();
            projector.AppendGeneratedText(Participant, "turn-1", "Text only. With speech off");
            projector.EndSentence(Participant);

            Assert.That(projector.CloseReply(Participant, "turn-1", cutShort: false), Is.Empty);
            Assert.That(projector.StartSpeech(Participant, "turn-1"), Is.Empty);
        }

        [Test]
        public void NextReply_DropsWhatThePreviousReplyNeverSpoke()
        {
            var projector = new SpokenLineProjector();
            projector.AppendGeneratedText(Participant, "turn-1", "Never spoken.");
            projector.EndSentence(Participant);

            projector.AppendGeneratedText(Participant, "turn-2", "Second reply.");
            projector.EndSentence(Participant);

            Assert.That(Texts(projector.StartSpeech(Participant, "turn-2")), Is.EqualTo(new[] { "Second reply." }));
        }

        [Test]
        public void WordTimingUpdate_BeforeSpeechStart_StartsTheReply()
        {
            var projector = new SpokenLineProjector();

            IReadOnlyList<SpokenLine> lines = projector.ObserveSpokenSegment(Participant, "turn-1", 1, "Hello there.");

            Assert.That(Texts(lines), Is.EqualTo(new[] { "Hello there." }));
            Assert.That(projector.StartSpeech(Participant, "turn-1"), Is.Empty);
        }

        [Test]
        public void VoiceThatStopsSendingWordTimings_FallsBackOnItsNextReply()
        {
            var projector = new SpokenLineProjector();
            TeachWordTimings(projector);
            projector.StartSpeech(Participant, "turn-2");
            projector.CloseReply(Participant, "turn-2", cutShort: false);

            projector.AppendGeneratedText(Participant, "turn-3", "Back to text.");
            projector.EndSentence(Participant);

            Assert.That(Texts(projector.StartSpeech(Participant, "turn-3")), Is.EqualTo(new[] { "Back to text." }));
        }

        // One completed reply with a word-timing update, so the participant is known to send them.
        private static void TeachWordTimings(SpokenLineProjector projector)
        {
            projector.StartSpeech(Participant, "turn-1");
            projector.ObserveSpokenSegment(Participant, "turn-1", 1, "Warm up.");
            projector.CloseReply(Participant, "turn-1", cutShort: false);
        }

        private static IEnumerable<string> Texts(IReadOnlyList<SpokenLine> lines) =>
            lines.Select(line => line.Text).ToArray();
    }
}
