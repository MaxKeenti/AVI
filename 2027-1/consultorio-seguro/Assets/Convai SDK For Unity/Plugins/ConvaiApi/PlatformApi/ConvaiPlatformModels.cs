using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Convai.PlatformApi
{
    /// <summary>
    /// Represents an end user from the /user/end-users/* APIs.
    /// </summary>
    [Serializable]
    public class EndUserDetails
    {
        public EndUserDetails(string endUserId, string lastActiveTs, string lastLtmUsageTs, Dictionary<string, object> metadata)
        {
            EndUserId = endUserId;
            LastActiveTs = lastActiveTs;
            LastLtmUsageTs = lastLtmUsageTs;
            Metadata = metadata ?? new Dictionary<string, object>();
        }

        [JsonProperty("end_user_id")] public string EndUserId { get; set; }
        [JsonProperty("last_active_ts")] public string LastActiveTs { get; set; }
        [JsonProperty("last_ltm_usage_ts")] public string LastLtmUsageTs { get; set; }
        [JsonProperty("end_user_metadata")] public Dictionary<string, object> Metadata { get; set; }

        /// <summary>
        /// Gets the display name from metadata, or a descriptive fallback with last active info.
        /// </summary>
        public string DisplayName
        {
            get
            {
                if (Metadata != null && Metadata.TryGetValue("name", out var name) && name != null)
                {
                    string nameStr = name.ToString();
                    if (!string.IsNullOrWhiteSpace(nameStr))
                    {
                        return nameStr;
                    }
                }

                string idPrefix = GetIdPrefix();
                string activeInfo = FormatLastActive();

                if (!string.IsNullOrEmpty(activeInfo))
                {
                    return $"{idPrefix} ({activeInfo})";
                }

                return idPrefix;
            }
        }

        /// <summary>
        /// Gets a short prefix from the end_user_id for identification.
        /// </summary>
        private string GetIdPrefix()
        {
            if (string.IsNullOrEmpty(EndUserId))
            {
                return "Unknown User";
            }

            string prefix = EndUserId.Length > 8 ? EndUserId.Substring(0, 8) : EndUserId;
            return $"User {prefix}";
        }

        /// <summary>
        /// Formats the last active timestamp for display.
        /// </summary>
        private string FormatLastActive()
        {
            if (string.IsNullOrEmpty(LastActiveTs))
            {
                return null;
            }

            try
            {
                if (System.DateTime.TryParse(LastActiveTs, out System.DateTime lastActive))
                {
                    var now = System.DateTime.UtcNow;
                    var diff = now - lastActive;

                    if (diff.TotalMinutes < 1)
                    {
                        return "just now";
                    }
                    if (diff.TotalHours < 1)
                    {
                        return $"{(int)diff.TotalMinutes}m ago";
                    }
                    if (diff.TotalDays < 1)
                    {
                        return $"{(int)diff.TotalHours}h ago";
                    }
                    if (diff.TotalDays < 30)
                    {
                        return $"{(int)diff.TotalDays}d ago";
                    }

                    return lastActive.ToString("MMM d");
                }
            }
            catch
            {
            }

            return null;
        }

        /// <summary>
        /// Gets a truncated version of the end_user_id for compact display.
        /// </summary>
        public string ShortId
        {
            get
            {
                if (string.IsNullOrEmpty(EndUserId))
                {
                    return "N/A";
                }

                if (EndUserId.Length <= 16)
                {
                    return EndUserId;
                }

                return EndUserId.Substring(0, 8) + "..." + EndUserId.Substring(EndUserId.Length - 4);
            }
        }
    }

    /// <summary>
    /// Response model for the /user/end-users/list API.
    /// </summary>
    [Serializable]
    public class EndUsersListResponse
    {
        [JsonProperty("end_users")] public List<EndUserDetails> EndUsers { get; set; }
        [JsonProperty("total_count")] public int TotalCount { get; set; }
        [JsonProperty("next_cursor")] public string NextCursor { get; set; }
        [JsonProperty("has_more")] public bool HasMore { get; set; }

        public static EndUsersListResponse Default()
        {
            return new EndUsersListResponse
            {
                EndUsers = new List<EndUserDetails>(),
                TotalCount = 0,
                NextCursor = null,
                HasMore = false
            };
        }
    }

    /// <summary>
    /// Response model for the /user/end-users/update API.
    /// </summary>
    [Serializable]
    public class EndUserUpdateResponse : EndUserDetails
    {
        public EndUserUpdateResponse(
            string endUserId,
            string lastActiveTs,
            string lastLtmUsageTs,
            Dictionary<string, object> metadata,
            string message = "")
            : base(endUserId, lastActiveTs, lastLtmUsageTs, metadata)
        {
            Message = message;
        }

        [JsonProperty("message")] public string Message { get; set; }
    }

    /// <summary>
    /// Response model for the /user/end-users/delete API.
    /// </summary>
    [Serializable]
    public class EndUserDeleteResponse
    {
        [JsonProperty("message")] public string Message { get; set; } = string.Empty;
        [JsonProperty("end_user_id")] public string EndUserId { get; set; } = string.Empty;
        [JsonProperty("deleted")] public bool Deleted { get; set; }
    }

    /// <summary>
    /// Single memory entry returned by the /memory/* APIs.
    /// </summary>
    [Serializable]
    public class MemoryRecord
    {
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("memory")] public string Memory { get; set; } = string.Empty;
        [JsonProperty("created_at")] public string CreatedAt { get; set; } = string.Empty;
        [JsonProperty("updated_at")] public string UpdatedAt { get; set; } = string.Empty;
        [JsonProperty("metadata")] public Dictionary<string, object> Metadata { get; set; } = new();
    }

    /// <summary>
    /// Result item returned when adding a memory.
    /// </summary>
    [Serializable]
    public class MemoryAddResult
    {
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("event")] public string Event { get; set; } = string.Empty;
        [JsonProperty("memory")] public string Memory { get; set; } = string.Empty;
    }

    /// <summary>
    /// Response model for the /memory/add API.
    /// </summary>
    [Serializable]
    public class AddMemoriesResponse
    {
        [JsonProperty("memories")] public List<MemoryAddResult> Memories { get; set; } = new();
    }

    /// <summary>
    /// Response model for the /memory/list API.
    /// </summary>
    [Serializable]
    public class MemoryListResponse
    {
        [JsonProperty("memories")] public List<MemoryRecord> Memories { get; set; } = new();
        [JsonProperty("total_count")] public int TotalCount { get; set; }
        [JsonProperty("page")] public int Page { get; set; }
        [JsonProperty("page_size")] public int PageSize { get; set; }
        [JsonProperty("has_more")] public bool HasMore { get; set; }
    }

    /// <summary>
    /// Response model for the /memory/delete API.
    /// </summary>
    [Serializable]
    public class MemoryDeleteResponse
    {
        [JsonProperty("message")] public string Message { get; set; } = string.Empty;
        [JsonProperty("memory_id")] public string MemoryId { get; set; } = string.Empty;
        [JsonProperty("deleted")] public bool Deleted { get; set; }
    }

    /// <summary>
    /// Response model for the /memory/delete-all API.
    /// </summary>
    [Serializable]
    public class MemoryDeleteAllResponse
    {
        [JsonProperty("message")] public string Message { get; set; } = string.Empty;
        [JsonProperty("character_id")] public string CharacterId { get; set; } = string.Empty;
        [JsonProperty("end_user_id")] public string EndUserId { get; set; } = string.Empty;
    }

    /// <summary>
    ///     A character's long-term memory settings. They apply to every app that uses the character.
    ///     Read and change them with <see cref="ConvaiPlatformClient.GetMemorySettingsAsync" /> and
    ///     <see cref="ConvaiPlatformClient.UpdateMemorySettingsAsync" />.
    /// </summary>
    [Serializable]
    public class MemorySettings
    {
        private const string OptionalMode = "optional";
        private const string MandateMode = "mandate";

        public MemorySettings(bool isEnabled) => IsEnabled = isEnabled;

        public static MemorySettings Default() => new MemorySettings(false);

        /// <summary>Whether the character remembers end users across sessions.</summary>
        [JsonProperty("enabled")] public bool IsEnabled { get; set; }

        /// <summary>
        ///     The service's raw <c>end_user_mode</c> value, or <c>null</c> when the character has none.
        ///     Use <see cref="EndUserIdRequirement" /> to read what it means.
        /// </summary>
        [JsonProperty("end_user_mode")] public string EndUserMode { get; internal set; }

        /// <summary>What happens to a connect that sends no end-user ID while memory is on.</summary>
        [JsonIgnore]
        public EndUserIdRequirement EndUserIdRequirement => ParseEndUserIdRequirement(EndUserMode);

        // The service trims and lowercases the mode, and treats anything but "optional" as "mandate".
        internal static EndUserIdRequirement ParseEndUserIdRequirement(string mode) =>
            string.Equals(mode?.Trim(), OptionalMode, StringComparison.OrdinalIgnoreCase)
                ? EndUserIdRequirement.Optional
                : EndUserIdRequirement.Required;

        internal static string ToEndUserMode(EndUserIdRequirement requirement) =>
            requirement == EndUserIdRequirement.Optional ? OptionalMode : MandateMode;
    }

    /// <summary>
    ///     Whether a character with long-term memory on needs an end-user ID on every connect.
    /// </summary>
    public enum EndUserIdRequirement
    {
        /// <summary>
        ///     A connect without an end-user ID is refused with <c>connection.connect_end_user_id_required</c>.
        ///     This is the service default.
        /// </summary>
        Required,

        /// <summary>
        ///     A connect without an end-user ID is served, but nothing from it is remembered.
        /// </summary>
        Optional
    }

    /// <summary>A character the API key's account owns.</summary>
    internal readonly struct OwnedCharacter
    {
        internal OwnedCharacter(string id, string name)
        {
            Id = id;
            Name = name;
        }

        internal string Id { get; }
        internal string Name { get; }
    }

    [Serializable]
    public class ReferralSourceStatus
    {
        [JsonProperty("referral_source_status")]
        public string ReferralSourceStatusProperty { get; set; } = string.Empty;

        [JsonProperty("status")]
        public string Status { get; set; } = string.Empty;

        public static ReferralSourceStatus Default()
        {
            return new ReferralSourceStatus(string.Empty, string.Empty);
        }

        public ReferralSourceStatus(string referralSourceStatusProperty = "", string status = "")
        {
            ReferralSourceStatusProperty = referralSourceStatusProperty;
            Status = status;
        }
    }
}
