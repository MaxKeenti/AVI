using System;
using Convai.CoreApi;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;

namespace Convai.Runtime.Networking.Session
{
    internal readonly struct RoomSessionStartupPlan
    {
        private readonly RoomConnectRequest _input;

        internal RoomSessionStartupPlan(RoomConnectionRequest request, RoomConnectRequest input)
        {
            Request = request;
            _input = input;
        }

        public RoomConnectionRequest Request { get; }
        public string ConnectUrl => _input.CoreServerUrl;
        public bool EnableSessionResume => _input.EnableSessionResume;
        public bool IsJoinRequest => _input.IsJoinRequest;
        public string FormatModeLogMessage(string prefix = null) => _input.FormatModeLogMessage(prefix);
    }

    internal enum RoomSessionStartupDecisionKind
    {
        Accepted,
        Failed
    }

    internal readonly struct RoomSessionStartupDecision
    {
        private readonly AppliedRoomDetailsState? _appliedRoomDetailsState;
        private readonly RoomInitializationFailureOutcome? _failureOutcome;

        internal RoomSessionStartupDecision(
            in AppliedRoomDetailsState appliedRoomDetailsState,
            in RoomInitializationOutcome initializationOutcome)
        {
            Kind = RoomSessionStartupDecisionKind.Accepted;
            InitializationOutcome = initializationOutcome;
            _appliedRoomDetailsState = appliedRoomDetailsState;
            _failureOutcome = null;
            DiagnosticsMetadata = CreateAcceptedDiagnosticsMetadata(appliedRoomDetailsState, initializationOutcome);
        }

        internal RoomSessionStartupDecision(in RoomInitializationFailureOutcome failureOutcome)
        {
            Kind = RoomSessionStartupDecisionKind.Failed;
            InitializationOutcome = failureOutcome.RecoveryOutcome;
            _appliedRoomDetailsState = null;
            _failureOutcome = failureOutcome;
            DiagnosticsMetadata =
                $"kind=Failed; shouldApplyRoomDetails=False; shouldProceedToTransportConnect=False; failure={{{failureOutcome.DiagnosticsMetadata}}}";
        }

        public RoomSessionStartupDecisionKind Kind { get; }
        public RoomInitializationOutcome InitializationOutcome { get; }
        public bool ShouldApplyRoomDetails => Kind == RoomSessionStartupDecisionKind.Accepted;
        public bool ShouldProceedToTransportConnect => Kind == RoomSessionStartupDecisionKind.Accepted;
        public string DiagnosticsMetadata { get; }

        public AppliedRoomDetailsState AppliedRoomDetailsState => _appliedRoomDetailsState ??
                                                                  throw new InvalidOperationException(
                                                                      "Accepted room-details state is only available for accepted startup decisions.");

        public RoomInitializationFailureOutcome FailureOutcome => _failureOutcome ??
                                                                  throw new InvalidOperationException(
                                                                      "Failure outcome is only available for failed startup decisions.");

        public string FormatDiagnosticsLogMessage(string prefix = null) => Prefix(
            prefix,
            $"Room startup decision: {DiagnosticsMetadata}");

        private static string CreateAcceptedDiagnosticsMetadata(
            in AppliedRoomDetailsState appliedRoomDetailsState,
            in RoomInitializationOutcome initializationOutcome) =>
            $"kind=Accepted; shouldApplyRoomDetails=True; shouldProceedToTransportConnect=True; roomName={Normalize(appliedRoomDetailsState.RoomName)}; roomUrl={LogRedaction.Url(appliedRoomDetailsState.RoomURL)}; sessionId={LogRedaction.ShortId(appliedRoomDetailsState.SessionID)}; characterSessionId={LogRedaction.ShortId(appliedRoomDetailsState.CharacterSessionID)}; recovery={{{initializationOutcome.DiagnosticsMetadata}}}";

        private static string Normalize(string value) => string.IsNullOrWhiteSpace(value) ? "<none>" : value;

        private static string Prefix(string prefix, string message) => string.IsNullOrWhiteSpace(prefix)
            ? message
            : $"{prefix} {message}";
    }

    internal static class RoomSessionStartupKernel
    {
        internal static RoomSessionStartupDecision AcceptRoomDetails(
            in RoomSessionStartupPlan startupPlan,
            RoomDetails roomDetails)
        {
            ConvaiConnectResponseLog.Record(roomDetails);
            AppliedRoomDetailsState appliedRoomDetailsState = RoomDetailsStateApplier.CreateState(roomDetails);
            RoomInitializationOutcome initializationOutcome = RoomInitializationRecoverySupport.FromAccepted(
                startupPlan.Request.CharacterSessionId,
                startupPlan.EnableSessionResume);
            return new RoomSessionStartupDecision(appliedRoomDetailsState, initializationOutcome);
        }

        internal static RoomSessionStartupDecision FromRequestFailure(
            in RoomSessionStartupPlan startupPlan,
            string failureMessage,
            long? responseCode = null,
            string sessionErrorMessage = null)
        {
            RoomInitializationFailureOutcome failureOutcome = RoomInitializationFailureSupport.FromRequestFailure(
                startupPlan.Request.CharacterSessionId,
                startupPlan.EnableSessionResume,
                failureMessage,
                responseCode,
                sessionErrorMessage);
            return new RoomSessionStartupDecision(failureOutcome);
        }

        internal static RoomSessionStartupDecision FromRequestException(
            in RoomSessionStartupPlan startupPlan,
            Exception exception)
        {
            RoomInitializationFailureOutcome failureOutcome = RoomInitializationFailureSupport.FromRequestException(
                startupPlan.Request.CharacterSessionId,
                startupPlan.EnableSessionResume,
                exception);
            return new RoomSessionStartupDecision(failureOutcome);
        }

        internal static RoomSessionStartupDecision FromInvalidRoomDetails(
            in RoomSessionStartupPlan startupPlan,
            string failureMessage)
        {
            RoomInitializationFailureOutcome failureOutcome = RoomInitializationFailureSupport.FromInvalidRoomDetails(
                startupPlan.Request.CharacterSessionId,
                startupPlan.EnableSessionResume,
                failureMessage);
            return new RoomSessionStartupDecision(failureOutcome);
        }
    }
}
