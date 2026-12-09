namespace Convai.Runtime.Networking.Session
{
    internal enum RoomInitializationOutcomeStatus
    {
        RoomDetailsAccepted,
        Failed
    }

    internal readonly struct RoomInitializationOutcome
    {
        internal RoomInitializationOutcome(
            RoomInitializationOutcomeStatus status,
            bool attemptedWithStoredSession,
            string failureMessage)
        {
            Status = status;
            AttemptedWithStoredSession = attemptedWithStoredSession;
            FailureMessage = failureMessage;
            DiagnosticsMetadata = CreateDiagnosticsMetadata(
                status,
                attemptedWithStoredSession,
                failureMessage);
        }

        public RoomInitializationOutcomeStatus Status { get; }
        public bool AttemptedWithStoredSession { get; }
        public string FailureMessage { get; }
        public string DiagnosticsMetadata { get; }

        public string FormatDiagnosticsLogMessage(string prefix = null) => Prefix(
            prefix,
            $"Room init outcome: {DiagnosticsMetadata}");

        private static string CreateDiagnosticsMetadata(
            RoomInitializationOutcomeStatus status,
            bool attemptedWithStoredSession,
            string failureMessage)
        {
            string normalizedFailureMessage = string.IsNullOrWhiteSpace(failureMessage) ? "<none>" : failureMessage;
            return
                $"status={status}; attemptedStoredSession={attemptedWithStoredSession}; failure={normalizedFailureMessage}";
        }

        private static string Prefix(string prefix, string message) => string.IsNullOrWhiteSpace(prefix)
            ? message
            : $"{prefix} {message}";
    }

    internal static class RoomInitializationRecoverySupport
    {
        internal static RoomInitializationOutcome FromAccepted(
            string attemptedCharacterSessionId,
            bool enableSessionResume)
        {
            bool attemptedWithStoredSession = enableSessionResume && !string.IsNullOrEmpty(attemptedCharacterSessionId);
            return new RoomInitializationOutcome(
                RoomInitializationOutcomeStatus.RoomDetailsAccepted,
                attemptedWithStoredSession,
                null);
        }

        internal static RoomInitializationOutcome FromFailure(
            string attemptedCharacterSessionId,
            bool enableSessionResume,
            string failureMessage)
        {
            bool attemptedWithStoredSession = enableSessionResume && !string.IsNullOrEmpty(attemptedCharacterSessionId);
            return new RoomInitializationOutcome(
                RoomInitializationOutcomeStatus.Failed,
                attemptedWithStoredSession,
                failureMessage);
        }
    }
}
