using System;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Models;
using Convai.Runtime.Core;
using UnityEngine;

namespace Convai.Runtime.Events
{
    [Serializable]
    public sealed class SessionStateChangedRelayData
    {
        [SerializeField] private SessionState _oldState;
        [SerializeField] private SessionState _newState;
        [SerializeField] private string _sessionId;
        [SerializeField] private string _errorCode;

        public SessionStateChangedRelayData(SessionStateChanged e)
        {
            _oldState = e.OldState;
            _newState = e.NewState;
            _sessionId = e.SessionId ?? string.Empty;
            _errorCode = e.ErrorCode ?? string.Empty;
        }

        public SessionState OldState => _oldState;
        public SessionState NewState => _newState;
        public string SessionId => _sessionId;
        public string ErrorCode => _errorCode;
        public bool IsError => _newState == SessionState.Error;
        public bool IsReconnecting => _oldState == SessionState.Connected && _newState == SessionState.Reconnecting;

        public bool IsConnectionEstablished =>
            _oldState == SessionState.Connecting && _newState == SessionState.Connected;

        public bool IsReconnectionSuccessful =>
            _oldState == SessionState.Reconnecting && _newState == SessionState.Connected;

        public bool IsDisconnected => _newState == SessionState.Disconnected;
    }

    [Serializable]
    public sealed class SessionErrorRelayData
    {
        [SerializeField] private string _errorCode;
        [SerializeField] private string _message;
        [SerializeField] private string _sessionId;
        [SerializeField] private bool _isRecoverable;
        [SerializeField] private SessionErrorStage _stage;
        [SerializeField] private int _httpStatusCode;

        public SessionErrorRelayData(SessionError e)
        {
            _errorCode = e.ErrorCode ?? string.Empty;
            _message = e.Message ?? string.Empty;
            _sessionId = e.SessionId ?? string.Empty;
            _isRecoverable = e.IsRecoverable;
            _stage = e.Stage;
            _httpStatusCode = e.HttpStatusCode ?? 0;
        }

        public string ErrorCode => _errorCode;
        public string Message => _message;
        public string SessionId => _sessionId;
        public bool IsRecoverable => _isRecoverable;
        public SessionErrorStage Stage => _stage;
        public int HttpStatusCode => _httpStatusCode;
        public bool HasHttpStatusCode => _httpStatusCode > 0;
    }

    [Serializable]
    public sealed class UserIdleWarningRelayData
    {
        [SerializeField] private int _remainingSeconds;
        [SerializeField] private string _message;

        public UserIdleWarningRelayData(UserIdleWarningReceived e)
        {
            _remainingSeconds = e.RemainingSeconds;
            _message = e.Message ?? string.Empty;
        }

        public int RemainingSeconds => _remainingSeconds;
        public string Message => _message;
    }

    [Serializable]
    public sealed class UserIdleTimeoutRelayData
    {
        [SerializeField] private string _warningReceivedAtUtc;
        [SerializeField] private string _deadlineUtc;

        public UserIdleTimeoutRelayData(UserIdleTimeoutElapsed e)
        {
            _warningReceivedAtUtc = e.WarningReceivedAt.ToString("O");
            _deadlineUtc = e.DeadlineUtc.ToString("O");
        }

        public string WarningReceivedAtUtc => _warningReceivedAtUtc;
        public string DeadlineUtc => _deadlineUtc;
    }

    [Serializable]
    public sealed class RuntimeBackgroundStateRelayData
    {
        [SerializeField] private bool _isBackgrounded;
        [SerializeField] private RuntimeBackgroundPolicy _requestedPolicy;
        [SerializeField] private RuntimeBackgroundPolicy _effectivePolicy;
        [SerializeField] private RuntimePauseReason _reason;

        public RuntimeBackgroundStateRelayData(RuntimeBackgroundStateChanged e)
        {
            _isBackgrounded = e.IsBackgrounded;
            _requestedPolicy = e.RequestedPolicy;
            _effectivePolicy = e.EffectivePolicy;
            _reason = e.Reason;
        }

        public bool IsBackgrounded => _isBackgrounded;
        public RuntimeBackgroundPolicy RequestedPolicy => _requestedPolicy;
        public RuntimeBackgroundPolicy EffectivePolicy => _effectivePolicy;
        public RuntimePauseReason Reason => _reason;
        public bool UsedPlatformFallback => _requestedPolicy != _effectivePolicy;
    }

    /// <summary>One line a character spoke, as relayed by <c>ConvaiCharacterEventRelay</c>.</summary>
    [Serializable]
    public sealed class CharacterSpokenLineRelayData
    {
        [SerializeField] private string _characterId;
        [SerializeField] private string _text;

        public CharacterSpokenLineRelayData(string characterId, string text)
        {
            _characterId = characterId ?? string.Empty;
            _text = text ?? string.Empty;
        }

        public string CharacterId => _characterId;
        public string Text => _text;
    }

    /// <summary>One transcript entry change, as relayed by <c>ConvaiTranscriptEventRelay</c>.</summary>
    [Serializable]
    public sealed class TranscriptEntryRelayData
    {
        [SerializeField] private string _entryId;
        [SerializeField] private string _text;
        [SerializeField] private TranscriptSpeakerType _speakerType;
        [SerializeField] private string _speakerId;
        [SerializeField] private string _speakerName;
        [SerializeField] private string _participantId;
        [SerializeField] private TranscriptOutcome _outcome;
        [SerializeField] private bool _isFinal;
        [SerializeField] private bool _isReplay;
        [SerializeField] private string _conversationLineId;
        [SerializeField] private long _order;

        public TranscriptEntryRelayData(
            string entryId,
            string text,
            TranscriptSpeakerType speakerType,
            string speakerId,
            string speakerName,
            string participantId,
            TranscriptOutcome outcome,
            bool isFinal,
            bool isReplay,
            string conversationLineId = null,
            long order = 0)
        {
            _entryId = entryId ?? string.Empty;
            _text = text ?? string.Empty;
            _speakerType = speakerType;
            _speakerId = speakerId ?? string.Empty;
            _speakerName = speakerName ?? string.Empty;
            _participantId = participantId ?? string.Empty;
            _outcome = outcome;
            _isFinal = isFinal;
            _isReplay = isReplay;
            _conversationLineId = conversationLineId ?? string.Empty;
            _order = order;
        }

        public string EntryId => _entryId;

        /// <summary>The entry's complete current text; empty for a removed entry.</summary>
        public string Text => _text;

        public TranscriptSpeakerType SpeakerType => _speakerType;

        /// <summary>The character id for a character; for a player, the server speaker id when known, else the player id.</summary>
        public string SpeakerId => _speakerId;

        public string SpeakerName => _speakerName;
        public string ParticipantId => _participantId;
        public TranscriptOutcome Outcome => _outcome;
        public bool IsFinal => _isFinal;

        /// <summary>Whether this replays existing history to a relay that just subscribed.</summary>
        public bool IsReplay => _isReplay;

        /// <summary>
        ///     The group conversation line this character reply speaks: the <c>LineId</c> that
        ///     <c>ConvaiGroupConversation.LineStarted</c> and <c>LineEnded</c> report. Empty outside a group
        ///     conversation and on player entries.
        /// </summary>
        public string ConversationLineId => _conversationLineId;

        /// <summary>The entry's room-wide position. Sort rows built from these events by it.</summary>
        public long Order => _order;
    }

    [Serializable]
    public sealed class CharacterTurnCompletedRelayData
    {
        [SerializeField] private string _characterId;
        [SerializeField] private string _characterName;
        [SerializeField] private bool _wasInterrupted;

        public CharacterTurnCompletedRelayData(string characterId, string characterName, bool wasInterrupted)
        {
            _characterId = characterId ?? string.Empty;
            _characterName = characterName ?? string.Empty;
            _wasInterrupted = wasInterrupted;
        }

        public string CharacterId => _characterId;
        public string CharacterName => _characterName;

        /// <summary>
        ///     True when the reply was cut short: the player interrupted it, or the server could not
        ///     deliver its audio.
        /// </summary>
        public bool WasInterrupted => _wasInterrupted;
    }
}
