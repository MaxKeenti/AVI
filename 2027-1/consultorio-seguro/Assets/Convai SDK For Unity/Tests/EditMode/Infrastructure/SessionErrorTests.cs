using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public sealed class SessionErrorTests
    {
        // lipsync.contract_conflict and connection.failed are what LipSyncTransportResolver and
        // ConvaiManager publish without a flag; both must stay non-recoverable.
        [TestCase("lipsync.contract_conflict", false)]
        [TestCase(SessionErrorCodes.ConnectionFailed, false)]
        [TestCase(SessionErrorCodes.ConnectionTimeout, true)]
        [TestCase(SessionErrorCodes.ServerError, true)]
        public void Create_WithoutFlag_UsesCodeTable(string errorCode, bool expected)
        {
            Assert.That(SessionError.Create(errorCode, "message").IsRecoverable, Is.EqualTo(expected));
        }

        [Test]
        public void Create_ExplicitFlag_OverridesCodeTable()
        {
            Assert.That(SessionError.Create(SessionErrorCodes.ServerError, "m", isRecoverable: false).IsRecoverable,
                Is.False);
            Assert.That(SessionError.Create(SessionErrorCodes.ConnectionFailed, "m", isRecoverable: true).IsRecoverable,
                Is.True);
        }

        [TestCase("connection.timeout", "connection")]
        [TestCase("nodot", "nodot")]
        [TestCase("", "unknown")]
        public void Category_MatchesCodeTable(string errorCode, string expected)
        {
            Assert.That(SessionError.Create(errorCode, "m").Category, Is.EqualTo(expected));
        }
    }
}
