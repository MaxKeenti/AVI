using System;

namespace Convai.Runtime.Logging
{
    /// <summary>
    ///     The forms in which credentials, URLs and identifiers may appear in a log line. Logs reach the
    ///     browser console in a WebGL development build and get pasted into tickets, so a value that grants
    ///     access or names a real player is written as its presence, and a long random id as a prefix that
    ///     still finds it in the backend's logs.
    /// </summary>
    internal static class LogRedaction
    {
        internal const int ShortIdLength = 8;

        /// <summary>"absent", or "present (N chars)": for tokens, keys and personal values such as end-user ids.</summary>
        internal static string Presence(string value) =>
            string.IsNullOrEmpty(value) ? "absent" : $"present ({value.Length} chars)";

        /// <summary>
        ///     The first eight characters of a long random id, such as a session id, followed by an ellipsis.
        ///     Not for end-user ids or names, whose prefix can still identify the player.
        /// </summary>
        internal static string ShortId(string value)
        {
            if (string.IsNullOrEmpty(value)) return "absent";
            return value.Length <= ShortIdLength ? value : value.Substring(0, ShortIdLength) + "…";
        }

        /// <summary>
        ///     The URL's scheme, host, port and path. User info, query and fragment are dropped, since that is
        ///     where access tokens and signatures travel.
        /// </summary>
        internal static string Url(string value)
        {
            if (string.IsNullOrEmpty(value)) return "absent";
            return Uri.TryCreate(value, UriKind.Absolute, out Uri uri) && !string.IsNullOrEmpty(uri.Host)
                ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
                : Presence(value);
        }
    }
}
