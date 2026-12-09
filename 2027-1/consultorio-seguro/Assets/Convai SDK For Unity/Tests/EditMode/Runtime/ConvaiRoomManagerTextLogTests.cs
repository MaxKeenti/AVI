using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public class ConvaiRoomManagerTextLogTests
    {
        [Test]
        public void SentUserTextLog_NamesMessageIdAndLengthOnly()
        {
            string line = ConvaiRoomManager.DescribeSentUserText("msg-1", "my private question");

            Assert.That(line, Does.Contain("id=msg-1"));
            Assert.That(line, Does.Contain("length=19"));
            Assert.That(line, Does.Not.Contain("private"));
        }
    }
}
