using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Convai.Runtime.Room;
using Newtonsoft.Json;

namespace Convai.Runtime.Identity
{
    /// <summary>
    ///     The end user one connect speaks for: the <c>end_user_id</c> and <c>end_user_metadata</c> it sends,
    ///     resolved and checked once, when the connect starts.
    /// </summary>
    /// <remarks>
    ///     Every attempt of that connect sends this value on either transport, so a retry, the fallback from a
    ///     failed join to a create, a provider replaced meanwhile, a renamed player or a caller editing the
    ///     dictionary it passed in cannot change who the service is told it is talking to. The metadata is a
    ///     deep copy: nothing the caller still holds reaches into it.
    /// </remarks>
    internal sealed class ConnectionIdentity
    {
        /// <summary>The longest end-user ID the service can store (its speaker table's column width).</summary>
        internal const int MaxEndUserIdLength = 512;

        /// <summary>The longest name the service can store as the speaker's name.</summary>
        internal const int MaxNameLength = 255;

        private const string NameKey = RoomSessionConnectOptions.EndUserNameMetadataKey;

        // A string that looks like a date stays the string the caller wrote.
        private static readonly JsonSerializerSettings CopySettings = new() { DateParseHandling = DateParseHandling.None };

        private ConnectionIdentity(string endUserId, IReadOnlyDictionary<string, object> metadata)
        {
            EndUserId = endUserId;
            Metadata = metadata;
        }

        /// <summary>The trimmed end-user ID, or <c>null</c> to send none.</summary>
        internal string EndUserId { get; }

        /// <summary>A read-only copy of the metadata to send, or <c>null</c> to send none.</summary>
        internal IReadOnlyDictionary<string, object> Metadata { get; }

        /// <summary>
        ///     Resolves the identity a connect sends and checks it against what the service can store.
        /// </summary>
        /// <param name="endUserId">The end-user ID. Blank sends none.</param>
        /// <param name="metadata">The end-user metadata. It is copied, never kept.</param>
        /// <param name="endUserName">
        ///     The connect's typed name (<see cref="RoomSessionConnectOptions.EndUserName" />). When set it
        ///     replaces a <c>name</c> in the metadata.
        /// </param>
        /// <param name="playerName">
        ///     The local player's display name. It is sent as the <c>name</c> only when neither of the above
        ///     names one.
        /// </param>
        /// <param name="identity">The snapshot, when the input is valid.</param>
        /// <param name="error">Why the input was refused. It never repeats the values themselves.</param>
        internal static bool TryCreate(
            string endUserId,
            IReadOnlyDictionary<string, object> metadata,
            string endUserName,
            string playerName,
            out ConnectionIdentity identity,
            out string error)
        {
            identity = null;
            string id = Trim(endUserId);
            if (id != null && id.Length > MaxEndUserIdLength)
            {
                error = $"The end-user ID is {id.Length} characters long; the service accepts at most {MaxEndUserIdLength}.";
                return false;
            }

            var copy = new Dictionary<string, object>();
            if (metadata != null)
            {
                foreach (KeyValuePair<string, object> entry in metadata)
                {
                    string key = Trim(entry.Key);
                    if (key == null) continue;

                    if (copy.ContainsKey(key))
                    {
                        error = $"The end-user metadata has two entries named '{key}' once spaces are trimmed.";
                        return false;
                    }

                    if (!TryCopy(entry.Value, out object value))
                    {
                        error = $"The end-user metadata entry '{key}' cannot be sent as JSON.";
                        return false;
                    }

                    copy[key] = value;
                }
            }

            string typedName = Trim(endUserName);
            copy.TryGetValue(NameKey, out object metadataName);
            if (typedName == null && metadataName != null && metadataName is not string)
            {
                error = $"The end-user metadata '{NameKey}' must be text.";
                return false;
            }

            string name = typedName ?? Trim(metadataName as string) ?? Trim(playerName);
            if (name != null)
            {
                if (name.Length > MaxNameLength)
                {
                    error = $"The end-user name is {name.Length} characters long; the service accepts at most {MaxNameLength}.";
                    return false;
                }

                copy[NameKey] = name;
            }

            identity = new ConnectionIdentity(
                id,
                copy.Count == 0 ? null : new ReadOnlyDictionary<string, object>(copy));
            error = null;
            return true;
        }

        /// <summary>
        ///     <see cref="TryCreate" /> for a caller that treats refused input as a programming error.
        /// </summary>
        /// <exception cref="ArgumentException">The input is not an identity the service accepts.</exception>
        internal static ConnectionIdentity Create(
            string endUserId,
            IReadOnlyDictionary<string, object> metadata = null,
            string endUserName = null,
            string playerName = null) =>
            TryCreate(endUserId, metadata, endUserName, playerName, out ConnectionIdentity identity, out string error)
                ? identity
                : throw new ArgumentException(error);

        private static bool TryCopy(object value, out object copy)
        {
            try
            {
                copy = value == null
                    ? null
                    : JsonConvert.DeserializeObject(JsonConvert.SerializeObject(value), CopySettings);
                return true;
            }
            catch (JsonException)
            {
                copy = null;
                return false;
            }
        }

        private static string Trim(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
