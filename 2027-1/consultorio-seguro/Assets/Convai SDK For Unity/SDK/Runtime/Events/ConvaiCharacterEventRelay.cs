using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using UnityEngine;
using UnityEngine.Events;

namespace Convai.Runtime.Events
{
    /// <summary>
    ///     Inspector-friendly relay for local <see cref="ConvaiCharacter" /> callbacks.
    /// </summary>
    /// <remarks>
    ///     Use this when designers want to react to one character's local speech, turn, or readiness callbacks.
    ///     For room-level orchestration and typed domain events, prefer <c>ConvaiManager.Events</c>.
    /// </remarks>
    [AddComponentMenu("Convai/Events/Character Events")]
    [DisallowMultipleComponent]
    public sealed class ConvaiCharacterEventRelay : MonoBehaviour
    {
        [Tooltip(
            "Optional explicit character reference. If omitted, this component can use a ConvaiCharacter on the same GameObject.")]
        [SerializeField]
        private ConvaiCharacter _character;

        [Tooltip("If enabled, this component looks for a ConvaiCharacter on the same GameObject.")] [SerializeField]
        private bool _autoResolveCharacter = true;

        [SerializeField] private UnityEvent<CharacterSpokenLineRelayData> _onSpokenLine = new();

        [SerializeField] private UnityEvent _onSpeechStarted = new();

        [SerializeField] private UnityEvent _onSpeechStopped = new();

        [SerializeField] private UnityEvent<CharacterTurnCompletedRelayData> _onTurnCompleted = new();

        [SerializeField] private UnityEvent _onCharacterReady = new();

        private ConvaiCharacter _boundCharacter;
        private bool _loggedTargetWarning;
        private bool _subscribed;

        public ConvaiCharacter Character => _character;
        public bool AutoResolveCharacter => _autoResolveCharacter;
        public UnityEvent<CharacterSpokenLineRelayData> OnSpokenLine => _onSpokenLine;
        public UnityEvent OnSpeechStarted => _onSpeechStarted;
        public UnityEvent OnSpeechStopped => _onSpeechStopped;
        public UnityEvent<CharacterTurnCompletedRelayData> OnTurnCompleted => _onTurnCompleted;
        public UnityEvent OnCharacterReady => _onCharacterReady;

        private void OnEnable()
        {
            _loggedTargetWarning = false;
            TrySubscribe(true);
        }

        private void OnDisable() => Unsubscribe();

        internal void BindForTesting(ConvaiCharacter character)
        {
            Unsubscribe();
            _character = character;
            TrySubscribe(true);
        }

        internal string GetConfigurationWarning()
        {
            if (_character == null && _autoResolveCharacter && GetComponent<ConvaiCharacter>() == null)
                return "No Convai Character found on this GameObject. Assign one or disable Auto Resolve Character.";

            if (_character == null && !_autoResolveCharacter)
                return "Assign a Convai Character or enable Auto Resolve Character.";

            return string.Empty;
        }

        private void TrySubscribe(bool logFailures)
        {
            if (_subscribed) return;

            ConvaiCharacter character = _character != null ? _character :
                _autoResolveCharacter ? GetComponent<ConvaiCharacter>() : null;
            if (character == null)
            {
                if (logFailures) LogConfigurationWarning();
                return;
            }

            character.OnSpokenLine += HandleSpokenLine;
            character.OnSpeechStarted += HandleSpeechStarted;
            character.OnSpeechStopped += HandleSpeechStopped;
            character.OnTurnCompleted += HandleTurnCompleted;
            character.OnCharacterReady += HandleCharacterReady;

            _boundCharacter = character;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed || _boundCharacter == null) return;

            _boundCharacter.OnSpokenLine -= HandleSpokenLine;
            _boundCharacter.OnSpeechStarted -= HandleSpeechStarted;
            _boundCharacter.OnSpeechStopped -= HandleSpeechStopped;
            _boundCharacter.OnTurnCompleted -= HandleTurnCompleted;
            _boundCharacter.OnCharacterReady -= HandleCharacterReady;

            _boundCharacter = null;
            _subscribed = false;
        }

        private void HandleSpokenLine(string line) =>
            _onSpokenLine?.Invoke(new CharacterSpokenLineRelayData(GetCharacterId(), line));

        private void HandleSpeechStarted() => _onSpeechStarted?.Invoke();

        private void HandleSpeechStopped() => _onSpeechStopped?.Invoke();

        private void HandleTurnCompleted(bool wasInterrupted) =>
            _onTurnCompleted?.Invoke(new CharacterTurnCompletedRelayData(
                GetCharacterId(),
                GetCharacterName(),
                wasInterrupted));

        private void HandleCharacterReady() => _onCharacterReady?.Invoke();

        private string GetCharacterId() => _boundCharacter != null ? _boundCharacter.CharacterId : string.Empty;

        private string GetCharacterName()
        {
            if (_boundCharacter == null) return string.Empty;
            return string.IsNullOrWhiteSpace(_boundCharacter.CharacterName)
                ? _boundCharacter.gameObject.name
                : _boundCharacter.CharacterName;
        }

        private void LogConfigurationWarning()
        {
            if (_loggedTargetWarning) return;

            string warning = GetConfigurationWarning();
            if (string.IsNullOrWhiteSpace(warning)) return;

            ConvaiLogger.Warning(warning, LogCategory.Events, this);
            _loggedTargetWarning = true;
        }
    }
}
