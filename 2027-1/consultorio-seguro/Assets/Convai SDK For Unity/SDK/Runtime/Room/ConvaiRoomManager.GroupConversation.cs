using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager : IGroupConversationAudio, IGroupConversationSender
    {
        private const float GroupConversationFadeSeconds = 0.1f;

        /// <summary>
        ///     The reason on context held while a group conversation starts. It is no connection problem: the
        ///     session's start sends what each member held.
        /// </summary>
        internal const string GroupConversationStartingReason = "group_conversation_starting";

        // Why the policy refuses a command, after "<command> is not sent in a group conversation, ".
        private const string ServerDecidesWhoSpeaks =
            "where the server decides who speaks; use ConvaiGroupConversation.SendSceneEventAsync to make characters react.";
        private const string ReachesOnlyTheTarget = "where it would reach only the conversation target.";
        private const string PushToTalkOwnsSpeechRecognition =
            "where push-to-talk alone opens and closes speech recognition.";

        private bool _groupConversationInterruptWarned;

        // What a group conversation refused or downgraded, each warned of once: refused commands by name, and the
        // characters whose context asked to be answered.
        private readonly HashSet<string> _groupConversationWarnings = new(StringComparer.Ordinal);

        // Dispatchers the session turned Cancel On User Speech off on; the session's end turns it back on.
        private readonly List<ConvaiActionDispatcher> _groupConversationCancelOnSpeechRestores = new();

        // The track manager the session's re-silence hook is attached to; a new composition brings a new one.
        private AudioTrackManager _groupConversationAudioTrackManager;

        // Initial dynamic info kept in context, by membership. Outside a group conversation the server keeps a
        // connect's initial info as static text, which no replacement drops; a group connect sends none, and a
        // character-context-update cannot set static text, so the room puts it back in front of each replacement.
        private readonly Dictionary<string, string> _groupConversationKeptContext = new(StringComparer.Ordinal);

        // Members whose initial dynamic info needs no more sending: sent once each is ready, carried by a replacement,
        // or given up on.
        private readonly HashSet<string> _groupConversationContextSeeded = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingGroupContextSeed> _groupConversationContextSeeds = new(StringComparer.Ordinal);

        private sealed class PendingGroupContextSeed
        {
            public readonly string EnvelopeId = Guid.NewGuid().ToString();
            public ConvaiDynamicContextUpdate Update;
            public CharacterRoomMembership Membership;
            public int Attempts;
            public double RetryAt;
        }

        private SubscriptionToken _groupConversationReadyToken;

        /// <summary>The group conversation of this room; null outside group mode and once the room disconnects.</summary>
        internal GroupConversationSession GroupConversationSession { get; private set; }

        /// <summary>Raised with the session when a group-mode connect succeeds, and with null when it ends.</summary>
        internal event Action<GroupConversationSession> GroupConversationSessionChanged;

        /// <summary>
        ///     Where this room is in group mode. Connect and configuration rules apply from
        ///     <see cref="GroupConversationPhase.Connecting" />; turn and send rules need
        ///     <see cref="GroupConversationPhase.Active" />, which a simulated session attached offline also is.
        /// </summary>
        internal GroupConversationPhase GroupConversationPhase =>
            GroupConversationSession != null ? GroupConversationPhase.Active
            : ActiveGroupConversationRequest != null || _roomConnectionRuntimeAdapter?.ConnectingGroupConversation != null
                ? GroupConversationPhase.Connecting
                : GroupConversationPhase.None;

        /// <summary>The room has a group conversation session, live or simulated.</summary>
        internal bool IsGroupConversationActive => GroupConversationPhase == GroupConversationPhase.Active;

        /// <summary>The source that makes a multi-character connect a group conversation; the scene's enabled
        /// group conversation component registers itself here while it is bound to this room.</summary>
        internal IGroupConversationConnectSource GroupConversationConnectSource
        {
            get => _roomConnectionRuntimeAdapter?.GroupConversationSource;
            set => ConnectionRuntime.GroupConversationSource = value;
        }

        // The session is the simulator's, attached while the room has no connection. The simulator ticks it; the
        // room never sends through it, and letting go of it ends it as a live session ends.
        private bool _groupConversationSessionSimulated;

        /// <summary>
        ///     Makes a simulated conversation this room's while the room has no connection, so its listeners follow it
        ///     as they follow a live one. A connect or a disconnect lets go of it.
        /// </summary>
        internal bool TryAttachSimulatedGroupConversationSession(GroupConversationSession session)
        {
            if (session == null || IsConnected || IsGroupConversationRoom || GroupConversationSession != null ||
                CurrentState == Convai.Domain.DomainEvents.Session.SessionState.Connecting)
                return false;

            GroupConversationSession = session;
            _groupConversationSessionSimulated = true;
            RaiseGroupConversationSessionChanged(session);
            return true;
        }

        internal void DetachSimulatedGroupConversationSession(GroupConversationSession session)
        {
            if (!_groupConversationSessionSimulated || !ReferenceEquals(GroupConversationSession, session)) return;

            _groupConversationSessionSimulated = false;
            GroupConversationSession = null;
            // Open lines end before listeners let go, as they do for a live session.
            session.Dispose();
            RaiseGroupConversationSessionChanged(null);
        }

        /// <summary>
        ///     Whether this room is a group conversation, from the start of its connect until it disconnects. The room
        ///     reports Connected before <see cref="GroupConversationSession" /> exists, and group rules apply from then.
        ///     A simulated session belongs to an offline room, which is no group room.
        /// </summary>
        internal bool IsGroupConversationRoom =>
            GroupConversationPhase != GroupConversationPhase.None && !_groupConversationSessionSimulated;

        // Runs at the end of RecordConnectionSuccess, once ActiveGroupConversationRequest is set.
        internal void StartGroupConversationSession()
        {
            if (ActiveGroupConversationRequest == null) return;

            DetachSimulatedGroupConversationSession(GroupConversationSession);
            MultiCharacterRoomSession room = CurrentMultiCharacterSession;
            if (room == null)
            {
                ConvaiLogger.Error("Group conversation connected without a character roster; it will not start.",
                    LogCategory.SDK);
                return;
            }

            IReadOnlyList<CharacterRoomMembership> memberships = room.Characters;
            var members = new List<GroupMember>(memberships.Count);
            foreach (CharacterRoomMembership membership in memberships)
                members.Add(new GroupMember(membership.MembershipId, membership.CharacterId,
                    membership.Character as ConvaiCharacter));

            foreach (CharacterRoomMembership membership in memberships)
            {
                IConvaiCharacterAgent character = membership.Character;
                if (character != null && character.InitialDynamicInfoKeepInContext &&
                    !string.IsNullOrWhiteSpace(character.InitialDynamicInfoText))
                    _groupConversationKeptContext[membership.MembershipId] = character.InitialDynamicInfoText;
            }
            // Register before the session, so a final member's context is sent before client-ready starts the group.
            if (_eventHub != null) _groupConversationReadyToken = _eventHub.Subscribe<CharacterReady>(OnGroupMemberReady);
            KeepGroupMemberActionsThroughPlayerSpeech(members);
            var session = new GroupConversationSession(room.RoomSessionId, members, this, this, _eventHub, _logger,
                memberContextReady: IsGroupMemberContextReady);
            GroupConversationSession = session;
            session.PlayerUtterance += ObserveGroupPlayerUtterance;
            RTVIHandler handler = RtvHandler;
            if (handler != null) handler.GroupConversationGate = session;
            _groupConversationAudioTrackManager = _audioTrackManager;
            if (_groupConversationAudioTrackManager != null)
                _groupConversationAudioTrackManager.CharacterAudioRegistered += ReapplyGroupConversationSilence;

            // Listeners attach first, so they also see the Started that seeding readiness can raise.
            RaiseGroupConversationSessionChanged(session);

            // Each member's initial dynamic info goes to that member alone, once it is ready; the connect sent none.
            foreach (CharacterRoomMembership membership in memberships)
                if (membership.Status == CharacterRoomStatus.Ready)
                    SeedGroupMemberContext(session, membership);

            // Members ready before the session existed kept their context: it was flushed while the room was still
            // connecting, or held as a non-target command. Send it now as character-context-update.
            foreach (GroupMember member in members)
                if (member.Character != null) member.Character.DynamicContext.Flush();

            // Ready members reported before the session existed; seed their context before starting the conversation.
            foreach (CharacterRoomMembership membership in memberships)
                if (membership.Status == CharacterRoomStatus.Ready)
                    session.NotifyMemberReady(membership.MembershipId);
        }

        // Runs wherever ActiveGroupConversationRequest is cleared.
        internal void EndGroupConversationSession()
        {
            GroupConversationSession session = GroupConversationSession;
            if (session == null) return;

            if (_groupConversationSessionSimulated)
            {
                DetachSimulatedGroupConversationSession(session);
                return;
            }

            GroupConversationSession = null;
            if (_groupConversationReadyToken != default) _eventHub?.Unsubscribe(_groupConversationReadyToken);
            _groupConversationReadyToken = default;
            _groupConversationKeptContext.Clear();
            _groupConversationContextSeeded.Clear();
            _groupConversationContextSeeds.Clear();
            RTVIHandler handler = RtvHandler;
            if (handler != null) handler.GroupConversationGate = null;
            if (_groupConversationAudioTrackManager != null)
                _groupConversationAudioTrackManager.CharacterAudioRegistered -= ReapplyGroupConversationSilence;
            _groupConversationAudioTrackManager = null;
            foreach (ConvaiActionDispatcher dispatcher in _groupConversationCancelOnSpeechRestores)
                if (dispatcher != null) dispatcher.CancelOnUserSpeech = true;
            _groupConversationCancelOnSpeechRestores.Clear();
            session.Dispose();
            RaiseGroupConversationSessionChanged(null);
        }

        // U-3: a press stops speech only. A dispatcher that cancels actions when the player speaks would stop a
        // member's running walk on every press.
        private void KeepGroupMemberActionsThroughPlayerSpeech(IReadOnlyList<GroupMember> members)
        {
            foreach (GroupMember member in members)
            {
                ConvaiActionDispatcher dispatcher =
                    member.Character != null ? member.Character.GetComponent<ConvaiActionDispatcher>() : null;
                if (dispatcher == null || !dispatcher.CancelOnUserSpeech) continue;

                dispatcher.CancelOnUserSpeech = false;
                _groupConversationCancelOnSpeechRestores.Add(dispatcher);
                _logger?.Warning($"'{member.Character.CharacterName}': Cancel On User Speech is turned off for the " +
                                 "group conversation, where push-to-talk stops speech only.");
            }
        }

        // The server resolving a press settles its release too, so a lost answer to the release does not hold the
        // next press until the commit times out. One that comes before the release is committed changes nothing.
        private void ObserveGroupPlayerUtterance(PlayerUtterancePayload utterance)
        {
            string pressId = utterance?.PressId;
            if (string.IsNullOrEmpty(pressId)) return;

            // Nobody answers the newest press, released: the wait for a reply ends, and the press's late final
            // transcript finds no turn open to start it again.
            GroupConversationSession group = GroupConversationSession;
            if (utterance.Mode == "none" && group != null && group.ActivePressId == null && group.IsNewestPress(pressId))
                _awaitingReplyTracker?.Reset();

            PushToTalk.CompleteGroupPress(pressId,
                utterance.Reason == "empty-transcript" ? PttCommitStatus.Empty : PttCommitStatus.Committed);
        }

        /// <summary>
        ///     The conversation-mode policy: what this room does with <paramref name="command" />. Refusals and
        ///     target-only warnings apply from the start of a group connect; a broadcast needs the session. Outside
        ///     group mode every command is sent.
        /// </summary>
        internal GroupConversationCommandMode GroupConversationModeFor(GroupConversationCommand command)
        {
            GroupConversationCommandMode mode = GroupConversationRule(command).Mode;
            bool applies = mode == GroupConversationCommandMode.Broadcast
                ? IsGroupConversationActive
                : IsGroupConversationRoom;
            return applies ? mode : GroupConversationCommandMode.Send;
        }

        /// <summary>The session that carries <paramref name="command" /> while the policy broadcasts it; null otherwise.</summary>
        internal GroupConversationSession GroupConversationBroadcastFor(GroupConversationCommand command) =>
            GroupConversationModeFor(command) == GroupConversationCommandMode.Broadcast ? GroupConversationSession : null;

        // Each command's mode in a group conversation, with the name and reason its warning gives. A command that
        // makes the target speak is refused because the server decides who speaks. Contract v0.1 has no per-member
        // template keys or scene metadata, so those reach only the target.
        private static (GroupConversationCommandMode Mode, string What, string Reason) GroupConversationRule(
            GroupConversationCommand command) => command switch
        {
            GroupConversationCommand.NarrativeTrigger =>
                (GroupConversationCommandMode.Refuse, "trigger-message", ServerDecidesWhoSpeaks),
            GroupConversationCommand.VisionTrigger =>
                (GroupConversationCommandMode.Refuse, "vision-trigger", ServerDecidesWhoSpeaks),
            GroupConversationCommand.TypedText => (GroupConversationCommandMode.Refuse, "Typed text",
                "which accepts player input through push-to-talk only; use push-to-talk."),
            GroupConversationCommand.TtsToggle =>
                (GroupConversationCommandMode.Refuse, "tts-toggle", ReachesOnlyTheTarget),
            GroupConversationCommand.RespondModeUpdate =>
                (GroupConversationCommandMode.Refuse, "respond-mode-update", ReachesOnlyTheTarget),
            GroupConversationCommand.SttToggle =>
                (GroupConversationCommandMode.Refuse, "stt-toggle", PushToTalkOwnsSpeechRecognition),
            GroupConversationCommand.ForceUserStoppedSpeaking => (GroupConversationCommandMode.Refuse,
                "force-user-stopped-speaking", PushToTalkOwnsSpeechRecognition),
            GroupConversationCommand.SceneMetadata =>
                (GroupConversationCommandMode.WarnTargetOnly, "scene metadata updates", null),
            GroupConversationCommand.TemplateKeys =>
                (GroupConversationCommandMode.WarnTargetOnly, "template keys", null),
            GroupConversationCommand.ActionFeedback => (GroupConversationCommandMode.Broadcast, null, null),
            GroupConversationCommand.ObjectState => (GroupConversationCommandMode.Broadcast, null, null),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null)
        };

        /// <summary>Whether the policy refuses <paramref name="command" />, warning once per command when it does.</summary>
        private bool RefuseInGroupConversation(GroupConversationCommand command)
        {
            if (GroupConversationModeFor(command) != GroupConversationCommandMode.Refuse) return false;

            (_, string what, string reason) = GroupConversationRule(command);
            if (_groupConversationWarnings.Add(what))
                _logger?.Warning($"{what} is not sent in a group conversation, {reason}");
            return true;
        }

        /// <summary>
        ///     Warns once per character when the policy sends <paramref name="command" /> to the target only and
        ///     <paramref name="character" /> is not the target: it keeps the change until it is, which in a group
        ///     conversation it seldom becomes.
        /// </summary>
        private void WarnTargetOnlyInGroupConversation(GroupConversationCommand command, IConvaiCharacterAgent character)
        {
            if (GroupConversationModeFor(command) != GroupConversationCommandMode.WarnTargetOnly || character == null ||
                TryRouteCommand(CurrentMultiCharacterSession, character, out _)) return;

            string what = GroupConversationRule(command).What;
            if (!_groupConversationWarnings.Add(what + ":" + character.CharacterId)) return;

            _logger?.Warning($"'{character.CharacterName}': {what} reach only the conversation target in a group " +
                             "conversation; this character gets them only once it is the target.");
        }

        // Sends a member's initial dynamic info to it alone, once: the seat must be ready for the server to apply it.
        private void SeedGroupMemberContext(GroupConversationSession group, CharacterRoomMembership membership)
        {
            IConvaiCharacterAgent character = membership?.Character;
            if (character == null || string.IsNullOrWhiteSpace(character.InitialDynamicInfoText) ||
                _groupConversationContextSeeded.Contains(membership.MembershipId) ||
                _groupConversationContextSeeds.ContainsKey(membership.MembershipId)) return;

            var seed = new PendingGroupContextSeed
            {
                Membership = membership,
                Update = new ConvaiDynamicContextUpdate(character.InitialDynamicInfoText, ConvaiContextUpdateMode.Append,
                    ConvaiRespondMode.Silent, updateId: Guid.NewGuid().ToString("N"))
            };
            _groupConversationContextSeeds.Add(membership.MembershipId, seed);
            SendGroupContextSeed(group, seed, UnityEngine.Time.unscaledTimeAsDouble);
        }

        private bool IsGroupMemberContextReady(string membershipId)
        {
            IConvaiCharacterAgent character = CurrentMultiCharacterSession?.FindByMembershipId(membershipId)?.Character;
            return character == null || string.IsNullOrWhiteSpace(character.InitialDynamicInfoText) ||
                   _groupConversationContextSeeded.Contains(membershipId);
        }

        internal void RetryGroupContextSeeds(double now)
        {
            GroupConversationSession group = GroupConversationSession;
            if (group == null || _groupConversationContextSeeds.Count == 0) return;
            foreach (PendingGroupContextSeed seed in new List<PendingGroupContextSeed>(_groupConversationContextSeeds.Values))
                if (now >= seed.RetryAt) SendGroupContextSeed(group, seed, now);
        }

        private void SendGroupContextSeed(GroupConversationSession group, PendingGroupContextSeed seed, double now)
        {
            CharacterRoomMembership membership = seed.Membership;
            if (_groupConversationContextSeeded.Contains(membership.MembershipId))
            {
                _groupConversationContextSeeds.Remove(membership.MembershipId);
                group.NotifyMemberReady(membership.MembershipId);
                return;
            }

            seed.Attempts++;
            IConvaiOperation<ServerCommandResult> operation = SendCharacterContext(group, membership.MembershipId,
                membership.Character, seed.Update, seed.EnvelopeId, out Task sent);
            ServerCommandStatus? unsent = ServerCommandResult.UnsentStatus(operation);
            // The transport can still fail the send after its first await: the member stays unready, and the seed
            // is not tried again, until the send completes.
            if (!unsent.HasValue && !sent.IsCompleted)
            {
                seed.RetryAt = double.PositiveInfinity;
                _ = SettleGroupContextSeedAsync(group, seed, operation, sent);
                return;
            }

            SettleGroupContextSeed(group, seed, unsent, now, sentLater: false);
        }

        private async Task SettleGroupContextSeedAsync(GroupConversationSession group, PendingGroupContextSeed seed,
            IConvaiOperation<ServerCommandResult> operation, Task sent)
        {
            // A failed send completes the operation, and the session logs it.
            await sent;

            // The session's end dropped its seeds: a later session's members are not this send's to make ready.
            if (!ReferenceEquals(GroupConversationSession, group)) return;
            SettleGroupContextSeed(group, seed, ServerCommandResult.UnsentStatus(operation),
                UnityEngine.Time.unscaledTimeAsDouble, sentLater: true);
        }

        private void SettleGroupContextSeed(GroupConversationSession group, PendingGroupContextSeed seed,
            ServerCommandStatus? unsent, double now, bool sentLater)
        {
            CharacterRoomMembership membership = seed.Membership;
            // A refusal is final: the text is over the data limit or cannot be serialized.
            if (unsent.HasValue && unsent != ServerCommandStatus.Refused && seed.Attempts < 3)
            {
                seed.RetryAt = now + 1d;
                return;
            }

            if (unsent == ServerCommandStatus.Refused)
            {
                // Every replacement would carry the kept text, and be refused too.
                _groupConversationKeptContext.Remove(membership.MembershipId);
                _logger?.Warning($"'{membership.Character.CharacterName}': Initial Dynamic Info is over the group " +
                                 "data limit or could not be serialized, and was not sent " +
                                 $"({Encoding.UTF8.GetByteCount(seed.Update.Text)} bytes). Shorten it.");
            }
            else if (unsent.HasValue)
                _logger?.Warning($"'{membership.Character.CharacterName}': Initial Dynamic Info was not sent: the " +
                                 "room was not connected after three attempts.");

            // Sent or given up on, the member's context no longer holds the start.
            _groupConversationContextSeeds.Remove(membership.MembershipId);
            _groupConversationContextSeeded.Add(membership.MembershipId);
            // A first attempt settled at once is counted by its caller, which reports the member ready after seeding.
            if (seed.Attempts > 1 || sentLater) group.NotifyMemberReady(membership.MembershipId);
        }

        // The session's only readiness feed for a member that becomes ready after the session is created: seeds the
        // member's context, then reports it. A seed still in flight leaves it unready until it settles.
        private void OnGroupMemberReady(CharacterReady ready)
        {
            GroupConversationSession group = GroupConversationSession;
            if (group == null) return;

            string membershipId = ready.MembershipId;
            if (!group.TryGetMember(membershipId, out _) &&
                !group.TryGetMembershipIdByCharacterId(ready.CharacterId, out membershipId)) return;

            MultiCharacterRoomSession room = CurrentMultiCharacterSession;
            if (room != null) SeedGroupMemberContext(group, room.FindByMembershipId(membershipId));
            group.NotifyMemberReady(membershipId);
        }

        // A replacement or a reset would drop the member's kept initial info: it is put back in front, and a reset
        // that removes static text forgets it, as the server does with static text outside a group conversation.
        private ConvaiDynamicContextUpdate WithKeptInitialContext(string membershipId, ConvaiDynamicContextUpdate update)
        {
            if (!_groupConversationKeptContext.TryGetValue(membershipId, out string kept)) return update;

            if (update.Mode == ConvaiContextUpdateMode.Reset && update.RemoveStatic)
            {
                _groupConversationKeptContext.Remove(membershipId);
                return update;
            }

            string text;
            if (update.Mode == ConvaiContextUpdateMode.Reset) text = kept;
            else if (update.Mode == ConvaiContextUpdateMode.Replace && update.Text != null)
                text = update.Text.Length == 0 ? kept : kept + "\n" + update.Text;
            else return update;

            return new ConvaiDynamicContextUpdate(text, ConvaiContextUpdateMode.Replace, update.Reaction,
                currentAttentionObject: update.CurrentAttentionObject, updateId: update.UpdateId,
                actionConfig: update.ActionConfig);
        }

        /// <summary>
        ///     Sends a dynamic context update as <c>character-context-update</c> (contract §2.7): broadcast to any
        ///     member, target or not, and always silent. The session matches its answer by envelope id.
        /// </summary>
        private IConvaiOperation<ServerCommandResult> SendCharacterContext(GroupConversationSession group,
            string membershipId, IConvaiCharacterAgent character, ConvaiDynamicContextUpdate update) =>
            SendCharacterContext(group, membershipId, character, update, null, out _);

        /// <param name="commandId">The envelope id; a new one when null. A retried send keeps its first id.</param>
        /// <param name="sent">The transport send; it reports a failure on the operation, never by throwing.</param>
        private IConvaiOperation<ServerCommandResult> SendCharacterContext(GroupConversationSession group,
            string membershipId, IConvaiCharacterAgent character, ConvaiDynamicContextUpdate update, string commandId,
            out Task sent)
        {
            const string type = GroupConversationMessageTypes.CharacterContextUpdate;
            sent = Task.CompletedTask;
            if (RtvHandler == null || !IsConnected) return Unsent(type, ServerCommandStatus.NotConnected, character);

            var payload = new Convai.Runtime.Protocol.Messages.DynamicContext(update);
            if (payload.RunLlm != "false" && _groupConversationWarnings.Add("run_llm:" + character.CharacterId))
                _logger?.Warning($"'{character.CharacterName}': context with run_llm {payload.RunLlm} is silent in " +
                                 "group conversation; use SendSceneEventAsync to make characters react.");

            // Serializing happens before the send's first await: one that cannot be serialized or is over LiveKit's
            // data limit has already completed as Refused, and would fail again. A transport failure may not.
            IConvaiOperation<ServerCommandResult> operation =
                group.SendCharacterContext(membershipId, character.CharacterId, payload, commandId, out sent);
            if (ServerCommandResult.UnsentStatus(operation) != null) return operation;
            // A replacement with text carries the retained initial text; do not append that seed again.
            if (update.Mode == ConvaiContextUpdateMode.Replace && update.Text != null &&
                _groupConversationKeptContext.ContainsKey(membershipId))
                _groupConversationContextSeeded.Add(membershipId);
            return operation;
        }

        // Runs inside connect and disconnect bookkeeping, which a listener's exception must not abort.
        private void RaiseGroupConversationSessionChanged(GroupConversationSession session)
        {
            try
            {
                GroupConversationSessionChanged?.Invoke(session);
            }
            catch (Exception ex)
            {
                _logger?.Error(ex, "A group conversation session listener failed.", LogCategory.SDK);
            }
        }

        // A re-subscribed track gets a fresh registration, which starts uninterrupted: a muted member would be heard.
        private void ReapplyGroupConversationSilence(string characterId)
        {
            if (GroupConversationSession?.IsSuppressed(characterId) == true)
                ((IGroupConversationAudio)this).Silence(characterId);
        }

        void IGroupConversationAudio.Silence(string characterId)
        {
            AudioTrackManager manager = _audioTrackManager;
            if (manager != null)
            {
                // Only audible audio fades. A fade advances on rendered samples, so on an idle stream it would let
                // about 130 ms of stale audio still in flight prime and play.
                float fade = manager.IsCharacterAudioInterruptible(characterId, false)
                    ? GroupConversationFadeSeconds
                    : 0f;
                manager.CommitCharacterAudioInterruption(characterId, fade, true);
            }

            _eventHub?.Publish(CharacterLipSyncStopRequested.Create(characterId));
        }

        // Frames that arrived while silenced were dropped; playback resumes with the next audio.
        void IGroupConversationAudio.Unsilence(string characterId) =>
            _audioTrackManager?.RestoreInterruptedCharacterAudio(characterId, GroupConversationFadeSeconds);

        // A send with no handler fails rather than vanishing, so client-ready is retried and callers see it. One that
        // cannot be sent at all fails with ArgumentException, which tells callers sending it again will not help.
        Task IGroupConversationSender.SendAsync(RTVISendMessageBase message, CancellationToken ct)
        {
            RTVIHandler handler = RtvHandler;
            if (handler == null)
                return Task.FromException(new InvalidOperationException(
                    $"Group conversation {message?.Type} was not sent: the room is not connected."));
            if (!handler.TryPrepare(message, out byte[] bytes))
                return Task.FromException(new ArgumentException(
                    $"Group conversation {message?.Type} was not sent: it is over LiveKit's " +
                    $"{RTVIHandler.MaxDataMessageBytes}-byte data limit or could not be serialized."));
            return handler.SendPreparedAsync(message, bytes, null, ct);
        }
    }

    /// <summary>Where a room is in group mode; see <see cref="ConvaiRoomManager.GroupConversationPhase" />.</summary>
    internal enum GroupConversationPhase
    {
        /// <summary>No group connect and no session.</summary>
        None,

        /// <summary>A group connect has started, and the room has no session yet; one that fails to start leaves it here.</summary>
        Connecting,

        /// <summary>The room has a group conversation session, live or simulated.</summary>
        Active
    }

    /// <summary>A command whose delivery a group conversation decides; see <see cref="ConvaiRoomManager.GroupConversationModeFor" />.</summary>
    internal enum GroupConversationCommand
    {
        NarrativeTrigger,
        VisionTrigger,
        TypedText,
        TtsToggle,
        RespondModeUpdate,
        SttToggle,
        ForceUserStoppedSpeaking,
        SceneMetadata,
        TemplateKeys,
        ActionFeedback,
        ObjectState
    }

    /// <summary>What a room does with a <see cref="GroupConversationCommand" />.</summary>
    internal enum GroupConversationCommandMode
    {
        /// <summary>Sent as in a one-to-one conversation.</summary>
        Send,

        /// <summary>Not sent; the room warns once.</summary>
        Refuse,

        /// <summary>Sent, but it reaches only the conversation target; the room warns once per other character.</summary>
        WarnTargetOnly,

        /// <summary>Sent through the group conversation session, to every member.</summary>
        Broadcast
    }
}
