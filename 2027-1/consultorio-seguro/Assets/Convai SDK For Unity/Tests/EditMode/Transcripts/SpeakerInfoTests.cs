using Convai.Domain.Models;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    public sealed class SpeakerInfoTests
    {
        [TestCase("speaker-1", "Rishav", true)]
        [TestCase("speaker-1", null, true)]
        [TestCase(null, "Rishav", true)]
        [TestCase(null, null, false)]
        public void Validity_RequiresAnIdentity(string speakerId, string speakerName, bool expected)
        {
            var speaker = new SpeakerInfo(speakerId, speakerName, null);
            Assert.That(speaker.IsValid, Is.EqualTo(expected));
        }

        [TestCase("speaker-1", "Rishav", "Rishav")]
        [TestCase("speaker-1", null, "speaker-1")]
        [TestCase(null, null, "Unknown")]
        public void ToString_NamesTheSpeakerByNameThenIdThenFallback(
            string speakerId,
            string speakerName,
            string expected)
        {
            var speaker = new SpeakerInfo(speakerId, speakerName, "participant-1");
            Assert.That(speaker.ToString(),
                Is.EqualTo($"[Player] {expected} (id: {speakerId ?? string.Empty}, participant: participant-1)"));
        }

        [Test]
        public void NullConstructorValues_AreNormalized()
        {
            var speaker = new SpeakerInfo(null, null, null);
            Assert.That((speaker.SpeakerId, speaker.SpeakerName, speaker.ParticipantId),
                Is.EqualTo((string.Empty, string.Empty, string.Empty)));
        }
    }
}
