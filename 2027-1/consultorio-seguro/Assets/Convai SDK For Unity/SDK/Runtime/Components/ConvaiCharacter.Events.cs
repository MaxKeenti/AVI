using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        /// <summary>
        ///     Whether <see cref="ReportUnrunActionsOnce" /> has already reported that this
        ///     character's action commands had nowhere to go. Once per character, per the SDK's
        ///     log-once rule for unusable setups.
        /// </summary>
        private bool _reportedUnrunActions;

        // While disabled: the ready signal this character missed, handled when it is enabled again.
        private SubscriptionToken _readyWhileDisabledToken;
        private CharacterReady? _readyWhileDisabled;

        private void SubscribeToEvents()
        {
            StopWatchingSessionWhileDisabled();
            if (EventHub != null)
            {
                _spokenLineToken = EventHub.Subscribe<CharacterSpokenLine>(HandleSpokenLine);
                _speechStateToken = EventHub.Subscribe<CharacterSpeechStateChanged>(OnSpeechStateChanged);
                _characterReadyToken = EventHub.Subscribe<CharacterReady>(OnCharacterReadyReceived);
                _turnCompletedToken = EventHub.Subscribe<CharacterTurnCompleted>(OnCharacterTurnCompleted);
                _actionReceivedToken = EventHub.Subscribe<CharacterActionReceived>(OnCharacterActionReceived);
                _narrativeSectionChangedToken = EventHub.Subscribe<NarrativeSectionChanged>(HandleNarrativeSectionChanged);
                _conversationTargetToken = EventHub.Subscribe<ConversationTargetChanged>(OnConversationTargetChanged);
            }
            else
                Logger?.Warning("EventHub is null - cannot subscribe to events");

            if (SessionEvents != null) SessionEvents.OnSessionStateChanged += OnSessionStateChangedInternal;
        }

        private void UnsubscribeFromEvents()
        {
            if (EventHub != null)
            {
                if (_spokenLineToken != default) EventHub.Unsubscribe(_spokenLineToken);
                if (_speechStateToken != default) EventHub.Unsubscribe(_speechStateToken);
                if (_characterReadyToken != default) EventHub.Unsubscribe(_characterReadyToken);
                if (_turnCompletedToken != default) EventHub.Unsubscribe(_turnCompletedToken);
                if (_actionReceivedToken != default) EventHub.Unsubscribe(_actionReceivedToken);
                if (_narrativeSectionChangedToken != default) EventHub.Unsubscribe(_narrativeSectionChangedToken);
                if (_conversationTargetToken != default) EventHub.Unsubscribe(_conversationTargetToken);
            }

            _spokenLineToken = default;
            _speechStateToken = default;
            _characterReadyToken = default;
            _turnCompletedToken = default;
            _actionReceivedToken = default;
            _narrativeSectionChangedToken = default;
            _conversationTargetToken = default;

            if (SessionEvents != null) SessionEvents.OnSessionStateChanged -= OnSessionStateChangedInternal;
            StopWatchingSessionWhileDisabled();
        }

        /// <summary>
        ///     A disabled character keeps its room seat but hears no events, so it still follows that seat: a session
        ///     that ends clears what belonged to it, and a ready signal is kept for when the character is enabled.
        /// </summary>
        private void WatchSessionWhileDisabled()
        {
            if (SessionEvents != null)
            {
                SessionEvents.OnSessionStateChanged -= OnSessionStateChangedWhileDisabled;
                SessionEvents.OnSessionStateChanged += OnSessionStateChangedWhileDisabled;
            }

            if (EventHub != null && _readyWhileDisabledToken == default)
                _readyWhileDisabledToken = EventHub.Subscribe<CharacterReady>(e =>
                {
                    if (IsReadySignalForThisCharacter(e)) _readyWhileDisabled = e;
                });
        }

        private void StopWatchingSessionWhileDisabled()
        {
            if (SessionEvents != null) SessionEvents.OnSessionStateChanged -= OnSessionStateChangedWhileDisabled;
            if (EventHub != null && _readyWhileDisabledToken != default) EventHub.Unsubscribe(_readyWhileDisabledToken);
            _readyWhileDisabledToken = default;
        }

        private void OnSessionStateChangedWhileDisabled(SessionStateChanged e)
        {
            if (e.NewState != SessionState.Disconnected && e.NewState != SessionState.Error) return;

            _readyWhileDisabled = null;
            ResetSessionScopedState();
        }

        private void HandleReadySignalMissedWhileDisabled()
        {
            if (_readyWhileDisabled is not CharacterReady ready) return;

            _readyWhileDisabled = null;
            OnCharacterReadyReceived(ready);
        }

        private void OnSessionStateChangedInternal(SessionStateChanged e)
        {
            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{_characterName}] Session state changed: {e.OldState} -> {e.NewState}");

            if (e.NewState == SessionState.Disconnected || e.NewState == SessionState.Error)
                ResetSessionScopedState();

            // The character can be ready first: the room manager holds Connected until the room has
            // connected, and bot-ready may arrive before that. What the ready handler staged was not
            // sent then, because nothing is sent outside a conversation, so it is sent now.
            if (e.NewState == SessionState.Connected && IsCharacterReady)
            {
                try
                {
                    FlushPendingContextUpdates();
                    FlushPendingNarrativeDesign();
                }
                catch (Exception exception)
                {
                    // This runs inside the room's Connected announcement; a throw here would keep
                    // it from the listeners after this character.
                    if (Logger?.IsEnabled(LogLevel.Error) == true)
                        Logger?.Error($"[{_characterName}] Sending pending updates on connect failed: {exception.Message}");
                }
            }
        }

        private void ResetSessionScopedState()
        {
            IsCharacterReady = false;
            _isSpeaking = false;
            EndActionSession();
            ClearPendingRuntimeActionStateUpdates();
            ClearEnvironmentSnapshotAtConnect();

            _dynamicContextTracker.StageCanonicalResync();

            MarkPendingNarrativeReplayAfterDisconnect();
        }

        private bool IsReadySignalForThisCharacter(CharacterReady e) =>
            (string.IsNullOrWhiteSpace(e.CharacterSessionId) ||
             string.Equals(CharacterSessionId, e.CharacterSessionId, StringComparison.Ordinal)) &&
            (MatchesCharacterIdentity(e.CharacterId) || MatchesCharacterIdentity(e.ParticipantId));

        private void OnCharacterReadyReceived(CharacterReady e)
        {
            if (!IsReadySignalForThisCharacter(e)) return;

            if (Logger?.IsEnabled(LogLevel.Info) == true)
                Logger?.Info($"[{_characterName}] Received character ready signal");
            IsCharacterReady = true;
            SeedAllWorldObjectTrackedState();
            MarkPendingSceneMetadataSync();
            StageActionConfigSyncIfBackendIsMissingTargets();
            FlushPendingContextUpdates();
            FlushPendingNarrativeDesign();
        }

        /// <summary>
        ///     Sends what this character kept while another character was the conversation target, or while the
        ///     conversation was moving, once the move ends with this character as the target: confirmed to it, or
        ///     refused while it still had the conversation.
        /// </summary>
        private void OnConversationTargetChanged(ConversationTargetChanged e)
        {
            if (e.Phase == ConversationTargetChangePhase.Requested || !IsInConversation) return;

            MultiCharacterRoomSession session = CurrentRoomSession;
            CharacterRoomMembership membership = session?.FindByCharacter(this);
            // A refused move names the character it was for; the conversation stays with the room's target.
            string target = e.Phase == ConversationTargetChangePhase.Confirmed
                ? e.MembershipId
                : session?.ActiveMembershipId;
            if (membership == null ||
                !string.Equals(membership.MembershipId, target, StringComparison.Ordinal))
                return;

            FlushPendingContextUpdates();
            FlushPendingNarrativeDesign();
        }

        /// <summary>
        ///     Raises <see cref="OnSpokenLine" /> once for each line of this character's reply as it is spoken.
        /// </summary>
        /// <remarks>
        ///     Lines come from <see cref="CharacterSpokenLine" />, one per sentence, published only once the
        ///     character is speaking. The reply's streamed text (<see cref="CharacterTranscriptReceived" />) is
        ///     not used: it runs ahead of the voice, and part of it is never spoken when the player interrupts.
        ///     Matched on the participant the transport stamps on the packet, with the character id as a second
        ///     key.
        /// </remarks>
        private void HandleSpokenLine(CharacterSpokenLine e)
        {
            if (e.IsEmpty) return;
            if (!MatchesCharacterIdentity(e.ParticipantId) && !MatchesCharacterIdentity(e.CharacterId)) return;

            SafeEventInvoker.Invoke(
                OnSpokenLine,
                e.Text,
                Logger,
                "ConvaiCharacter.OnSpokenLine",
                LogCategory.Character);
        }

        private void OnSpeechStateChanged(CharacterSpeechStateChanged e)
        {
            if (!MatchesCharacterIdentity(e.CharacterId)) return;

            _isSpeaking = e.IsSpeaking;

            if (e.IsSpeaking)
            {
                SafeEventInvoker.Invoke(
                    OnSpeechStarted,
                    Logger,
                    "ConvaiCharacter.OnSpeechStarted",
                    LogCategory.Character);
            }
            else
            {
                SafeEventInvoker.Invoke(
                    OnSpeechStopped,
                    Logger,
                    "ConvaiCharacter.OnSpeechStopped",
                    LogCategory.Character);
            }
        }

        private void OnCharacterTurnCompleted(CharacterTurnCompleted e)
        {
            if (!MatchesCharacterIdentity(e.CharacterId) && !MatchesCharacterIdentity(e.ParticipantId)) return;

            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug(
                    $"[{_characterName}] Turn completed (interrupted={e.WasInterrupted}, aborted={e.WasAborted})");
            SafeEventInvoker.Invoke(
                OnTurnCompleted,
                e.WasCutShort,
                Logger,
                "ConvaiCharacter.OnTurnCompleted",
                LogCategory.Character);
        }

        private void OnCharacterActionReceived(CharacterActionReceived e)
        {
            if (!MatchesCharacterIdentity(e.CharacterId)) return;

            ReportUnrunActionsOnce(e.Actions);

            SafeEventInvoker.Invoke(
                OnActionsReceived,
                e.Actions,
                Logger,
                "ConvaiCharacter.OnActionsReceived",
                LogCategory.Character);
        }

        /// <summary>
        ///     Reports, once per character, the one action-setup mistake that otherwise produces no
        ///     symptom whatsoever: the Convai Character offered an action, the backend decided to
        ///     perform it, and nothing in the project is set up to run it — so the command is
        ///     received and silently dropped.
        /// </summary>
        /// <remarks>
        ///     This is the authoritative check, and the only one that can be made truthfully: unlike
        ///     the authoring-time <see cref="Convai.Runtime.Actions.ConvaiActionConfigValidator" />
        ///     pass, it does not guess from component presence but observes that no handler exists on
        ///     either supported path — this character's <see cref="OnActionsReceived" /> (a
        ///     <see cref="Convai.Runtime.Actions.ConvaiActionDispatcher" /> or a per-character custom
        ///     script subscribes here) or the room-wide
        ///     <c>ConvaiManager.Events.OnCharacterActionReceived</c>. An empty batch is skipped: the
        ///     backend uses it as an explicit no-op, so nothing was lost.
        /// </remarks>
        private void ReportUnrunActionsOnce(IReadOnlyList<ConvaiActionCommand> actions)
        {
            if (_reportedUnrunActions) return;
            if (actions == null || actions.Count == 0) return;
            if (OnActionsReceived != null) return;
            // EventsOrNull, never the public Events: that property builds the facades and throws
            // when initialization has not finished, and this check must never be able to disturb
            // delivery of the batch it is reporting on.
            if (_deps?.Manager?.EventsOrNull?.HasCharacterActionSubscribers == true) return;

            _reportedUnrunActions = true;
            if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                $"[{_characterName}] Received {actions.Count} action command(s) but nothing is set up " +
                "to run them, so they were ignored. Add the Convai Action Runner component to " +
                "this Convai Character, or handle ConvaiCharacter.OnActionsReceived (this character) " +
                "or ConvaiManager.Events.OnCharacterActionReceived (every character) in your own " +
                "code. Reported once per character.");
        }

        /// <summary>
        ///     Whether an event's character id or participant id names this character. In a roster room
        ///     the room's seat for that id decides; otherwise the character id, or a participant mapped
        ///     to it. Character modules filter their events through this so they agree with the character.
        /// </summary>
        internal bool MatchesCharacterIdentity(string participantIdOrCharacterId)
        {
            if (string.IsNullOrWhiteSpace(participantIdOrCharacterId) || string.IsNullOrWhiteSpace(CharacterId))
                return false;

            if (AgentRegistry is IMultiCharacterSessionRegistry multiRegistry &&
                multiRegistry.CurrentMultiCharacterSession is { } multiSession)
            {
                CharacterRoomMembership membership = multiSession.Resolve(
                    null,
                    participantIdOrCharacterId,
                    participantIdOrCharacterId);
                membership ??= multiSession.FindUniqueByCharacterId(participantIdOrCharacterId);
                return membership != null && ReferenceEquals(membership.Character, this);
            }

            if (string.Equals(participantIdOrCharacterId, CharacterId, StringComparison.OrdinalIgnoreCase))
                return true;

            if (AgentRegistry == null) return false;

            if (AgentRegistry.TryGetParticipantId(CharacterId, out string mappedParticipantId) &&
                !string.IsNullOrWhiteSpace(mappedParticipantId) &&
                string.Equals(mappedParticipantId, participantIdOrCharacterId, StringComparison.OrdinalIgnoreCase))
                return true;

            return AgentRegistry.TryGetCharacterByParticipantId(participantIdOrCharacterId,
                       out IConvaiCharacterAgent agent) &&
                   agent != null &&
                   string.Equals(agent.CharacterId, CharacterId, StringComparison.OrdinalIgnoreCase);
        }
    }
}
