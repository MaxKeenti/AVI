using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Backend acknowledgement of a <c>respond-mode-update</c> request, echoing the lane and the
    ///     mode that was applied (or the rejection when a lane cannot be changed). A typed view over the
    ///     answer's extras: build it with <see cref="Create" /> from the <c>UpdateRespondModeAsync</c> result.
    /// </summary>
    public readonly struct RespondModeUpdateResultReceived
    {
        private RespondModeUpdateResultReceived(
            string status,
            string message,
            string updateId,
            string modality,
            string mode,
            IReadOnlyDictionary<string, string> respondModes,
            JObject rawExtras,
            DateTime timestamp)
        {
            Status = status ?? string.Empty;
            Message = message ?? string.Empty;
            UpdateId = updateId ?? string.Empty;
            Modality = modality ?? string.Empty;
            Mode = mode ?? string.Empty;
            RespondModes = respondModes;
            RawExtras = rawExtras;
            Timestamp = timestamp;
        }

        /// <summary>Response status: <c>success</c> when applied, <c>error</c> when rejected.</summary>
        public string Status { get; }

        /// <summary>Optional human-readable message (e.g. the rejection reason for a user-input lane).</summary>
        public string Message { get; }

        /// <summary>Echo of the request's idempotency key, when the backend returns one.</summary>
        public string UpdateId { get; }

        /// <summary>The lane the update targeted, as a backend modality string (e.g. <c>vision</c>, <c>context_update</c>).</summary>
        public string Modality { get; }

        /// <summary>The respond mode now in effect for the lane (<c>silent</c>/<c>auto</c>/<c>must_respond</c>).</summary>
        public string Mode { get; }

        /// <summary>
        ///     The backend's mode for every lane after the update, keyed by modality string; empty when the answer
        ///     carried no snapshot (a rejection).
        /// </summary>
        public IReadOnlyDictionary<string, string> RespondModes { get; }

        internal JObject RawExtras { get; }

        /// <summary>UTC time this event was created on the client.</summary>
        public DateTime Timestamp { get; }

        public static RespondModeUpdateResultReceived Create(string status, string message, JObject extras)
        {
            extras ??= new JObject();
            return new RespondModeUpdateResultReceived(
                status,
                message,
                ExtrasReader.ReadString(extras, "update_id"),
                ExtrasReader.ReadString(extras, "modality"),
                ExtrasReader.ReadString(extras, "mode"),
                ReadRespondModes(extras),
                extras,
                DateTime.UtcNow);
        }

        /// <summary>Reads a <c>respond-mode-update</c> answer published as <see cref="ServerCommandResultReceived" />.</summary>
        public static RespondModeUpdateResultReceived Create(ServerCommandResultReceived result) =>
            Create(result.Status, result.Message, result.RawExtras);

        private static IReadOnlyDictionary<string, string> ReadRespondModes(JObject extras)
        {
            var modes = new Dictionary<string, string>();
            if (extras["respond_modes"] is JObject snapshot)
                foreach (JProperty lane in snapshot.Properties())
                    modes[lane.Name] = ExtrasReader.ReadString(snapshot, lane.Name);
            return modes;
        }
    }
}
