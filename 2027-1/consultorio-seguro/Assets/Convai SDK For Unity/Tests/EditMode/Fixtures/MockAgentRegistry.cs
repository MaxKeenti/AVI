using System;
using System.Collections.Generic;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using UnityEngine;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Lightweight mock for IAgentRegistry used in edit-mode tests.
    /// </summary>
    public sealed class MockAgentRegistry : IAgentRegistry
    {
        private readonly Dictionary<IConvaiCharacterAgent, AudioSource> _audioSources = new();
        private readonly List<IConvaiCharacterAgent> _characters = new();
        private readonly Dictionary<string, string> _participantIds = new();
        private readonly Dictionary<string, IConvaiCharacterAgent> _participantToCharacter = new();
        private readonly HashSet<string> _mutedCharacters = new();

        public IReadOnlyList<IConvaiCharacterAgent> Characters => _characters;

        public event Action<IConvaiCharacterAgent> CharacterRegistered;
        public event Action<IConvaiCharacterAgent> CharacterUnregistered;

        public void RegisterCharacter(IConvaiCharacterAgent character)
        {
            if (character != null && !_characters.Contains(character))
            {
                _characters.Add(character);
                CharacterRegistered?.Invoke(character);
            }
        }

        public void Unregister(IConvaiCharacterAgent character)
        {
            if (character != null)
            {
                _characters.Remove(character);
                _audioSources.Remove(character);
                CharacterUnregistered?.Invoke(character);
            }
        }

        public bool TryGetCharacter(string characterId, out IConvaiCharacterAgent agent)
        {
            agent = _characters.Find(c => c.CharacterId == characterId);
            return agent != null;
        }

        public bool TryGetAudioSource(IConvaiCharacterAgent character, out AudioSource audioSource)
        {
            audioSource = null;
            return character != null && _audioSources.TryGetValue(character, out audioSource) && audioSource != null;
        }

        public void SetAudioSource(IConvaiCharacterAgent character, AudioSource audioSource)
        {
            if (character == null) return;
            if (audioSource != null) _audioSources[character] = audioSource;
            else _audioSources.Remove(character);
        }

        #region Transport Binding (ParticipantId Mapping)

        public void SetParticipantId(string characterId, string participantId)
        {
            if (string.IsNullOrEmpty(characterId)) return;

            _participantIds[characterId] = participantId;
            if (TryGetCharacter(characterId, out var agent))
            {
                _participantToCharacter[participantId] = agent;
            }
        }

        public bool TryGetParticipantId(string characterId, out string participantId)
        {
            return _participantIds.TryGetValue(characterId, out participantId);
        }

        public bool TryGetCharacterByParticipantId(string participantId, out IConvaiCharacterAgent agent)
        {
            return _participantToCharacter.TryGetValue(participantId, out agent);
        }

        public void ClearTransportBindings()
        {
            _participantIds.Clear();
            _participantToCharacter.Clear();
            _mutedCharacters.Clear();
        }

        #endregion

        #region Mute State

        public void SetCharacterMuted(string characterId, bool muted)
        {
            if (string.IsNullOrEmpty(characterId)) return;

            if (muted)
                _mutedCharacters.Add(characterId);
            else
                _mutedCharacters.Remove(characterId);
        }

        public bool IsCharacterMuted(string characterId)
        {
            return !string.IsNullOrEmpty(characterId) && _mutedCharacters.Contains(characterId);
        }

        #endregion

        // Test helper methods
        public bool HasCharacter(string characterId) =>
            _characters.Exists(c => c.CharacterId == characterId);

        public void Clear()
        {
            _characters.Clear();
            _audioSources.Clear();
        }
    }
}
