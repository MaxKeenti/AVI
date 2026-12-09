using System;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime.Networking.Session;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RoomInitializationFailureSupportTests
    {
        [TestCase(404, "Session 3f2a not found.")]
        [TestCase(404, "Session 3f2a not found")]
        [TestCase(403, "Session 3f2a does not belong to this user.")]
        [TestCase(403, "Conversation does not belong to this Personal credential")]
        [TestCase(403, "Conversation does not belong to this Workspace actor")]
        [TestCase(403, "Character session belongs to a different speaker")]
        [TestCase(403, "Character session cannot be resumed")]
        public void FromRequestFailure_WithRejectedResumeSession_ReportsInvalidSessionId(int status, string detail)
        {
            RoomInitializationFailureOutcome outcome = Classify(status, detail);

            Assert.That(outcome.Category, Is.EqualTo(RoomInitializationFailureCategory.RoomDetailsRequestFailed));
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectInvalidSessionId));
            Assert.That(outcome.SessionErrorMessage, Is.EqualTo(detail));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void FromRequestFailure_WithUnrelatedNotFound_StillReportsCharacterNotFound()
        {
            RoomInitializationFailureOutcome outcome = Classify(404, "Character not found");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectCharacterNotFound));
        }

        [Test]
        public void FromRequestException_WithFetchException_PreservesDetailedFailureAndRecoverableHttpCode()
        {
            var exception = new RoomInitializationFetchException(
                "HTTP request failed: Service Unavailable (Code: 503). Response: temporary outage",
                "HTTP request failed: Service Unavailable (Code: 503)",
                responseCode: 503);

            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestException(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                exception);

            Assert.That(outcome.FailureMessage,
                Is.EqualTo("HTTP request failed: Service Unavailable (Code: 503). Response: temporary outage"));
            Assert.That(outcome.SessionErrorMessage,
                Is.EqualTo("HTTP request failed: Service Unavailable (Code: 503)"));
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionServiceUnavailable));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.True);
        }

        [Test]
        public void FromRequestException_WithGenericException_MapsConnectionFailed()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestException(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                new Exception("boom"));

            Assert.That(outcome.Category, Is.EqualTo(RoomInitializationFailureCategory.RoomDetailsRequestFailed));
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionFailed));
            Assert.That(outcome.SessionErrorMessage, Is.EqualTo("boom"));
            Assert.That(outcome.ShouldPublishSessionError, Is.True);
            Assert.That(outcome.RecoveryOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
        }

        [Test]
        public void FromAuthTokenFetchFailure_UsesExpectedCodeStageAndRecoverability()
        {
            var exception = new InvalidOperationException("token endpoint unavailable");

            ConnectionFailure failure = RoomInitializationFailureSupport.FromAuthTokenFetchFailure(
                "Unable to resolve a fresh credential.",
                exception);

            Assert.That(failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionAuthTokenFetchFailed));
            Assert.That(failure.Message, Is.EqualTo("Unable to resolve a fresh credential."));
            Assert.That(failure.Stage, Is.EqualTo(SessionErrorStage.ConnectApi));
            Assert.That(failure.IsRecoverable, Is.True);
            Assert.That(failure.Exception, Is.SameAs(exception));
        }

        [Test]
        public void FromAuthTokenFetchFailure_WithEmptyMessage_UsesSafeFallback()
        {
            ConnectionFailure failure = RoomInitializationFailureSupport.FromAuthTokenFetchFailure("   ");

            Assert.That(failure.Code, Is.EqualTo(SessionErrorCodes.ConnectionAuthTokenFetchFailed));
            Assert.That(failure.Message, Is.EqualTo("Failed to fetch an auth token before connecting."));
            Assert.That(failure.Stage, Is.EqualTo(SessionErrorStage.ConnectApi));
            Assert.That(failure.IsRecoverable, Is.True);
            Assert.That(failure.Exception, Is.Null);
        }

        [Test]
        public void FromInvalidRoomDetails_DoesNotProducePublishableSessionError()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromInvalidRoomDetails(
                "stored-session",
                enableSessionResume: true,
                failureMessage: "Failed to get room details");

            Assert.That(outcome.Category, Is.EqualTo(RoomInitializationFailureCategory.InvalidRoomDetails));
            Assert.That(outcome.RecoveryOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
            Assert.That(outcome.ShouldPublishSessionError, Is.True);
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionFailed));
            Assert.That(outcome.SessionErrorMessage, Is.EqualTo("Failed to get room details"));
        }
        [Test]
        public void FromRequestFailure_WithMultiCharacterDisabled_NamesTheAccountFeatureRatherThanRealtime()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Forbidden (Code: 403).",
                responseCode: 403,
                sessionErrorMessage: null,
                responseBody: "{\"detail\":\"MULTI_CHARACTER_V0_DISABLED\"}");

            Assert.That(outcome.SessionErrorCode,
                Is.EqualTo(SessionErrorCodes.ConnectionConnectMultiCharacterNotAllowed));
            Assert.That(outcome.SessionErrorMessage, Does.Contain("more than one character"));
            Assert.That(outcome.SessionErrorMessage, Does.Contain("Characters Joining The Room"));
            Assert.That(outcome.SessionErrorMessage, Does.Not.Contain("MULTI_CHARACTER_V0_DISABLED"));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void FromRequestFailure_WithRosterLimitExceeded_NamesThePlanLimit()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Forbidden (Code: 403).",
                responseCode: 403,
                sessionErrorMessage: null,
                responseBody: "{\"detail\":\"MULTI_CHARACTER_ROSTER_LIMIT_EXCEEDED\"}");

            Assert.That(outcome.SessionErrorCode,
                Is.EqualTo(SessionErrorCodes.ConnectionConnectMultiCharacterRosterLimit));
            Assert.That(outcome.SessionErrorMessage, Does.Contain("more characters"));
            Assert.That(outcome.SessionErrorMessage, Does.Not.Contain("MULTI_CHARACTER_ROSTER_LIMIT_EXCEEDED"));
        }

        /// <summary>
        ///     Proves the two branches above read the service's reason rather than the status alone.
        ///     Without this, a 403 that means something else would be reported as a multi-character
        ///     problem and the new messages would be confidently wrong.
        /// </summary>
        [Test]
        public void FromRequestFailure_WithUnrelatedForbidden_StillReportsRealtimeNotAllowed()
        {
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: "HTTP request failed: Forbidden (Code: 403).",
                responseCode: 403,
                sessionErrorMessage: null,
                responseBody: "{\"detail\":\"REALTIME_DISABLED\"}");

            Assert.That(outcome.SessionErrorCode,
                Is.EqualTo(SessionErrorCodes.ConnectionConnectRealtimeNotAllowed));
        }

        private static RoomInitializationFailureOutcome Classify(int status, string detail) =>
            RoomInitializationFailureSupport.FromRequestFailure(
                attemptedCharacterSessionId: null,
                enableSessionResume: false,
                failureMessage: $"HTTP request failed (Code: {status}).",
                responseCode: status,
                sessionErrorMessage: null,
                responseBody: "{\"detail\":\"" + detail + "\"}");

        [Test]
        public void FromRequestFailure_WithMissingEndUserId_SaysHowToSendOneOrMakeItOptional()
        {
            RoomInitializationFailureOutcome outcome = Classify(400,
                "Missing end_user_id. end_user_id is required when the character has Long Term Memory enabled. " +
                "Provide end_user_id or disable Long Term Memory.");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectEndUserIdRequired));
            Assert.That(outcome.SessionErrorMessage, Does.Contain("Optional"));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void FromRequestFailure_WithLtmSpeakerLimit_IsTheMemoryLimitNotTheGeneralOne()
        {
            RoomInitializationFailureOutcome outcome = Classify(429, "LTM speaker limit reached");

            Assert.That(outcome.SessionErrorCode,
                Is.EqualTo(SessionErrorCodes.ConnectionConnectLtmEndUserLimitReached));
            Assert.That(outcome.SessionErrorMessage, Does.Contain("long-term memory"));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void FromRequestFailure_WithGeneralSpeakerLimit_KeepsTheSpeakerLimitCode()
        {
            RoomInitializationFailureOutcome outcome = Classify(429, "speaker limit reached");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectSpeakerLimitReached));
        }

        [Test]
        public void FromRequestFailure_WithNoLtmAllowance_IsNotReportedAsATemporaryOutage()
        {
            RoomInitializationFailureOutcome outcome = Classify(503,
                "LTM speaker allowance is not configured for this plan");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectLtmNotConfigured));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.False);
        }

        [Test]
        public void FromRequestFailure_WithOtherServiceUnavailable_StaysRecoverable()
        {
            RoomInitializationFailureOutcome outcome = Classify(503, "temporary outage");

            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionServiceUnavailable));
            Assert.That(outcome.SessionErrorIsRecoverable, Is.True);
        }
    }
}
