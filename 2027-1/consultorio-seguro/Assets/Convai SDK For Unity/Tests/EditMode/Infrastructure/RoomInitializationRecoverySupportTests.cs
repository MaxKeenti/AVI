using Convai.Runtime.Networking.Session;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RoomInitializationRecoverySupportTests
    {
        [Test]
        public void FromAccepted_WithResumeEnabledAndStoredSession_RecordsStoredSessionAttempt()
        {
            RoomInitializationOutcome outcome = RoomInitializationRecoverySupport.FromAccepted(
                "stored-session",
                enableSessionResume: true);

            Assert.That(outcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.RoomDetailsAccepted));
            Assert.That(outcome.AttemptedWithStoredSession, Is.True);
            Assert.That(outcome.DiagnosticsMetadata, Does.Contain("status=RoomDetailsAccepted"));
            Assert.That(outcome.DiagnosticsMetadata, Does.Contain("attemptedStoredSession=True"));
        }
    }
}
