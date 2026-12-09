using System;
using System.ComponentModel;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Participant;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;
using Convai.Runtime.Core;

namespace Convai.Runtime.Facades
{
    /// <summary>
    ///     Canonical typed reactive event facade exposed from <c>ConvaiManager.Events</c>.
    /// </summary>
    /// <remarks>
    ///     Use this for code-driven reactions to room, session, narrative, and runtime domain events. It raises no
    ///     transcript text: use <c>ConvaiManager.Transcripts</c> for what was said (history, entry state, captions)
    ///     and <c>ConvaiCharacter.OnSpokenLine</c> for each line a character speaks.
    ///     For inspector-driven designer workflows, use the relay components in <c>Convai.Runtime.Events</c>.
    /// </remarks>
    public sealed class ConvaiEvents : IDisposable
    {
        private SubscriptionToken _actionReceivedToken;
        private SubscriptionToken _blendshapeTurnStatsToken;
        private SubscriptionToken _characterEmotionToken;
        private SubscriptionToken _characterReadyToken;
        private SubscriptionToken _characterSpeechToken;
        private SubscriptionToken _characterTurnCompletedToken;
        private SubscriptionToken _characterToolCallToken;
        private SubscriptionToken _characterAudioPlaybackToken;
        private SubscriptionToken _characterTurnPlaybackCompletedToken;
        private SubscriptionToken _conversationAvailabilityToken;
        private SubscriptionToken _conversationTargetToken;
        private SubscriptionToken _interactionCreatedToken;
        private bool _isDisposed;
        private SubscriptionToken _llmNoResponseToken;
        private SubscriptionToken _micMuteToken;
        private SubscriptionToken _moderationResponseToken;
        private SubscriptionToken _narrativeSectionChangedToken;
        private SubscriptionToken _participantConnectedToken;
        private SubscriptionToken _participantDisconnectedToken;
        private SubscriptionToken _playerSpeakingToken;
        private ConvaiRoomManager _room;
        private SubscriptionToken _roomOwnershipRebindToken;
        private SubscriptionToken _roomRosterToken;
        private SubscriptionToken _serverCommandResultToken;
        private SubscriptionToken _sessionEndingToken;
        private SubscriptionToken _awaitingReplyToken;
        private SubscriptionToken _runtimeBackgroundStateToken;
        private SubscriptionToken _sessionErrorToken;

        private SubscriptionToken _sessionStateToken;
        private SubscriptionToken _usageLimitReachedToken;
        private SubscriptionToken _userIdleWarningToken;
        private SubscriptionToken _userIdleTimeoutToken;
        private SubscriptionToken _vadSttStateToken;

        internal ConvaiEvents(IEventHub eventHub)
        {
            Hub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
            Subscribe();
        }

        /// <summary>
        ///     Subscribe-only access to the event hub, for typed events this facade does not mirror. Only the SDK
        ///     publishes.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Advanced)]
        public IEventSubscriberHub Raw => Hub;

        internal IEventHub Hub { get; }

        /// <summary>
        ///     Detaches this facade from the event hub. Called by the SDK when the runtime shuts
        ///     down; games do not need to call it.
        /// </summary>
        /// <remarks>Safe to call more than once.</remarks>
        public void Dispose()
        {
            if (_isDisposed) return;

            BindRoom(null);
            Unsubscribe();
            _isDisposed = true;
        }

        /// <summary>Raised whenever session state changes.</summary>
        public event Action<SessionStateChanged> OnSessionStateChanged;

        /// <summary>Raised when a room connection succeeds.</summary>
        public event Action OnConnected;

        /// <summary>Raised when a room disconnects.</summary>
        public event Action OnDisconnected;

        /// <summary>Raised when a lifecycle/session error occurs.</summary>
        public event Action<SessionError> OnSessionError;

        /// <summary>Raised when character speaking state changes.</summary>
        public event Action<CharacterSpeechStateChanged> OnCharacterSpeechStateChanged;

        /// <summary>Raised when character emotion changes.</summary>
        public event Action<CharacterEmotionChanged> OnCharacterEmotionChanged;

        /// <summary>Raised when a character is ready.</summary>
        public event Action<CharacterReady> OnCharacterReady;

        /// <summary>Raised when character turn completes.</summary>
        public event Action<CharacterTurnCompleted> OnCharacterTurnCompleted;

        /// <summary>
        ///     Raised when a character's reply calls a tool: the model asked for it, it is running, it is still
        ///     running (MCP tools), or it returned.
        /// </summary>
        public event Action<CharacterToolCallChanged> OnCharacterToolCallChanged;

        /// <summary>
        ///     Raised when the character's audio starts or stops being heard. A stop is not the end of a reply,
        ///     which can pause and resume; <see cref="OnCharacterTurnPlaybackCompleted" /> is. On WebGL it marks
        ///     only the character's audio stream starting and stopping.
        /// </summary>
        public event Action<CharacterAudioPlaybackStateChanged> OnCharacterAudioPlaybackStateChanged;

        /// <summary>
        ///     Raised once for each reply that played audio, when the reply is complete and its audio has stopped:
        ///     the player has heard it to the end. Use it to wait for the end of a reply, for example before
        ///     opening the microphone. Not raised on WebGL; there, use <see cref="OnCharacterTurnCompleted" />.
        /// </summary>
        public event Action<CharacterTurnPlaybackCompleted> OnCharacterTurnPlaybackCompleted;

        /// <summary>Raised when player speaking state changes.</summary>
        public event Action<PlayerSpeakingStateChanged> OnPlayerSpeakingStateChanged;

        /// <summary>Raised when local microphone mute state changes.</summary>
        public event Action<MicMuteChanged> OnMicMuteChanged;

        /// <summary>Raised when participant joins the room.</summary>
        public event Action<ParticipantInfo> OnParticipantJoined;

        /// <summary>Raised when participant leaves the room.</summary>
        public event Action<ParticipantInfo> OnParticipantLeft;

        /// <summary>Raised when narrative section changes.</summary>
        public event Action<NarrativeSectionChanged> OnNarrativeSectionChanged;

        /// <summary>Raised when a usage quota is exhausted.</summary>
        public event Action<UsageLimitReached> OnUsageLimitReached;

        /// <summary>Raised when the backend warns user is idle.</summary>
        public event Action<UserIdleWarningReceived> OnUserIdleWarningReceived;

        /// <summary>
        ///     Raised when the local deadline from the latest server idle-warning countdown elapses.
        ///     This is not an authoritative transport-disconnected signal.
        /// </summary>
        public event Action<UserIdleTimeoutElapsed> OnUserIdleTimeoutElapsed;

        /// <summary>
        ///     Raised when the server is about to end a character's session (for example
        ///     <c>idle_timeout</c>). In a single-character room the room disconnects right after.
        /// </summary>
        public event Action<SessionEndingReceived> OnSessionEndingReceived;

        /// <summary>Raised after an application background policy is applied or removed.</summary>
        public event Action<RuntimeBackgroundStateChanged> OnRuntimeBackgroundStateChanged;

        /// <summary>Raised when the backend returns ordered structured actions for a character turn.</summary>
        public event Action<CharacterActionReceived> OnCharacterActionReceived;

        /// <summary>
        ///     Whether anything is subscribed to <see cref="OnCharacterActionReceived" />, i.e.
        ///     whether some project code handles action commands room-wide. Read by
        ///     <c>ConvaiCharacter</c> so it can tell the difference between "a script elsewhere is
        ///     running these commands" and "nothing anywhere is", and only report the second.
        /// </summary>
        internal bool HasCharacterActionSubscribers => OnCharacterActionReceived != null;

        /// <summary>Raised when content moderation evaluates user input.</summary>
        public event Action<ModerationResponseReceived> OnModerationResponseReceived;

        /// <summary>Raised when the backend LLM explicitly decides not to respond.</summary>
        public event Action<LlmNoResponseReceived> OnLlmNoResponseReceived;

        /// <summary>Raised when backend creates a new interaction for the active character conversation.</summary>
        public event Action<InteractionCreated> OnInteractionCreated;

        /// <summary>Raised when turn-level blendshape statistics are received from the backend.</summary>
        public event Action<BlendshapeTurnStatsReceived> OnBlendshapeTurnStatsReceived;

        /// <summary>
        ///     Raised when the backend Voice Activity Detection (VAD) or Speech-to-Text (STT)
        ///     gating state changes, indicating if the pipeline is currently listening.
        /// </summary>
        public event Action<VadSttStateChanged> OnVadSttStateChanged;

        /// <summary>Raised when room ownership rebinding is evaluated or consumed by room lifecycle logic.</summary>
        public event Action<RoomOwnershipRebindStateChanged> OnRoomOwnershipRebindStateChanged;

        /// <summary>
        ///     Raised as the conversation moves from one character in a multi-character room to
        ///     another: once when the move is sent, once when the service acknowledges it, and once
        ///     if it is refused.
        /// </summary>
        /// <remarks>
        ///     The first two are a round trip apart, and everything the service does because of the
        ///     move arrives between them. Use <c>Requested</c> to show the player something at once.
        /// </remarks>
        public event Action<ConversationTargetChanged> OnConversationTargetChanged;

        /// <summary>
        ///     Raised when the answer to "can the player talk right now" changes for the character
        ///     they are addressing.
        /// </summary>
        /// <remarks>
        ///     This is what a chat field or a microphone button should react to. A connected room
        ///     does not mean the addressed character has been announced by the service yet, and a
        ///     message sent in that gap reaches nobody.
        /// </remarks>
        public event Action<ConversationAvailabilityChanged> OnConversationAvailabilityChanged;

        /// <summary>
        ///     Raised when a connected room's roster is edited during play — a character joined, a
        ///     character left, or the edit was refused.
        /// </summary>
        public event Action<RoomRosterChanged> OnRoomRosterChanged;

        /// <summary>
        ///     Raised for every server answer to a command the client sent: narrative triggers, context and
        ///     scene updates, toggles, interrupts, and messages the server could not read.
        /// </summary>
        public event Action<ServerCommandResultReceived> OnServerCommandResultReceived;

        /// <summary>
        ///     Raised on the main thread when <c>ConvaiManager.ConnectionQuality</c> changes, including back to
        ///     <see cref="ConnectionQuality.Unknown" /> when the session ends.
        /// </summary>
        public event Action<ConnectionQuality> OnConnectionQualityChanged;

        /// <summary>Raised on the main thread when <c>ConvaiManager.IsAwaitingReply</c> changes.</summary>
        public event Action<bool> OnAwaitingReplyChanged;

        /// <summary>Forwards the room's live readings. Passing <c>null</c> detaches from the current room.</summary>
        internal void BindRoom(ConvaiRoomManager room)
        {
            if (ReferenceEquals(_room, room) || (_isDisposed && room != null)) return;

            if (_room != null) _room.ConnectionQualityChanged -= HandleConnectionQualityChanged;

            _room = room;
            if (_room == null) return;

            _room.ConnectionQualityChanged += HandleConnectionQualityChanged;
        }

        private void HandleConnectionQualityChanged(ConnectionQuality quality) =>
            SafeEventInvoker.Invoke(
                OnConnectionQualityChanged,
                quality,
                null,
                "ConvaiEvents.OnConnectionQualityChanged",
                LogCategory.Events);

        private void HandleAwaitingReplyChanged(AwaitingReplyChanged e) =>
            SafeEventInvoker.Invoke(
                OnAwaitingReplyChanged,
                e.IsAwaiting,
                null,
                "ConvaiEvents.OnAwaitingReplyChanged",
                LogCategory.Events);

        private void Subscribe()
        {
            _sessionStateToken = Raw.Subscribe<SessionStateChanged>(HandleSessionStateChanged);
            _participantConnectedToken = Raw.Subscribe<ParticipantConnected>(HandleParticipantConnected);
            _participantDisconnectedToken = Raw.Subscribe<ParticipantDisconnected>(HandleParticipantDisconnected);


            _characterSpeechToken = Raw.Subscribe<CharacterSpeechStateChanged>(HandleCharacterSpeechStateChanged);
            _characterEmotionToken = Raw.Subscribe<CharacterEmotionChanged>(HandleCharacterEmotionChanged);
            _characterReadyToken = Raw.Subscribe<CharacterReady>(HandleCharacterReady);
            _characterTurnCompletedToken = Raw.Subscribe<CharacterTurnCompleted>(HandleCharacterTurnCompleted);
            _characterToolCallToken = Raw.Subscribe<CharacterToolCallChanged>(HandleCharacterToolCallChanged);
            _characterAudioPlaybackToken =
                Raw.Subscribe<CharacterAudioPlaybackStateChanged>(HandleCharacterAudioPlaybackStateChanged);
            _characterTurnPlaybackCompletedToken =
                Raw.Subscribe<CharacterTurnPlaybackCompleted>(HandleCharacterTurnPlaybackCompleted);
            _playerSpeakingToken = Raw.Subscribe<PlayerSpeakingStateChanged>(HandlePlayerSpeakingStateChanged);
            _micMuteToken = Raw.Subscribe<MicMuteChanged>(HandleMicMuteChanged);
            _narrativeSectionChangedToken = Raw.Subscribe<NarrativeSectionChanged>(HandleNarrativeSectionChanged);
            _usageLimitReachedToken = Raw.Subscribe<UsageLimitReached>(HandleUsageLimitReached);
            _userIdleWarningToken = Raw.Subscribe<UserIdleWarningReceived>(HandleUserIdleWarningReceived);
            _userIdleTimeoutToken = Raw.Subscribe<UserIdleTimeoutElapsed>(HandleUserIdleTimeoutElapsed);
            _runtimeBackgroundStateToken =
                Raw.Subscribe<RuntimeBackgroundStateChanged>(HandleRuntimeBackgroundStateChanged);
            _actionReceivedToken = Raw.Subscribe<CharacterActionReceived>(HandleActionReceived);
            _moderationResponseToken = Raw.Subscribe<ModerationResponseReceived>(HandleModerationResponse);
            _llmNoResponseToken = Raw.Subscribe<LlmNoResponseReceived>(HandleLlmNoResponseReceived);
            _interactionCreatedToken = Raw.Subscribe<InteractionCreated>(HandleInteractionCreated);
            _blendshapeTurnStatsToken = Raw.Subscribe<BlendshapeTurnStatsReceived>(HandleBlendshapeTurnStatsReceived);
            _vadSttStateToken = Raw.Subscribe<VadSttStateChanged>(HandleVadSttStateChanged);
            _roomOwnershipRebindToken =
                Raw.Subscribe<RoomOwnershipRebindStateChanged>(HandleRoomOwnershipRebindStateChanged);
            _conversationTargetToken = Raw.Subscribe<ConversationTargetChanged>(HandleConversationTargetChanged);
            _conversationAvailabilityToken =
                Raw.Subscribe<ConversationAvailabilityChanged>(HandleConversationAvailabilityChanged);
            _roomRosterToken = Raw.Subscribe<RoomRosterChanged>(HandleRoomRosterChanged);
            _sessionErrorToken = Raw.Subscribe<SessionError>(HandleSessionError);
            _serverCommandResultToken =
                Raw.Subscribe<ServerCommandResultReceived>(HandleServerCommandResultReceived);
            _sessionEndingToken = Raw.Subscribe<SessionEndingReceived>(HandleSessionEndingReceived);
            _awaitingReplyToken = Raw.Subscribe<AwaitingReplyChanged>(HandleAwaitingReplyChanged);
        }

        private void Unsubscribe()
        {
            if (_sessionStateToken != default) Raw.Unsubscribe(_sessionStateToken);
            if (_participantConnectedToken != default) Raw.Unsubscribe(_participantConnectedToken);
            if (_participantDisconnectedToken != default) Raw.Unsubscribe(_participantDisconnectedToken);
            if (_characterSpeechToken != default) Raw.Unsubscribe(_characterSpeechToken);
            if (_characterEmotionToken != default) Raw.Unsubscribe(_characterEmotionToken);
            if (_characterReadyToken != default) Raw.Unsubscribe(_characterReadyToken);
            if (_characterTurnCompletedToken != default) Raw.Unsubscribe(_characterTurnCompletedToken);
            if (_characterToolCallToken != default) Raw.Unsubscribe(_characterToolCallToken);
            if (_characterAudioPlaybackToken != default) Raw.Unsubscribe(_characterAudioPlaybackToken);
            if (_characterTurnPlaybackCompletedToken != default)
                Raw.Unsubscribe(_characterTurnPlaybackCompletedToken);
            if (_playerSpeakingToken != default) Raw.Unsubscribe(_playerSpeakingToken);
            if (_micMuteToken != default) Raw.Unsubscribe(_micMuteToken);
            if (_narrativeSectionChangedToken != default) Raw.Unsubscribe(_narrativeSectionChangedToken);
            if (_usageLimitReachedToken != default) Raw.Unsubscribe(_usageLimitReachedToken);
            if (_userIdleWarningToken != default) Raw.Unsubscribe(_userIdleWarningToken);
            if (_userIdleTimeoutToken != default) Raw.Unsubscribe(_userIdleTimeoutToken);
            if (_runtimeBackgroundStateToken != default) Raw.Unsubscribe(_runtimeBackgroundStateToken);
            if (_actionReceivedToken != default) Raw.Unsubscribe(_actionReceivedToken);
            if (_moderationResponseToken != default) Raw.Unsubscribe(_moderationResponseToken);
            if (_llmNoResponseToken != default) Raw.Unsubscribe(_llmNoResponseToken);
            if (_interactionCreatedToken != default) Raw.Unsubscribe(_interactionCreatedToken);
            if (_blendshapeTurnStatsToken != default) Raw.Unsubscribe(_blendshapeTurnStatsToken);
            if (_vadSttStateToken != default) Raw.Unsubscribe(_vadSttStateToken);
            if (_roomOwnershipRebindToken != default) Raw.Unsubscribe(_roomOwnershipRebindToken);
            if (_conversationTargetToken != default) Raw.Unsubscribe(_conversationTargetToken);
            if (_conversationAvailabilityToken != default) Raw.Unsubscribe(_conversationAvailabilityToken);
            if (_roomRosterToken != default) Raw.Unsubscribe(_roomRosterToken);
            if (_sessionErrorToken != default) Raw.Unsubscribe(_sessionErrorToken);
            if (_serverCommandResultToken != default) Raw.Unsubscribe(_serverCommandResultToken);
            if (_sessionEndingToken != default) Raw.Unsubscribe(_sessionEndingToken);
            if (_awaitingReplyToken != default) Raw.Unsubscribe(_awaitingReplyToken);

            _sessionStateToken = default;
            _participantConnectedToken = default;
            _participantDisconnectedToken = default;
            _characterSpeechToken = default;
            _characterEmotionToken = default;
            _characterReadyToken = default;
            _characterTurnCompletedToken = default;
            _characterToolCallToken = default;
            _characterAudioPlaybackToken = default;
            _characterTurnPlaybackCompletedToken = default;
            _playerSpeakingToken = default;
            _micMuteToken = default;
            _narrativeSectionChangedToken = default;
            _usageLimitReachedToken = default;
            _userIdleWarningToken = default;
            _userIdleTimeoutToken = default;
            _runtimeBackgroundStateToken = default;
            _actionReceivedToken = default;
            _moderationResponseToken = default;
            _llmNoResponseToken = default;
            _interactionCreatedToken = default;
            _blendshapeTurnStatsToken = default;
            _vadSttStateToken = default;
            _roomOwnershipRebindToken = default;
            _conversationTargetToken = default;
            _conversationAvailabilityToken = default;
            _roomRosterToken = default;
            _sessionErrorToken = default;
            _serverCommandResultToken = default;
            _sessionEndingToken = default;
            _awaitingReplyToken = default;
        }

        private void HandleSessionStateChanged(SessionStateChanged e)
        {
            SafeEventInvoker.Invoke(
                OnSessionStateChanged,
                e,
                null,
                "ConvaiEvents.OnSessionStateChanged",
                LogCategory.Events);

            switch (e.NewState)
            {
                case SessionState.Connected
                    when e.OldState == SessionState.Connecting || e.OldState == SessionState.Reconnecting:
                    SafeEventInvoker.Invoke(OnConnected, null, "ConvaiEvents.OnConnected", LogCategory.Events);
                    break;
                case SessionState.Disconnected when e.OldState != SessionState.Disconnected:
                    SafeEventInvoker.Invoke(OnDisconnected, null, "ConvaiEvents.OnDisconnected", LogCategory.Events);
                    break;
            }
        }

        private void HandleParticipantConnected(ParticipantConnected e) =>
            SafeEventInvoker.Invoke(
                OnParticipantJoined,
                e.Participant,
                null,
                "ConvaiEvents.OnParticipantJoined",
                LogCategory.Events);

        private void HandleParticipantDisconnected(ParticipantDisconnected e) =>
            SafeEventInvoker.Invoke(
                OnParticipantLeft,
                e.Participant,
                null,
                "ConvaiEvents.OnParticipantLeft",
                LogCategory.Events);

        private void HandleCharacterSpeechStateChanged(CharacterSpeechStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnCharacterSpeechStateChanged,
                e,
                null,
                "ConvaiEvents.OnCharacterSpeechStateChanged",
                LogCategory.Events);

        private void HandleCharacterEmotionChanged(CharacterEmotionChanged e) =>
            SafeEventInvoker.Invoke(
                OnCharacterEmotionChanged,
                e,
                null,
                "ConvaiEvents.OnCharacterEmotionChanged",
                LogCategory.Events);

        private void HandleCharacterReady(CharacterReady e) =>
            SafeEventInvoker.Invoke(
                OnCharacterReady,
                e,
                null,
                "ConvaiEvents.OnCharacterReady",
                LogCategory.Events);

        private void HandleCharacterTurnCompleted(CharacterTurnCompleted e) =>
            SafeEventInvoker.Invoke(
                OnCharacterTurnCompleted,
                e,
                null,
                "ConvaiEvents.OnCharacterTurnCompleted",
                LogCategory.Events);

        private void HandleCharacterToolCallChanged(CharacterToolCallChanged e) =>
            SafeEventInvoker.Invoke(
                OnCharacterToolCallChanged,
                e,
                null,
                "ConvaiEvents.OnCharacterToolCallChanged",
                LogCategory.Events);

        private void HandleCharacterAudioPlaybackStateChanged(CharacterAudioPlaybackStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnCharacterAudioPlaybackStateChanged,
                e,
                null,
                "ConvaiEvents.OnCharacterAudioPlaybackStateChanged",
                LogCategory.Events);

        private void HandleCharacterTurnPlaybackCompleted(CharacterTurnPlaybackCompleted e) =>
            SafeEventInvoker.Invoke(
                OnCharacterTurnPlaybackCompleted,
                e,
                null,
                "ConvaiEvents.OnCharacterTurnPlaybackCompleted",
                LogCategory.Events);

        private void HandlePlayerSpeakingStateChanged(PlayerSpeakingStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnPlayerSpeakingStateChanged,
                e,
                null,
                "ConvaiEvents.OnPlayerSpeakingStateChanged",
                LogCategory.Events);

        private void HandleMicMuteChanged(MicMuteChanged e) =>
            SafeEventInvoker.Invoke(
                OnMicMuteChanged,
                e,
                null,
                "ConvaiEvents.OnMicMuteChanged",
                LogCategory.Events);

        private void HandleVadSttStateChanged(VadSttStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnVadSttStateChanged,
                e,
                null,
                "ConvaiEvents.OnVadSttStateChanged",
                LogCategory.Events);

        private void HandleNarrativeSectionChanged(NarrativeSectionChanged e) =>
            SafeEventInvoker.Invoke(
                OnNarrativeSectionChanged,
                e,
                null,
                "ConvaiEvents.OnNarrativeSectionChanged",
                LogCategory.Events);

        private void HandleUsageLimitReached(UsageLimitReached e) =>
            SafeEventInvoker.Invoke(
                OnUsageLimitReached,
                e,
                null,
                "ConvaiEvents.OnUsageLimitReached",
                LogCategory.Events);

        private void HandleUserIdleWarningReceived(UserIdleWarningReceived e) =>
            SafeEventInvoker.Invoke(
                OnUserIdleWarningReceived,
                e,
                null,
                "ConvaiEvents.OnUserIdleWarningReceived",
                LogCategory.Events);

        private void HandleUserIdleTimeoutElapsed(UserIdleTimeoutElapsed e) =>
            SafeEventInvoker.Invoke(
                OnUserIdleTimeoutElapsed,
                e,
                null,
                "ConvaiEvents.OnUserIdleTimeoutElapsed",
                LogCategory.Events);

        private void HandleSessionEndingReceived(SessionEndingReceived e) =>
            SafeEventInvoker.Invoke(
                OnSessionEndingReceived,
                e,
                null,
                "ConvaiEvents.OnSessionEndingReceived",
                LogCategory.Events);

        private void HandleRuntimeBackgroundStateChanged(RuntimeBackgroundStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnRuntimeBackgroundStateChanged,
                e,
                null,
                "ConvaiEvents.OnRuntimeBackgroundStateChanged",
                LogCategory.Events);

        private void HandleActionReceived(CharacterActionReceived e) =>
            SafeEventInvoker.Invoke(
                OnCharacterActionReceived,
                e,
                null,
                "ConvaiEvents.OnCharacterActionReceived",
                LogCategory.Events);

        private void HandleModerationResponse(ModerationResponseReceived e) =>
            SafeEventInvoker.Invoke(
                OnModerationResponseReceived,
                e,
                null,
                "ConvaiEvents.OnModerationResponseReceived",
                LogCategory.Events);

        private void HandleLlmNoResponseReceived(LlmNoResponseReceived e) =>
            SafeEventInvoker.Invoke(
                OnLlmNoResponseReceived,
                e,
                null,
                "ConvaiEvents.OnLlmNoResponseReceived",
                LogCategory.Events);

        private void HandleInteractionCreated(InteractionCreated e) =>
            SafeEventInvoker.Invoke(
                OnInteractionCreated,
                e,
                null,
                "ConvaiEvents.OnInteractionCreated",
                LogCategory.Events);

        private void HandleBlendshapeTurnStatsReceived(BlendshapeTurnStatsReceived e) =>
            SafeEventInvoker.Invoke(
                OnBlendshapeTurnStatsReceived,
                e,
                null,
                "ConvaiEvents.OnBlendshapeTurnStatsReceived",
                LogCategory.Events);

        private void HandleRoomOwnershipRebindStateChanged(RoomOwnershipRebindStateChanged e) =>
            SafeEventInvoker.Invoke(
                OnRoomOwnershipRebindStateChanged,
                e,
                null,
                "ConvaiEvents.OnRoomOwnershipRebindStateChanged",
                LogCategory.Events);

        private void HandleConversationTargetChanged(ConversationTargetChanged e) =>
            SafeEventInvoker.Invoke(
                OnConversationTargetChanged,
                e,
                null,
                "ConvaiEvents.OnConversationTargetChanged",
                LogCategory.Events);

        private void HandleConversationAvailabilityChanged(ConversationAvailabilityChanged e) =>
            SafeEventInvoker.Invoke(
                OnConversationAvailabilityChanged,
                e,
                null,
                "ConvaiEvents.OnConversationAvailabilityChanged",
                LogCategory.Events);

        private void HandleRoomRosterChanged(RoomRosterChanged e) =>
            SafeEventInvoker.Invoke(
                OnRoomRosterChanged,
                e,
                null,
                "ConvaiEvents.OnRoomRosterChanged",
                LogCategory.Events);

        private void HandleServerCommandResultReceived(ServerCommandResultReceived e) =>
            SafeEventInvoker.Invoke(
                OnServerCommandResultReceived,
                e,
                null,
                "ConvaiEvents.OnServerCommandResultReceived",
                LogCategory.Events);

        private void HandleSessionError(SessionError e) =>
            SafeEventInvoker.Invoke(OnSessionError, e, null, "ConvaiEvents.OnSessionError", LogCategory.Events);
    }
}
