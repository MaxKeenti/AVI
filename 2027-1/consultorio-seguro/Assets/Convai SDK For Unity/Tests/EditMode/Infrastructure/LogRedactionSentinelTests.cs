using Convai.Runtime.Networking.Models;
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Participant;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Api.Transport;
using Convai.PlatformApi;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Identity;
using Convai.Runtime.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Tests.EditMode.Fixtures;
using Convai.Transport.WebGL;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Connects that succeed and fail with an API key, a room token, a token-bearing room URL, an end-user id,
    ///     player names and an echoing error body, and checks every line a developer can see: none of those
    ///     values appear, while the status, error code, trace ID and session-id prefixes still do.
    /// </summary>
    public sealed class LogRedactionSentinelTests
    {
        private const string ApiKey = "SENTINEL-API-KEY";
        private const string Token = "eyJhbGciOiJIUzI1NiJ9.SENTINEL-ROOM-TOKEN";
        private const string UrlToken = "SENTINEL-URL-TOKEN";
        private const string RoomUrl = "wss://rooms.example.test/rtc?access_token=" + UrlToken;
        private const string EndUserId = "SENTINEL-END-USER-42";
        private const string PlayerName = "SENTINEL-PLAYER-NAME";
        private const string SessionTail = "SENTINEL-SESSION-TAIL";
        private const string SessionId = "3f2a9c1e-" + SessionTail;
        private const string CharacterSessionId = "9b7d5e21-SENTINEL-CHARACTER-SESSION";
        private const string SpeakerId = "c4d8a0f3-SENTINEL-SPEAKER";
        private const string TraceId = "trace-7f3a";

        /// <summary>A FastAPI validation error, which echoes each rejected value in <c>input</c>.</summary>
        private const string EchoingValidationBody =
            "{\"detail\":[{\"type\":\"string_too_long\",\"loc\":[\"body\",\"end_user_id\"]," +
            "\"msg\":\"String should have at most 64 characters\",\"input\":\"" + EndUserId + "\"," +
            "\"ctx\":{\"max_length\":64}},{\"type\":\"extra\",\"loc\":[\"body\",\"end_user_metadata\",\"name\"]," +
            "\"msg\":\"Extra inputs are not permitted\",\"input\":\"" + PlayerName + "\"}]}";

        private static readonly string[] Sentinels =
        {
            ApiKey, "SENTINEL-ROOM-TOKEN", UrlToken, EndUserId, PlayerName, SessionTail, "SENTINEL-CHARACTER-SESSION",
            "SENTINEL-SPEAKER"
        };

        [Test]
        public void AcceptedRoomDetails_LogNoCredentialOrPersonalValue_ButKeepCorrelation()
        {
            var logger = new TestLogger();
            RoomDetails details = JsonConvert.DeserializeObject<RoomDetails>(@"{
                ""token"": """ + Token + @""",
                ""room_name"": ""convai-room-1"",
                ""room_url"": """ + RoomUrl + @""",
                ""session_id"": """ + SessionId + @""",
                ""character_session_id"": """ + CharacterSessionId + @""",
                ""speaker_id"": """ + SpeakerId + @""",
                ""request_trace_id"": """ + TraceId + @""",
                ""end_user_id"": """ + EndUserId + @""",
                ""end_user_metadata"": { ""name"": """ + PlayerName + @""" }
            }")!;
            RoomSessionStartupPlan plan = RoomConnectionRequestFactory.Create(
                new RoomConnectRequest("audio",
                    "https://core.example.test",
                    "char-1",
                    storedSessionId: null,
                    enableSessionResume: true,
                    joinOptions: null,
                    identity: ConnectionIdentity.Create(EndUserId),
                    emotionConfig: null),
                "camera-main", LipSyncTransportOptions.Disabled);

            try
            {
                logger.Debug(RoomSessionStartupKernel.AcceptRoomDetails(plan, details).FormatDiagnosticsLogMessage(),
                    LogCategory.Transport);
            }
            finally
            {
                ConvaiConnectResponseLog.Clear();
            }

            RoomDetailsStateApplier.Apply(new RecordingTarget(), details, logger);

            string output = Render(logger);
            AssertNoSentinel(output);
            Assert.That(output, Does.Contain("Room Name: convai-room-1"));
            Assert.That(output, Does.Contain("Room URL: wss://rooms.example.test/rtc;"));
            Assert.That(output, Does.Contain($"Token: present ({Token.Length} chars)"));
            Assert.That(output, Does.Contain("Session ID: 3f2a9c1e…"));
            Assert.That(output, Does.Contain("Character Session ID: 9b7d5e21…"));
            Assert.That(output, Does.Contain("Resolved Speaker ID (diagnostics): c4d8a0f3…"));
            Assert.That(output, Does.Contain($"Request Trace ID: {TraceId}"));
            Assert.That(output, Does.Contain("End User ID: present"));
            Assert.That(output, Does.Contain("End User Metadata Keys: 1"));
            Assert.That(output, Does.Contain(
                "roomName=convai-room-1; roomUrl=wss://rooms.example.test/rtc; sessionId=3f2a9c1e…; " +
                "characterSessionId=9b7d5e21…;"));
        }

        /// <summary>
        ///     A FastAPI validation error echoes the rejected request in <c>input</c>. Drives the real connect
        ///     client over a fake transport and reproduces the room controller's two log lines, the
        ///     session error it publishes and the exception a component logs.
        /// </summary>
        [Test]
        public async Task RefusedConnect_SurfacesStatusCodeReasonAndTrace_ButNotTheEchoedRequest()
        {
            const string body = EchoingValidationBody;

            RoomInitializationFetchException fetchFailure = await FailConnectAsync(
                HttpStatusCode.UnprocessableEntity, body, new Dictionary<string, string>
                {
                    ["x-request-trace-id"] = TraceId
                });
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestException(
                SessionId, true, fetchFailure);

            string surfaced = SurfacedText(fetchFailure, outcome);
            AssertNoSentinel(surfaced);
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectValidationError));
            Assert.That(outcome.SessionErrorMessage, Is.EqualTo(
                "body.end_user_id: String should have at most 64 characters; " +
                "body.end_user_metadata.name: Extra inputs are not permitted"));
            Assert.That(surfaced, Does.Contain("Room-details request failed with HTTP 422"));
            Assert.That(surfaced, Does.Contain($"Request trace ID: {TraceId}."));
            Assert.That(surfaced, Does.Contain($"sessionErrorCode={SessionErrorCodes.ConnectionConnectValidationError}"));
            Assert.That(outcome.Failure.RawResponseBody, Is.EqualTo(body), "The body stays available to code.");
        }

        /// <summary>
        ///     A proxy's HTML page and an unclassified status: nothing readable to quote, so the body appears
        ///     nowhere, including the fallback warning that used to print it in full.
        /// </summary>
        [Test]
        public async Task UnreadableErrorBody_IsNeverQuoted_AndTheFallbackCodeIsStillLogged()
        {
            string body = $"<html><body>Teapot for {EndUserId} at {RoomUrl}</body></html>";
            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                RoomInitializationFetchException fetchFailure =
                    await FailConnectAsync((HttpStatusCode)418, body, new Dictionary<string, string>());
                RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestException(
                    null, false, fetchFailure);

                string surfaced = SurfacedText(fetchFailure, outcome) + "\n" + Render(sink.Entries);
                AssertNoSentinel(surfaced);
                Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionBadRequest));
                Assert.That(outcome.SessionErrorMessage, Is.EqualTo("Convai API returned HTTP 418."));
                Assert.That(Render(sink.Entries), Does.Contain(
                    $"[ConnectAPI] Unclassified response (418). Falling back to '{SessionErrorCodes.ConnectionBadRequest}'."));
            }
            finally
            {
                ConvaiLogger.UnregisterSink(sink);
            }
        }

        /// <summary>The WebGL controller fetches room details itself; its failure line must read the same.</summary>
        [Test]
        public void WebGLRefusedConnect_LogsTheReasonAndTraceWithoutTheBody()
        {
            RoomInitializationFetchException fetchFailure = WebGLRoomController.CreateRoomDetailsRequestException(
                "HTTP/1.1 422 Unprocessable Entity", 422, EchoingValidationBody, TraceId);
            RoomInitializationFailureOutcome outcome = RoomInitializationFailureSupport.FromRequestException(
                null, false, fetchFailure);

            string surfaced = SurfacedText(fetchFailure, outcome);
            AssertNoSentinel(surfaced);
            Assert.That(surfaced, Does.Contain(
                "Service reason: body.end_user_id: String should have at most 64 characters"));
            Assert.That(surfaced, Does.Contain($"Request trace ID: {TraceId}."));
            Assert.That(outcome.SessionErrorCode, Is.EqualTo(SessionErrorCodes.ConnectionConnectValidationError));
        }

        /// <summary>
        ///     Every other REST call: the exception's message is what Editor windows and services log, so it
        ///     names the status, the service's reason and the trace ID, and never quotes the body.
        /// </summary>
        [TestCase(422, EchoingValidationBody,
            "HTTP 422 (UnprocessableEntity) - body.end_user_id: String should have at most 64 characters; " +
            "body.end_user_metadata.name: Extra inputs are not permitted (request trace ID: trace-7f3a)")]
        [TestCase(500, "<html><body>Error for " + EndUserId + " with " + ApiKey + "</body></html>",
            "HTTP 500 (InternalServerError) (request trace ID: trace-7f3a)")]
        public void RestFailure_MessageKeepsStatusReasonAndTrace_ButNotTheBody(int status, string body, string expected)
        {
            var transport = new RecordingApiTransport(body)
            {
                StatusCode = status,
                ResponseHeaders = new Dictionary<string, string> { ["x-request-trace-id"] = TraceId }
            };
            using var client = new ConvaiPlatformClient(
                new ConvaiPlatformOptions(new Uri("https://api.convai.com/"), ConvaiCredential.ApiKey(ApiKey)),
                transport);

            ConvaiApiException error = Assert.ThrowsAsync<ConvaiApiException>(() =>
                client.UpdateMemorySettingsAsync("char-1", enabled: true))!;

            string surfaced = error.ToString();
            AssertNoSentinel(surfaced);
            Assert.That(error.Message, Is.EqualTo(expected));
            Assert.That(error.StatusCode, Is.EqualTo(status));
            Assert.That(error.RequestTraceId, Is.EqualTo(TraceId));
            Assert.That(error.ResponseBody, Is.EqualTo(body), "The body stays available to code.");
        }

        [Test]
        public void HumanParticipant_IsLoggedByTypeAndSid_WithoutNameOrIdentity()
        {
            var logger = new TestLogger();

            ParticipantEventPublicationSupport.PublishConnected(
                new FakeEventHub(), logger, ParticipantInfo.ForRemotePlayer("PA_remote1", EndUserId, PlayerName),
                "Test");

            string output = Render(logger);
            AssertNoSentinel(output);
            Assert.That(output, Does.Contain("Published ParticipantConnected via EventHub: RemotePlayer (PA_remote1)"));
        }

        [TestCase("wss://rooms.example.test/rtc?access_token=secret", "wss://rooms.example.test/rtc")]
        [TestCase("https://user:secret@cdn.example.test/avatars/a.png?X-Goog-Signature=secret#frag",
            "https://cdn.example.test/avatars/a.png")]
        [TestCase("not a url secret", "present (16 chars)")]
        [TestCase("", "absent")]
        public void Url_KeepsSchemeHostAndPath_Only(string url, string expected) =>
            Assert.That(LogRedaction.Url(url), Is.EqualTo(expected));

        private static async Task<RoomInitializationFetchException> FailConnectAsync(
            HttpStatusCode status, string body, IReadOnlyDictionary<string, string> headers)
        {
            var transport = new RecordingApiTransport(body)
            {
                StatusCode = (int)status, ResponseHeaders = new Dictionary<string, string>(headers)
            };
            using var client = new ConvaiCoreApiClient(
                new ConvaiCoreApiOptions(new Uri("https://core.example.test/connect"), ConvaiCredential.ApiKey(ApiKey)),
                transport);
            try
            {
                await client.ConnectAsync(new RoomConnectionRequest
                {
                    CharacterId = "char-1", CharacterSessionId = SessionId, EndUserId = EndUserId
                });
            }
            catch (ConvaiApiException ex)
            {
                // What TransportRoomController.TryGetRoomDetailsAsync wraps a refused connect in.
                return RoomInitializationFetchException.FromApiException(ex);
            }

            throw new AssertionException("The connect was expected to fail.");
        }

        /// <summary>Every text a developer sees from a failed connect.</summary>
        private static string SurfacedText(RoomInitializationFetchException fetchFailure,
            RoomInitializationFailureOutcome outcome)
        {
            var logger = new TestLogger();
            logger.Debug(outcome.FormatDiagnosticsLogMessage(), LogCategory.Transport);
            logger.Error(RoomInitializationFailureLog.Describe(fetchFailure), LogCategory.Transport);
            logger.Error(outcome.Failure.ToException(), "Connection failed.", LogCategory.Transport);
            return string.Join("\n",
                Render(logger),
                outcome.Failure.ToSessionError().Message,
                fetchFailure.InnerException?.ToString() ?? string.Empty);
        }

        private static string Render(TestLogger logger) => Render(logger.Entries);

        private static string Render(IEnumerable<LogEntry> entries) =>
            string.Join("\n", entries.Select(entry => LogFormatting.Format(entry, false, LogStackTraceLevels.All)));

        private static void AssertNoSentinel(string text)
        {
            foreach (string sentinel in Sentinels)
                Assert.That(text, Does.Not.Contain(sentinel), $"'{sentinel}' reached the log:\n{text}");
        }

        private sealed class RecordingTarget : IRoomDetailsStateTarget
        {
            public string Token { get; set; } = string.Empty;
            public string RoomName { get; set; } = string.Empty;
            public string RoomURL { get; set; } = string.Empty;
            public string SessionID { get; set; } = string.Empty;
            public string CharacterSessionID { get; set; } = string.Empty;
            public string ResolvedSpeakerId { get; set; } = string.Empty;
            public string RequestTraceId { get; set; } = string.Empty;
            public string ResolvedEndUserId { get; set; } = string.Empty;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata { get; set; } = null!;
            public string? ResolvedMemoryStatus { get; set; }
            public bool HasRoomDetails { get; set; }
        }
    }
}
