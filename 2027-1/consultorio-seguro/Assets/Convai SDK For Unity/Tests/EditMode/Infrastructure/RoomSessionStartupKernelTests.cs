using Convai.CoreApi;
using Convai.Domain.Errors;
using Convai.Domain.Types;
using Convai.Runtime.Identity;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Transport.WebGL;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RoomSessionStartupKernelTests
    {
        [Test]
        public void Prepare_ExposesPreparedRequestAndModeLogMessage()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan(joinOptions: new RoomJoinOptions("room-a", spawnAgent: true));

            Assert.That(startupPlan.Request.CharacterSessionId, Is.EqualTo("stored-session"));
            Assert.That(startupPlan.ConnectUrl, Is.EqualTo("https://core.convai.com"));
            Assert.That(startupPlan.FormatModeLogMessage(),
                Is.EqualTo("Room join mode: room=room-a, spawnAgent=True"));
        }

        [Test]
        public void AcceptRoomDetails_WithResolvedSession_ProducesAcceptedDecisionAndPersistenceOutcome()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();
            var roomDetails = new RoomDetails(
                "token-a",
                "room-a",
                "session-a",
                "wss://room-a",
                "fresh-session",
                "speaker-a");

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.AcceptRoomDetails(startupPlan, roomDetails);

            Assert.That(decision.Kind, Is.EqualTo(RoomSessionStartupDecisionKind.Accepted));
            Assert.That(decision.ShouldApplyRoomDetails, Is.True);
            Assert.That(decision.ShouldProceedToTransportConnect, Is.True);
            Assert.That(decision.AppliedRoomDetailsState.CharacterSessionID, Is.EqualTo("fresh-session"));
            Assert.That(decision.InitializationOutcome.Status,
                Is.EqualTo(RoomInitializationOutcomeStatus.RoomDetailsAccepted));
            Assert.That(decision.InitializationOutcome.AttemptedWithStoredSession, Is.True);
            Assert.That(decision.DiagnosticsMetadata, Does.Contain("kind=Accepted"));
            Assert.That(decision.DiagnosticsMetadata, Does.Contain("roomName=room-a"));
        }

        [Test]
        public void AcceptRoomDetails_WithoutSessionInRequest_ReportsFreshAttempt()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();
            startupPlan.Request.CharacterSessionId = null;

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.AcceptRoomDetails(startupPlan,
                new RoomDetails("token-a", "room-a", "session-a", "wss://room-a", "fresh-session", "speaker-a"));

            Assert.That(decision.InitializationOutcome.AttemptedWithStoredSession, Is.False);
        }

        [Test]
        public void FromRequestFailure_ProducesFailedDecision()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.FromRequestFailure(
                startupPlan,
                "HTTP request failed: Forbidden (Code: 403).");

            Assert.That(decision.Kind, Is.EqualTo(RoomSessionStartupDecisionKind.Failed));
            Assert.That(decision.ShouldApplyRoomDetails, Is.False);
            Assert.That(decision.ShouldProceedToTransportConnect, Is.False);
            Assert.That(decision.InitializationOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
            Assert.That(decision.InitializationOutcome.AttemptedWithStoredSession, Is.True);
            Assert.That(decision.FailureOutcome.Category,
                Is.EqualTo(RoomInitializationFailureCategory.RoomDetailsRequestFailed));
        }

        [Test]
        public void FromRequestException_WithFetchException_MapsSessionError()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();
            var exception = new RoomInitializationFetchException(
                "HTTP request failed: Bad Request (Code: 400). Response: bad request",
                "HTTP request failed: Bad Request (Code: 400)",
                responseCode: 400);

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.FromRequestException(startupPlan, exception);

            Assert.That(decision.InitializationOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
            Assert.That(decision.FailureOutcome.ShouldPublishSessionError, Is.True);
            Assert.That(decision.FailureOutcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
            Assert.That(decision.FailureOutcome.SessionErrorMessage,
                Is.EqualTo("HTTP request failed: Bad Request (Code: 400)"));
        }

        [Test]
        public void WebGLRequestFailure_PreservesBodyForRejectedSessionClassification()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();
            RoomInitializationFetchException exception =
                WebGLRoomController.CreateRoomDetailsRequestException(
                    "Forbidden",
                    403,
                    "{\"detail\":\"Conversation does not belong to this Personal credential\"}");

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.FromRequestException(
                startupPlan,
                exception);

            Assert.That(exception.ResponseBody, Does.Contain("Conversation does not belong"));
            Assert.That(decision.InitializationOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
            Assert.That(decision.FailureOutcome.SessionErrorCode,
                Is.EqualTo(SessionErrorCodes.ConnectionConnectInvalidSessionId));
        }

        [Test]
        public void FromInvalidRoomDetails_ProducesNonPublishableFailureDecision()
        {
            RoomSessionStartupPlan startupPlan = CreatePlan();

            RoomSessionStartupDecision decision = RoomSessionStartupKernel.FromInvalidRoomDetails(
                startupPlan,
                "Failed to get room details");

            Assert.That(decision.InitializationOutcome.Status, Is.EqualTo(RoomInitializationOutcomeStatus.Failed));
            Assert.That(decision.FailureOutcome.ShouldPublishSessionError, Is.True);
            Assert.That(decision.FailureOutcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionFailed));
            Assert.That(decision.FailureOutcome.SessionErrorMessage, Is.EqualTo("Failed to get room details"));
        }

        private static RoomSessionStartupPlan CreatePlan(RoomJoinOptions joinOptions = null)
            => RoomConnectionRequestFactory.Create(
                new RoomConnectRequest("audio",
                    "https://core.convai.com",
                    "char-123",
                    storedSessionId: "stored-session",
                    enableSessionResume: true,
                    joinOptions: joinOptions,
                    identity: ConnectionIdentity.Create("user-1"),
                    emotionConfig: null),
                "camera-main", LipSyncTransportOptions.Disabled);
    }
}
