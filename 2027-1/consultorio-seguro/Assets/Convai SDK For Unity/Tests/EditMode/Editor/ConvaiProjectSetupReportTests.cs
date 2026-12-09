using Convai.Editor.Diagnostics;
using Convai.Editor.Settings.Services;
using NUnit.Framework;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Tests.EditMode.Editor
{
    internal sealed class ConvaiProjectSetupReportTests
    {
        [Test]
        public void ApiKeyFinding_WithoutAKey_IsAMissingError()
        {
            var row = ConvaiProjectSetupReport.ApiKeyFinding(false, null);
            Assert.That(row.Severity, Is.EqualTo(Severity.Error));
            Assert.That(row.Id, Is.EqualTo("api-key"));
            Assert.That(row.Title, Is.EqualTo("API Key"));
            Assert.That(row.Message, Does.StartWith("Missing."));
        }

        [Test]
        public void ApiKeyFinding_WithoutAResult_IsAWarning()
        {
            Assert.That(ConvaiProjectSetupReport.ApiKeyFinding(true, null).Severity, Is.EqualTo(Severity.Warning));
        }

        [Test]
        public void ApiKeyFinding_TransportFailureLeavesTheKeyUnverified()
        {
            var row = ConvaiProjectSetupReport.ApiKeyFinding(true,
                new ApiKeyValidationResult(false, "Temporarily unavailable", isDefinitive: false));
            Assert.That(row.Severity, Is.EqualTo(Severity.Warning));
            Assert.That(row.Message, Does.Contain("not yet validated"));
        }

        [Test]
        public void ApiKeyFinding_Valid_IsOk()
        {
            var row = ConvaiProjectSetupReport.ApiKeyFinding(true, new ApiKeyValidationResult(true, "Accepted"));
            Assert.That(row.Severity, Is.EqualTo(Severity.Ok));
        }

        [Test]
        public void ApiKeyFinding_Invalid_IsAnErrorWithTheReason()
        {
            var row = ConvaiProjectSetupReport.ApiKeyFinding(true, new ApiKeyValidationResult(false, "Rejected"));
            Assert.That(row.Severity, Is.EqualTo(Severity.Error));
            Assert.That(row.Message, Does.Contain("Rejected"));
        }

        [TestCase(Severity.Error, Severity.Warning, "Something here stops a conversation from starting. Fix what is marked Blocked.")]
        [TestCase(Severity.Ok, Severity.Warning, "Nothing stops a conversation, but some checks are worth a look.")]
        [TestCase(Severity.Ok, Severity.Info, "Ready. You can test a conversation now.")]
        public void Verdict_FollowsTheWorstCheck(Severity first, Severity second, string expected)
        {
            var checks = new[] { new ConvaiSetupFinding("one", first, "One", ""), new ConvaiSetupFinding("two", second, "Two", "") };
            Assert.That(ConvaiProjectSetupReport.Verdict(checks), Is.EqualTo(expected));
        }

        [Test]
        public void CredentialsAndScene_StartsWithCredentials()
        {
            Assert.That(ConvaiProjectSetupReport.CredentialsAndScene()[0].Id, Is.EqualTo("api-key"));
        }
    }
}
