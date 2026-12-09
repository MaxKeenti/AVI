using System;
using System.Security.Cryptography;
using System.Text;
using Convai.Runtime.Networking.Models;

namespace Convai.Runtime.Room
{
    /// <summary>Creates non-identifying keys that isolate resumable sessions by user and topology.</summary>
    internal static class SessionResumeScope
    {
        internal static string CreateIdentityScope(string endUserId, string serviceScope = null) =>
            Hash("identity|" + Normalize(endUserId) + (serviceScope == null ? string.Empty : "|service=" + serviceScope));

        // Credentials are deliberately absent. URL user-info, query and fragments are never scope material.
        internal static string CreateServiceScope(string apiUrl, string environment, string developerNamespace)
        {
            string origin = "-";
            if (!string.IsNullOrWhiteSpace(apiUrl))
            {
                if (!Uri.TryCreate(apiUrl.Trim(), UriKind.Absolute, out Uri uri) ||
                    (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                    throw new ArgumentException("Session resume requires an absolute HTTP API URL.");
                origin = uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped).TrimEnd('/');
            }
            string env = Normalize(environment);
            string account = Normalize(developerNamespace);
            return Hash($"service-v1|{origin.Length}:{origin}|{env.Length}:{env}|{account.Length}:{account}");
        }

        internal static string CreatePersistenceKey(
            string characterId,
            string endUserId,
            string serviceScope,
            RoomConnectRequest joinOptions)
        {
            if (string.IsNullOrEmpty(serviceScope))
                throw new ArgumentException("Session resume requires a service scope.", nameof(serviceScope));

            // The "v2|" material prefix predates the service scope; it feeds the v3 hash and must not change.
            var material = new StringBuilder()
                .Append("v2|character=").Append(Normalize(characterId))
                .Append("|identity=").Append(CreateIdentityScope(endUserId))
                .Append("|mode=").Append(joinOptions?.IsJoinRequest == true ? "join" : "create")
                .Append("|room=").Append(Normalize(joinOptions?.RoomName))
                .Append("|room_session=").Append(Normalize(joinOptions?.RoomSessionId))
                .Append("|shared=").Append(Normalize(joinOptions?.SharedSessionKey));

            // Keep existing custom-agent keys unchanged; version-aware sessions never share them.
            if (!string.IsNullOrWhiteSpace(joinOptions?.CharacterReference))
                material.Append("|reference=").Append(NormalizeCharacterReference(joinOptions.CharacterReference));

            if (joinOptions?.CharacterRoster != null)
            {
                material.Append("|roster=");
                foreach (var character in joinOptions.CharacterRoster)
                    material.Append(Normalize(character?.CharacterId)).Append(',');
            }

            material.Append("|service=").Append(serviceScope);
            return "convai-session-v3:" + Hash(material.ToString());
        }

        internal static bool CharacterReferencesMatch(string first, string second) =>
            string.Equals(first, second, StringComparison.Ordinal) ||
            (TryGetBareCharacterIdentity(first, out Guid firstIdentity) &&
             TryGetBareCharacterIdentity(second, out Guid secondIdentity) && firstIdentity == secondIdentity);

        private static string NormalizeCharacterReference(string reference) =>
            TryGetBareCharacterIdentity(reference, out Guid identity) ? identity.ToString("D") : Normalize(reference);

        private static bool TryGetBareCharacterIdentity(string reference, out Guid identity)
        {
            identity = default;
            // Only Live UUIDs are case-insensitive. Release references remain exact API-owned identifiers.
            return reference != null && reference.Length == 36 && Guid.TryParseExact(reference, "D", out identity);
        }

        private static string Normalize(string value) =>
            string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

        private static string Hash(string value)
        {
            using SHA256 sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
            var output = new StringBuilder(digest.Length * 2);
            foreach (byte item in digest)
                output.Append(item.ToString("x2"));
            return output.ToString();
        }
    }
}
