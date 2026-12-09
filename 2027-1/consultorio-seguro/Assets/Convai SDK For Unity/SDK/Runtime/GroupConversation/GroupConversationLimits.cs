using System.Globalization;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     What a group conversation connect may hold (contract v0.1 §1.3), and the override ranges the service
    ///     accepts. Checked before anything is sent, so a bad scene is refused with the field named instead of as
    ///     a <c>group_conversation_invalid</c> after a full connect round trip.
    /// </summary>
    internal static class GroupConversationLimits
    {
        internal const int MinCharacters = 2;
        internal const int MaxCharacters = 4;
        internal const int MaxBriefLength = 4000;
        internal const int MaxTopics = 20;
        internal const int MaxTopicIdLength = 64;
        internal const int MaxTopicTextLength = 500;
        internal const int MaxAliases = 5;
        internal const int MaxAliasLength = 32;
        internal const int MaxPlayerDisplayNameLength = 64;

        /// <summary>The service names the topics it picks itself free-1, free-2, ..., so an authored id may not.</summary>
        internal const string FreeTopicIdPrefix = "free-";

        /// <summary>The largest distance override, in metres.</summary>
        internal const float MaxDistanceM = 1000f;

        /// <summary>The largest timing override, in seconds.</summary>
        internal const float MaxDurationSeconds = 3600f;

        /// <summary>
        ///     Says what an override of <paramref name="key" />, its wire name such as <c>gaze_dwell_threshold</c>,
        ///     must be, or null when <paramref name="value" /> is accepted. Every override is a finite number above 0,
        ///     except <c>pause_hysteresis_m</c>, which may be 0. Distances go up to 1000 m, timings up to 3600 s,
        ///     and <c>gaze_dwell_threshold</c>, a share of the press, up to 1.
        /// </summary>
        internal static string DescribeInvalidOverride(string key, float value)
        {
            bool zeroAllowed = key == "pause_hysteresis_m";
            float max = key switch
            {
                "gaze_dwell_threshold" => 1f,
                "hearing_range_m" or "pause_hysteresis_m" or "address_radius_m" or "group_radius_m" => MaxDistanceM,
                _ => MaxDurationSeconds
            };

            // NaN fails both comparisons, and an infinity fails one.
            if ((zeroAllowed ? value >= 0f : value > 0f) && value <= max) return null;

            return (zeroAllowed ? "must be 0 or more" : "must be more than 0") + " and at most " +
                   max.ToString(CultureInfo.InvariantCulture);
        }
    }
}
