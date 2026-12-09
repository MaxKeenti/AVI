using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Utilities;
using Unity.Profiling;

namespace Convai.Runtime.Transcripts
{
    internal interface IRoomTranscriptEngine : IDisposable
    {
        public TranscriptTimelineSnapshot CurrentTimeline { get; }

        public TranscriptCaptionSnapshot CurrentCaptions { get; }

        /// <summary>Entries with text removed so far to keep the history within its retention limits.</summary>
        public long EvictedEntryCount { get; }

        public event Action<TranscriptUpdateBatch> Changed;

        public event Action<TranscriptCaptionSnapshot> CaptionsChanged;

        public void UpdatePlayerDisplayName(string displayName);

        public void Clear();
    }

    /// <summary>
    ///     Canonical room-scoped transcript authority that normalizes raw transcript events into turn snapshots.
    /// </summary>
    internal sealed class RoomTranscriptEngine : IRoomTranscriptEngine
    {
        private static readonly ProfilerMarker BuildTimelineMarker = new("Convai.Transcript.BuildTimeline");
        private static readonly Func<TranscriptTurnSnapshot, string> SnapshotTurnId = snapshot => snapshot.TurnId;

        private const int MaxFingerprintEntries = 2048;

        // History bounds. The oldest closed turns leave once either retention limit is passed; one turn's text stops
        // growing at MaxEntryTextLength; past MaxOpenTurns the oldest open turn that is not a reply in progress is
        // closed. Turns open at a clear are remembered (at most MaxClearedOpenTurns) so their late text is ignored.
        internal const int DefaultMaxClosedTurns = 500;
        internal const int DefaultMaxRetainedTextLength = 1_000_000;
        internal const int MaxEntryTextLength = 32_768;
        internal const int MaxOpenTurns = 64;
        private const int MaxClearedOpenTurns = 1024;

        // The mark the server ends text with when it cut the text to fit an event.
        private const string CutTextMark = "…";
        private static readonly TranscriptSegmentSourceKind[] TranscriptSourceKinds =
            (TranscriptSegmentSourceKind[])Enum.GetValues(typeof(TranscriptSegmentSourceKind));

        private readonly SubscriptionToken _characterSpeechToken;
        private readonly SubscriptionToken _characterTranscriptToken;
        private readonly SubscriptionToken _characterSpokenLineToken;
        private readonly SubscriptionToken _typedSubmissionStatusToken;
        private readonly SubscriptionToken _sessionStateToken;
        private readonly SubscriptionToken _groupLineStartedToken;
        private readonly SubscriptionToken _groupLineEndedToken;
        private readonly SubscriptionToken _groupPressToken;
        private readonly SubscriptionToken _groupPressUtteranceToken;
        private readonly int _maxClosedTurns;
        private readonly int _maxRetainedTextLength;
        private readonly List<TurnState> _locallyClosedTurns = new();
        private readonly List<string> _locallyRemovedTurnIds = new();
        private static readonly Predicate<TurnState> IsRemovedTurn = turn => turn.IsRemoved;
        private readonly HashSet<string> _clearedOpenTurnIds = new(StringComparer.Ordinal);
        private readonly Queue<string> _clearedOpenTurnOrder = new();
        private long _retainedTextLength;
        private long _evictedEntryCount;
        private readonly SubscriptionToken _characterTurnCompletedToken;
        private readonly IEventHub _eventHub;
        private readonly SubscriptionToken _finalUserTranscriptionToken;
        private readonly object _gate = new();
        private readonly ILogger _logger;
        private readonly Dictionary<string, TurnState> _openCharacterTurnsByActor = new();
        private readonly Dictionary<string, TurnState> _openPlayerTurnsByActor = new();
        private readonly Dictionary<string, string> _lastUpdateFingerprintByMessageId = new();
        private readonly Queue<string> _updateFingerprintOrder = new();
        private readonly Dictionary<string, CaptionState> _captionsByActor = new();

        // Character actors whose voice reports word timings.
        private readonly HashSet<string> _actorsReportingWords = new(StringComparer.Ordinal);
        private readonly SubscriptionToken _playerSpeakingToken;
        private readonly SubscriptionToken _playerTranscriptToken;
        private readonly Dictionary<string, TurnState> _turnsById = new();

        // Incrementally maintained views over _turnsById. Room order is append-only because
        // RoomSequence only ever increases, so an interim update touches the open turns alone.
        private readonly List<TurnState> _turnsInRoomOrder = new();
        private readonly List<TurnState> _activeTurnStates = new();
        private readonly List<TurnState> _changedTurnScratch = new();
        private TranscriptTurnSnapshot[] _committedSnapshots = Array.Empty<TranscriptTurnSnapshot>();
        private TranscriptTurnSnapshot[] _activeSnapshots = Array.Empty<TranscriptTurnSnapshot>();
        private Dictionary<string, TranscriptTurnSnapshot> _committedById = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, TranscriptTurnSnapshot> _turnIndex;
        private bool _committedIndexDirty;
        private bool _activeIndexDirty;
        private TranscriptTimelineSnapshot _currentTimeline = TranscriptTimelineSnapshot.Empty;
        private TranscriptCaptionSnapshot _currentCaptions = TranscriptCaptionSnapshot.Empty;
        private bool _disposed;
        private bool _isLocalPlayerSpeaking;
        private long _nextRoomSequence = 1;
        private long _nextSyntheticId = 1;
        private long _timelineCursor;
        private long _captionCursor;

        // Character text that arrived for a reply already closed, and the last reply such text was logged for.
        private long _droppedLateTextCount;
        private string _lastDroppedLateTextTurnId;

        private readonly Func<DateTime> _utcNow;

        // The group conversation line whose character has not opened its reply yet, with the speaker its membership
        // resolved to. Only one member holds the floor, so at most one line waits. The group session has already
        // dropped relayed, late and out-of-date line events. A press's utterance can complete only a turn opened at
        // or after the first turn sequence of that press.
        private readonly Func<string, (string CharacterId, string ParticipantId)> _resolveMembership;
        private (string LineId, string CharacterId, string ParticipantId)? _pendingConversationLine;
        private long _currentGroupPressFirstTurnSequence;

        /// <param name="resolveMembership">
        ///     Resolves a group conversation membership id to the character id and transport participant its replies
        ///     arrive with; <c>default</c> when unknown. Without it, replies carry no conversation line id.
        /// </param>
        public RoomTranscriptEngine(
            IEventHub eventHub,
            ILogger logger = null,
            Func<string, (string CharacterId, string ParticipantId)> resolveMembership = null)
            : this(eventHub, logger, () => DateTime.UtcNow, resolveMembership: resolveMembership)
        {
        }

        internal RoomTranscriptEngine(
            IEventHub eventHub,
            ILogger logger,
            Func<DateTime> utcNow,
            int maxClosedTurns = DefaultMaxClosedTurns,
            int maxRetainedTextLength = DefaultMaxRetainedTextLength,
            Func<string, (string CharacterId, string ParticipantId)> resolveMembership = null)
        {
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
            _resolveMembership = resolveMembership;
            _maxClosedTurns = maxClosedTurns;
            _maxRetainedTextLength = maxRetainedTextLength;
            _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
            _logger = logger.WithSource(nameof(RoomTranscriptEngine), LogCategory.Transcript);

            _playerTranscriptToken = _eventHub.Subscribe<PlayerTranscriptReceived>(HandlePlayerTranscriptReceived);
            _characterTranscriptToken =
                _eventHub.Subscribe<CharacterTranscriptReceived>(HandleCharacterTranscriptReceived);
            _finalUserTranscriptionToken =
                _eventHub.Subscribe<FinalUserTranscriptionReceived>(HandleFinalUserTranscriptionReceived);
            _playerSpeakingToken = _eventHub.Subscribe<PlayerSpeakingStateChanged>(HandlePlayerSpeakingStateChanged);
            _characterSpeechToken =
                _eventHub.Subscribe<CharacterSpeechStateChanged>(HandleCharacterSpeechStateChanged);
            _characterTurnCompletedToken =
                _eventHub.Subscribe<CharacterTurnCompleted>(HandleCharacterTurnCompleted);
            _characterSpokenLineToken =
                _eventHub.Subscribe<CharacterSpokenLine>(HandleCharacterSpokenLine);
            _typedSubmissionStatusToken =
                _eventHub.Subscribe<TypedSubmissionStatusChanged>(HandleTypedSubmissionStatusChanged);
            _sessionStateToken = _eventHub.Subscribe<SessionStateChanged>(HandleSessionStateChanged);
            _groupLineStartedToken = _eventHub.Subscribe<GroupLineStarted>(e =>
                HandleGroupEvent(() => OnEvent(e), nameof(GroupLineStarted)));
            _groupLineEndedToken = _eventHub.Subscribe<GroupLineEnded>(e =>
                HandleGroupEvent(() => OnEvent(e), nameof(GroupLineEnded)));
            _groupPressUtteranceToken = _eventHub.Subscribe<GroupPressUtterance>(e =>
                HandleGroupEvent(() => OnEvent(e), nameof(GroupPressUtterance)));
            _groupPressToken = _eventHub.Subscribe<GroupConversationPressStarted>(_ =>
            {
                if (_disposed) return;
                lock (_gate) _currentGroupPressFirstTurnSequence = _nextRoomSequence;
            });
        }

        private void OnEvent(CharacterSpeechStateChanged e)
        {
            if (_disposed || !e.IsSpeaking) return;

            TranscriptUpdateBatch batch = null;
            TranscriptCaptionSnapshot captions = null;

            lock (_gate)
            {
                if (!string.IsNullOrEmpty(e.TurnId) && _turnsById.TryGetValue(e.TurnId, out TurnState reply))
                    reply.Spoke = true;

                if (!_isLocalPlayerSpeaking)
                {
                    // A player turn still waiting for its final stays open: another character can start speaking
                    // between the player's pause and their final transcript, and closing the turn then puts the
                    // final in a second turn.
                    CompleteOpenPlayerTurnsLocked(e.Timestamp, out List<TurnState> completedTurns,
                        finalTextOnly: true);
                    batch = BuildBatchLocked(completedTurns);
                    captions = FinalizeCaptionsLocked(
                        TranscriptSpeakerType.Player,
                        null,
                        TranscriptCaptionState.Completed,
                        e.Timestamp);
                }
            }

            PublishBatch(batch);
            PublishCaptions(captions);
        }

        private void OnEvent(CharacterTranscriptReceived e)
        {
            if (_disposed) return;

            // A reply's text comes from bot-llm-text alone; bot-output only says how far the voice got.
            bool spokenOutput = e.SourceKind == TranscriptSegmentSourceKind.BotOutput;
            if (!spokenOutput && e.SourceKind != TranscriptSegmentSourceKind.BotLlmPreview) return;

            // A whitespace-only delta ("\n\n") is part of the reply; only an empty one carries nothing.
            if (spokenOutput ? string.IsNullOrWhiteSpace(e.Text) : string.IsNullOrEmpty(e.Text)) return;

            TranscriptUpdateBatch batch;

            lock (_gate)
            {
                TranscriptParticipantRef actor = BuildCharacterActor(e);
                string actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
                string preferredTurnId = ResolveCharacterTurnId(e);

                // The rest of a reply that was open when the history was cleared.
                if (IsClearedLocked(preferredTurnId)) return;

                // Ignore stale output delivered after a turn was committed or interrupted. It can also be the text
                // of the character's next reply when that reply's start was lost, so it is counted and logged once
                // per reply.
                if (!string.IsNullOrWhiteSpace(preferredTurnId) &&
                    _turnsById.TryGetValue(preferredTurnId, out TurnState completedTurn) &&
                    completedTurn.Actor.Kind == TranscriptParticipantKind.Character &&
                    completedTurn.IsCompleted)
                {
                    _droppedLateTextCount++;
                    if (string.Equals(_lastDroppedLateTextTurnId, preferredTurnId, StringComparison.Ordinal)) return;

                    _lastDroppedLateTextTurnId = preferredTurnId;
                    if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.Transcript) == true)
                        _logger.Debug(
                            $"Dropped character text that arrived after its reply closed: turnId={preferredTurnId}, participantId={e.ParticipantId}, source={e.SourceKind}.",
                            LogCategory.Transcript);
                    return;
                }

                // bot-output's word updates, one per spoken word, only move the reply's spoken extent: they never
                // change its text and do not republish the turn.
                if (spokenOutput)
                {
                    if (!string.IsNullOrWhiteSpace(preferredTurnId) &&
                        _turnsById.TryGetValue(preferredTurnId, out TurnState spokenTurn) &&
                        spokenTurn.Actor.Kind == TranscriptParticipantKind.Character)
                        RecordSpokenOutputLocked(spokenTurn, e);
                    return;
                }

                TurnState turn = null;
                List<TurnState> completedPlayerTurns = null;
                List<TurnState> completedCharacterTurns = null;
                bool hasIdentityMatch = !string.IsNullOrWhiteSpace(preferredTurnId) &&
                                        _turnsById.TryGetValue(preferredTurnId, out turn) &&
                                        !turn.IsCompleted;

                // Only a new reply ends the player's open turn. Text continuing an open reply can stream
                // while the player speaks over it, and committing their turn then would split it in two.
                if (!hasIdentityMatch && !string.IsNullOrWhiteSpace(preferredTurnId))
                {
                    CompleteOpenPlayerTurnsLocked(e.Timestamp, out completedPlayerTurns);
                    if (_openCharacterTurnsByActor.TryGetValue(actorKey, out TurnState openActorTurn) &&
                        !openActorTurn.IsCompleted)
                    {
                        openActorTurn.IsSynthesized = true;
                        CompleteTurnLocked(openActorTurn, e.Timestamp, false);
                        SettleReplacedTurnLocked(openActorTurn);
                        completedCharacterTurns = new List<TurnState> { openActorTurn };
                    }

                    turn = CreateTurnLocked(actor, e.Timestamp, preferredTurnId, e.ResponseId);
                    StampConversationLineLocked(turn);
                    _openCharacterTurnsByActor[actorKey] = turn;
                }
                else if (!hasIdentityMatch &&
                         (!_openCharacterTurnsByActor.TryGetValue(actorKey, out turn) || turn.IsCompleted))
                {
                    CompleteOpenPlayerTurnsLocked(e.Timestamp, out completedPlayerTurns);
                    turn = CreateTurnLocked(actor, e.Timestamp, preferredTurnId, e.ResponseId);
                    StampConversationLineLocked(turn);
                    _openCharacterTurnsByActor[actorKey] = turn;
                }
                else if (!string.IsNullOrWhiteSpace(e.ResponseId))
                {
                    turn.ResponseId = e.ResponseId;
                }

                if (hasIdentityMatch)
                    _openCharacterTurnsByActor[actorKey] = turn;

                UpdateTurnActorLocked(turn, actor);

                SegmentState segment = turn.GetOrCreateCharacterSegment(e.Timestamp, e.SourceKind, e.RoundNumber);
                bool applied = ApplyCharacterTextLocked(turn, segment, e.Text, e.Timestamp);

                List<TurnState> changedTurns = applied
                    ? new List<TurnState> { turn }
                    : new List<TurnState>();
                if (completedPlayerTurns != null && completedPlayerTurns.Count > 0)
                    changedTurns.AddRange(completedPlayerTurns);
                if (completedCharacterTurns != null && completedCharacterTurns.Count > 0)
                    changedTurns.AddRange(completedCharacterTurns);

                batch = BuildBatchLocked(changedTurns);
            }

            PublishBatch(batch);
        }

        private void OnEvent(FinalUserTranscriptionReceived e)
        {
            if (_disposed || string.IsNullOrWhiteSpace(e.Text)) return;

            TranscriptUpdateBatch batch;

            lock (_gate)
            {
                // The echo of a typed submission that was waiting for it when the history was cleared.
                if (IsClearedLocked(e.MessageId)) return;

                TurnState turn = FindPlayerTurnForProcessedFinalLocked(e);
                if (turn == null)
                {
                    if (string.IsNullOrWhiteSpace(e.MessageId)) return;

                    // The echo of a typed submission whose entry is gone, evicted by retention: it becomes the entry.
                    turn = CreateTurnLocked(BuildPlayerActor(e, default), e.Timestamp, e.MessageId);
                    ApplyTypedPlayerTextLocked(turn,
                        GetOrCreateTypedPlayerSegmentLocked(turn, e.MessageId, e.Timestamp), e.Text, e.Timestamp);
                    ApplyTypedEchoLocked(turn, e);
                    batch = BuildBatchLocked(new[] { turn });
                }
                else
                {
                    bool actorChanged = UpdateTurnActorLocked(turn, BuildPlayerActor(e, turn.Actor));
                    bool statusChanged = ApplyTypedEchoLocked(turn, e);
                    batch = CommitProcessedFinalLocked(turn, e.Text, e.MessageId, e.Timestamp,
                        actorChanged || statusChanged);
                }
            }

            PublishBatch(batch);
        }

        /// <summary>
        ///     Applies a processed final to its player turn and commits the turn; null when neither the text nor
        ///     <paramref name="metadataChanged" /> changed anything.
        /// </summary>
        private TranscriptUpdateBatch CommitProcessedFinalLocked(
            TurnState turn,
            string text,
            string messageId,
            DateTime timestamp,
            bool metadataChanged)
        {
            bool wasCommitted = turn.IsCompleted;

            SegmentState segment = turn.ActiveSegment ?? turn.Segments.LastOrDefault() ??
                                   GetOrCreatePlayerSegmentLocked(turn, messageId, timestamp,
                                       TranscriptionPhase.ProcessedFinal);

            bool transcriptChanged = ApplyPlayerProcessedFinalLocked(turn, segment, text, timestamp);

            if (!transcriptChanged && !metadataChanged)
                return null;

            if (!transcriptChanged)
            {
                turn.LastUpdatedAtUtc = timestamp;
                turn.Revision++;
            }

            bool shouldCommit = !wasCommitted && turn.HasAnyText;
            if (shouldCommit)
            {
                CompleteTurnLocked(turn, timestamp, false);
                _openPlayerTurnsByActor.Remove(turn.ActorKey);
            }

            return BuildBatchLocked(new[] { turn });
        }

        private void OnEvent(CharacterTurnCompleted e)
        {
            if (_disposed) return;

            TranscriptUpdateBatch batch;
            TranscriptCaptionSnapshot captions;

            bool cutShort = e.WasCutShort;
            lock (_gate)
            {
                // A completion for a reply that already closed must not end the caption of the character's next
                // reply, or of every character when it names no participant. The end of a reply that was open when
                // the history was cleared changes no entry, but still ends its caption.
                bool namedTurnClosed = !string.IsNullOrWhiteSpace(e.TurnId) &&
                                       _turnsById.TryGetValue(e.TurnId, out TurnState named) && named.IsCompleted;
                bool cleared = IsClearedLocked(e.TurnId);
                List<TurnState> turns = null;
                if (!cleared) CompleteCharacterTurnLocked(e, out turns);
                batch = cleared
                    ? null
                    : BuildBatchLocked(turns);
                captions = namedTurnClosed
                    ? null
                    : FinalizeCaptionsLocked(
                        TranscriptSpeakerType.Character,
                        e.ParticipantId,
                        cutShort ? TranscriptCaptionState.Interrupted : TranscriptCaptionState.Completed,
                        e.Timestamp,
                        e.TurnId);
            }

            PublishBatch(batch);
            PublishCaptions(captions);
        }

        private void OnEvent(PlayerSpeakingStateChanged e)
        {
            if (_disposed) return;

            TranscriptCaptionSnapshot captions = null;
            lock (_gate)
            {
                _isLocalPlayerSpeaking = e.IsSpeaking;
                // A character's turn and caption end with its reply's completion, not when the player starts
                // speaking: with several characters the player's speech interrupts at most one of them.
                if (!e.IsSpeaking)
                    captions = FinalizeCaptionsLocked(
                        TranscriptSpeakerType.Player,
                        null,
                        TranscriptCaptionState.Completed,
                        e.Timestamp);
            }

            // VAD stops delimit acoustic bursts, not semantic transcript turns. The backend
            // can continue one utterance after a short pause, so commit only when a processed
            // final or character output supplies an authoritative conversation boundary.
            PublishCaptions(captions);
        }

        private void OnEvent(PlayerTranscriptReceived e)
        {
            if (_disposed) return;

            TranscriptUpdateBatch batch = null;
            TranscriptCaptionSnapshot captions = null;

            lock (_gate)
            {
                captions = UpdatePlayerCaptionLocked(e);

                if (_clearedOpenTurnIds.Count > 0 &&
                    IsClearedLocked(string.IsNullOrWhiteSpace(e.MessageId) ? e.TurnId : e.MessageId))
                {
                    // Speech that was open when the history was cleared.
                }
                else if (e.SourceKind == TranscriptSegmentSourceKind.PlayerTypedText)
                {
                    if (IsDuplicateUpdateLocked(e.MessageId, e.Lifecycle, e.SourceKind, e.Text))
                        return;

                    batch = HandleTypedPlayerTranscriptLocked(e);
                }
                else if (e.Phase == TranscriptionPhase.Completed)
                {
                    batch = HandlePlayerSessionCompletedLocked(e);
                }
                else
                {
                    if (IsDuplicateUpdateLocked(e.MessageId, e.Lifecycle, e.SourceKind, e.Text))
                        return;

                    TranscriptParticipantRef actor = BuildPlayerActor(e);
                    string actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
                    TurnState turn = GetOrCreatePlayerTurnLocked(actor, actorKey, e.Timestamp, e.MessageId);
                    SegmentState segment = GetOrCreatePlayerSegmentLocked(turn, e.MessageId, e.Timestamp, e.Phase);
                    bool actorChanged = UpdateTurnActorLocked(turn, actor);
                    bool turnChanged = true;

                    switch (e.Phase)
                    {
                        case TranscriptionPhase.Listening:
                            ApplyPlayerInterimLocked(turn, segment, string.Empty, e.Timestamp);
                            break;

                        case TranscriptionPhase.Interim:
                            turnChanged = ApplyPlayerInterimLocked(turn, segment, e.Text, e.Timestamp);
                            break;

                        case TranscriptionPhase.AsrFinal:
                            ApplyPlayerAsrFinalLocked(turn, segment, e.Text, e.Timestamp);
                            break;

                        default:
                            return;
                    }

                    if (!turnChanged && !actorChanged)
                        return;

                    if (actorChanged && !turnChanged)
                    {
                        turn.LastUpdatedAtUtc = e.Timestamp;
                        turn.Revision++;
                    }

                    batch = BuildBatchLocked(new[] { turn });
                }
            }

            PublishBatch(batch);
            PublishCaptions(captions);
        }

        private void OnEvent(CharacterSpokenLine e)
        {
            if (_disposed || e.IsEmpty) return;

            TranscriptCaptionSnapshot captions;
            lock (_gate)
            {
                // A spoken line of a reply that was open when the history was cleared.
                if (IsClearedLocked(e.TurnId)) return;
                captions = UpdateCharacterCaptionLocked(e);
            }

            PublishCaptions(captions);
        }

        private void OnEvent(TypedSubmissionStatusChanged e)
        {
            if (_disposed) return;

            TranscriptUpdateBatch batch;
            lock (_gate)
            {
                // A status published while the echo was on its way is stale once the echo arrived.
                if (!_turnsById.TryGetValue(e.SubmissionId, out TurnState turn) || !IsTypedTurn(turn) ||
                    turn.WasAborted || turn.EchoReceived)
                    return;

                if (e.Status == TypedSubmissionStatus.SendFailed)
                {
                    turn.WasAborted = true;
                    turn.AbortReason = TypedSubmissionStatusChanged.SendFailedAbortReason;
                    turn.IsSynthesized = true;
                    turn.Flags &= ~TranscriptEntryFlags.DeliveryUnknown;
                }
                else if ((turn.Flags & TranscriptEntryFlags.DeliveryUnknown) == 0)
                {
                    turn.Flags |= TranscriptEntryFlags.DeliveryUnknown;
                }
                else
                {
                    return;
                }

                turn.LastUpdatedAtUtc = e.Timestamp;
                turn.Revision++;
                batch = BuildBatchLocked(new[] { turn });
            }

            PublishBatch(batch);
        }

        /// <summary>
        ///     A connection that ends closes the player's open turns as <c>Incomplete</c>; one without text is dropped.
        ///     Character replies are closed by their own synthesized completions.
        /// </summary>
        private void OnEvent(SessionStateChanged e)
        {
            if (_disposed || (e.NewState != SessionState.Disconnected && e.NewState != SessionState.Error)) return;

            TranscriptUpdateBatch batch = null;
            lock (_gate)
            {
                _isLocalPlayerSpeaking = false;
                _pendingConversationLine = null;
                List<TurnState> closed = null;
                List<string> removed = null;
                foreach (TurnState turn in _activeTurnStates.ToArray())
                {
                    if (turn.Actor.Kind != TranscriptParticipantKind.Player) continue;

                    if (turn.HasAnyText)
                    {
                        CloseIncompleteLocked(turn, e.Timestamp);
                        (closed ??= new List<TurnState>()).Add(turn);
                    }
                    else
                    {
                        RemoveTurnLocked(turn);
                        (removed ??= new List<string>()).Add(turn.TurnId);
                    }
                }

                if (closed != null || removed != null)
                    batch = BuildBatchLocked(closed, removed);
            }

            PublishBatch(batch);
        }

        /// <summary>
        ///     A line that starts tags the first reply its character opens afterwards; a reply already open stays
        ///     untagged. Only one line waits for its reply: a newer line or the line's end drops it. A lost or late line
        ///     event then leaves a reply untagged, never tagged with another line.
        /// </summary>
        private void OnEvent(GroupLineStarted e)
        {
            if (_disposed || string.IsNullOrEmpty(e.LineId) || string.IsNullOrEmpty(e.SpeakerMembershipId)) return;

            // Resolved outside the gate: the room session takes its own lock.
            (string characterId, string participantId) = _resolveMembership?.Invoke(e.SpeakerMembershipId) ?? default;
            if (string.IsNullOrEmpty(characterId) && string.IsNullOrEmpty(participantId)) return;

            lock (_gate) _pendingConversationLine = (e.LineId, characterId, participantId);
        }

        /// <summary>A line that ends stops waiting for its reply, and a completed line's text repairs its reply's text.</summary>
        private void OnEvent(GroupLineEnded e)
        {
            if (_disposed || string.IsNullOrEmpty(e.LineId)) return;

            TranscriptUpdateBatch batch = null;
            lock (_gate)
            {
                if (string.Equals(_pendingConversationLine?.LineId, e.LineId, StringComparison.Ordinal))
                    _pendingConversationLine = null;
                if (e.Status == ConversationLineStatus.Completed)
                    batch = RepairFromLineTextLocked(e.LineId, e.Text, _utcNow());
            }

            PublishBatch(batch);
        }

        /// <summary>The newest press's <c>player-utterance</c> stands in for the player's lost processed final.</summary>
        private void OnEvent(GroupPressUtterance e)
        {
            if (_disposed) return;

            TranscriptUpdateBatch batch;
            lock (_gate) batch = ApplyPlayerUtteranceLocked(e.Transcript, _utcNow());
            PublishBatch(batch);
        }

        /// <summary>
        ///     A completed line's text is the character's whole reply. It replaces the text of the reply tagged with
        ///     the line only when it holds all of that text and more: chunks of the reply were lost on the way, at its
        ///     start, middle or end. An open reply takes it when it closes. The server cuts a long text, at a length
        ///     limit or with an ellipsis. One cut with an ellipsis is not used; one cut at the limit lacks the reply's
        ///     end, so it changes nothing. A relayed copy finds the text already applied and changes nothing.
        /// </summary>
        private TranscriptUpdateBatch RepairFromLineTextLocked(string lineId, string text, DateTime timestamp)
        {
            if (string.IsNullOrWhiteSpace(text) || IsTruncatedRoomText(text))
                return null;

            TurnState turn = null;
            for (int i = _turnsInRoomOrder.Count - 1; i >= 0 && turn == null; i--)
                if (string.Equals(_turnsInRoomOrder[i].ConversationLineId, lineId, StringComparison.Ordinal))
                    turn = _turnsInRoomOrder[i];
            if (turn == null) return null;

            if (!turn.IsCompleted)
            {
                turn.LineText = text;
                return null;
            }

            return ReplaceWithFullerTextLocked(turn, text, timestamp, isLineText: true)
                ? BuildBatchLocked(new[] { turn })
                : null;
        }

        /// <summary>
        ///     <c>player-utterance</c> carries the press's transcript: the press's speech-to-text finals joined, which
        ///     are also what its processed finals carry. Only an event for the newest local press can complete a
        ///     voice turn opened during that press and still missing its processed final: the newest player turn.
        ///     A transcript the server cut with an ellipsis is not used.
        /// </summary>
        private TranscriptUpdateBatch ApplyPlayerUtteranceLocked(string transcript, DateTime timestamp)
        {
            if (string.IsNullOrWhiteSpace(transcript) ||
                IsTruncatedRoomText(transcript))
                return null;

            TurnState turn = null;
            for (int i = _turnsInRoomOrder.Count - 1; i >= 0 && turn == null; i--)
                if (_turnsInRoomOrder[i].Actor.Kind == TranscriptParticipantKind.Player)
                    turn = _turnsInRoomOrder[i];
            if (!IsVoicePlayerTurnAwaitingProcessedFinal(turn) ||
                turn.RoomSequence < _currentGroupPressFirstTurnSequence) return null;

            // Local press identity fences delayed room messages. Keep the text check too: a room transcript
            // can repair missing chunks, but must not overwrite a different interpretation of this speech. Interim
            // speech-to-text differs from the final in punctuation and case, so only letters and digits count.
            string current = LettersAndDigitsLower(GetTurnDisplayTextLocked(turn));
            if (current.Length == 0 || LettersAndDigitsLower(transcript).IndexOf(current, StringComparison.Ordinal) < 0)
                return null;

            return CommitProcessedFinalLocked(turn, transcript, null, timestamp, false);
        }

        // A new reply speaks the waiting line when its character holds it, matched by transport participant when both
        // sides know it, otherwise by character id.
        private void StampConversationLineLocked(TurnState turn)
        {
            if (_pendingConversationLine is not { } pending) return;

            TranscriptParticipantRef actor = turn.Actor;
            bool sameSpeaker = !string.IsNullOrEmpty(pending.ParticipantId) &&
                               !string.IsNullOrEmpty(actor.ParticipantId)
                ? string.Equals(pending.ParticipantId, actor.ParticipantId, StringComparison.Ordinal)
                : !string.IsNullOrEmpty(pending.CharacterId) &&
                  string.Equals(pending.CharacterId, actor.PlayerOrCharacterId, StringComparison.Ordinal);
            if (!sameSpeaker) return;

            turn.ConversationLineId = pending.LineId;
            _pendingConversationLine = null;
        }

        /// <summary>
        ///     Replaces a character reply's text with <paramref name="text" /> when the reply lost chunks of it on the
        ///     way. What the voice reported speaking must, whitespace aside, be longer and contain the reply's text: the
        ///     voice can be given reworded text. A completed line's text is the whole reply, so the chunks lost can be
        ///     anywhere (see <see cref="HoldsLostChunks" />). The reply keeps its text source and one segment. A reply
        ///     already settled as heard whole was heard with the text it lost.
        /// </summary>
        private static bool ReplaceWithFullerTextLocked(TurnState turn, string text, DateTime timestamp,
            bool isLineText)
        {
            string current = GetTurnDisplayTextLocked(turn);
            if (turn.Segments.Count == 0 ||
                !(isLineText ? HoldsLostChunks(text, current) : HoldsMoreText(text, current))) return false;

            for (int i = turn.Segments.Count - 1; i > 0; i--)
                turn.RemoveSegment(turn.Segments[i]);
            SegmentState segment = turn.Segments[0];
            segment.CommittedText = FitTextLocked(turn, segment, text, 0);
            segment.InterimText = string.Empty;
            segment.UpdatedAtUtc = timestamp;
            turn.LastUpdatedAtUtc = timestamp;
            turn.Revision++;

            if (turn.SettledSpokenExtent == TranscriptSpokenExtent.Complete)
                turn.SettleSpokenExtent(TranscriptSpokenExtent.Complete, GetTurnDisplayTextLocked(turn));
            return true;
        }

        private static bool IsTruncatedRoomText(string text)
        {
            string trimmed = text.TrimEnd();
            return trimmed.EndsWith(CutTextMark, StringComparison.Ordinal) ||
                   trimmed.EndsWith("...", StringComparison.Ordinal);
        }

        private static bool HoldsMoreText(string candidate, string current)
        {
            string offered = WithoutWhitespace(candidate);
            if (offered.Length == 0) return false;

            string held = WithoutWhitespace(current);
            return held.Length > 0 && offered.Length > held.Length &&
                   offered.IndexOf(held, StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        ///     The reply's letters and digits all appear in the line's, in order, with more before, between or after
        ///     them: whole messages of the reply were lost, wherever they were. Only letters and digits count, because
        ///     the server sends the line the model's raw text and the client the same text with markdown flattened and
        ///     performed audio tags removed; for the same reason text in square brackets is skipped on both sides.
        /// </summary>
        private static bool HoldsLostChunks(string lineText, string replyText)
        {
            string line = LettersAndDigitsOutsideBrackets(lineText);
            string reply = LettersAndDigitsOutsideBrackets(replyText);
            if (reply.Length == 0 || line.Length <= reply.Length) return false;

            int matched = 0;
            for (int i = 0; i < line.Length && matched < reply.Length; i++)
                if (line[i] == reply[matched]) matched++;
            return matched == reply.Length;
        }

        private static string LettersAndDigitsOutsideBrackets(string text)
        {
            var kept = new StringBuilder(text.Length);
            int depth = 0;
            foreach (char c in text)
            {
                if (c == '[') depth++;
                else if (c == ']') depth = Math.Max(0, depth - 1);
                else if (depth == 0 && char.IsLetterOrDigit(c)) kept.Append(char.ToLowerInvariant(c));
            }

            return kept.ToString();
        }

        private static string WithoutWhitespace(string text) =>
            string.IsNullOrEmpty(text) ? string.Empty : string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

        private static string LettersAndDigitsLower(string text) =>
            string.IsNullOrEmpty(text) ? string.Empty : string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

        /// <summary>
        ///     Closes a turn the SDK ends without its normal end: the connection ended, or too many turns were open.
        /// </summary>
        private void CloseIncompleteLocked(TurnState turn, DateTime timestamp)
        {
            turn.IsIncomplete = true;
            turn.IsSynthesized = true;
            CompleteTurnLocked(turn, timestamp, false);
            ClearDuplicateFingerprintsLocked(turn);
            RemoveOpenTurnLocked(turn);
        }

        private void RemoveOpenTurnLocked(TurnState turn)
        {
            if (_openPlayerTurnsByActor.TryGetValue(turn.ActorKey, out TurnState openPlayerTurn) &&
                ReferenceEquals(openPlayerTurn, turn))
                _openPlayerTurnsByActor.Remove(turn.ActorKey);
            if (_openCharacterTurnsByActor.TryGetValue(turn.ActorKey, out TurnState openCharacterTurn) &&
                ReferenceEquals(openCharacterTurn, turn))
                _openCharacterTurnsByActor.Remove(turn.ActorKey);
        }

        /// <summary>
        ///     Past <see cref="MaxOpenTurns" />, closes the oldest open turn that is not a character's reply in progress
        ///     as <c>Incomplete</c>; it is published with the update that caused it.
        /// </summary>
        private void EnforceOpenTurnLimitLocked(DateTime timestamp)
        {
            if (_activeTurnStates.Count < MaxOpenTurns) return;

            TurnState oldest = null;
            foreach (TurnState turn in _activeTurnStates)
            {
                if (turn.Actor.Kind == TranscriptParticipantKind.Character &&
                    _openCharacterTurnsByActor.TryGetValue(turn.ActorKey, out TurnState owner) &&
                    ReferenceEquals(owner, turn))
                    continue;

                oldest = turn;
                break;
            }

            if (oldest == null) return;

            // A turn without text was never an entry: it is dropped rather than kept as a blank final turn.
            if (!oldest.HasAnyText)
            {
                RemoveTurnLocked(oldest);
                _locallyRemovedTurnIds.Add(oldest.TurnId);
                return;
            }

            CloseIncompleteLocked(oldest, timestamp);
            _locallyClosedTurns.Add(oldest);
        }

        /// <summary>
        ///     The text <paramref name="segment" /> can hold within the turn's <see cref="MaxEntryTextLength" />:
        ///     <paramref name="candidate" />, or as much of it as fits, cut at a safe boundary, which flags the turn
        ///     truncated. <paramref name="reserved" /> is the length of the segment's other text that stays. Without a
        ///     segment the candidate replaces the whole turn's text.
        /// </summary>
        private static string FitTextLocked(TurnState turn, SegmentState segment, string candidate, int reserved)
        {
            if (string.IsNullOrEmpty(candidate)) return candidate ?? string.Empty;

            int budget = MaxEntryTextLength - reserved;
            for (int i = 0; segment != null && i < turn.Segments.Count; i++)
            {
                SegmentState other = turn.Segments[i];
                if (!ReferenceEquals(other, segment))
                    budget -= other.StableDisplayText.Length + other.InterimText.Length + 1;
            }
            // Text that replaces what was cut and fits whole leaves the turn untruncated.
            if (candidate.Length <= budget)
            {
                if ((turn.Flags & TranscriptEntryFlags.Truncated) != 0) turn.Flags &= ~TranscriptEntryFlags.Truncated;
                return candidate;
            }

            if ((turn.Flags & TranscriptEntryFlags.Truncated) == 0) turn.Flags |= TranscriptEntryFlags.Truncated;
            return TruncateAtSafeBoundary(candidate, Math.Max(0, budget));
        }

        /// <summary>
        ///     Cuts <paramref name="text" /> to at most <paramref name="length" /> code units without splitting a
        ///     surrogate pair or leaving a combining mark without its base.
        /// </summary>
        internal static string TruncateAtSafeBoundary(string text, int length)
        {
            if (text.Length <= length) return text;

            int cut = length;
            while (cut > 0 && (char.IsLowSurrogate(text[cut]) || IsCombiningMark(text[cut]))) cut--;
            return text.Substring(0, cut);
        }

        private static bool IsCombiningMark(char c)
        {
            UnicodeCategory category = char.GetUnicodeCategory(c);
            return category == UnicodeCategory.NonSpacingMark ||
                   category == UnicodeCategory.SpacingCombiningMark ||
                   category == UnicodeCategory.EnclosingMark;
        }

        /// <summary>
        ///     The server's echo of a typed submission: its delivery is no longer in doubt, and the entry records
        ///     whether the echo named the submission or was matched by its text.
        /// </summary>
        private static bool ApplyTypedEchoLocked(TurnState turn, FinalUserTranscriptionReceived e)
        {
            if (!IsTypedTurn(turn) ||
                !string.Equals(turn.TurnId, e.MessageId, StringComparison.Ordinal))
                return false;

            turn.EchoReceived = true;
            TranscriptEntryFlags flags = turn.Flags & ~TranscriptEntryFlags.DeliveryUnknown;
            if (flags == turn.Flags && turn.CorrelationQuality == e.MessageIdQuality) return false;

            turn.Flags = flags;
            turn.CorrelationQuality = e.MessageIdQuality;
            return true;
        }

        private static bool IsTypedTurn(TurnState turn) =>
            turn.Actor.Kind == TranscriptParticipantKind.Player &&
            turn.PrimaryTextSource == TranscriptSegmentSourceKind.PlayerTypedText;

        private TranscriptUpdateBatch HandlePlayerSessionCompletedLocked(PlayerTranscriptReceived e)
        {
            TranscriptParticipantRef actor = BuildPlayerActor(e);
            string actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
            string sourceSessionId = ResolveFirstNonEmpty(e.MessageId, e.TurnId);
            TurnState turn = null;

            if (!string.IsNullOrWhiteSpace(sourceSessionId) &&
                _turnsById.TryGetValue(sourceSessionId, out TurnState exactTurn) &&
                exactTurn.Actor.Kind == TranscriptParticipantKind.Player &&
                !exactTurn.IsCompleted)
            {
                turn = exactTurn;
            }

            if (turn == null &&
                _openPlayerTurnsByActor.TryGetValue(actorKey, out TurnState openTurn) &&
                !openTurn.IsCompleted)
                turn = openTurn;

            if (turn == null)
                return null;

            SegmentState segment = !string.IsNullOrWhiteSpace(sourceSessionId)
                ? turn.Segments.FirstOrDefault(candidate =>
                    string.Equals(candidate.SourceSessionId, sourceSessionId, StringComparison.Ordinal))
                : null;
            segment ??= turn.ActiveSegment;
            if (segment == null || segment.IsClosed)
                return null;

            FinalizePlayerSegmentLocked(turn, segment, e.Timestamp);
            if (turn.HasAnyText)
                return BuildBatchLocked(new[] { turn });

            string removedTurnId = turn.TurnId;
            turn.State = TranscriptTurnState.Discarded;
            turn.Revision++;
            RemoveTurnLocked(turn);
            return BuildBatchLocked(null, new[] { removedTurnId });
        }

        private TranscriptUpdateBatch HandleTypedPlayerTranscriptLocked(PlayerTranscriptReceived e)
        {
            TranscriptParticipantRef actor = BuildPlayerActor(e);
            TurnState turn = null;
            if (!string.IsNullOrWhiteSpace(e.MessageId)) _turnsById.TryGetValue(e.MessageId, out turn);
            if (turn == null)
                turn = CreateTurnLocked(actor, e.Timestamp, e.MessageId);

            UpdateTurnActorLocked(turn, actor);
            SegmentState segment = GetOrCreateTypedPlayerSegmentLocked(turn, e.MessageId, e.Timestamp);
            ApplyTypedPlayerTextLocked(turn, segment, e.Text, e.Timestamp);
            return BuildBatchLocked(new[] { turn });
        }

        public TranscriptTimelineSnapshot CurrentTimeline
        {
            get
            {
                lock (_gate) return _currentTimeline;
            }
        }

        public TranscriptCaptionSnapshot CurrentCaptions
        {
            get
            {
                lock (_gate) return _currentCaptions;
            }
        }

        public long EvictedEntryCount
        {
            get
            {
                lock (_gate) return _evictedEntryCount;
            }
        }

        /// <summary>Pieces of character text dropped because their reply had already closed.</summary>
        internal long DroppedLateTextCount
        {
            get
            {
                lock (_gate) return _droppedLateTextCount;
            }
        }

        public event Action<TranscriptUpdateBatch> Changed;

        public event Action<TranscriptCaptionSnapshot> CaptionsChanged;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _eventHub.Unsubscribe(_playerTranscriptToken);
            _eventHub.Unsubscribe(_characterTranscriptToken);
            _eventHub.Unsubscribe(_finalUserTranscriptionToken);
            _eventHub.Unsubscribe(_playerSpeakingToken);
            _eventHub.Unsubscribe(_characterSpeechToken);
            _eventHub.Unsubscribe(_characterTurnCompletedToken);
            _eventHub.Unsubscribe(_characterSpokenLineToken);
            _eventHub.Unsubscribe(_typedSubmissionStatusToken);
            _eventHub.Unsubscribe(_sessionStateToken);
            _eventHub.Unsubscribe(_groupLineStartedToken);
            _eventHub.Unsubscribe(_groupLineEndedToken);
            _eventHub.Unsubscribe(_groupPressToken);
            _eventHub.Unsubscribe(_groupPressUtteranceToken);
        }

        public void UpdatePlayerDisplayName(string displayName)
        {
            if (_disposed || string.IsNullOrWhiteSpace(displayName)) return;

            string effectiveDisplayName = displayName.Trim();
            TranscriptUpdateBatch batch = null;
            TranscriptCaptionSnapshot captions = null;

            lock (_gate)
            {
                var changedTurns = new List<TurnState>();

                foreach (TurnState turn in _turnsById.Values)
                {
                    if (turn.Actor.Kind != TranscriptParticipantKind.Player ||
                        string.Equals(turn.Actor.DisplayName, effectiveDisplayName, StringComparison.Ordinal))
                        continue;

                    var renamedActor = new TranscriptParticipantRef(
                        turn.Actor.Kind,
                        turn.Actor.PlayerOrCharacterId,
                        effectiveDisplayName,
                        turn.Actor.ParticipantId);
                    UpdateTurnActorLocked(turn, renamedActor);
                    turn.Revision++;
                    changedTurns.Add(turn);
                }

                if (changedTurns.Count > 0)
                {
                    batch = BuildBatchLocked(changedTurns);
                }

                bool captionsChanged = false;
                foreach (KeyValuePair<string, CaptionState> pair in _captionsByActor.ToArray())
                {
                    CaptionState caption = pair.Value;
                    if (caption.Speaker?.Type != TranscriptSpeakerType.Player ||
                        string.Equals(caption.Speaker.DisplayName, effectiveDisplayName, StringComparison.Ordinal))
                        continue;

                    var renamedSpeaker = new TranscriptSpeaker(
                        caption.Speaker.Type,
                        caption.Speaker.Id,
                        effectiveDisplayName,
                        caption.Speaker.ParticipantId,
                        caption.Speaker.SpeakerId);
                    _captionsByActor[pair.Key] = caption.WithSpeaker(renamedSpeaker);
                    captionsChanged = true;
                }

                if (captionsChanged)
                    captions = BuildCaptionSnapshotLocked();
            }

            PublishBatch(batch);
            PublishCaptions(captions);
        }

        public void Clear()
        {
            TranscriptUpdateBatch batch;
            TranscriptCaptionSnapshot captions;

            lock (_gate)
            {
                // A reply or speech still open goes on after the clear, and a typed submission still waits for its
                // echo; their late pieces must not bring them back.
                foreach (TurnState open in _activeTurnStates)
                    RememberClearedOpenTurnLocked(ResolveFirstNonEmpty(open.DuplicateFingerprintKey, open.TurnId));
                foreach (TurnState turn in _turnsInRoomOrder)
                    if (IsTypedTurn(turn) && !turn.EchoReceived && !turn.WasAborted)
                        RememberClearedOpenTurnLocked(turn.TurnId);

                string[] removedIds = _turnsById.Keys.ToArray();
                _turnsById.Clear();
                foreach (TurnState turn in _turnsInRoomOrder)
                {
                    turn.IsIndexedAsActive = false;
                    turn.IsIndexedAsCommitted = false;
                    turn.IsRemoved = true;
                }

                _turnsInRoomOrder.Clear();
                _activeTurnStates.Clear();
                _locallyClosedTurns.Clear();
                _locallyRemovedTurnIds.Clear();
                _retainedTextLength = 0;
                _committedIndexDirty = true;
                _activeIndexDirty = true;
                _openPlayerTurnsByActor.Clear();
                _openCharacterTurnsByActor.Clear();
                _lastUpdateFingerprintByMessageId.Clear();
                _updateFingerprintOrder.Clear();
                _actorsReportingWords.Clear();
                _isLocalPlayerSpeaking = false;
                batch = BuildBatchLocked(null, removedIds);
                _captionsByActor.Clear();
                captions = BuildCaptionSnapshotLocked();
            }

            PublishBatch(batch);
            PublishCaptions(captions);
        }

        // Ids stay until they age out of the bounded set, so a stray piece after a cleared turn's end is ignored too.
        private bool IsClearedLocked(string turnId) =>
            !string.IsNullOrEmpty(turnId) && _clearedOpenTurnIds.Contains(turnId);

        private void RememberClearedOpenTurnLocked(string turnId)
        {
            if (!_clearedOpenTurnIds.Add(turnId)) return;

            _clearedOpenTurnOrder.Enqueue(turnId);
            while (_clearedOpenTurnOrder.Count > MaxClearedOpenTurns)
                _clearedOpenTurnIds.Remove(_clearedOpenTurnOrder.Dequeue());
        }

        private void HandlePlayerTranscriptReceived(PlayerTranscriptReceived e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling PlayerTranscriptReceived: phase={e.Phase}, turnId={e.TurnId}, messageId={e.MessageId}, textLength={e.Text?.Length ?? 0}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleCharacterTranscriptReceived(CharacterTranscriptReceived e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling CharacterTranscriptReceived: characterId='{e.CharacterId}', participantId='{e.ParticipantId}', final={e.IsFinal}, textLength={e.Text?.Length ?? 0}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleFinalUserTranscriptionReceived(FinalUserTranscriptionReceived e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling FinalUserTranscriptionReceived: messageId={e.MessageId}, participantId={e.ParticipantId}, textLength={e.Text?.Length ?? 0}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandlePlayerSpeakingStateChanged(PlayerSpeakingStateChanged e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling PlayerSpeakingStateChanged: isSpeaking={e.IsSpeaking}. {ex}",
                    LogCategory.UI);
            }
        }

        private TurnState FindPlayerTurnForProcessedFinalLocked(FinalUserTranscriptionReceived e)
        {
            if (!string.IsNullOrWhiteSpace(e.MessageId))
            {
                if (_turnsById.TryGetValue(e.MessageId, out TurnState exact) &&
                    exact.Actor.Kind == TranscriptParticipantKind.Player)
                    return exact;

                TurnState segmentMatch = _turnsById.Values
                    .Where(turn => turn.Actor.Kind == TranscriptParticipantKind.Player)
                    .OrderByDescending(turn => turn.RoomSequence)
                    .FirstOrDefault(turn => turn.Segments.Any(segment =>
                        string.Equals(segment.SourceSessionId, e.MessageId, StringComparison.Ordinal)));
                // An id always names a typed submission, so the heuristics below never apply to it.
                return segmentMatch;
            }

            string speakerActorKey = BuildActorKey(
                TranscriptParticipantKind.Player,
                e.SpeakerInfo.SpeakerId,
                e.SpeakerInfo.ParticipantId);

            if (_openPlayerTurnsByActor.TryGetValue(speakerActorKey, out TurnState openBySpeaker))
                return openBySpeaker;

            TurnState activeMatch = _openPlayerTurnsByActor.Values
                .Where(turn => SpeakerMatchesProcessedFinal(turn.Actor, e))
                .OrderByDescending(turn => turn.RoomSequence)
                .FirstOrDefault();
            if (activeMatch != null)
                return activeMatch;

            // A processed final can introduce speaker attribution that was absent from raw ASR.
            // A single open voice turn is therefore a stronger correlation than actor metadata.
            TurnState[] openVoiceCandidates = _openPlayerTurnsByActor.Values
                .Where(IsVoicePlayerTurnAwaitingProcessedFinal)
                .Take(2)
                .ToArray();
            if (openVoiceCandidates.Length == 1)
                return openVoiceCandidates[0];

            TurnState attributedMatch = _turnsById.Values
                .Where(IsVoicePlayerTurnAwaitingProcessedFinal)
                .Where(turn => turn.IsCompleted)
                .Where(turn => SpeakerMatchesProcessedFinal(turn.Actor, e))
                .OrderByDescending(turn => turn.RoomSequence)
                .FirstOrDefault();
            if (attributedMatch != null)
                return attributedMatch;

            TurnState[] unresolvedVoiceCandidates = _turnsById.Values
                .Where(IsVoicePlayerTurnAwaitingProcessedFinal)
                .Where(turn => turn.IsCompleted)
                .Take(2)
                .ToArray();

            if (unresolvedVoiceCandidates.Length == 1)
                return unresolvedVoiceCandidates[0];

            int ambiguousCount = Math.Max(openVoiceCandidates.Length, unresolvedVoiceCandidates.Length);
            if (ambiguousCount > 1)
            {
                if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.UI) == true)
                    _logger?.Warning(
                    $"Ignoring processed final without stable identity because {ambiguousCount} unresolved voice turns are eligible.",
                    LogCategory.UI);
            }

            return null;
        }

        private static bool IsVoicePlayerTurnAwaitingProcessedFinal(TurnState turn) =>
            turn != null &&
            turn.Actor.Kind == TranscriptParticipantKind.Player &&
            string.IsNullOrWhiteSpace(turn.ProcessedOverrideText) &&
            turn.PrimaryTextSource == TranscriptSegmentSourceKind.PlayerAsr;

        private static bool SpeakerMatchesProcessedFinal(TranscriptParticipantRef actor, FinalUserTranscriptionReceived e)
        {
            bool participantMatches = !string.IsNullOrWhiteSpace(e.ParticipantId) &&
                                      string.Equals(actor.ParticipantId, e.ParticipantId, StringComparison.Ordinal);
            bool speakerMatches = !string.IsNullOrWhiteSpace(e.SpeakerId) &&
                                  string.Equals(actor.PlayerOrCharacterId, e.SpeakerId, StringComparison.Ordinal);
            return participantMatches || speakerMatches;
        }

        private void HandleCharacterSpeechStateChanged(CharacterSpeechStateChanged e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling CharacterSpeechStateChanged: characterId='{e.CharacterId}', isSpeaking={e.IsSpeaking}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleCharacterTurnCompleted(CharacterTurnCompleted e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling CharacterTurnCompleted: characterId='{e.CharacterId}', participantId='{e.ParticipantId}', interrupted={e.WasInterrupted}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleSessionStateChanged(SessionStateChanged e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error($"Failed handling SessionStateChanged: state={e.NewState}. {ex}", LogCategory.UI);
            }
        }

        private void HandleTypedSubmissionStatusChanged(TypedSubmissionStatusChanged e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling TypedSubmissionStatusChanged: status={e.Status}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleCharacterSpokenLine(CharacterSpokenLine e)
        {
            try
            {
                OnEvent(e);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error(
                    $"Failed handling CharacterSpokenLine: participantId='{e.ParticipantId}', textLength={e.Text?.Length ?? 0}. {ex}",
                    LogCategory.UI);
            }
        }

        private void HandleGroupEvent(Action apply, string eventName)
        {
            try
            {
                apply();
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.UI) == true)
                    _logger?.Error($"Failed handling {eventName}. {ex}", LogCategory.UI);
            }
        }

        private TurnState GetOrCreatePlayerTurnLocked(
            TranscriptParticipantRef actor,
            string actorKey,
            DateTime timestamp,
            string preferredTurnId)
        {
            if (!string.IsNullOrWhiteSpace(preferredTurnId) &&
                _turnsById.TryGetValue(preferredTurnId, out TurnState exactTurn) &&
                exactTurn.Actor.Kind == TranscriptParticipantKind.Player &&
                !exactTurn.IsCompleted)
                return exactTurn;

            if (_openPlayerTurnsByActor.TryGetValue(actorKey, out TurnState existing) && !existing.IsCompleted)
                return existing;

            TurnState turn = CreateTurnLocked(actor, timestamp, preferredTurnId);
            _openPlayerTurnsByActor[actorKey] = turn;
            return turn;
        }

        private SegmentState GetOrCreatePlayerSegmentLocked(
            TurnState turn,
            string sourceSessionId,
            DateTime timestamp,
            TranscriptionPhase phase)
        {
            string safeSessionId = string.IsNullOrWhiteSpace(sourceSessionId)
                ? $"player-session-{_nextSyntheticId++:D6}"
                : sourceSessionId;

            SegmentState activeSegment = turn.ActiveSegment;

            bool shouldStartNewSegment = activeSegment == null ||
                                         !string.Equals(activeSegment.SourceSessionId, safeSessionId,
                                             StringComparison.Ordinal) ||
                                         (phase == TranscriptionPhase.Interim && activeSegment.CanStartNewSubsegment);

            if (!shouldStartNewSegment) return activeSegment;

            if (activeSegment != null)
                FinalizePlayerSegmentLocked(turn, activeSegment, timestamp);

            string segmentId = $"{safeSessionId}:{turn.NextSegmentIndex++}";
            SegmentState segment = new(
                segmentId,
                safeSessionId,
                turn.Actor,
                timestamp,
                TranscriptSegmentSourceKind.PlayerAsr);

            turn.AddSegment(segment);
            return segment;
        }

        private SegmentState GetOrCreateTypedPlayerSegmentLocked(
            TurnState turn,
            string messageId,
            DateTime timestamp)
        {
            string safeMessageId = string.IsNullOrWhiteSpace(messageId)
                ? $"typed-message-{_nextSyntheticId++:D6}"
                : messageId;

            SegmentState segment = turn.Segments
                .FirstOrDefault(existing => string.Equals(existing.SourceSessionId, safeMessageId, StringComparison.Ordinal));
            if (segment != null)
                return segment;

            segment = new SegmentState(
                $"{safeMessageId}:{turn.NextSegmentIndex++}",
                safeMessageId,
                turn.Actor,
                timestamp,
                TranscriptSegmentSourceKind.PlayerTypedText);

            turn.AddSegment(segment);
            return segment;
        }

        /// <summary>Applies an interim; false when a truncated turn's text stayed the same, so nothing changed.</summary>
        private bool ApplyPlayerInterimLocked(TurnState turn, SegmentState segment, string text, DateTime timestamp)
        {
            string interim = FitTextLocked(turn, segment, text, segment.StableDisplayText.Length);
            if (IsUnchangedTruncatedText(turn, segment.InterimText, interim)) return false;

            segment.UpdatedAtUtc = timestamp;
            segment.InterimText = interim;
            segment.Lifecycle = TranscriptLifecycle.Streaming;
            segment.Actor = turn.Actor;
            segment.SourceKind = TranscriptSegmentSourceKind.PlayerAsr;
            turn.LastUpdatedAtUtc = timestamp;
            turn.State = string.IsNullOrWhiteSpace(text) ? TranscriptTurnState.Listening : TranscriptTurnState.Streaming;
            turn.PrimaryTextSource = TranscriptSegmentSourceKind.PlayerAsr;
            turn.Revision++;
            return true;
        }

        // Text past a turn's length limit is dropped, so an update that only adds such text changes nothing.
        private static bool IsUnchangedTruncatedText(TurnState turn, string current, string next) =>
            (turn.Flags & TranscriptEntryFlags.Truncated) != 0 && string.Equals(current, next, StringComparison.Ordinal);

        private void ApplyPlayerAsrFinalLocked(TurnState turn, SegmentState segment, string text, DateTime timestamp)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            segment.UpdatedAtUtc = timestamp;
            segment.SourceKind = TranscriptSegmentSourceKind.PlayerAsr;
            segment.CommittedText = FitTextLocked(turn, segment, text, 0);
            segment.ProcessedOverrideText = string.Empty;
            segment.InterimText = string.Empty;
            segment.CanStartNewSubsegment = true;
            segment.Lifecycle = TranscriptLifecycle.Stable;
            segment.Actor = turn.Actor;
            turn.LastUpdatedAtUtc = timestamp;
            turn.State = TranscriptTurnState.Stable;
            turn.PrimaryTextSource = TranscriptSegmentSourceKind.PlayerAsr;
            turn.Revision++;
        }

        private bool ApplyPlayerProcessedFinalLocked(TurnState turn, SegmentState segment, string text,
            DateTime timestamp)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            // A typed submission stays typed after the server's echo replaces its text.
            bool typed = turn.PrimaryTextSource == TranscriptSegmentSourceKind.PlayerTypedText;
            bool alreadyApplied = string.Equals(turn.ProcessedOverrideText, text, StringComparison.Ordinal) &&
                                  (typed || turn.PrimaryTextSource == TranscriptSegmentSourceKind.PlayerProcessedFinal) &&
                                  turn.Segments.All(candidate => string.IsNullOrWhiteSpace(candidate.InterimText));
            if (alreadyApplied) return false;

            // The processed text replaces the whole turn's.
            text = FitTextLocked(turn, null, text, 0);
            segment.UpdatedAtUtc = timestamp;
            segment.SourceKind = typed
                ? TranscriptSegmentSourceKind.PlayerTypedText
                : TranscriptSegmentSourceKind.PlayerProcessedFinal;
            foreach (SegmentState candidate in turn.Segments)
            {
                candidate.ProcessedOverrideText = string.Empty;
                candidate.InterimText = string.Empty;
            }
            segment.ProcessedOverrideText = turn.Segments.Count == 1 ? text : string.Empty;
            segment.CanStartNewSubsegment = true;
            segment.Lifecycle = TranscriptLifecycle.Stable;
            segment.Actor = turn.Actor;
            turn.ProcessedOverrideText = text;
            turn.LastUpdatedAtUtc = timestamp;
            if (!typed) turn.PrimaryTextSource = TranscriptSegmentSourceKind.PlayerProcessedFinal;
            if (!turn.IsCompleted)
                turn.State = TranscriptTurnState.Stable;
            turn.Revision++;
            return true;
        }

        private void ApplyTypedPlayerTextLocked(TurnState turn, SegmentState segment, string text, DateTime timestamp)
        {
            segment.UpdatedAtUtc = timestamp;
            segment.SourceKind = TranscriptSegmentSourceKind.PlayerTypedText;
            segment.CommittedText = FitTextLocked(turn, segment, text, 0);
            segment.ProcessedOverrideText = string.Empty;
            segment.InterimText = string.Empty;
            segment.CanStartNewSubsegment = false;
            segment.Actor = turn.Actor;
            segment.IsClosed = true;
            segment.StoppedAtUtc = timestamp;
            segment.Lifecycle = TranscriptLifecycle.Completed;

            turn.LastUpdatedAtUtc = timestamp;
            turn.CompletedAtUtc = timestamp;
            turn.WasInterrupted = false;
            turn.State = TranscriptTurnState.Committed;
            turn.PrimaryTextSource = TranscriptSegmentSourceKind.PlayerTypedText;
            turn.ProcessedOverrideText = string.Empty;
            turn.Revision++;
        }

        private void FinalizePlayerSegmentLocked(
            TurnState turn,
            SegmentState segment,
            DateTime timestamp,
            bool keepTurnOpen = true)
        {
            if (segment == null) return;

            segment.UpdatedAtUtc = timestamp;
            segment.StoppedAtUtc = timestamp;

            if (!segment.HasStableText)
            {
                turn.RemoveSegment(segment);
                return;
            }

            segment.InterimText = string.Empty;
            segment.IsClosed = true;
            segment.Lifecycle = keepTurnOpen ? TranscriptLifecycle.Stable : TranscriptLifecycle.Completed;
            turn.LastUpdatedAtUtc = timestamp;
            if (keepTurnOpen)
                turn.State = TranscriptTurnState.Stable;
            turn.Revision++;
        }

        /// <summary>
        ///     Appends a <c>bot-llm-text</c> delta to the reply; false when nothing changed because the reply already
        ///     reached its length limit.
        /// </summary>
        private bool ApplyCharacterTextLocked(TurnState turn, SegmentState segment, string text, DateTime timestamp)
        {
            // Deltas carry their own spacing and are never revised, so they are appended exactly as received.
            // Merging them inserted spaces inside words and before punctuation.
            // Once the reply reached its length limit its text stops growing; the rest is dropped.
            if ((turn.Flags & TranscriptEntryFlags.Truncated) != 0) return false;

            segment.UpdatedAtUtc = timestamp;
            segment.SourceKind = TranscriptSegmentSourceKind.BotLlmPreview;
            segment.CommittedText = FitTextLocked(turn, segment, segment.CommittedText + text, 0);
            segment.InterimText = string.Empty;
            segment.Lifecycle = TranscriptLifecycle.Stable;
            segment.Actor = turn.Actor;
            turn.LastUpdatedAtUtc = timestamp;
            turn.State = TranscriptTurnState.Stable;
            turn.PrimaryTextSource = TranscriptSegmentSourceKind.BotLlmPreview;
            turn.Revision++;
            return true;
        }

        private void CompleteOpenPlayerTurnsLocked(DateTime timestamp, out List<TurnState> completedTurns,
            bool finalTextOnly = false)
        {
            completedTurns = null;

            foreach (TurnState turn in _openPlayerTurnsByActor.Values.ToArray())
            {
                if (turn.IsCompleted || !turn.HasAnyText ||
                    (finalTextOnly && IsStreamingAsrTurn(turn))) continue;
                CompleteTurnLocked(turn, timestamp, false);
                ClearDuplicateFingerprintsLocked(turn);
                completedTurns ??= new List<TurnState>();
                completedTurns.Add(turn);
            }

            if (completedTurns == null) return;

            foreach (TurnState turn in completedTurns)
                _openPlayerTurnsByActor.Remove(turn.ActorKey);
        }

        /// <summary>
        ///     Closes the character turn a reply completion names. The SDK's completions carry the reply slot's
        ///     turn id. That is the id of the turn the reply's text built unless the text carried its own
        ///     <c>turn_id</c>, which wins for the turn (the server sends none on reply text today); such a turn
        ///     misses its completion and stays open until the character's next reply. A completion without a turn
        ///     id closes the character's open turn.
        /// </summary>
        private void CompleteCharacterTurnLocked(CharacterTurnCompleted e, out List<TurnState> completedTurns)
        {
            completedTurns = null;

            if (!string.IsNullOrWhiteSpace(e.TurnId))
            {
                // No character turn with that id: the reply had no text, or its text named its own turn id.
                if (!_turnsById.TryGetValue(e.TurnId, out TurnState named) ||
                    named.Actor.Kind != TranscriptParticipantKind.Character)
                    return;

                if (named.IsCompleted)
                {
                    if (ReviseLocallyClosedTurnLocked(named, e)) completedTurns = new List<TurnState> { named };
                    return;
                }

                CloseCharacterTurnLocked(named, e);
                completedTurns = new List<TurnState> { named };
                return;
            }

            bool hasCharacterId = !string.IsNullOrWhiteSpace(e.CharacterId);
            bool hasParticipantId = !string.IsNullOrWhiteSpace(e.ParticipantId);
            if (!hasCharacterId && !hasParticipantId) return;

            foreach (TurnState turn in _openCharacterTurnsByActor.Values.ToArray())
            {
                bool matchesCharacterId = hasCharacterId &&
                                          string.Equals(turn.Actor.PlayerOrCharacterId, e.CharacterId,
                                              StringComparison.Ordinal);
                bool matchesParticipantId = hasParticipantId &&
                                            string.Equals(turn.Actor.ParticipantId, e.ParticipantId,
                                                StringComparison.Ordinal);
                if (!matchesCharacterId && !matchesParticipantId) continue;

                CloseCharacterTurnLocked(turn, e);
                completedTurns ??= new List<TurnState>();
                completedTurns.Add(turn);
            }
        }

        private void CloseCharacterTurnLocked(TurnState turn, CharacterTurnCompleted e)
        {
            // bot-llm-text carries no response id; a word-timing reply only learns the server's from
            // bot-started-speaking, and bot-output's ResponseId is ignored to keep word updates inert. A real
            // completion's ResponseId is never empty, so it settles this here.
            if (!string.IsNullOrEmpty(e.ResponseId) &&
                !string.Equals(turn.ResponseId, e.ResponseId, StringComparison.Ordinal))
                turn.ResponseId = e.ResponseId;
            turn.WasAborted = e.WasAborted;
            turn.AbortReason = e.AbortReason;
            turn.IsSynthesized = e.IsSynthesized;
            CompleteTurnLocked(turn, e.Timestamp, e.WasCutShort);
            SettleSpokenExtentLocked(turn, e);
            ClearDuplicateFingerprintsLocked(turn);
            if (_openCharacterTurnsByActor.TryGetValue(turn.ActorKey, out TurnState open) &&
                ReferenceEquals(open, turn))
                _openCharacterTurnsByActor.Remove(turn.ActorKey);
        }

        /// <summary>
        ///     A reply the SDK closed itself (the next reply replaced it, or a synthesized completion) can learn
        ///     later from its own completion that it was cut short. Only the outcome changes: the text and spoken
        ///     extent stay as settled, and text arriving for the closed turn is still ignored. Defensive: in a live
        ///     connection the reply's response state drops a completion for a reply it already closed, so a second
        ///     completion reaches the engine only from another publisher.
        /// </summary>
        private static bool ReviseLocallyClosedTurnLocked(TurnState turn, CharacterTurnCompleted e)
        {
            if (!turn.IsSynthesized || !e.WasCutShort) return false;
            if (turn.WasInterrupted && turn.WasAborted == e.WasAborted &&
                string.Equals(turn.AbortReason, e.AbortReason, StringComparison.Ordinal) &&
                turn.IsSynthesized == e.IsSynthesized)
                return false;

            turn.WasInterrupted = true;
            turn.WasAborted = e.WasAborted;
            turn.AbortReason = e.AbortReason;
            turn.IsSynthesized = e.IsSynthesized;
            turn.State = TranscriptTurnState.Interrupted;
            turn.LastUpdatedAtUtc = e.Timestamp;
            turn.Revision++;
            return true;
        }

        /// <summary>
        ///     Decides how much of a closed reply was heard; the reply always keeps its whole text. A completed
        ///     reply was spoken whole unless it never started speaking and the SDK closed it (character speech off,
        ///     or a reply the next one replaced). A cut-short reply with word-timing progress settles at its last
        ///     word update: <c>Complete</c> when that update already covers the whole generated text (the reply had
        ///     already been fully spoken by the time it closed), <c>Partial</c> otherwise, and <c>None</c> when the
        ///     progress resolves to blank text (a transformed span, such as a number or audio tag, held the voice's
        ///     progress at nothing or at whitespace between real words). A cut-short reply with no word-timing
        ///     progress settles <c>None</c> when it never started speaking or its voice reports words but had
        ///     reported none for this reply, and <c>Unknown</c> otherwise.
        /// </summary>
        private void SettleSpokenExtentLocked(TurnState turn, CharacterTurnCompleted e)
        {
            if (!e.WasCutShort)
                SettleCompletedTurnLocked(turn, turn.Spoke || !e.IsSynthesized);
            else if (turn.HasWordProgress)
            {
                if (!IsGeneratedSource(turn.PrimaryTextSource))
                {
                    turn.SettleSpokenExtent(TranscriptSpokenExtent.Partial, turn.SpokenText);
                    return;
                }

                // A transformed span (a number, an audio tag) can hold the voice's progress at nothing, or at
                // whitespace, between real words: nothing was heard yet, the same as a reply that never started
                // speaking.
                if (string.IsNullOrWhiteSpace(turn.SpokenText))
                {
                    turn.SettleSpokenExtent(TranscriptSpokenExtent.None, string.Empty);
                    return;
                }

                string generated = GetTurnDisplayTextLocked(turn);
                string spoken = TranscriptSpokenPrefix.Resolve(generated, turn.SpokenText);
                string generatedTrimmed = generated.TrimEnd();
                bool spokeTheWholeReply = spoken.StartsWith(generatedTrimmed, StringComparison.Ordinal);
                turn.SettleSpokenExtent(
                    spokeTheWholeReply ? TranscriptSpokenExtent.Complete : TranscriptSpokenExtent.Partial,
                    spokeTheWholeReply ? generatedTrimmed : spoken);
            }
            else if (!turn.Spoke || _actorsReportingWords.Contains(turn.ActorKey))
                turn.SettleSpokenExtent(TranscriptSpokenExtent.None, string.Empty);
            else
                turn.SettleSpokenExtent(TranscriptSpokenExtent.Unknown, string.Empty);
        }

        /// <summary>The same character's next reply replaced this one before anything closed it.</summary>
        private void SettleReplacedTurnLocked(TurnState turn) => SettleCompletedTurnLocked(turn, turn.Spoke);

        private static void SettleCompletedTurnLocked(TurnState turn, bool spoken)
        {
            // Generated text that lost chunks on the way takes what the voice reported speaking when that holds all
            // of it and more. Any other difference stays: the voice can be given reworded text, such as numbers.
            if (spoken && IsGeneratedSource(turn.PrimaryTextSource))
                ReplaceWithFullerTextLocked(turn, turn.SpokenText, turn.LastUpdatedAtUtc, isLineText: false);

            turn.SettleSpokenExtent(
                spoken ? TranscriptSpokenExtent.Complete : TranscriptSpokenExtent.NotSpoken,
                spoken ? GetTurnDisplayTextLocked(turn) : string.Empty);
        }

        private void RecordSpokenOutputLocked(TurnState turn, CharacterTranscriptReceived e)
        {
            // A segment the server will not speak says nothing about the voice.
            if (!e.IsSpoken) return;
            if (e.SpokenProgress.HasValue) _actorsReportingWords.Add(turn.ActorKey);
            turn.RecordSpokenOutput(e.OutputSegmentId, e.Text, e.SpokenProgress);
        }

        private static bool IsGeneratedSource(TranscriptSegmentSourceKind source) =>
            source == TranscriptSegmentSourceKind.BotLlmPreview;

        // Only an interim leaves an ASR turn listening or streaming; an ASR final makes it stable.
        private static bool IsStreamingAsrTurn(TurnState turn) =>
            turn.PrimaryTextSource == TranscriptSegmentSourceKind.PlayerAsr &&
            turn.State is TranscriptTurnState.Listening or TranscriptTurnState.Streaming;

        private void CompleteTurnLocked(TurnState turn, DateTime timestamp, bool wasInterrupted)
        {
            if (turn.IsCompleted) return;

            // ActiveSegment is derived from open segments; cache before closing or the getter returns null after IsClosed.
            SegmentState activeSegment = turn.ActiveSegment;
            if (activeSegment != null)
            {
                activeSegment.StoppedAtUtc = timestamp;
                activeSegment.CommittedText = TranscriptTextMerge.Merge(
                    activeSegment.CommittedText,
                    activeSegment.InterimText);
                activeSegment.InterimText = string.Empty;
                activeSegment.Lifecycle = TranscriptLifecycle.Completed;
                activeSegment.IsClosed = true;
            }

            turn.CompletedAtUtc = timestamp;
            turn.WasInterrupted = wasInterrupted;
            turn.LastUpdatedAtUtc = timestamp;
            turn.State = wasInterrupted ? TranscriptTurnState.Interrupted : TranscriptTurnState.Committed;
            if (turn.PrimaryTextSource == TranscriptSegmentSourceKind.Unknown)
            {
                turn.PrimaryTextSource = turn.Actor.Kind == TranscriptParticipantKind.Character
                    ? TranscriptSegmentSourceKind.BotOutput
                    : TranscriptSegmentSourceKind.PlayerAsr;
            }

            turn.Revision++;

            // The text of the reply's completed line, which arrived while the reply was open.
            if (turn.LineText != null)
            {
                ReplaceWithFullerTextLocked(turn, turn.LineText, timestamp, isLineText: true);
                turn.LineText = null;
            }
        }

        private TurnState CreateTurnLocked(
            TranscriptParticipantRef actor,
            DateTime timestamp,
            string preferredTurnId = null,
            string responseId = null)
        {
            EnforceOpenTurnLimitLocked(timestamp);

            string turnId = string.IsNullOrWhiteSpace(preferredTurnId)
                ? $"turn-{_nextSyntheticId++:D6}"
                : preferredTurnId;

            if (_turnsById.ContainsKey(turnId))
                turnId = $"{turnId}-{_nextSyntheticId++:D6}";

            TurnState turn = new(
                this,
                turnId,
                _nextRoomSequence++,
                actor,
                timestamp);

            // Registered before any setter runs, so the first mutation notification finds the turn
            // already in the indexes instead of inserting it twice.
            _turnsById[turnId] = turn;
            _turnsInRoomOrder.Add(turn);
            _activeTurnStates.Add(turn);
            turn.IsIndexedAsActive = true;
            _activeIndexDirty = true;

            if (!string.IsNullOrWhiteSpace(responseId))
                turn.ResponseId = responseId;
            if (!string.IsNullOrWhiteSpace(preferredTurnId))
                turn.DuplicateFingerprintKey = preferredTurnId;

            return turn;
        }

        private bool UpdateTurnActorLocked(TurnState turn, TranscriptParticipantRef actor)
        {
            // The server's speaker id comes with the final transcript only; later updates without one keep it.
            if (string.IsNullOrEmpty(actor.SpeakerId) && !string.IsNullOrEmpty(turn.Actor.SpeakerId))
                actor = new TranscriptParticipantRef(actor.Kind, actor.PlayerOrCharacterId, actor.DisplayName,
                    actor.ParticipantId, turn.Actor.SpeakerId);
            bool changed = !ParticipantEquals(turn.Actor, actor);
            string oldActorKey = turn.ActorKey;
            turn.Actor = actor;
            string newActorKey = turn.ActorKey;
            foreach (SegmentState segment in turn.Segments)
                segment.Actor = actor;
            if (string.Equals(oldActorKey, newActorKey, StringComparison.Ordinal)) return changed;

            if (_openPlayerTurnsByActor.TryGetValue(oldActorKey, out TurnState openPlayerTurn) &&
                ReferenceEquals(openPlayerTurn, turn))
            {
                _openPlayerTurnsByActor.Remove(oldActorKey);
                _openPlayerTurnsByActor[newActorKey] = turn;
            }

            if (_openCharacterTurnsByActor.TryGetValue(oldActorKey, out TurnState openCharacterTurn) &&
                ReferenceEquals(openCharacterTurn, turn))
            {
                _openCharacterTurnsByActor.Remove(oldActorKey);
                _openCharacterTurnsByActor[newActorKey] = turn;
            }

            return changed;
        }

        private static bool ParticipantEquals(TranscriptParticipantRef left, TranscriptParticipantRef right) =>
            left.Kind == right.Kind &&
            string.Equals(left.PlayerOrCharacterId, right.PlayerOrCharacterId, StringComparison.Ordinal) &&
            string.Equals(left.DisplayName, right.DisplayName, StringComparison.Ordinal) &&
            string.Equals(left.ParticipantId, right.ParticipantId, StringComparison.Ordinal) &&
            string.Equals(left.SpeakerId, right.SpeakerId, StringComparison.Ordinal);

        private void RemoveTurnLocked(TurnState turn, bool removeFromRoomOrder = true)
        {
            _turnsById.Remove(turn.TurnId);
            if (removeFromRoomOrder) _turnsInRoomOrder.Remove(turn);
            _retainedTextLength -= turn.RetainedTextLength;
            turn.RetainedTextLength = 0;
            turn.IsRemoved = true;
            if (turn.IsIndexedAsActive)
            {
                _activeTurnStates.Remove(turn);
                turn.IsIndexedAsActive = false;
            }

            _activeIndexDirty = true;
            _committedIndexDirty = true;
            RemoveOpenTurnLocked(turn);
            ClearDuplicateFingerprintsLocked(turn);
        }

        /// <summary>
        ///     Counts the changed turns' text, then evicts the oldest closed turns while the history holds more than
        ///     its closed-turn or text limit. Returns <paramref name="removedTurnIds" /> with the evicted ids added.
        /// </summary>
        private IReadOnlyList<string> RetainWithinLimitsLocked(IReadOnlyList<string> removedTurnIds)
        {
            for (int i = 0; i < _changedTurnScratch.Count; i++)
            {
                TurnState turn = _changedTurnScratch[i];
                if (turn.IsRemoved) continue;

                TranscriptTurnSnapshot snapshot = turn.GetSnapshot();
                int length = snapshot.CommittedText.Length + snapshot.InterimText.Length;
                _retainedTextLength += length - turn.RetainedTextLength;
                turn.RetainedTextLength = length;
            }

            int closed = _turnsInRoomOrder.Count - _activeTurnStates.Count;
            if (closed <= _maxClosedTurns && _retainedTextLength <= _maxRetainedTextLength) return removedTurnIds;

            var removed = new List<string>(removedTurnIds ?? Array.Empty<string>());
            for (int i = 0;
                 i < _turnsInRoomOrder.Count && (closed > _maxClosedTurns || _retainedTextLength > _maxRetainedTextLength);
                 i++)
            {
                TurnState turn = _turnsInRoomOrder[i];
                if (!IsCommittedState(turn.State)) continue;

                if (turn.HasAnyText) _evictedEntryCount++;
                RemoveTurnLocked(turn, removeFromRoomOrder: false);
                closed--;
                removed.Add(turn.TurnId);
            }

            // One pass for every evicted turn instead of a search per turn.
            _turnsInRoomOrder.RemoveAll(IsRemovedTurn);

            for (int i = _changedTurnScratch.Count - 1; i >= 0; i--)
                if (_changedTurnScratch[i].IsRemoved)
                    _changedTurnScratch.RemoveAt(i);
            return removed;
        }

        /// <summary>
        ///     Single notification point for every turn and segment mutation. Membership of the two
        ///     published index arrays is decided here, so a mutation can never leave a stale snapshot
        ///     in a republished array.
        /// </summary>
        private void OnTurnChangedLocked(TurnState turn)
        {
            // A removed turn must never re-enter an index, whatever a late mutation does to it.
            if (turn.IsRemoved) return;

            bool active = IsActiveState(turn.State);
            if (active != turn.IsIndexedAsActive)
            {
                if (active) InsertActiveTurnLocked(turn);
                else _activeTurnStates.Remove(turn);

                turn.IsIndexedAsActive = active;
                _activeIndexDirty = true;
            }
            else if (active)
            {
                _activeIndexDirty = true;
            }

            if (turn.IsIndexedAsCommitted || IsCommittedState(turn.State))
                _committedIndexDirty = true;
        }

        private void InsertActiveTurnLocked(TurnState turn)
        {
            int index = _activeTurnStates.Count;
            while (index > 0 && _activeTurnStates[index - 1].RoomSequence > turn.RoomSequence)
                index--;

            _activeTurnStates.Insert(index, turn);
        }

        private static bool IsCommittedState(TranscriptTurnState state) =>
            state == TranscriptTurnState.Committed || state == TranscriptTurnState.Interrupted;

        private static bool IsActiveState(TranscriptTurnState state) =>
            state != TranscriptTurnState.Committed &&
            state != TranscriptTurnState.Interrupted &&
            state != TranscriptTurnState.Discarded;

        private TranscriptUpdateBatch BuildBatchLocked(
            IReadOnlyList<TurnState> changedStates,
            IReadOnlyList<string> removedTurnIds = null)
        {
            _changedTurnScratch.Clear();
            if (changedStates != null)
            {
                for (int i = 0; i < changedStates.Count; i++)
                {
                    TurnState turn = changedStates[i];
                    if (turn == null || _changedTurnScratch.Contains(turn)) continue;
                    _changedTurnScratch.Add(turn);
                }
            }

            // Turns closed to stay within the open-turn limit are finalized with the update that closed them.
            if (_locallyClosedTurns.Count > 0)
            {
                foreach (TurnState turn in _locallyClosedTurns)
                    if (!_changedTurnScratch.Contains(turn)) _changedTurnScratch.Add(turn);

                _locallyClosedTurns.Clear();
            }

            // Blank turns dropped to stay within the open-turn limit leave with the same update.
            if (_locallyRemovedTurnIds.Count > 0)
            {
                var removed = new List<string>(removedTurnIds ?? Array.Empty<string>());
                removed.AddRange(_locallyRemovedTurnIds);
                _locallyRemovedTurnIds.Clear();
                removedTurnIds = removed;
            }

            removedTurnIds = RetainWithinLimitsLocked(removedTurnIds);

            _timelineCursor++;
            _currentTimeline = BuildTimelineLocked();

            IReadOnlyList<TranscriptTurnSnapshot> changedTurns = Array.Empty<TranscriptTurnSnapshot>();
            if (_changedTurnScratch.Count > 0)
            {
                var snapshots = new TranscriptTurnSnapshot[_changedTurnScratch.Count];
                for (int i = 0; i < snapshots.Length; i++)
                    snapshots[i] = _changedTurnScratch[i].GetSnapshot();

                SortByRoomSequence(snapshots);
                changedTurns = snapshots;
            }

            return new TranscriptUpdateBatch(_currentTimeline, changedTurns, removedTurnIds);
        }

        private static void SortByRoomSequence(TranscriptTurnSnapshot[] snapshots)
        {
            for (int i = 1; i < snapshots.Length; i++)
            {
                TranscriptTurnSnapshot current = snapshots[i];
                int j = i - 1;
                while (j >= 0 && snapshots[j].RoomSequence > current.RoomSequence)
                {
                    snapshots[j + 1] = snapshots[j];
                    j--;
                }

                snapshots[j + 1] = current;
            }
        }

        private void PublishBatch(TranscriptUpdateBatch batch)
        {
            if (batch == null) return;
            if (batch.ChangedTurns.Count == 0 && batch.RemovedTurnIds.Count == 0) return;

            SafeEventInvoker.Invoke(
                Changed,
                batch,
                _logger,
                "RoomTranscriptEngine.Changed",
                LogCategory.UI);
        }

        private TranscriptCaptionSnapshot UpdatePlayerCaptionLocked(PlayerTranscriptReceived e)
        {
            TranscriptParticipantRef actor = BuildPlayerActor(e);
            string actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
            string turnId = ResolveFirstNonEmpty(e.TurnId, e.MessageId, $"caption:{actorKey}");

            _captionsByActor.TryGetValue(actorKey, out CaptionState existing);
            if (existing == null)
            {
                KeyValuePair<string, CaptionState> previousIdentity = _captionsByActor
                    .FirstOrDefault(pair => string.Equals(pair.Value.TurnId, turnId, StringComparison.Ordinal));
                if (previousIdentity.Value != null)
                {
                    existing = previousIdentity.Value;
                    _captionsByActor.Remove(previousIdentity.Key);
                }
            }

            // As for turns: later words of the same turn without the server's speaker id keep it.
            string carriedSpeakerId = existing?.Speaker?.SpeakerId;
            if (string.IsNullOrEmpty(actor.SpeakerId) && !string.IsNullOrEmpty(carriedSpeakerId) &&
                string.Equals(existing.TurnId, turnId, StringComparison.Ordinal))
                actor = new TranscriptParticipantRef(actor.Kind, actor.PlayerOrCharacterId, actor.DisplayName,
                    actor.ParticipantId, carriedSpeakerId);
            TranscriptSpeaker speaker = TranscriptSpeaker.FromParticipant(actor);
            string text = e.Text ?? string.Empty;
            if (e.Phase == TranscriptionPhase.Completed && string.IsNullOrWhiteSpace(text))
                text = existing?.Text ?? string.Empty;

            TranscriptCaptionState state = e.Phase == TranscriptionPhase.Completed
                ? TranscriptCaptionState.Completed
                : TranscriptCaptionState.Active;

            _captionsByActor[actorKey] = new CaptionState(turnId, speaker, text, state, e.Timestamp);
            return BuildCaptionSnapshotLocked();
        }

        private TranscriptCaptionSnapshot UpdateCharacterCaptionLocked(CharacterSpokenLine e)
        {
            // The line names the reply that owns it; a line without one goes to the participant's newest open reply.
            if (string.IsNullOrEmpty(e.TurnId) || !_turnsById.TryGetValue(e.TurnId, out TurnState turn))
                turn = _openCharacterTurnsByActor.Values
                    .Where(candidate => !candidate.IsCompleted)
                    .Where(candidate => string.Equals(
                        candidate.Actor.ParticipantId,
                        e.ParticipantId,
                        StringComparison.Ordinal))
                    .OrderByDescending(candidate => candidate.RoomSequence)
                    .FirstOrDefault();

            // Without a turn yet, the line still names its character, so character-filtered captions keep it.
            TranscriptParticipantRef actor = turn?.Actor ?? new TranscriptParticipantRef(
                TranscriptParticipantKind.Character,
                e.CharacterId ?? string.Empty,
                "Character",
                e.ParticipantId);
            TranscriptSpeaker speaker = TranscriptSpeaker.FromParticipant(actor);
            string actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
            // A line that names no reply gets the speaker's fallback id, which any completion for the speaker ends.
            string turnId = string.IsNullOrEmpty(e.TurnId) ? $"caption:{actorKey}" : e.TurnId;

            _captionsByActor.TryGetValue(actorKey, out CaptionState existing);
            bool continuesExistingCaption = existing != null &&
                                            !existing.IsFinal &&
                                            (string.Equals(existing.TurnId, turnId, StringComparison.Ordinal) ||
                                             IsFallbackCaptionTurnId(existing.TurnId));
            // Lines are sentences without their joining space.
            string text = continuesExistingCaption
                ? TranscriptTextMerge.Append(existing.Text, e.Text)
                : e.Text;

            _captionsByActor[actorKey] = new CaptionState(turnId, speaker, text, TranscriptCaptionState.Active,
                e.Timestamp, e.Timing);
            return BuildCaptionSnapshotLocked();
        }

        // With a turn id, a caption that names another reply stays open: one reply's completion never ends the next.
        // A fallback caption, or any caption when the completion names no reply, ends with the speaker's completion.
        private TranscriptCaptionSnapshot FinalizeCaptionsLocked(
            TranscriptSpeakerType speakerType,
            string participantId,
            TranscriptCaptionState state,
            DateTime timestamp,
            string turnId = null)
        {
            bool changed = false;

            foreach (KeyValuePair<string, CaptionState> pair in _captionsByActor.ToArray())
            {
                CaptionState caption = pair.Value;
                if (caption.Speaker?.Type != speakerType || caption.IsFinal) continue;
                if (!string.IsNullOrWhiteSpace(participantId) &&
                    !string.Equals(caption.Speaker?.ParticipantId, participantId, StringComparison.Ordinal))
                    continue;
                if (!string.IsNullOrWhiteSpace(turnId) && !IsFallbackCaptionTurnId(caption.TurnId) &&
                    !string.Equals(caption.TurnId, turnId, StringComparison.Ordinal))
                    continue;

                _captionsByActor[pair.Key] = caption.WithState(state, timestamp);
                changed = true;
            }

            return changed ? BuildCaptionSnapshotLocked() : null;
        }

        private TranscriptCaptionSnapshot BuildCaptionSnapshotLocked()
        {
            _captionCursor++;
            _currentCaptions = new TranscriptCaptionSnapshot(
                _captionCursor,
                _captionsByActor.Values
                    .OrderBy(caption => caption.UpdatedAtUtc)
                    .Select(caption => caption.ToModel())
                    .ToArray());
            return _currentCaptions;
        }

        private void PublishCaptions(TranscriptCaptionSnapshot captions)
        {
            if (captions == null) return;

            SafeEventInvoker.Invoke(
                CaptionsChanged,
                captions,
                _logger,
                "RoomTranscriptEngine.CaptionsChanged",
                LogCategory.UI);
        }

        private TranscriptTimelineSnapshot BuildTimelineLocked()
        {
            using ProfilerMarker.AutoScope _ = BuildTimelineMarker.Auto();

            if (_committedIndexDirty) RebuildCommittedIndexLocked();
            if (_activeIndexDirty) RebuildActiveIndexLocked();

            // The overlay is immutable given its inputs, so an update that changed neither side
            // republishes the same instance behind a new cursor.
            _turnIndex ??= new TurnOverlayIndex<TranscriptTurnSnapshot>(
                _committedById,
                _activeSnapshots,
                SnapshotTurnId);

            return new TranscriptTimelineSnapshot(
                _timelineCursor,
                _activeSnapshots,
                _committedSnapshots,
                _turnIndex);
        }

        /// <summary>
        ///     Rebuilds the settled half of the timeline. Only a commit, interruption, correction,
        ///     rename or removal reaches this; interim updates reuse the published array by reference.
        /// </summary>
        private void RebuildCommittedIndexLocked()
        {
            _committedIndexDirty = false;
            _turnIndex = null;

            int count = 0;
            for (int i = 0; i < _turnsInRoomOrder.Count; i++)
                if (IsCommittedState(_turnsInRoomOrder[i].State))
                    count++;

            TranscriptTurnSnapshot[] snapshots = count == 0
                ? Array.Empty<TranscriptTurnSnapshot>()
                : new TranscriptTurnSnapshot[count];
            Dictionary<string, TranscriptTurnSnapshot> byId = new(count, StringComparer.Ordinal);
            int index = 0;

            for (int i = 0; i < _turnsInRoomOrder.Count; i++)
            {
                TurnState turn = _turnsInRoomOrder[i];
                bool committed = IsCommittedState(turn.State);
                turn.IsIndexedAsCommitted = committed;
                if (!committed) continue;

                TranscriptTurnSnapshot snapshot = turn.GetSnapshot();
                snapshots[index++] = snapshot;
                byId[snapshot.TurnId] = snapshot;
            }

            _committedSnapshots = snapshots;
            _committedById = byId;
        }

        private void RebuildActiveIndexLocked()
        {
            _activeIndexDirty = false;
            _turnIndex = null;

            int count = _activeTurnStates.Count;
            if (count == 0)
            {
                _activeSnapshots = Array.Empty<TranscriptTurnSnapshot>();
                return;
            }

            var snapshots = new TranscriptTurnSnapshot[count];
            for (int i = 0; i < count; i++)
                snapshots[i] = _activeTurnStates[i].GetSnapshot();

            _activeSnapshots = snapshots;
        }

        private static TranscriptParticipantRef BuildPlayerActor(PlayerTranscriptReceived e)
        {
            // The publisher names the actor. For the local player that is the configured player id, whatever
            // speaker id the server attached.
            string actorId = !string.IsNullOrWhiteSpace(e.PlayerId)
                ? e.PlayerId
                : e.SpeakerInfo.SpeakerId;

            string displayName = !string.IsNullOrWhiteSpace(e.PlayerName)
                ? e.PlayerName
                : e.SpeakerInfo.SpeakerName;

            string participantId = !string.IsNullOrWhiteSpace(e.SpeakerInfo.ParticipantId)
                ? e.SpeakerInfo.ParticipantId
                : e.ParticipantId;

            return new TranscriptParticipantRef(
                TranscriptParticipantKind.Player,
                actorId,
                displayName,
                participantId,
                e.SpeakerInfo.SpeakerId);
        }

        private static TranscriptParticipantRef BuildPlayerActor(
            FinalUserTranscriptionReceived e,
            TranscriptParticipantRef current)
        {
            // The turn keeps the id it started with; the server's speaker id only names a turn that has none.
            string actorId = ResolveFirstNonEmpty(current.PlayerOrCharacterId, e.SpeakerId);
            string displayName = PlayerDisplayName.IsAuthored(current.DisplayName)
                ? current.DisplayName
                : !string.IsNullOrWhiteSpace(e.SpeakerName)
                    ? e.SpeakerName
                    : PlayerDisplayName.Default;

            return new TranscriptParticipantRef(
                TranscriptParticipantKind.Player,
                actorId,
                displayName,
                e.ParticipantId,
                e.SpeakerId);
        }

        private static TranscriptParticipantRef BuildCharacterActor(CharacterTranscriptReceived e)
        {
            return new TranscriptParticipantRef(
                TranscriptParticipantKind.Character,
                e.CharacterId,
                e.CharacterName,
                e.ParticipantId);
        }

        private static string BuildActorKey(TranscriptParticipantKind kind, string actorId, string participantId) =>
            !string.IsNullOrWhiteSpace(participantId)
                ? $"{kind}:participant:{participantId}"
                : !string.IsNullOrWhiteSpace(actorId)
                    ? $"{kind}:actor:{actorId}"
                    : $"{kind}:anonymous";

        private static bool IsFallbackCaptionTurnId(string turnId) =>
            !string.IsNullOrWhiteSpace(turnId) &&
            turnId.StartsWith("caption:", StringComparison.Ordinal);

        private bool IsDuplicateUpdateLocked(
            string messageId,
            TranscriptLifecycle lifecycle,
            TranscriptSegmentSourceKind sourceKind,
            string text)
        {
            if (string.IsNullOrWhiteSpace(messageId))
                return false;

            string cacheKey = BuildDuplicateCacheKey(messageId, sourceKind);
            string fingerprint = $"{lifecycle}|{text ?? string.Empty}";
            if (_lastUpdateFingerprintByMessageId.TryGetValue(cacheKey, out string lastFingerprint) &&
                string.Equals(lastFingerprint, fingerprint, StringComparison.Ordinal))
                return true;

            if (!_lastUpdateFingerprintByMessageId.ContainsKey(cacheKey))
                _updateFingerprintOrder.Enqueue(cacheKey);
            _lastUpdateFingerprintByMessageId[cacheKey] = fingerprint;

            while (_lastUpdateFingerprintByMessageId.Count > MaxFingerprintEntries &&
                   _updateFingerprintOrder.Count > 0)
            {
                string oldestKey = _updateFingerprintOrder.Dequeue();
                _lastUpdateFingerprintByMessageId.Remove(oldestKey);
            }

            return false;
        }

        private static string BuildDuplicateCacheKey(
            string messageId,
            TranscriptSegmentSourceKind sourceKind) =>
            $"{messageId?.Length ?? 0}:{messageId ?? string.Empty}|{(int)sourceKind}";

        private void ClearDuplicateFingerprintsLocked(TurnState turn)
        {
            if (turn == null) return;

            if (!string.IsNullOrWhiteSpace(turn.TurnId))
                ClearDuplicateFingerprintsForMessageLocked(turn.TurnId);

            if (!string.IsNullOrWhiteSpace(turn.DuplicateFingerprintKey))
                ClearDuplicateFingerprintsForMessageLocked(turn.DuplicateFingerprintKey);
        }

        private void ClearDuplicateFingerprintsForMessageLocked(string messageId)
        {
            foreach (TranscriptSegmentSourceKind sourceKind in TranscriptSourceKinds)
                _lastUpdateFingerprintByMessageId.Remove(BuildDuplicateCacheKey(messageId, sourceKind));
        }

        private static string ResolveCharacterTurnId(CharacterTranscriptReceived e) =>
            ResolveFirstNonEmpty(e.TurnId, e.MessageId, e.ResponseId);

        private static string ResolveFirstNonEmpty(params string[] values)
        {
            if (values == null) return string.Empty;

            foreach (string value in values)
                if (!string.IsNullOrWhiteSpace(value))
                    return value;

            return string.Empty;
        }

        private static string AppendTurnText(string existing, string incoming)
        {
            return TranscriptTextMerge.Merge(existing, incoming);
        }

        /// <summary>
        ///     Joins a turn's segments. A character reply has one segment per model round, each verbatim; rounds join
        ///     with one space unless either side already has whitespace there. A player's segments merge.
        /// </summary>
        private static string JoinSegmentText(bool isCharacter, string existing, string incoming)
        {
            if (!isCharacter) return AppendTurnText(existing, incoming);
            if (string.IsNullOrEmpty(existing)) return incoming ?? string.Empty;
            if (string.IsNullOrEmpty(incoming)) return existing;
            return char.IsWhiteSpace(existing[existing.Length - 1]) || char.IsWhiteSpace(incoming[0])
                ? existing + incoming
                : existing + " " + incoming;
        }

        private static string GetTurnDisplayTextLocked(TurnState turn)
        {
            if (turn == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(turn.ProcessedOverrideText)) return turn.ProcessedOverrideText;

            bool isCharacter = turn.Actor.Kind == TranscriptParticipantKind.Character;
            string text = string.Empty;
            foreach (SegmentState segment in turn.Segments)
                text = JoinSegmentText(isCharacter, text, segment.DisplayText);
            return text;
        }

        /// <summary>
        ///     Mutable accumulator for one turn. Every setter bumps <see cref="Version" /> and tells the
        ///     engine, which is what makes the published snapshot safe to hand out by reference: an
        ///     unchanged turn returns the same immutable snapshot on the next update.
        /// </summary>
        private sealed class TurnState
        {
            private readonly RoomTranscriptEngine _engine;
            private readonly List<SegmentState> _segments = new();
            private SegmentState _activeSegment;
            private bool _activeSegmentValid = true;
            private TranscriptParticipantRef _actor;
            private string _actorKey;
            private DateTime? _completedAtUtc;
            private DateTime _lastUpdatedAtUtc;
            private TranscriptSegmentSourceKind _primaryTextSource = TranscriptSegmentSourceKind.Unknown;
            private string _processedOverrideText = string.Empty;
            private string _responseId = string.Empty;
            private int _revision;
            private TranscriptTurnSnapshot _snapshot;
            private int _snapshotVersion = -1;
            private TranscriptTurnState _state = TranscriptTurnState.Listening;
            private int _version;
            private bool _wasInterrupted;
            private bool _wasAborted;
            private string _abortReason = string.Empty;
            private bool _isSynthesized;
            private TranscriptEntryFlags _flags;
            private bool _isIncomplete;
            private TranscriptCorrelationQuality _correlationQuality = TranscriptCorrelationQuality.Explicit;
            private string _conversationLineId = string.Empty;

            // What the voice reported of this turn. Kept out of the version: word updates arrive once per word
            // and must not republish the turn.
            private string _spokenBeforeSegment = string.Empty;
            private long? _spokenSegmentId;
            private string _spokenSegmentText = string.Empty;
            private string _spokenInSegment = string.Empty;
            private TranscriptSpokenExtent _spokenExtent;
            private string _settledSpokenText;

            public TurnState(
                RoomTranscriptEngine engine,
                string turnId,
                long roomSequence,
                TranscriptParticipantRef actor,
                DateTime startedAtUtc)
            {
                _engine = engine;
                TurnId = turnId;
                RoomSequence = roomSequence;
                _actor = actor;
                _actorKey = BuildActorKey(actor.Kind, actor.PlayerOrCharacterId, actor.ParticipantId);
                StartedAtUtc = startedAtUtc;
                _lastUpdatedAtUtc = startedAtUtc;
            }

            public string TurnId { get; }

            public long RoomSequence { get; }

            public DateTime StartedAtUtc { get; }

            public int Version => _version;

            /// <summary>Whether the turn is currently a member of the published active array.</summary>
            public bool IsIndexedAsActive { get; set; }

            /// <summary>Whether the turn was a member of the committed array when it was last built.</summary>
            public bool IsIndexedAsCommitted { get; set; }

            /// <summary>Whether the turn has left the room, after removal or a session reset.</summary>
            public bool IsRemoved { get; set; }

            public TranscriptParticipantRef Actor
            {
                get => _actor;
                set
                {
                    _actor = value;
                    _actorKey = BuildActorKey(value.Kind, value.PlayerOrCharacterId, value.ParticipantId);
                    Touch();
                }
            }

            /// <summary>Participant-scoped index key, kept in step with <see cref="Actor" />.</summary>
            public string ActorKey => _actorKey;

            public DateTime LastUpdatedAtUtc
            {
                get => _lastUpdatedAtUtc;
                set
                {
                    _lastUpdatedAtUtc = value;
                    Touch();
                }
            }

            public DateTime? CompletedAtUtc
            {
                get => _completedAtUtc;
                set
                {
                    _completedAtUtc = value;
                    Touch();
                }
            }

            public bool WasInterrupted
            {
                get => _wasInterrupted;
                set
                {
                    _wasInterrupted = value;
                    Touch();
                }
            }

            /// <summary>The completion reported the reply aborted; see <see cref="AbortReason" />.</summary>
            public bool WasAborted
            {
                get => _wasAborted;
                set
                {
                    _wasAborted = value;
                    Touch();
                }
            }

            public string AbortReason
            {
                get => _abortReason;
                set
                {
                    _abortReason = value ?? string.Empty;
                    Touch();
                }
            }

            /// <summary>The SDK closed the reply itself: a synthesized completion, or the next reply replaced it.</summary>
            public bool IsSynthesized
            {
                get => _isSynthesized;
                set
                {
                    _isSynthesized = value;
                    Touch();
                }
            }

            /// <summary>The SDK closed the turn without its normal end; see <see cref="TranscriptTurnSnapshot.IsIncomplete" />.</summary>
            public bool IsIncomplete
            {
                get => _isIncomplete;
                set
                {
                    _isIncomplete = value;
                    Touch();
                }
            }

            /// <summary>A typed turn's echo arrived; later delivery statuses are stale. Not part of the snapshot.</summary>
            public bool EchoReceived { get; set; }

            /// <summary>The text length last counted toward the history's retention limit. Not part of the snapshot.</summary>
            public int RetainedTextLength { get; set; }

            /// <summary>Conditions that qualify the content: truncation, a typed submission's unknown delivery.</summary>
            public TranscriptEntryFlags Flags
            {
                get => _flags;
                set
                {
                    _flags = value;
                    Touch();
                }
            }

            /// <summary>How a typed turn's echo was matched to it; see <see cref="TranscriptTurnSnapshot.CorrelationQuality" />.</summary>
            public TranscriptCorrelationQuality CorrelationQuality
            {
                get => _correlationQuality;
                set
                {
                    _correlationQuality = value;
                    Touch();
                }
            }

            public string ResponseId
            {
                get => _responseId;
                set
                {
                    _responseId = value;
                    Touch();
                }
            }

            public string DuplicateFingerprintKey { get; set; } = string.Empty;

            /// <summary>
            ///     The text of this reply's completed line, kept until the open reply closes; null when none. Not part
            ///     of the snapshot.
            /// </summary>
            public string LineText { get; set; }

            /// <summary>The group conversation line this reply speaks; empty when none.</summary>
            public string ConversationLineId
            {
                get => _conversationLineId;
                set
                {
                    _conversationLineId = value ?? string.Empty;
                    Touch();
                }
            }

            public string ProcessedOverrideText
            {
                get => _processedOverrideText;
                set
                {
                    _processedOverrideText = value;
                    Touch();
                }
            }

            public TranscriptTurnState State
            {
                get => _state;
                set
                {
                    _state = value;
                    Touch();
                }
            }

            public TranscriptSegmentSourceKind PrimaryTextSource
            {
                get => _primaryTextSource;
                set
                {
                    _primaryTextSource = value;
                    Touch();
                }
            }

            public int Revision
            {
                get => _revision;
                set
                {
                    _revision = value;
                    Touch();
                }
            }

            public bool IsCompleted => _completedAtUtc.HasValue;

            /// <summary>The reply started speaking or reported spoken output. Not part of the snapshot.</summary>
            public bool Spoke { get; set; }

            /// <summary>Whether the voice reported word progress for this turn.</summary>
            public bool HasWordProgress { get; private set; }

            /// <summary>Earlier segments in full, then the current segment up to its last reported word.</summary>
            public string SpokenText => TranscriptTextMerge.Append(_spokenBeforeSegment, _spokenInSegment);

            /// <summary>The spoken extent settled when the turn closed; null while it is open.</summary>
            public TranscriptSpokenExtent? SettledSpokenExtent =>
                _settledSpokenText != null ? _spokenExtent : (TranscriptSpokenExtent?)null;

            /// <summary>
            ///     Records spoken output. A new segment means the voice finished the one before it, whether or not
            ///     that one reported its last word. Output without word progress was spoken whole. A segment id
            ///     tells segments apart. Without one, continuation can only be inferred from progress: it is the
            ///     same segment only when the text repeats exactly and the reported progress has not gone
            ///     backwards. Equal text with no progress, progress that reset, or any different text all start a
            ///     new segment, even where that means the same text appears twice in <see cref="SpokenText" />.
            /// </summary>
            public void RecordSpokenOutput(long? segmentId, string segmentText, TranscriptSpokenProgress? progress)
            {
                Spoke = true;
                segmentText ??= string.Empty;
                bool sameSegment;
                if (segmentId.HasValue)
                {
                    sameSegment = segmentId == _spokenSegmentId;
                }
                else
                {
                    // No segment id: the backend always pairs one with progress, so this is a robustness path.
                    // Progress is the only reliable continuation signal here; without it there is nothing to
                    // confirm the update extends the tracked segment rather than starting an identical-looking
                    // new one, so it is never treated as a continuation.
                    sameSegment = progress.HasValue && segmentText == _spokenSegmentText &&
                                  progress.Value.SpokenText.Length >= _spokenInSegment.Length;
                }

                if (!sameSegment)
                {
                    _spokenBeforeSegment = TranscriptTextMerge.Append(_spokenBeforeSegment, _spokenSegmentText);
                    _spokenSegmentId = segmentId;
                }

                // Tracks the current segment's latest known text, so the next call's "same segment" check (and,
                // once the segment changes, what gets pushed into _spokenBeforeSegment) compares against it.
                _spokenSegmentText = segmentText;

                HasWordProgress |= progress.HasValue;
                _spokenInSegment = progress.HasValue ? progress.Value.SpokenText : segmentText;
            }

            /// <summary>Settles the final spoken extent and releases the scratch state used while open.</summary>
            public void SettleSpokenExtent(TranscriptSpokenExtent extent, string spokenText)
            {
                _spokenExtent = extent;
                _settledSpokenText = spokenText ?? string.Empty;
                _spokenBeforeSegment = string.Empty;
                _spokenSegmentText = string.Empty;
                _spokenInSegment = string.Empty;
                Touch();
            }

            public int NextSegmentIndex { get; set; } = 1;

            public IReadOnlyList<SegmentState> Segments => _segments;

            /// <summary>
            ///     Last open segment. Cached because snapshot building compares every segment against
            ///     it, which used to rescan the segment list once per segment.
            /// </summary>
            public SegmentState ActiveSegment
            {
                get
                {
                    if (_activeSegmentValid) return _activeSegment;

                    _activeSegment = null;
                    for (int i = _segments.Count - 1; i >= 0; i--)
                    {
                        if (_segments[i].IsClosed) continue;
                        _activeSegment = _segments[i];
                        break;
                    }

                    _activeSegmentValid = true;
                    return _activeSegment;
                }
            }

            public bool HasAnyText
            {
                get
                {
                    for (int i = 0; i < _segments.Count; i++)
                        if (_segments[i].HasText)
                            return true;

                    return false;
                }
            }

            public void Touch()
            {
                _version++;
                _engine.OnTurnChangedLocked(this);
            }

            public void InvalidateActiveSegment() => _activeSegmentValid = false;

            public void AddSegment(SegmentState segment)
            {
                segment.Attach(this);
                _segments.Add(segment);
                _activeSegmentValid = false;
                _lastUpdatedAtUtc = segment.UpdatedAtUtc;
                Touch();
            }

            public void RemoveSegment(SegmentState segment)
            {
                if (_segments.Remove(segment)) segment.Detach();
                _activeSegmentValid = false;
                _lastUpdatedAtUtc = _engine._utcNow();
                Touch();
            }

            /// <summary>
            ///     The segment for the reply's model round <paramref name="round" />: a later round closes the open
            ///     segment and starts its own; an unknown (0) or earlier round continues the open one.
            /// </summary>
            public SegmentState GetOrCreateCharacterSegment(
                DateTime timestamp,
                TranscriptSegmentSourceKind sourceKind,
                int round)
            {
                SegmentState segment = ActiveSegment;
                if (segment != null && round <= segment.Round) return segment;

                if (segment != null)
                {
                    if (!string.IsNullOrEmpty(segment.InterimText))
                    {
                        segment.CommittedText = TranscriptTextMerge.Merge(segment.CommittedText, segment.InterimText);
                        segment.InterimText = string.Empty;
                    }

                    segment.StoppedAtUtc = timestamp;
                    segment.IsClosed = true;
                }

                segment = new SegmentState(
                    _segments.Count == 0 ? $"character-segment-{TurnId}" : $"character-segment-{TurnId}:{round}",
                    TurnId,
                    Actor,
                    timestamp,
                    sourceKind) { Round = round };

                AddSegment(segment);
                return segment;
            }

            /// <summary>Immutable projection of this turn, rebuilt only when the turn changed.</summary>
            public TranscriptTurnSnapshot GetSnapshot()
            {
                if (_snapshot != null && _snapshotVersion == _version) return _snapshot;

                _snapshot = BuildSnapshot();
                _snapshotVersion = _version;
                return _snapshot;
            }

            private TranscriptTurnSnapshot BuildSnapshot()
            {
                bool completed = IsCompleted;
                SegmentState active = ActiveSegment;

                TranscriptSegmentSnapshot[] segments = _segments.Count == 0
                    ? Array.Empty<TranscriptSegmentSnapshot>()
                    : new TranscriptSegmentSnapshot[_segments.Count];
                for (int i = 0; i < _segments.Count; i++)
                    segments[i] = _segments[i].GetSnapshot(TurnId, completed);

                string committedText = _processedOverrideText ?? string.Empty;
                string interimText = string.Empty;

                if (string.IsNullOrWhiteSpace(_processedOverrideText))
                {
                    bool isCharacter = _actor.Kind == TranscriptParticipantKind.Character;
                    for (int i = 0; i < _segments.Count; i++)
                    {
                        SegmentState segment = _segments[i];
                        if (ReferenceEquals(segment, active) && !segment.IsClosed)
                        {
                            committedText = JoinSegmentText(isCharacter, committedText, segment.StableDisplayText);
                            interimText = segment.InterimText ?? string.Empty;
                        }
                        else
                        {
                            committedText = JoinSegmentText(isCharacter, committedText, segment.DisplayText);
                        }
                    }
                }

                TranscriptLifecycle lifecycle = completed
                    ? TranscriptLifecycle.Completed
                    : string.IsNullOrWhiteSpace(interimText)
                        ? TranscriptLifecycle.Stable
                        : TranscriptLifecycle.Streaming;

                return new TranscriptTurnSnapshot(
                    TurnId,
                    RoomSequence,
                    _actor,
                    StartedAtUtc,
                    _lastUpdatedAtUtc,
                    _completedAtUtc,
                    lifecycle,
                    committedText,
                    interimText,
                    _wasInterrupted,
                    segments,
                    _responseId,
                    conversationTargetCharacterId: null,
                    state: _state,
                    primaryTextSource: _primaryTextSource,
                    revision: _revision,
                    // The extent settles when the turn closes; while open it is unknown, not guessed from
                    // in-flight word progress, which an interruption can still cut short before its next word.
                    spokenText: _settledSpokenText ?? string.Empty,
                    spokenExtent: _settledSpokenText != null ? _spokenExtent : TranscriptSpokenExtent.Unknown,
                    wasAborted: _wasAborted,
                    abortReason: _abortReason,
                    isSynthesized: _isSynthesized,
                    flags: _flags,
                    correlationQuality: _correlationQuality,
                    isIncomplete: _isIncomplete,
                    conversationLineId: _conversationLineId);
            }
        }

        private sealed class CaptionState
        {
            public CaptionState(
                string turnId,
                TranscriptSpeaker speaker,
                string text,
                TranscriptCaptionState state,
                DateTime updatedAtUtc,
                TranscriptCaptionTiming timing = TranscriptCaptionTiming.SpeechActivity)
            {
                TurnId = turnId ?? string.Empty;
                Speaker = speaker;
                Text = text ?? string.Empty;
                State = state;
                UpdatedAtUtc = updatedAtUtc;
                Timing = timing;
            }

            public string TurnId { get; }
            public TranscriptSpeaker Speaker { get; }
            public string Text { get; }
            public TranscriptCaptionState State { get; }
            public DateTime UpdatedAtUtc { get; }
            public TranscriptCaptionTiming Timing { get; }
            public bool IsFinal => State == TranscriptCaptionState.Completed ||
                                   State == TranscriptCaptionState.Interrupted;

            public CaptionState WithState(TranscriptCaptionState state, DateTime timestamp) =>
                new(TurnId, Speaker, Text, state, timestamp, Timing);

            public CaptionState WithSpeaker(TranscriptSpeaker speaker) =>
                new(TurnId, speaker, Text, State, UpdatedAtUtc, Timing);

            public TranscriptCaption ToModel() => new(TurnId, Speaker, Text, State, UpdatedAtUtc, Timing);
        }

        /// <summary>
        ///     Mutable accumulator for one segment. Mutations bump the owning turn so the turn's cached
        ///     snapshot is invalidated together with this segment's own cached projection.
        /// </summary>
        private sealed class SegmentState
        {
            private TranscriptParticipantRef _actor;
            private bool _isClosed;
            private string _committedText = string.Empty;
            private string _interimText = string.Empty;
            private TranscriptLifecycle _lifecycle = TranscriptLifecycle.Streaming;
            private bool _canStartNewSubsegment;
            private TurnState _owner;
            private string _processedOverrideText = string.Empty;
            private TranscriptSegmentSnapshot _snapshot;
            private bool _snapshotTurnCompleted;
            private int _snapshotVersion = -1;
            private TranscriptSegmentSourceKind _sourceKind;
            private DateTime? _stoppedAtUtc;
            private DateTime _updatedAtUtc;
            private int _version;

            public SegmentState(
                string segmentId,
                string sourceSessionId,
                TranscriptParticipantRef actor,
                DateTime startedAtUtc,
                TranscriptSegmentSourceKind sourceKind)
            {
                SegmentId = segmentId;
                SourceSessionId = sourceSessionId;
                _actor = actor;
                StartedAtUtc = startedAtUtc;
                _updatedAtUtc = startedAtUtc;
                _sourceKind = sourceKind;
            }

            public string SegmentId { get; }

            public string SourceSessionId { get; }

            /// <summary>The model round of a character reply this segment holds; 0 when not known.</summary>
            public int Round { get; set; }

            public DateTime StartedAtUtc { get; }

            public TranscriptParticipantRef Actor
            {
                get => _actor;
                set
                {
                    _actor = value;
                    Touch();
                }
            }

            public string CommittedText
            {
                get => _committedText;
                set
                {
                    _committedText = value;
                    Touch();
                }
            }

            public string InterimText
            {
                get => _interimText;
                set
                {
                    _interimText = value;
                    Touch();
                }
            }

            public string ProcessedOverrideText
            {
                get => _processedOverrideText;
                set
                {
                    _processedOverrideText = value;
                    Touch();
                }
            }

            public DateTime UpdatedAtUtc
            {
                get => _updatedAtUtc;
                set
                {
                    _updatedAtUtc = value;
                    Touch();
                }
            }

            public DateTime? StoppedAtUtc
            {
                get => _stoppedAtUtc;
                set
                {
                    _stoppedAtUtc = value;
                    Touch();
                }
            }

            public TranscriptLifecycle Lifecycle
            {
                get => _lifecycle;
                set
                {
                    _lifecycle = value;
                    Touch();
                }
            }

            public TranscriptSegmentSourceKind SourceKind
            {
                get => _sourceKind;
                set
                {
                    _sourceKind = value;
                    Touch();
                }
            }

            public bool CanStartNewSubsegment
            {
                get => _canStartNewSubsegment;
                set
                {
                    _canStartNewSubsegment = value;
                    Touch();
                }
            }

            public bool IsClosed
            {
                get => _isClosed;
                set
                {
                    _isClosed = value;
                    _owner?.InvalidateActiveSegment();
                    Touch();
                }
            }

            public bool HasStableText => !string.IsNullOrWhiteSpace(StableDisplayText);

            public bool HasText => !string.IsNullOrWhiteSpace(DisplayText);

            public string StableDisplayText => !string.IsNullOrWhiteSpace(_processedOverrideText)
                ? _processedOverrideText
                : _committedText ?? string.Empty;

            public string DisplayText
            {
                get
                {
                    if (!string.IsNullOrWhiteSpace(_processedOverrideText) &&
                        string.IsNullOrWhiteSpace(_interimText))
                        return _processedOverrideText;

                    if (string.IsNullOrWhiteSpace(_committedText)) return _interimText ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(_interimText)) return StableDisplayText;

                    return TranscriptTextMerge.Merge(StableDisplayText, _interimText);
                }
            }

            public void Attach(TurnState owner) => _owner = owner;

            public void Detach() => _owner = null;

            public TranscriptLifecycle GetLifecycle(bool turnCompleted)
            {
                if (turnCompleted) return TranscriptLifecycle.Completed;
                if (!string.IsNullOrWhiteSpace(_interimText)) return TranscriptLifecycle.Streaming;
                return TranscriptLifecycle.Stable;
            }

            public TranscriptSegmentSnapshot GetSnapshot(string turnId, bool turnCompleted)
            {
                if (_snapshot != null && _snapshotVersion == _version && _snapshotTurnCompleted == turnCompleted)
                    return _snapshot;

                _snapshot = new TranscriptSegmentSnapshot(
                    SegmentId,
                    turnId,
                    _actor,
                    _committedText,
                    _interimText,
                    _processedOverrideText,
                    StartedAtUtc,
                    _updatedAtUtc,
                    _stoppedAtUtc,
                    GetLifecycle(turnCompleted),
                    _sourceKind);
                _snapshotVersion = _version;
                _snapshotTurnCompleted = turnCompleted;
                return _snapshot;
            }

            private void Touch()
            {
                _version++;
                _owner?.Touch();
            }
        }
    }
}
