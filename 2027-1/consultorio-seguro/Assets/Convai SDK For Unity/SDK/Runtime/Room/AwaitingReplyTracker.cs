using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Knows when a player has finished a turn and the character they are talking to owes them a
    ///     reply that has not started yet: the "thinking" moment an interface wants to show.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>The answer is a reply, not a guess from speech.</b> Every character reply has a
    ///         <c>TurnId</c> from <see cref="CharacterResponseState" /> whose number grows with each reply
    ///         in the process, and exactly one completion, including a reply the SDK closes itself and a
    ///         reply that calls tools over several rounds. When a player's question opens, the latest turn
    ///         number is taken; the first reply of the target character numbered after it is the answer,
    ///         and once bound only that reply counts. This is how push-to-talk finds the answer to a
    ///         release.
    ///     </para>
    ///     <para>
    ///         <b>When the wait starts.</b> A turn opens when the player starts speaking, recognition
    ///         reports partial text, or the talk button is pressed. The wait starts once the turn has a
    ///         non-empty final and the player has finished: not while they are still speaking (hands-free
    ///         reports a final for each segment, so a pause mid-sentence has one), and not while the talk
    ///         button is held. A typed message starts it when it is sent. If the answer has already started
    ///         by then, it does not start at all. Where the service sends no speech start or stop, only
    ///         recognition marks the turn, so a final at a pause starts the wait until partial text shows the
    ///         player going on.
    ///     </para>
    ///     <para>
    ///         <b>When it ends.</b> The answer's first speech, or its completion, which also covers a reply
    ///         with speech turned off and one the SDK closed; a no-reply notice from the target or a flagged
    ///         input; a session error that <see cref="EndsReplyWait" /> accepts, a usage limit among them; the
    ///         session leaving Connected; or <see cref="TimeoutSeconds" /> without any sign of the answer. The
    ///         answer's tool calls are such a sign: while one runs the deadline is held, and it restarts when
    ///         the last returns.
    ///     </para>
    ///     <para>
    ///         <b>The target.</b> Replies, no-reply notices, flagged inputs, errors, usage limits and tool
    ///         calls count only from the character the player is talking to, as the push-to-talk controller
    ///         filters them, so in a multi-character room another character's reply neither answers the
    ///         question nor ends the wait. A flag, error or limit that names no character, such as a
    ///         connection error, still ends it. With no target known, any character's reply is taken as the
    ///         answer.
    ///     </para>
    ///     <para>
    ///         A turn that opens while a question is still unanswered keeps that question's turn number, so
    ///         its reply still counts: the player adding to an unanswered question does not restart it. The
    ///         wait is off while they talk, and a reply that completes unspoken meanwhile was cut off by them
    ///         going on, so it is not the answer: the reply to the whole turn is.
    ///         Main thread only; events are subscribed on the main-thread delivery policy.
    ///     </para>
    /// </remarks>
    internal sealed class AwaitingReplyTracker
    {
        /// <summary>How long without any sign of the answer the wait is given up on.</summary>
        internal const double TimeoutSeconds = 30d;

        private readonly Func<double> _clock;
        private readonly Func<string> _targetCharacterId;
        private readonly Func<long> _latestTurnNumber;
        private readonly HashSet<string> _answerToolCalls = new(StringComparer.Ordinal);

        private IEventHub _eventHub;
        private SubscriptionToken _playerSpeakingToken;
        private SubscriptionToken _playerTranscriptToken;
        private SubscriptionToken _finalTranscriptToken;
        private SubscriptionToken _localActivityToken;
        private SubscriptionToken _characterSpeechToken;
        private SubscriptionToken _characterTurnToken;
        private SubscriptionToken _toolCallToken;
        private SubscriptionToken _noResponseToken;
        private SubscriptionToken _moderationToken;
        private SubscriptionToken _sessionErrorToken;

        // The question: open from its first turn until its answer starts or it is given up on, with the
        // turn number taken when it opened and the reply bound as its answer.
        private bool _questionOpen;
        private long _questionTurnNumber;
        private string _answerTurnId;

        // The player's current turn: open until its final and the player's finishing start the wait.
        private bool _turnOpen;
        private bool _turnHasFinal;
        private bool _playerSpeaking;
        private bool _pushToTalkHeld;

        private double _lastSignOfAnswer;

        /// <param name="clock">Seconds on a monotonic clock that ignores time scale.</param>
        /// <param name="targetCharacterId">
        ///     The character the player is talking to now, or null or empty when none is known.
        /// </param>
        /// <param name="latestTurnNumber">
        ///     The number of the latest reply turn handed out, <see cref="CharacterResponseState.LatestTurnNumber" />
        ///     in the room.
        /// </param>
        internal AwaitingReplyTracker(
            Func<double> clock,
            Func<string> targetCharacterId,
            Func<long> latestTurnNumber)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _targetCharacterId = targetCharacterId ?? throw new ArgumentNullException(nameof(targetCharacterId));
            _latestTurnNumber = latestTurnNumber ?? throw new ArgumentNullException(nameof(latestTurnNumber));
        }

        /// <summary>Each change is published on the attached hub as <see cref="AwaitingReplyChanged" />.</summary>
        internal bool IsAwaiting { get; private set; }

        /// <summary>
        ///     Whether a <see cref="SessionError" /> means no answer is coming, for this wait and for push-to-talk's
        ///     wait for the answer to end: a server-reported error the SDK will not recover from, or a usage limit
        ///     even if the server ever marks it recoverable. After a recoverable server error the server still
        ///     finishes the turn it has, and a microphone, lip-sync or connection error does not stop the reply; a
        ///     lost connection ends the wait when the session leaves Connected.
        /// </summary>
        internal static bool EndsReplyWait(SessionError error) =>
            error.IsServerError &&
            (!error.IsRecoverable || error.ErrorCode == SessionErrorCodes.ServerUsageLimitReached);

        internal void Attach(IEventHub eventHub)
        {
            if (ReferenceEquals(eventHub, _eventHub)) return;

            Detach();
            if (eventHub == null) return;

            _eventHub = eventHub;
            _playerSpeakingToken = eventHub.Subscribe<PlayerSpeakingStateChanged>(OnPlayerSpeaking);
            _playerTranscriptToken = eventHub.Subscribe<PlayerTranscriptReceived>(OnPlayerTranscript);
            _finalTranscriptToken = eventHub.Subscribe<FinalUserTranscriptionReceived>(OnFinalTranscript);
            _localActivityToken = eventHub.Subscribe<LocalPlayerActivityChanged>(OnLocalActivity);
            _characterSpeechToken = eventHub.Subscribe<CharacterSpeechStateChanged>(OnCharacterSpeech);
            _characterTurnToken = eventHub.Subscribe<CharacterTurnCompleted>(OnCharacterTurnCompleted);
            _toolCallToken = eventHub.Subscribe<CharacterToolCallChanged>(OnToolCall);
            _noResponseToken = eventHub.Subscribe<LlmNoResponseReceived>(OnNoResponse);
            _moderationToken = eventHub.Subscribe<ModerationResponseReceived>(OnModeration);
            _sessionErrorToken = eventHub.Subscribe<SessionError>(OnSessionError);
        }

        internal void Detach()
        {
            // Before unsubscribing, so the hub hears the wait end.
            Reset();

            if (_eventHub != null)
            {
                _eventHub.Unsubscribe(_playerSpeakingToken);
                _eventHub.Unsubscribe(_playerTranscriptToken);
                _eventHub.Unsubscribe(_finalTranscriptToken);
                _eventHub.Unsubscribe(_localActivityToken);
                _eventHub.Unsubscribe(_characterSpeechToken);
                _eventHub.Unsubscribe(_characterTurnToken);
                _eventHub.Unsubscribe(_toolCallToken);
                _eventHub.Unsubscribe(_noResponseToken);
                _eventHub.Unsubscribe(_moderationToken);
                _eventHub.Unsubscribe(_sessionErrorToken);
                _eventHub = null;
            }
        }

        /// <summary>
        ///     A typed message was sent: a whole player turn at once, so the wait starts now rather than
        ///     when the service echoes the text back.
        /// </summary>
        internal void BeginTypedTurn()
        {
            OpenTurn();
            _turnOpen = false;
            Begin();
        }

        /// <summary>
        ///     Ends the wait and forgets the question, for a session that left Connected or a room being
        ///     torn down. Nothing said in the old session is owed a reply in the next.
        /// </summary>
        internal void Reset()
        {
            _turnOpen = false;
            _turnHasFinal = false;
            _playerSpeaking = false;
            _pushToTalkHeld = false;
            CloseQuestion();
        }

        /// <summary>
        ///     Gives up on an answer that has shown no sign for <see cref="TimeoutSeconds" />. Held while one
        ///     of the answer's tool calls runs.
        /// </summary>
        internal void Tick()
        {
            if (IsAwaiting && _answerToolCalls.Count == 0 && _clock() - _lastSignOfAnswer >= TimeoutSeconds)
                GiveUp();
        }

        private void OnPlayerSpeaking(PlayerSpeakingStateChanged e)
        {
            // Inferred starts still open a turn, but only a real VAD start requires a VAD stop.
            if (!e.IsInferred) _playerSpeaking = e.IsSpeaking;
            if (e.IsSpeaking) OpenTurn();
            else TryBegin();
        }

        private void OnPlayerTranscript(PlayerTranscriptReceived e)
        {
            if (e.Phase is TranscriptionPhase.Listening or TranscriptionPhase.Interim)
            {
                // Recognition under way is a turn under way, even where the service sent no start.
                OpenTurn();
                return;
            }

            // The server's post-processed final arrives as FinalUserTranscriptionReceived, not here.
            if (e.Phase == TranscriptionPhase.AsrFinal)
                OnFinal(e.Text);
        }

        private void OnFinalTranscript(FinalUserTranscriptionReceived e) => OnFinal(e.Text);

        private void OnLocalActivity(LocalPlayerActivityChanged e)
        {
            if (e.Source != LocalPlayerActivitySource.PushToTalk) return;

            _pushToTalkHeld = e.IsActive;
            if (e.IsActive) OpenTurn();
            else TryBegin();
        }

        private void OnCharacterSpeech(CharacterSpeechStateChanged e)
        {
            if (e.IsSpeaking && IsTarget(e.CharacterId) && IsAnswer(e.TurnId))
                CloseQuestion();
        }

        private void OnCharacterTurnCompleted(CharacterTurnCompleted e)
        {
            if (!IsTarget(e.CharacterId) || !IsAnswer(e.TurnId)) return;

            // A reply that spoke already closed the question, so this one ended unspoken. With the player
            // talking again it was cut off by them going on, and the service answers the whole turn instead.
            if (_turnOpen)
            {
                _answerTurnId = null;
                _answerToolCalls.Clear();
                return;
            }

            // The answer's one and only completion: a reply with speech off, a text-only reply, one the SDK
            // closed and a tool-calling reply after its last round all end here.
            CloseQuestion();
        }

        private void OnToolCall(CharacterToolCallChanged e)
        {
            if (!IsTarget(e.CharacterId) || !IsAnswer(e.TurnId)) return;

            string id = e.ToolCallId ?? string.Empty;
            if (e.Stage == CharacterToolCallStage.InProgress && id.Length > 0)
                _answerToolCalls.Add(id);
            else if (e.Stage == CharacterToolCallStage.Stopped && id.Length > 0)
                _answerToolCalls.Remove(id);

            // The answer is working: whatever the stage, the deadline counts from here.
            _lastSignOfAnswer = _clock();
        }

        private void OnNoResponse(LlmNoResponseReceived e)
        {
            if (IsTarget(e.CharacterId)) GiveUp();
        }

        private void OnModeration(ModerationResponseReceived e)
        {
            if (e.WasFlagged && MayBeTarget(e.CharacterId)) GiveUp();
        }

        // A usage limit arrives as a SessionError too, naming the same character.
        private void OnSessionError(SessionError e)
        {
            if (EndsReplyWait(e) && MayBeTarget(e.CharacterId)) GiveUp();
        }

        private void OpenTurn()
        {
            if (_turnOpen) return;

            _turnOpen = true;
            _turnHasFinal = false;
            // Nothing is owed while the player is talking; the wait comes back when they finish.
            Set(false);
            if (_questionOpen) return;

            // A new question: its answer is the first reply opened after this point.
            _questionOpen = true;
            _questionTurnNumber = _latestTurnNumber();
            _answerTurnId = null;
            _answerToolCalls.Clear();
        }

        private void OnFinal(string text)
        {
            if (!_turnOpen || string.IsNullOrWhiteSpace(text)) return;

            _turnHasFinal = true;
            TryBegin();
        }

        private void TryBegin()
        {
            // Hands-free reports a final for each speech segment, and a held button is still talking.
            if (!_turnOpen || !_turnHasFinal || _playerSpeaking || _pushToTalkHeld) return;

            _turnOpen = false;
            Begin();
        }

        private void Begin()
        {
            // An answer that already started, or a question given up on, has nothing left to wait for.
            if (!_questionOpen) return;

            _lastSignOfAnswer = _clock();
            Set(true);
        }

        // The answer is the first reply opened after the question; once bound, only that reply counts.
        private bool IsAnswer(string turnId)
        {
            if (!_questionOpen || string.IsNullOrEmpty(turnId)) return false;
            if (_answerTurnId != null) return string.Equals(_answerTurnId, turnId, StringComparison.Ordinal);
            if (!CharacterResponseState.IsTurnAfter(turnId, _questionTurnNumber)) return false;

            _answerTurnId = turnId;
            return true;
        }

        private bool IsTarget(string characterId)
        {
            string target = _targetCharacterId();
            return string.IsNullOrWhiteSpace(target) ||
                   string.Equals(target, characterId, StringComparison.OrdinalIgnoreCase);
        }

        // A notice that names no character, such as a connection error or one from a sender the room could not
        // place, may concern the target.
        private bool MayBeTarget(string characterId) => string.IsNullOrEmpty(characterId) || IsTarget(characterId);

        private void GiveUp()
        {
            _turnOpen = false;
            _turnHasFinal = false;
            CloseQuestion();
        }

        private void CloseQuestion()
        {
            _questionOpen = false;
            _answerTurnId = null;
            _answerToolCalls.Clear();
            Set(false);
        }

        private void Set(bool awaiting)
        {
            if (awaiting == IsAwaiting) return;

            IsAwaiting = awaiting;
            string target = _targetCharacterId();
            _eventHub?.Publish(new AwaitingReplyChanged(string.IsNullOrWhiteSpace(target) ? null : target, awaiting));
        }
    }
}
