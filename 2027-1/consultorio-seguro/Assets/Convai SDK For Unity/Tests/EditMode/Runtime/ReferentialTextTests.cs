using Convai.Runtime.TextMatching;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class ReferentialTextTests
    {
        [Test]
        public void EqualLengthMentionsKeepTheFirstRegisteredNameInBothEntryPoints()
        {
            const string input = "The bronze bell is beside the red door.";
            string[] names = { "Red Door", "Bronze Bell", "door", "RED DOOR" };

            Assert.That(ReferentialText.TryMatchObjectMention(input, names, 4, out string fromText), Is.True);
            Assert.That(ReferentialText.TryMatchObjectMention(ReferentialText.Tokenize(input), names, 4,
                out string fromWords), Is.True);
            Assert.That(fromText, Is.EqualTo("Red Door"));
            Assert.That(fromWords, Is.EqualTo(fromText));
        }

        // Both entry points over the edges of the tokeniser: a name that is a word-prefix of a longer one,
        // a name at either end of the text, diacritics kept, punctuation inside a name, repeated mentions.
        [TestCase("Look at the magic painting.", "painting|magic painting", "magic painting")]
        [TestCase("Door first, then the lamp", "door|chair", "door")]
        [TestCase("then the lamp, then the door", "chair|door", "door")]
        [TestCase("We met at the café", "cafe|café", "café")]
        [TestCase("ask dr who about it", "Dr. Who", "Dr. Who")]
        [TestCase("the door, the door, the door", "door", "door")]
        public void TheLongestMentionWinsAtTheEdgesInBothEntryPoints(string input, string registered, string expected)
        {
            string[] names = registered.Split('|');

            Assert.That(ReferentialText.TryMatchObjectMention(input, names, 4, out string fromText), Is.True);
            Assert.That(ReferentialText.TryMatchObjectMention(ReferentialText.Tokenize(input), names, 4,
                out string fromWords), Is.True);
            Assert.That(fromText, Is.EqualTo(expected));
            Assert.That(fromWords, Is.EqualTo(expected));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void NonpositiveLimitsStillAllowOneWordNames(int limit)
        {
            const string input = "The red door.";
            string[] names = { "red door", "door" };

            Assert.That(ReferentialText.TryMatchObjectMention(input, names, limit, out string fromText), Is.True);
            Assert.That(ReferentialText.TryMatchObjectMention(ReferentialText.Tokenize(input), names, limit,
                out string fromWords), Is.True);
            Assert.That(fromText, Is.EqualTo("door"));
            Assert.That(fromWords, Is.EqualTo(fromText));
        }
    }
}
