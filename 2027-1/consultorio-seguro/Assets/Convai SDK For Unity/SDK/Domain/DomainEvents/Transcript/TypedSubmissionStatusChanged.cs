using System;

namespace Convai.Domain.DomainEvents.Transcript
{
    /// <summary>What the SDK learned about a sent typed submission other than its echo.</summary>
    internal enum TypedSubmissionStatus
    {
        /// <summary>No echo arrived in time; the server may or may not have received the text.</summary>
        DeliveryUnknown = 0,

        /// <summary>The transport failed to send the text.</summary>
        SendFailed = 1
    }

    /// <summary>
    ///     Raised for a typed submission that got no echo in time, or that the transport failed to send. The echo
    ///     itself arrives as <see cref="FinalUserTranscriptionReceived" />.
    /// </summary>
    internal readonly struct TypedSubmissionStatusChanged
    {
        /// <summary>The <c>send_failed</c> abort reason a typed entry carries when its send failed.</summary>
        internal const string SendFailedAbortReason = "send_failed";

        public TypedSubmissionStatusChanged(string submissionId, TypedSubmissionStatus status, DateTime timestamp)
        {
            SubmissionId = submissionId ?? string.Empty;
            Status = status;
            Timestamp = timestamp;
        }

        public string SubmissionId { get; }
        public TypedSubmissionStatus Status { get; }
        public DateTime Timestamp { get; }
    }
}
