using Convai.Runtime.Transcripts;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    public class TranscriptSpokenPrefixTests
    {
        [TestCase("Hello there. How are you?", "Hello there. How", "Hello there. How")]
        [TestCase("Hello there.\nHow are you?", "Hello there. How are", "Hello there.\nHow are")]
        [TestCase("Hello  there.", "Hello there.", "Hello  there.")]
        [TestCase("Hello there. ", "Hello there.", "Hello there.")]
        public void Resolve_IgnoresWhitespaceDifferences(string generated, string spoken, string expected)
        {
            Assert.AreEqual(expected, TranscriptSpokenPrefix.Resolve(generated, spoken));
        }

        [Test]
        public void Resolve_ReturnsTheSpokenText_WhenTheVoiceWasGivenOtherText()
        {
            Assert.AreEqual("Hello there, friend",
                TranscriptSpokenPrefix.Resolve("**Hello** there, friend. Bye.", " Hello there, friend "));
        }

        [TestCase("Hello there.", "")]
        [TestCase("Hello there.", null)]
        public void Resolve_WithNothingSpoken_IsEmpty(string generated, string spoken)
        {
            Assert.AreEqual(string.Empty, TranscriptSpokenPrefix.Resolve(generated, spoken));
        }

        [Test]
        public void Resolve_SpokenPastTheGeneratedText_ReturnsTheSpokenText()
        {
            Assert.AreEqual("Hello there. More",
                TranscriptSpokenPrefix.Resolve("Hello there.", "Hello there. More"));
        }

        [Test]
        public void Resolve_MatchesCjkTextCharacterByCharacter()
        {
            Assert.AreEqual("你好,世界",
                TranscriptSpokenPrefix.Resolve("你好,世界!今天天气很好。", "你好,世界"));
        }
    }
}
