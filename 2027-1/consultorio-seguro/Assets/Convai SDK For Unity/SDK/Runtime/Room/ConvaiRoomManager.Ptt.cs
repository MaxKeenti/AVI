using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
        private RoomPushToTalk _pushToTalk;
        internal RoomPushToTalk PushToTalk => ComposePushToTalk();

        // One module for the room's lifetime. Tests compose the same module with a recording host and clock.
        internal RoomPushToTalk ComposePushToTalk(RoomPttHost host = null,
            Func<int, CancellationToken, Task> delay = null)
        {
            // A host or clock handed over after the first use would be dropped without a trace.
            if (_pushToTalk != null && (host != null || delay != null))
                throw new InvalidOperationException(
                    "Push-to-talk is already composed; supply its host and clock before the room first uses it.");
            return _pushToTalk ??= new RoomPushToTalk(host ?? new PttHost(this), delay);
        }

        public PttState PttState => PushToTalk.PttState;
        public string PttReleaseId => PushToTalk.PttReleaseId;
        public string PttError => PushToTalk.PttError;
        public PttCommitResult LastPttCommitResult => PushToTalk.LastPttCommitResult;
        public event Action<PttState> PttStateChanged
        {
            add => PushToTalk.PttStateChanged += value;
            remove => PushToTalk.PttStateChanged -= value;
        }
        public event Action<PttCommitResult> PttCommitCompleted
        {
            add => PushToTalk.PttCommitCompleted += value;
            remove => PushToTalk.PttCommitCompleted -= value;
        }

        /// <summary>
        /// Send a stable release ID and await Core's matching terminal result.
        /// The caller must first drain capture and send STT mute. Cancelling this
        /// wait does not discard a release already sent to Core.
        /// </summary>
        /// <remarks>Fails in a group conversation, where push-to-talk alone opens and closes speech recognition.</remarks>
        public IConvaiOperation<PttCommitResult> ForceUserStoppedSpeakingAsync(string releaseId,
            CancellationToken cancellationToken = default)
        {
            if (RefuseInGroupConversation(GroupConversationCommand.ForceUserStoppedSpeaking))
                return ConvaiOperation<PttCommitResult>.Failed(new InvalidOperationException(
                    "Not available in a group conversation; use ConvaiPushToTalkController."));

            RTVIHandler handler = RtvHandler;
            if (handler == null) return ConvaiOperation<PttCommitResult>.Failed(new InvalidOperationException("Room is disconnected."));
            string participant = PushToTalk.ParticipantId ?? handler.ResolvePttParticipant();
            return ConvaiOperation<PttCommitResult>.FromTask(handler.PttCommits.CommitAsync(releaseId, participant, cancellationToken));
        }

        /// <summary>
        ///     Explicit user retry ends the session and connects to a fresh room, leaving the old agent
        ///     behind. It never replays the failed capture.
        /// </summary>
        public IConvaiOperation<RoomSession> RetryPttAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<RoomSession>.FromTask(RetryPttCoreAsync(cancellationToken));

        private async Task<RoomSession> RetryPttCoreAsync(CancellationToken ct)
        {
            if (PttState != PttState.Error) throw new InvalidOperationException("Push To Talk does not need recovery.");
            await DisconnectAsync(cancellationToken: ct).AsTask();
            return await ConnectAsync(ct).AsTask();
        }

        // Compared by seat identity: TryGetRoutedIdentity given a null character accepts whoever the target is, which
        // a seat without a scene character would otherwise pass.
        private static bool OwnsMicrophoneRoute(MultiCharacterRoomSession session, string membershipId)
        {
            CharacterRoomMembership seat = session?.FindByMembershipId(membershipId);
            return seat != null && session.TryGetRoutedIdentity(null, out string owner) &&
                   string.Equals(owner, seat.ParticipantIdentity, StringComparison.Ordinal);
        }

        internal sealed class PttHost : RoomPttHost
        {
            private readonly ConvaiRoomManager _room;
            internal PttHost(ConvaiRoomManager room) => _room = room;
            internal override IRoomPttCapture Audio => _room._roomAudioRuntimeAdapter;
            internal override BargeInCoordinator BargeIn => _room._bargeInCoordinator;
            internal override IEventHub Events => _room._eventHub;
            internal override ILogger Logger => _room._logger;
            internal override GroupConversationSession Group => _room.GroupConversationSession;
            internal override ResolvedTurnTakingOptions Policy => _room.CurrentResolvedTurnTakingOptions;
            internal override ConversationInputMode InputMode => _room.ActiveConversationInputMode;
            internal override void SetMicMuted(bool muted) => _room.SetMicMuted(muted);
            internal override Task StartListeningAsync(CancellationToken ct) => _room.StartListeningAsync(ct).AsTask();
            internal override Task StopListeningAsync(CancellationToken ct) => _room.StopListeningAsync(ct).AsTask();
            internal override void InterruptBot() => _room.InterruptBot();

            internal override bool TryAdmitCapture(out RTVIHandler handler, out string refusal)
            {
                handler = _room.RtvHandler;
                refusal = string.Empty;
                if (handler == null) return false;
                // The press would turn backend speech recognition on before opening the microphone.
                // Under a hold the microphone stays closed, so the service would be left listening to
                // silence; refuse here, where every press passes, not only in the controller.
                if (_room.IsPlayerSpeechHeld) return false;
                // The same holds for a text-only session, whose microphone may not open at all.
                if (!_room.CurrentResolvedTurnTakingOptions.MicrophoneAllowed) return false;
                // A group room reports Connected before every member and its initial context are ready. Until
                // client-ready is sent, the service cannot address the player's utterance to an answering member.
                if (_room.IsGroupConversationRoom && _room.GroupConversationSession?.IsStarted != true)
                {
                    refusal = "Push-to-talk refused: the group conversation is still starting.";
                    return false;
                }

                return true;
            }

            internal override bool TryAdmitGroupCapture(GroupConversationSession group, string characterId,
                out string membershipId, out string refusal)
            {
                refusal = string.Empty;
                if (!group.TryGetMembershipIdByCharacterId(characterId, out membershipId))
                {
                    refusal = $"Push-to-talk refused: '{characterId}' is not in the group conversation.";
                    return false;
                }

                // stt-toggle and force-user-stopped-speaking reach only the seat that owns the microphone route, and no
                // seat does while the room has no target or is moving it. Such a press would silence everyone for a
                // transcript that never comes, so it is refused before anything is sent.
                if (!OwnsMicrophoneRoute(_room.CurrentMultiCharacterSession, membershipId))
                {
                    refusal = $"Push-to-talk refused: '{characterId}' is not the conversation target, or the " +
                                       "target is changing, so the server would not hear the press.";
                    return false;
                }

                return true;
            }
        }
    }
}
