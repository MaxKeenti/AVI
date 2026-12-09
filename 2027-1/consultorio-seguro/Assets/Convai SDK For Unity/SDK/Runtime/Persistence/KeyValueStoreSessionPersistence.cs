using System;
using System.Collections.Generic;
using Convai.Domain.Abstractions;

namespace Convai.Runtime.Persistence
{
    /// <summary>
    ///     Platform-agnostic implementation of <see cref="ISessionPersistence" />.
    ///     Stores session identifiers using an <see cref="IKeyValueStore" /> with an in-memory cache for performance.
    /// </summary>
    public sealed class KeyValueStoreSessionPersistence : ISessionPersistence
    {
        private const string DefaultKeyPrefix = "convai.session.";
        private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
        private readonly string _keyPrefix;
        private readonly IKeyValueStore _store;
        private readonly object _syncRoot = new();

        /// <summary>
        ///     Creates a new instance of <see cref="KeyValueStoreSessionPersistence" />.
        /// </summary>
        /// <param name="store">The key-value store to use for persistence.</param>
        /// <param name="keyPrefix">Optional prefix for storage keys. Defaults to "convai.session."</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="store" /> is null.</exception>
        public KeyValueStoreSessionPersistence(IKeyValueStore store, string keyPrefix = DefaultKeyPrefix)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _keyPrefix = keyPrefix ?? throw new ArgumentNullException(nameof(keyPrefix));
        }

        /// <inheritdoc />
        public string LoadSession(string characterId)
        {
            ValidateCharacterId(characterId);

            lock (_syncRoot)
            {
                if (_cache.TryGetValue(characterId, out string cachedSessionId))
                    return cachedSessionId;
            }

            string key = BuildKey(characterId);
            if (_store.HasKey(key))
            {
                string sessionId = _store.GetString(key);
                if (!string.IsNullOrEmpty(sessionId))
                {
                    lock (_syncRoot) _cache[characterId] = sessionId;
                    return sessionId;
                }
            }

            return null;
        }

        /// <inheritdoc />
        public void SaveSession(string characterId, string sessionId)
        {
            ValidateCharacterId(characterId);

            lock (_syncRoot)
            {
                if (string.IsNullOrEmpty(sessionId))
                    _cache.Remove(characterId);
                else
                    _cache[characterId] = sessionId;
            }

            string key = BuildKey(characterId);
            if (string.IsNullOrEmpty(sessionId))
                _store.DeleteKey(key);
            else
                _store.SetString(key, sessionId);

            _store.Save();
        }

        /// <inheritdoc />
        public void ClearSession(string characterId)
        {
            ValidateCharacterId(characterId);

            lock (_syncRoot) _cache.Remove(characterId);

            _store.DeleteKey(BuildKey(characterId));
            _store.Save();
        }

        private string BuildKey(string characterId) => $"{_keyPrefix}{characterId}";

        private static void ValidateCharacterId(string characterId)
        {
            if (characterId == null) throw new ArgumentNullException(nameof(characterId));

            if (characterId.Length == 0)
                throw new ArgumentException("Character ID cannot be empty.", nameof(characterId));
        }
    }
}
