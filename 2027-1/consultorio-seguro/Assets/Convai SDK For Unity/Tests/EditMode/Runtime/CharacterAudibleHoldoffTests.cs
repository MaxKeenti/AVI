using Convai.Runtime.Networking.Media;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public class CharacterAudibleHoldoffTests
    {
        // Clock values are frame times, so the assertions sit a little either side of the holdoff
        // rather than exactly on it, where binary rounding of the sums decides the answer.
        private const double JustBefore = CharacterAudibleHoldoff.HoldoffSeconds - 0.01;
        private const double JustAfter = CharacterAudibleHoldoff.HoldoffSeconds + 0.01;

        [Test]
        public void ShouldProcess_FalseUntilHoldoffElapsed()
        {
            var holdoff = new CharacterAudibleHoldoff();
            const double start = 10d;

            Assert.That(holdoff.ShouldProcess(true, false, start), Is.False);
            Assert.That(holdoff.ShouldProcess(true, false, start + JustBefore), Is.False);
            Assert.That(holdoff.ShouldProcess(true, false, start + JustAfter), Is.True);
        }

        [Test]
        public void ShouldProcess_ResetsWhenCharacterGoesSilent()
        {
            var holdoff = new CharacterAudibleHoldoff();

            Assert.That(holdoff.ShouldProcess(true, false, 0d), Is.False);
            Assert.That(holdoff.ShouldProcess(true, false, JustAfter), Is.True);
            Assert.That(holdoff.ShouldProcess(false, false, JustAfter + 1d), Is.False);

            const double next = 5d;
            Assert.That(holdoff.ShouldProcess(true, false, next), Is.False,
                "A new character turn must serve its own holdoff.");
            Assert.That(holdoff.ShouldProcess(true, false, next + JustBefore), Is.False);
            Assert.That(holdoff.ShouldProcess(true, false, next + JustAfter), Is.True);
        }

        [Test]
        public void ShouldProcess_ListensThroughAPausedReply_AndHoldsOffWhenItResumes()
        {
            var holdoff = new CharacterAudibleHoldoff();

            Assert.That(holdoff.ShouldProcess(true, false, 0d), Is.False);
            Assert.That(holdoff.ShouldProcess(true, false, JustAfter), Is.True);
            Assert.That(holdoff.ShouldProcess(false, true, JustAfter + 1d), Is.True,
                "A pause between sentences has no character audio to wait out.");
            Assert.That(holdoff.ShouldProcess(true, true, JustAfter + 1.1d), Is.True,
                "A duck on the silent reply is not character audio either.");

            const double resumed = 5d;
            Assert.That(holdoff.ShouldProcess(true, false, resumed), Is.False,
                "The reply resuming after the pause must serve its own holdoff.");
            Assert.That(holdoff.ShouldProcess(true, false, resumed + JustAfter), Is.True);
        }
    }
}
