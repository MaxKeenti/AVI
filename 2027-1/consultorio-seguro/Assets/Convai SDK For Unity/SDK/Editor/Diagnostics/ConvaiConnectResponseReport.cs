using System.Globalization;
using Convai.Runtime;
using Convai.Runtime.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Convai.Editor.Diagnostics
{
    /// <summary>
    ///     Turns the last room connect response into the JSON a backend engineer asks for: the
    ///     response as the server sent it, with personal fields replaced, and the handful of client
    ///     facts they would otherwise have to ask about.
    /// </summary>
    /// <remarks>
    ///     Three fields are replaced before the response is copied out: the room token (a live
    ///     credential for the room until it expires), the end-user id and the end-user metadata
    ///     (both identify a real player). This text is written to be pasted into chat and tickets, so
    ///     the token and end-user id keep their character length and the metadata keeps its key
    ///     count, so a missing or truncated value is still visible without exposing what it was.
    ///     Every other field, including ones the SDK does not model yet, is copied as the server
    ///     sent it.
    /// </remarks>
    internal static class ConvaiConnectResponseReport
    {
        internal const string TokenField = "token";
        internal const string EndUserIdField = "end_user_id";
        internal const string EndUserMetadataField = "end_user_metadata";

        /// <returns>Indented JSON, or null when <paramref name="snapshot" /> is null.</returns>
        internal static string Build(
            ConvaiConnectResponseSnapshot snapshot,
            string characterId = null, string characterName = null, string characterReference = null)
        {
            if (snapshot?.Details == null)
                return null;

            JObject response = JObject.FromObject(snapshot.Details);
            if (response[TokenField] is JValue { Value: string token } && token.Length > 0)
                response[TokenField] = $"<redacted, {token.Length} chars>";
            if (response[EndUserIdField] is JValue { Value: string endUserId } && endUserId.Length > 0)
                response[EndUserIdField] = $"<redacted, {endUserId.Length} chars>";
            if (response[EndUserMetadataField] is JObject endUserMetadata)
                response[EndUserMetadataField] = new JObject { ["redacted"] = true, ["keys"] = endUserMetadata.Count };

            var client = new JObject
            {
                ["sdk_version"] = ConvaiSDK.Version.ToString(),
                ["unity_version"] = UnityEngine.Application.unityVersion,
                ["platform"] = UnityEngine.Application.platform.ToString(),
                ["build_target"] = EditorUserBuildSettings.activeBuildTarget.ToString(),
                ["received_at_utc"] = snapshot.ReceivedAtUtc.ToString("o", CultureInfo.InvariantCulture)
            };

            // Copied from a character's inspector, the report says which character asked; from the
            // Room Manager there is no one character to name, and the response lists them all.
            if (!string.IsNullOrEmpty(characterId))
                client["character"] = new JObject
                {
                    ["id"] = characterId,
                    ["name"] = characterName ?? string.Empty,
                    ["reference"] = characterReference ?? string.Empty
                };

            var report = new JObject { ["client"] = client, ["response"] = response };

            return report.ToString(Formatting.Indented);
        }
    }
}
