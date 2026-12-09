using System;
using System.Collections.Generic;
using System.Text;
using Convai.Api.Transport;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Networking.Session
{
    internal enum RoomInitializationFailureCategory
    {
        RoomDetailsRequestFailed,
        InvalidRoomDetails
    }

    public readonly struct ConnectionFailure
    {
        private ConnectionFailure(
            string code,
            string message,
            SessionErrorStage stage,
            bool isRecoverable = false,
            int? httpStatusCode = null,
            string rawResponseBody = null,
            Exception exception = null)
        {
            Code = string.IsNullOrWhiteSpace(code) ? SessionErrorCodes.ConnectionFailed : code;
            Message = string.IsNullOrWhiteSpace(message) ? "Connection failed." : message;
            Stage = stage;
            IsRecoverable = isRecoverable;
            HttpStatusCode = httpStatusCode;
            RawResponseBody = rawResponseBody;
            Exception = exception;
        }

        public string Code { get; }
        public string Message { get; }
        public SessionErrorStage Stage { get; }
        public bool IsRecoverable { get; }
        public int? HttpStatusCode { get; }
        public string RawResponseBody { get; }
        public Exception Exception { get; }

        public SessionError ToSessionError(string sessionId = null) =>
            SessionError.Create(Code, Message, sessionId, IsRecoverable, Exception, Stage, HttpStatusCode);

        public ConvaiOperationException ToException() => new(Code, Message, Exception);

        public static ConnectionFailure Create(
            string code,
            string message,
            SessionErrorStage stage,
            bool isRecoverable = false,
            int? httpStatusCode = null,
            string rawResponseBody = null,
            Exception exception = null) =>
            new(code, message, stage, isRecoverable, httpStatusCode, rawResponseBody, exception);

        public static ConnectionFailure FromException(
            Exception exception,
            string code,
            string message,
            SessionErrorStage stage,
            bool isRecoverable = false,
            int? httpStatusCode = null,
            string rawResponseBody = null) =>
            new(code, message, stage, isRecoverable, httpStatusCode, rawResponseBody, exception);
    }

    public readonly struct RoomConnectionAttemptResult
    {
        private RoomConnectionAttemptResult(bool succeeded, ConnectionFailure failure)
        {
            Succeeded = succeeded;
            Failure = failure;
        }

        public bool Succeeded { get; }
        public ConnectionFailure Failure { get; }

        public static RoomConnectionAttemptResult Success() => new(true, default);
        public static RoomConnectionAttemptResult Fail(ConnectionFailure failure) => new(false, failure);
    }

    internal sealed class RoomInitializationFetchException : Exception
    {
        internal RoomInitializationFetchException(
            string failureMessage,
            string sessionErrorMessage = null,
            long? responseCode = null,
            string responseBody = null,
            Exception innerException = null,
            string requestTraceId = null)
            : base(failureMessage, innerException)
        {
            SessionErrorMessage = string.IsNullOrWhiteSpace(sessionErrorMessage)
                ? failureMessage
                : sessionErrorMessage;
            ResponseCode = responseCode;
            ResponseBody = responseBody;
            RequestTraceId = string.IsNullOrWhiteSpace(requestTraceId)
                ? (innerException as ConvaiApiException)?.RequestTraceId
                : requestTraceId;
        }

        /// <summary>
        ///     Wraps a failed core-service connect. When nothing answered there is no response body, so the
        ///     transport's own reason becomes the detail.
        /// </summary>
        internal static RoomInitializationFetchException FromApiException(ConvaiApiException exception) =>
            new(exception.Message,
                exception.Message,
                exception.StatusCode ?? 0,
                exception.ResponseBody ?? (exception.StatusCode.HasValue ? null : exception.InnerException?.Message),
                exception,
                exception.RequestTraceId);

        internal string SessionErrorMessage { get; }
        internal long? ResponseCode { get; }
        internal string ResponseBody { get; }

        /// <summary>The service's request trace ID, which finds this request in its logs.</summary>
        internal string RequestTraceId { get; }
    }

    /// <summary>
    ///     Turns a failed room-details attempt into one Console line a reader can act on.
    /// </summary>
    /// <remarks>
    ///     The failure carries the HTTP status and the service's own explanation, and both used to
    ///     stay in a <c>Debug</c> diagnostics line that default verbosity hides. What reached the
    ///     Console was the exception's type name, which cannot distinguish a rejected API key from a
    ///     character that belongs to another account, from a service that was never reached at all —
    ///     three problems with three different fixes. The status, the service's reason and the
    ///     request trace ID are part of the error now. Only the reason is read out of the body: the
    ///     body itself can echo the request, end-user id included, or be an arbitrary error page.
    ///     The text is capped, because a Console line that scrolls the rest of the failure away
    ///     helps nobody.
    /// </remarks>
    internal static class RoomInitializationFailureLog
    {
        private const int MaxDetailCharacters = 400;

        internal static string Describe(Exception error)
        {
            if (error == null)
                return "Room-details request failed for an unknown reason.";

            if (error is not RoomInitializationFetchException fetchFailure)
                return $"Room-details request failed: {error.Message} ({error.GetType().Name}).";

            var description = new StringBuilder("Room-details request failed");
            bool serviceAnswered = fetchFailure.ResponseCode.HasValue && fetchFailure.ResponseCode.Value > 0;
            if (serviceAnswered)
                description.Append(" with HTTP ").Append(fetchFailure.ResponseCode.Value);
            description.Append(": ").Append(fetchFailure.Message);

            // Without a status code nothing answered, so the text cannot be a service response —
            // it is the transport saying why it never got one.
            string detail = Cap(serviceAnswered
                ? ConvaiApiException.ReadServiceReason(fetchFailure.ResponseBody)
                : fetchFailure.ResponseBody);
            if (!string.IsNullOrEmpty(detail))
                description.Append(serviceAnswered ? " Service reason: " : " Details: ").Append(detail);

            if (!string.IsNullOrWhiteSpace(fetchFailure.RequestTraceId))
                description.Append(" Request trace ID: ").Append(fetchFailure.RequestTraceId).Append('.');

            return description.ToString();
        }

        private static string Cap(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string trimmed = text.Trim();
            return trimmed.Length <= MaxDetailCharacters
                ? trimmed
                : trimmed.Substring(0, MaxDetailCharacters) + "…";
        }
    }

    internal readonly struct RoomInitializationFailureOutcome
    {
        internal RoomInitializationFailureOutcome(
            RoomInitializationFailureCategory category,
            in RoomInitializationOutcome recoveryOutcome,
            ConnectionFailure failure)
        {
            Category = category;
            RecoveryOutcome = recoveryOutcome;
            FailureMessage = recoveryOutcome.FailureMessage;
            Failure = failure;
            DiagnosticsMetadata = CreateDiagnosticsMetadata(
                category,
                recoveryOutcome,
                failure);
        }

        public RoomInitializationFailureCategory Category { get; }
        public RoomInitializationOutcome RecoveryOutcome { get; }
        public string FailureMessage { get; }
        public ConnectionFailure Failure { get; }
        public string SessionErrorCode => Failure.Code;
        public string SessionErrorMessage => Failure.Message;
        public bool ShouldPublishSessionError => true;
        public bool SessionErrorIsRecoverable => Failure.IsRecoverable;
        public long? ResponseCode => Failure.HttpStatusCode;
        public string DiagnosticsMetadata { get; }

        public string FormatDiagnosticsLogMessage(string prefix = null) => Prefix(
            prefix,
            $"Room init failure outcome: {DiagnosticsMetadata}");

        private static string CreateDiagnosticsMetadata(
            RoomInitializationFailureCategory category,
            in RoomInitializationOutcome recoveryOutcome,
            in ConnectionFailure failure)
        {
            string normalizedSessionErrorCode =
                string.IsNullOrWhiteSpace(failure.Code) ? "<none>" : failure.Code;
            string normalizedSessionErrorMessage = string.IsNullOrWhiteSpace(failure.Message)
                ? "<none>"
                : failure.Message;
            string normalizedResponseCode = failure.HttpStatusCode?.ToString() ?? "<none>";
            return
                $"category={category}; responseCode={normalizedResponseCode}; shouldPublishSessionError=True; sessionErrorCode={normalizedSessionErrorCode}; sessionErrorRecoverable={failure.IsRecoverable}; sessionErrorMessage={normalizedSessionErrorMessage}; recovery={{{recoveryOutcome.DiagnosticsMetadata}}}";
        }

        private static string Prefix(string prefix, string message) => string.IsNullOrWhiteSpace(prefix)
            ? message
            : $"{prefix} {message}";
    }

    internal static class RoomInitializationFailureSupport
    {
        /// <summary>The service's 403 for a group conversation on a server where the feature is switched off.</summary>
        internal const string GroupConversationDisabledCode = "group_conversation_disabled";

        /// <summary>The service's own codes for refusing a group conversation (connect contract section 1.6).</summary>
        private static readonly HashSet<string> GroupConversationRefusalCodes = new(StringComparer.Ordinal)
        {
            GroupConversationDisabledCode,
            "group_conversation_invalid",
            "group_conversation_roster_size",
            "group_conversation_conflicts_group_chat",
            "unsupported_llm_for_group_conversation",
            "unsupported_action_protocol_topology"
        };

        internal static ConnectionFailure FromAuthTokenFetchFailure(
            string message,
            Exception exception = null)
        {
            const string fallbackMessage = "Failed to fetch an auth token before connecting.";
            string effectiveMessage = string.IsNullOrWhiteSpace(message) ? fallbackMessage : message;
            return ConnectionFailure.FromException(
                exception,
                SessionErrorCodes.ConnectionAuthTokenFetchFailed,
                effectiveMessage,
                SessionErrorStage.ConnectApi,
                SessionErrorCodes.IsRecoverable(SessionErrorCodes.ConnectionAuthTokenFetchFailed));
        }

        internal static ConnectionFailure ClassifyConnectApiFailure(
            long? httpStatusCode,
            string message,
            string rawResponseBody = null,
            Exception exception = null)
        {
            string serviceReason = ConvaiApiException.ReadServiceReason(rawResponseBody);
            string effectiveMessage = FirstNonEmpty(serviceReason, message, "Connection failed.");
            string normalized = FirstNonEmpty(ReadClassificationText(rawResponseBody), effectiveMessage)
                .ToLowerInvariant();
            int? statusCode = httpStatusCode.HasValue ? (int)httpStatusCode.Value : null;

            // The service already says exactly what is wrong with the group conversation, and its code
            // is the one thing a caller can branch on, so both pass through unchanged. The code is read
            // whatever the status: the switched-off feature answers 403, which the plain 403 branch below
            // would blame on realtime access. Its own message ("not enabled in this environment") does not
            // say what to change, so that one is replaced.
            if (TryReadGroupConversationRefusal(rawResponseBody, out string refusalCode, out string refusalMessage))
            {
                if (refusalCode == GroupConversationDisabledCode)
                    refusalMessage =
                        "Group conversation is not enabled for this account or server. Contact Convai to enable " +
                        "it, or disable the Group Conversation component to connect as an ordinary " +
                        "multi-character room.";

                return CreateConnectApiFailure(
                    refusalCode,
                    FirstNonEmpty(refusalMessage, effectiveMessage),
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 422)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectValidationError,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            // The character has memory on with its End-user ID set to Required, and the connect sent no ID.
            if (statusCode == 400 && normalized.Contains("missing end_user_id"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectEndUserIdRequired,
                    "This character has long-term memory on and requires an end-user ID. Send one (see " +
                    "ConvaiManager.SetEndUserIdentityProvider or RoomSessionConnectOptions.EndUserId), or set the " +
                    "character's End-user ID to Optional in its Inspector under Memory.",
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 401)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectInvalidApiKey,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            // A scene that gains its second character silently changes the room the service is
            // asked for, so an account without multi-character access stops connecting at all —
            // including the character that worked a moment ago. The service names the reason in a
            // token nobody outside it can read, and the plain 403 branch below would blame realtime
            // access instead, which is the wrong thing to go and check.
            if (statusCode == 403 && normalized.Contains("multi_character_v0_disabled"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectMultiCharacterNotAllowed,
                    "This room holds more than one character, and multi-character access is not " +
                    "enabled for the Convai account this API key belongs to. Ask Convai to enable " +
                    "it, or send one character at a time using Convai Manager > Characters Joining The Room.",
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 403 && normalized.Contains("multi_character_roster_limit_exceeded"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectMultiCharacterRosterLimit,
                    "This room holds more characters than the Convai plan for this API key allows. " +
                    "Send fewer of them using Convai Manager > Characters Joining The Room, or ask Convai " +
                    "to raise the limit.",
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            // The service refuses a character_session_id it cannot resume with 403 or 404: an unknown
            // session, or one owned by another user, credential, character or speaker.
            if ((statusCode == 403 || statusCode == 404) && IsRejectedSessionReason(serviceReason))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectInvalidSessionId,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 403)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectRealtimeNotAllowed,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 404)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectCharacterNotFound,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            // Checked before the general speaker limit, whose message is a substring of this one.
            if (statusCode == 429 && normalized.Contains("ltm speaker limit"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectLtmEndUserLimitReached,
                    "The Convai plan for this API key has reached its limit of end users with long-term memory, " +
                    "so this new end user can't be added. End users who already have memory still connect. " +
                    "Raise the limit with Convai, or turn memory off for the character.",
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 429 && normalized.Contains("speaker"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectSpeakerLimitReached,
                    effectiveMessage,
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 429)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectConcurrencyLimitReached,
                    effectiveMessage,
                    true,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 503 && normalized.Contains("ltm speaker allowance"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectLtmNotConfigured,
                    "This character has long-term memory on, but the Convai plan for this API key has no memory " +
                    "allowance. Ask Convai to add it to the plan, or turn memory off for the character.",
                    false,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 500 && normalized.Contains("failed to start bot"))
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectBotStartFailed,
                    effectiveMessage,
                    true,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            if (statusCode == 500)
            {
                return CreateConnectApiFailure(
                    SessionErrorCodes.ConnectionConnectUnhandledServerException,
                    effectiveMessage,
                    true,
                    statusCode,
                    rawResponseBody,
                    exception);
            }

            string fallbackCode = MapFallbackCode(statusCode);

            if (!string.IsNullOrWhiteSpace(rawResponseBody))
            {
                ConvaiLogger.Warning(
                    $"[ConnectAPI] Unclassified response ({statusCode}). Falling back to '{fallbackCode}'.",
                    LogCategory.Bootstrap);
            }

            return CreateConnectApiFailure(
                fallbackCode,
                effectiveMessage,
                SessionErrorCodes.IsRecoverable(fallbackCode),
                statusCode,
                rawResponseBody,
                exception);
        }

        internal static RoomInitializationFailureOutcome FromRequestFailure(
            string attemptedCharacterSessionId,
            bool enableSessionResume,
            string failureMessage,
            long? responseCode = null,
            string sessionErrorMessage = null,
            string responseBody = null)
        {
            string recoveryFailureMessage = FirstNonEmpty(
                ConvaiApiException.ReadServiceReason(responseBody),
                failureMessage);
            RoomInitializationOutcome recoveryOutcome = RoomInitializationRecoverySupport.FromFailure(
                attemptedCharacterSessionId,
                enableSessionResume,
                recoveryFailureMessage);
            ConnectionFailure failure = ClassifyConnectApiFailure(
                responseCode,
                string.IsNullOrWhiteSpace(sessionErrorMessage) ? failureMessage : sessionErrorMessage,
                responseBody);
            return new RoomInitializationFailureOutcome(
                RoomInitializationFailureCategory.RoomDetailsRequestFailed,
                recoveryOutcome,
                failure);
        }

        internal static RoomInitializationFailureOutcome FromRequestException(
            string attemptedCharacterSessionId,
            bool enableSessionResume,
            Exception exception)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));

            if (exception is RoomInitializationFetchException fetchException)
            {
                return FromRequestFailure(
                    attemptedCharacterSessionId,
                    enableSessionResume,
                    fetchException.Message,
                    fetchException.ResponseCode,
                    fetchException.SessionErrorMessage,
                    fetchException.ResponseBody);
            }

            return FromRequestFailure(
                attemptedCharacterSessionId,
                enableSessionResume,
                exception.Message);
        }

        internal static RoomInitializationFailureOutcome FromInvalidRoomDetails(
            string attemptedCharacterSessionId,
            bool enableSessionResume,
            string failureMessage)
        {
            RoomInitializationOutcome recoveryOutcome = RoomInitializationRecoverySupport.FromFailure(
                attemptedCharacterSessionId,
                enableSessionResume,
                failureMessage);
            var failure = ConnectionFailure.Create(
                SessionErrorCodes.ConnectionFailed,
                failureMessage,
                SessionErrorStage.ConnectApi);
            return new RoomInitializationFailureOutcome(
                RoomInitializationFailureCategory.InvalidRoomDetails,
                recoveryOutcome,
                failure);
        }

        private static bool IsRejectedSessionReason(string serviceReason)
        {
            if (string.IsNullOrWhiteSpace(serviceReason))
                return false;

            return serviceReason.StartsWith("Session ", StringComparison.Ordinal) ||
                   serviceReason.IndexOf("session belongs to", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   serviceReason.IndexOf("Conversation does not belong", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   serviceReason.IndexOf("cannot be resumed", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static ConnectionFailure CreateConnectApiFailure(
            string code,
            string message,
            bool isRecoverable,
            int? httpStatusCode,
            string rawResponseBody,
            Exception exception) =>
            ConnectionFailure.Create(
                code,
                message,
                SessionErrorStage.ConnectApi,
                isRecoverable,
                httpStatusCode,
                rawResponseBody,
                exception);

        private static string MapFallbackCode(int? responseCode)
        {
            if (!responseCode.HasValue) return SessionErrorCodes.ConnectionFailed;

            return responseCode.Value switch
            {
                0 => SessionErrorCodes.ConnectionNetworkError,
                401 => SessionErrorCodes.ConnectionInvalidToken,
                403 => SessionErrorCodes.ConnectionAuthFailed,
                404 => SessionErrorCodes.ConnectionNotFound,
                429 => SessionErrorCodes.ConnectionRateLimited,
                503 => SessionErrorCodes.ConnectionServiceUnavailable,
                >= 500 and < 600 => SessionErrorCodes.ConnectionServerError,
                >= 400 and < 500 => SessionErrorCodes.ConnectionBadRequest,
                _ => SessionErrorCodes.ConnectionFailed
            };
        }

        /// <summary>
        ///     Reads a group conversation refusal's <c>code</c> and <c>message</c> from the body itself or
        ///     from a <c>detail</c> object, the shape a FastAPI error takes.
        /// </summary>
        private static bool TryReadGroupConversationRefusal(string rawResponseBody, out string code, out string message)
        {
            code = null;
            message = null;
            if (string.IsNullOrWhiteSpace(rawResponseBody))
                return false;

            try
            {
                if (JToken.Parse(rawResponseBody) is not JObject root)
                    return false;

                JObject error = root["detail"] as JObject ?? root;
                string candidate = error["code"]?.Type == JTokenType.String ? error["code"].ToString() : null;
                if (candidate == null || !GroupConversationRefusalCodes.Contains(candidate))
                    return false;

                code = candidate;
                message = error["message"]?.ToString();
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        ///     The text the branches above look for the service's phrases in: the <c>detail</c>,
        ///     <c>message</c> or <c>error</c> field as JSON text, else the body. Only matched against,
        ///     never shown; <see cref="ConvaiApiException.ReadServiceReason" /> is what a reader sees.
        /// </summary>
        private static string ReadClassificationText(string rawResponseBody)
        {
            if (string.IsNullOrWhiteSpace(rawResponseBody))
                return null;

            try
            {
                if (JToken.Parse(rawResponseBody) is not JObject root)
                    return rawResponseBody;

                return FirstNonEmpty(
                    root["detail"]?.Type == JTokenType.Array
                        ? root["detail"]?.ToString(Formatting.None)
                        : root["detail"]?.ToString(),
                    root["message"]?.ToString(),
                    root["error"]?.ToString(),
                    rawResponseBody);
            }
            catch (JsonException)
            {
                return rawResponseBody;
            }
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }

            return null;
        }
    }
}
