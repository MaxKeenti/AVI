using System;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;

namespace Convai.Runtime.Networking.Connection
{
    internal interface IRoomDetailsStateTarget
    {
        public string Token { get; set; }
        public string RoomName { get; set; }
        public string RoomURL { get; set; }
        public string SessionID { get; set; }
        public string CharacterSessionID { get; set; }
        public string ResolvedSpeakerId { get; set; }
        public string RequestTraceId { get; set; }
        public string ResolvedEndUserId { get; set; }
        public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata { get; set; }

        /// <summary>The connect reply's raw <c>memory_status</c>, or <c>null</c> when it had none.</summary>
        public string ResolvedMemoryStatus { get; set; }

        public bool HasRoomDetails { get; set; }
    }

    internal readonly struct AppliedRoomDetailsState
    {
        internal AppliedRoomDetailsState(RoomDetails roomDetails)
        {
            if (roomDetails == null) throw new ArgumentNullException(nameof(roomDetails));

            Token = roomDetails.Token;
            RoomName = roomDetails.RoomName;
            RoomURL = roomDetails.RoomURL;
            SessionID = roomDetails.SessionId;
            CharacterSessionID = roomDetails.CharacterSessionId;
            ResolvedSpeakerId = roomDetails.SpeakerId;
            RequestTraceId = roomDetails.RequestTraceId;
            ResolvedEndUserId = roomDetails.EndUserId;
            ResolvedEndUserMetadata = roomDetails.EndUserMetadata;
            ResolvedMemoryStatus = roomDetails.MemoryStatus;
        }

        public string Token { get; }
        public string RoomName { get; }
        public string RoomURL { get; }
        public string SessionID { get; }
        public string CharacterSessionID { get; }
        public string ResolvedSpeakerId { get; }
        public string RequestTraceId { get; }
        public string ResolvedEndUserId { get; }
        public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata { get; }
        public string ResolvedMemoryStatus { get; }

        /// <summary>
        ///     One Debug line describing the room. The LiveKit token is a live room credential and the end-user
        ///     fields identify the developer's player, so only their presence is written; the room URL loses any
        ///     query, and session and speaker ids are shortened to a prefix. The room name and request trace ID
        ///     are written in full to correlate with backend logs. Built on each call; callers check the
        ///     Transport Debug filter first.
        /// </summary>
        public string FormatLogMessage(string prefix = null)
        {
            string message =
                $"Room details received: Room Name: {RoomName}; Room URL: {LogRedaction.Url(RoomURL)}; " +
                $"Session ID: {LogRedaction.ShortId(SessionID)}; " +
                $"Character Session ID: {LogRedaction.ShortId(CharacterSessionID)}; " +
                $"Token: {LogRedaction.Presence(Token)}";
            if (!string.IsNullOrWhiteSpace(ResolvedSpeakerId))
                message += $"; Resolved Speaker ID (diagnostics): {LogRedaction.ShortId(ResolvedSpeakerId)}";
            if (!string.IsNullOrWhiteSpace(RequestTraceId))
                message += $"; Request Trace ID: {RequestTraceId}";
            if (!string.IsNullOrWhiteSpace(ResolvedEndUserId))
                message += "; End User ID: present";
            if (ResolvedEndUserMetadata is { Count: > 0 })
                message += $"; End User Metadata Keys: {ResolvedEndUserMetadata.Count}";
            if (!string.IsNullOrWhiteSpace(ResolvedMemoryStatus))
                message += $"; Memory Status: {ResolvedMemoryStatus}";
            return string.IsNullOrWhiteSpace(prefix) ? message : $"{prefix} {message}";
        }
    }

    internal static class RoomDetailsStateApplier
    {
        internal const string MemorySkippedNoEndUserStatus = "skipped_no_end_user";

        internal const string MemorySkippedNoEndUserMessage =
            "Long-term memory is on for this character, but this connection sent no end-user ID, so nothing will " +
            "be remembered.";

        // Once per process: a shipped app that chose an Optional end-user ID would otherwise log it on every connect.
        private static bool s_memorySkippedNoticeLogged;

        internal static AppliedRoomDetailsState CreateState(RoomDetails roomDetails) => new(roomDetails);

        internal static AppliedRoomDetailsState Apply(
            IRoomDetailsStateTarget target,
            RoomDetails roomDetails,
            ILogger logger,
            string logPrefix = null)
        {
            AppliedRoomDetailsState state = CreateState(roomDetails);
            return Apply(target, state, logger, logPrefix);
        }

        internal static AppliedRoomDetailsState Apply(
            IRoomDetailsStateTarget target,
            in AppliedRoomDetailsState state,
            ILogger logger,
            string logPrefix = null)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (logger == null) throw new ArgumentNullException(nameof(logger));

            target.Token = state.Token;
            target.RoomName = state.RoomName;
            target.RoomURL = state.RoomURL;
            target.SessionID = state.SessionID;
            target.CharacterSessionID = state.CharacterSessionID;
            target.ResolvedSpeakerId = state.ResolvedSpeakerId;
            target.RequestTraceId = state.RequestTraceId;
            target.ResolvedEndUserId = state.ResolvedEndUserId;
            target.ResolvedEndUserMetadata = state.ResolvedEndUserMetadata;
            target.ResolvedMemoryStatus = state.ResolvedMemoryStatus;
            target.HasRoomDetails = true;

            if (logger.IsEnabled(LogLevel.Debug, LogCategory.Transport))
                logger.Debug(state.FormatLogMessage(logPrefix), LogCategory.Transport);

            LogMemorySkippedOnce(state.ResolvedMemoryStatus, logger);
            return state;
        }

        /// <summary>
        ///     Starts the roster session when the connect reply carries a room session and characters, and clears it
        ///     for a single-character room.
        /// </summary>
        internal static void ConfigureMultiCharacterSession(IAgentRegistry agentRegistry, RoomDetails roomDetails)
        {
            if (agentRegistry is not IMultiCharacterSessionRegistry registry) return;
            if (roomDetails?.Characters is { Count: > 0 } && !string.IsNullOrWhiteSpace(roomDetails.RoomSessionId))
                registry.Configure(roomDetails, agentRegistry.Characters);
            else
                registry.ClearMultiCharacterSession();
        }

        private static void LogMemorySkippedOnce(string memoryStatus, ILogger logger)
        {
            if (s_memorySkippedNoticeLogged ||
                !string.Equals(memoryStatus?.Trim(), MemorySkippedNoEndUserStatus, StringComparison.OrdinalIgnoreCase))
                return;

            s_memorySkippedNoticeLogged = true;
            // A developer in the Editor should see it; a player build that chose this only notes it.
            if (UnityEngine.Application.isEditor)
                logger.Warning(MemorySkippedNoEndUserMessage, LogCategory.Transport);
            else
                logger.Info(MemorySkippedNoEndUserMessage, LogCategory.Transport);
        }

        internal static void ResetMemorySkippedNoticeForTests() => s_memorySkippedNoticeLogged = false;

        // With domain reload off, the flag would otherwise survive into the next play session and hide the notice.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => s_memorySkippedNoticeLogged = false;
    }
}
