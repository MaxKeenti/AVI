using System;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.Core.Registry
{
    /// <summary>
    ///     Unified registry for all Convai agents.
    ///     Thread-safe implementation using Unity types directly.
    /// </summary>
    internal sealed class AgentRegistry : IAgentRegistry, IMultiCharacterSessionRegistry
    {
        private readonly Dictionary<IConvaiCharacterAgent, AudioSource> _instanceAudioSources = new();
        private readonly List<IConvaiCharacterAgent> _characters = new();
        private readonly object _lock = new();
        private readonly HashSet<string> _mutedCharacters = new(); // set of muted characterIds

        // Transport-layer bindings
        private readonly Dictionary<string, string> _participantIdMap = new(); // characterId → participantId
        private readonly Dictionary<string, string> _participantToCharacterMap = new(); // participantId → characterId
        private MultiCharacterRoomSession _multiCharacterSession;

        public MultiCharacterRoomSession CurrentMultiCharacterSession
        {
            get { lock (_lock) return _multiCharacterSession; }
        }

        public MultiCharacterRoomSession Configure(
            RoomDetails details,
            IReadOnlyList<IConvaiCharacterAgent> characters)
        {
            var session = new MultiCharacterRoomSession(details, characters);
            MultiCharacterRoomSession previous;
            lock (_lock)
            {
                previous = _multiCharacterSession;
                _multiCharacterSession = session;
            }

            previous?.Retire();
            return session;
        }

        public void ClearMultiCharacterSession()
        {
            MultiCharacterRoomSession previous;
            lock (_lock)
            {
                previous = _multiCharacterSession;
                _multiCharacterSession = null;
            }

            previous?.Retire();
        }

        /// <summary>
        ///     Atomically detaches exactly the session whose missing canonical response is being
        ///     recovered. The caller owns the ordered unavailable → retire → disconnect sequence.
        /// </summary>
        public bool TryClaimMultiCharacterSessionForRecovery(MultiCharacterRoomSession expected)
        {
            if (expected == null) return false;
            lock (_lock)
            {
                if (!ReferenceEquals(_multiCharacterSession, expected)) return false;
                _multiCharacterSession = null;
                return true;
            }
        }

        #region Events

        public event Action<IConvaiCharacterAgent> CharacterRegistered;
        public event Action<IConvaiCharacterAgent> CharacterUnregistered;

        #endregion

        #region Registration

        public void RegisterCharacter(IConvaiCharacterAgent character)
        {
            if (character == null) return;

            lock (_lock)
            {
                if (_characters.Contains(character)) return;
                _characters.Add(character);
            }

            CharacterRegistered?.Invoke(character);
        }

        public void Unregister(IConvaiCharacterAgent character)
        {
            if (character == null) return;

            bool removed;
            lock (_lock)
            {
                removed = _characters.Remove(character);
                if (removed)
                    _instanceAudioSources.Remove(character);
            }

            if (removed)
                CharacterUnregistered?.Invoke(character);
        }

        #endregion

        #region Query - Characters

        public IReadOnlyList<IConvaiCharacterAgent> Characters
        {
            get
            {
                lock (_lock) return _characters.ToArray();
            }
        }

        public bool TryGetCharacter(string characterId, out IConvaiCharacterAgent agent)
        {
            if (string.IsNullOrEmpty(characterId))
            {
                agent = null;
                return false;
            }

            lock (_lock)
            {
                foreach (IConvaiCharacterAgent character in _characters)
                {
                    if (character.CharacterId == characterId)
                    {
                        agent = character;
                        return true;
                    }
                }
            }

            agent = null;
            return false;
        }

        #endregion

        #region Audio Binding

        public void SetAudioSource(IConvaiCharacterAgent character, AudioSource source)
        {
            if (character == null) return;
            lock (_lock)
            {
                if (source != null) _instanceAudioSources[character] = source;
                else _instanceAudioSources.Remove(character);
            }
        }

        public bool TryGetAudioSource(IConvaiCharacterAgent character, out AudioSource source)
        {
            if (character == null)
            {
                source = null;
                return false;
            }
            lock (_lock) return _instanceAudioSources.TryGetValue(character, out source) && source != null;
        }

        #endregion

        #region Transport Binding

        public void SetParticipantId(string characterId, string participantId)
        {
            if (string.IsNullOrEmpty(characterId)) return;

            lock (_lock)
            {
                // Remove old mapping if exists
                if (_participantIdMap.TryGetValue(characterId, out string oldParticipantId) &&
                    !string.IsNullOrEmpty(oldParticipantId))
                    _participantToCharacterMap.Remove(oldParticipantId);

                if (!string.IsNullOrEmpty(participantId))
                {
                    _participantIdMap[characterId] = participantId;
                    _participantToCharacterMap[participantId] = characterId;
                }
                else
                    _participantIdMap.Remove(characterId);
            }
        }

        public bool TryGetParticipantId(string characterId, out string participantId)
        {
            if (string.IsNullOrEmpty(characterId))
            {
                participantId = null;
                return false;
            }

            lock (_lock) return _participantIdMap.TryGetValue(characterId, out participantId);
        }

        public bool TryGetCharacterByParticipantId(string participantId, out IConvaiCharacterAgent agent)
        {
            agent = null;
            if (string.IsNullOrEmpty(participantId)) return false;

            lock (_lock)
            {
                if (!_participantToCharacterMap.TryGetValue(participantId, out string characterId))
                    return false;

                return TryGetCharacterInternal(characterId, out agent);
            }
        }

        public void ClearTransportBindings()
        {
            lock (_lock)
            {
                _participantIdMap.Clear();
                _participantToCharacterMap.Clear();
                _mutedCharacters.Clear();
            }
        }

        // Internal helper to avoid lock recursion
        private bool TryGetCharacterInternal(string characterId, out IConvaiCharacterAgent agent)
        {
            foreach (IConvaiCharacterAgent character in _characters)
            {
                if (character.CharacterId == characterId)
                {
                    agent = character;
                    return true;
                }
            }

            agent = null;
            return false;
        }

        #endregion

        #region Mute State

        public void SetCharacterMuted(string characterId, bool muted)
        {
            if (string.IsNullOrEmpty(characterId)) return;

            lock (_lock)
            {
                if (muted)
                    _mutedCharacters.Add(characterId);
                else
                    _mutedCharacters.Remove(characterId);
            }
        }

        public bool IsCharacterMuted(string characterId)
        {
            if (string.IsNullOrEmpty(characterId)) return false;

            lock (_lock) return _mutedCharacters.Contains(characterId);
        }

        #endregion
    }
}
