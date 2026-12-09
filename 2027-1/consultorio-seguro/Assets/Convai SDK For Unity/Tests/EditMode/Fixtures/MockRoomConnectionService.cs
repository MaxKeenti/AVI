using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Room;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Vision.Context;
using Convai.Domain.Types;
using Newtonsoft.Json.Linq;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Lightweight mock for IConvaiRoomConnectionService used in edit-mode tests.
    /// </summary>
    public sealed class MockRoomConnectionService : IRoomSessionEvents, IConvaiDynamicContextTransport
    {
        // --- Messaging stubs (record calls for assertions) ---

        public List<ConvaiNarrativeTriggerRequest> SentNarrativeTriggers { get; } = new();
        public List<IReadOnlyList<RtviSceneMetadata>> SentSceneMetadataUpdates { get; } = new();
        public List<Dictionary<string, string>> SentTemplateKeys { get; } = new();
        public List<ConvaiDynamicContextUpdate> SentDynamicContextUpdates { get; } = new();
        public List<(ConvaiRespondModeLane Lane, ConvaiRespondMode Mode, string UpdateId)> RespondModeUpdates { get; } = new();
        public List<bool> TtsToggleStates { get; } = new();
        public List<ConversationInputMode> ConversationInputModeRequests { get; } = new();
        public int InterruptBotCallCount { get; private set; }
        public int ResetIdleTimerCallCount { get; private set; }

        /// <summary>
        ///     Refuses matching narrative, template-key, scene-metadata and dynamic-context sends the way the room
        ///     refuses a message over the data limit: nothing is sent, and the send completes as Refused. While
        ///     <see cref="IsConnected" /> is false every such send completes as NotConnected, as the room's does.
        /// </summary>
        public Predicate<object> RefuseSend { get; set; }
        public int RefusedSendCount { get; private set; }

        /// <summary>
        ///     Holds narrative, template-key, scene-metadata and dynamic-context sends for matching characters the way a
        ///     multi-character room holds a command while another character is the conversation target: nothing is
        ///     sent and the send completes as <see cref="ServerCommandStatus.NotTarget" />.
        /// </summary>
        public Predicate<IConvaiCharacterAgent> NotTarget { get; set; }

        /// <summary>The character each sent narrative, template-key, scene-metadata or dynamic-context command was for.</summary>
        public List<IConvaiCharacterAgent> CommandCharacters { get; } = new();

        /// <summary>The type of each sent narrative, template-key, scene-metadata or dynamic-context command, in order.</summary>
        public List<string> SentCommandTypes { get; } = new();
        public event Action Connected;
        public event Action<SessionStateChanged> OnSessionStateChanged;
        public event Action<ConversationInputMode> ConversationInputModeChanged;

        /// <summary>
        ///     Gets or sets the connection type for testing. Defaults to Audio.
        ///     Set to Video to test vision-related scenarios.
        /// </summary>
        public ConvaiConnectionType ConnectionType { get; set; } = ConvaiConnectionType.Audio;

        public SessionState CurrentState { get; private set; } = SessionState.Disconnected;
        public bool IsConnected { get; set; }
        public bool HasRoomDetails { get; set; }
        public bool HasPendingOwnershipReconnect { get; set; }
        public ConversationInputMode ActiveConversationInputMode { get; private set; } = ConversationInputMode.HandsFree;
        public IRoomFacade CurrentRoom { get; set; }
        public MultiCharacterRoomSession CurrentMultiCharacterSession { get; set; }

        public IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default)
        {
            SessionState oldState = CurrentState;
            CurrentState = SessionState.Connected;
            IsConnected = true;
            Connected?.Invoke();
            OnSessionStateChanged?.Invoke(SessionStateChanged.Create(oldState, CurrentState, "mock-session"));
            return ConvaiOperation<RoomSession>.Succeeded(new RoomSession(
                "mock-session",
                DateTime.UtcNow));
        }

        public IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken = default) =>
            ConnectAsync(cancellationToken);

        public IConvaiOperation<CharacterRosterUpdateResult> AddCharacterAsync(
            IConvaiCharacterAgent character,
            string characterSessionId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

        public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            string membershipId,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

        public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            IConvaiCharacterAgent character,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.Succeeded(default);

        public IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            SessionState oldState = CurrentState;
            CurrentState = SessionState.Disconnected;
            IsConnected = false;
            OnSessionStateChanged?.Invoke(SessionStateChanged.Create(oldState, CurrentState, "mock-session"));
            return ConvaiOperation<Unit>.Succeeded(Unit.Value);
        }

        public IConvaiOperation<Unit> SetConversationInputModeAsync(
            ConversationInputMode mode,
            CancellationToken cancellationToken = default)
        {
            ActiveConversationInputMode = mode;
            ConversationInputModeRequests.Add(mode);
            ConversationInputModeChanged?.Invoke(mode);
            return ConvaiOperation<Unit>.Succeeded(Unit.Value);
        }

        public IConvaiOperation<ServerCommandResult> SendNarrativeTrigger(IConvaiCharacterAgent character,
            ConvaiNarrativeTriggerRequest request)
        {
            if (TryHold("trigger-message", character, request, out IConvaiOperation<ServerCommandResult> held))
                return held;
            SentNarrativeTriggers.Add(request);
            return Sent("trigger-message", character);
        }

        public IConvaiOperation<ServerCommandResult> UpdateTemplateKeys(IConvaiCharacterAgent character,
            Dictionary<string, string> templateKeys)
        {
            if (TryHold("update-template-keys", character, templateKeys, out IConvaiOperation<ServerCommandResult> held))
                return held;
            SentTemplateKeys.Add(templateKeys);
            return Sent("update-template-keys", character);
        }

        public IConvaiOperation<ServerCommandResult> UpdateSceneMetadata(IConvaiCharacterAgent character,
            IReadOnlyList<RtviSceneMetadata> sceneMetadata)
        {
            if (TryHold("update-scene-metadata", character, sceneMetadata, out IConvaiOperation<ServerCommandResult> held))
                return held;
            SentSceneMetadataUpdates.Add(sceneMetadata);
            return Sent("update-scene-metadata", character);
        }

        IConvaiOperation<ServerCommandResult> IConvaiDynamicContextTransport.SendDynamicContext(
            IConvaiCharacterAgent character, ConvaiDynamicContextUpdate update)
        {
            if (update == null) return Unsent("context-update", ServerCommandStatus.Refused, character);
            if (TryHold("context-update", character, update, out IConvaiOperation<ServerCommandResult> held))
                return held;

            SentDynamicContextUpdates.Add(new ConvaiDynamicContextUpdate(
                update.Text,
                update.Mode,
                update.Reaction,
                update.RemoveStatic,
                update.CurrentAttentionObject,
                update.UpdateId,
                update.ActionConfig));
            CommandCharacters.Add(character);
            SentCommandTypes.Add("context-update");
            // Completed on the caller's thread, so the character's await continues at once.
            var answer = new TaskCompletionSource<ServerCommandResult>();
            _dynamicContextAnswers.Add((update.UpdateId, character, answer));
            return ConvaiOperation<ServerCommandResult>.FromTask(answer.Task);
        }

        private readonly List<(string UpdateId, IConvaiCharacterAgent Character,
            TaskCompletionSource<ServerCommandResult> Answer)> _dynamicContextAnswers = new();

        /// <summary>
        ///     Answers the waiting dynamic context update sent with <paramref name="updateId" />, as the server would;
        ///     false when none waits. <paramref name="status" /> Unanswered models the answer's wait running out.
        /// </summary>
        public bool AnswerDynamicContext(string updateId, ServerCommandStatus status, JObject extras = null)
        {
            int index = _dynamicContextAnswers.FindIndex(sent => sent.UpdateId == updateId);
            if (index < 0) return false;

            (_, IConvaiCharacterAgent character, TaskCompletionSource<ServerCommandResult> answer) =
                _dynamicContextAnswers[index];
            _dynamicContextAnswers.RemoveAt(index);
            answer.SetResult(new ServerCommandResult("context-update", status,
                characterId: character?.CharacterId, extras: extras));
            return true;
        }

        public IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled)
        {
            TtsToggleStates.Add(ttsEnabled);
            return Answered("tts-toggle");
        }

        public IConvaiOperation<ServerCommandResult> InterruptBot()
        {
            InterruptBotCallCount++;
            return Answered("interrupt-bot");
        }

        public IConvaiOperation<ServerCommandResult> ResetIdleTimer()
        {
            ResetIdleTimerCallCount++;
            return Answered("reset-idle-timer");
        }

        private static IConvaiOperation<ServerCommandResult> Answered(string commandType) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(commandType, ServerCommandStatus.Succeeded));

        public IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult("vision-status", ServerCommandStatus.NotConnected));

        public IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult("vision-trigger", ServerCommandStatus.NotConnected));

        public IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
            ConvaiRespondMode mode, string updateId = null)
        {
            RespondModeUpdates.Add((lane, mode, updateId));
            return ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult("respond-mode-update", ServerCommandStatus.Succeeded));
        }

        // A refused or held command completes at once, as the room's does, and nothing is recorded as sent. The
        // checks run in the room's order: not connected, then not the target, then refused.
        private bool TryHold(string commandType, IConvaiCharacterAgent character, object message,
            out IConvaiOperation<ServerCommandResult> held)
        {
            ServerCommandStatus? status = null;
            if (!IsConnected)
                status = ServerCommandStatus.NotConnected;
            else if (NotTarget?.Invoke(character) == true)
                status = ServerCommandStatus.NotTarget;
            else if (RefuseSend?.Invoke(message) == true)
                status = ServerCommandStatus.Refused;
            if (status is ServerCommandStatus.NotConnected or ServerCommandStatus.Refused) RefusedSendCount++;

            held = status.HasValue ? Unsent(commandType, status.Value, character) : null;
            return status.HasValue;
        }

        private IConvaiOperation<ServerCommandResult> Sent(string commandType, IConvaiCharacterAgent character)
        {
            CommandCharacters.Add(character);
            SentCommandTypes.Add(commandType);
            return ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(commandType, ServerCommandStatus.Succeeded, characterId: character?.CharacterId));
        }

        private static IConvaiOperation<ServerCommandResult> Unsent(string commandType, ServerCommandStatus status,
            IConvaiCharacterAgent character) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(commandType, status, characterId: character?.CharacterId));

        public void RaiseConnected()
        {
            SessionState oldState = CurrentState;
            CurrentState = SessionState.Connected;
            IsConnected = true;
            Connected?.Invoke();
            OnSessionStateChanged?.Invoke(SessionStateChanged.Create(oldState, CurrentState, "mock-session"));
        }

        public void RaiseState(SessionState state)
        {
            SessionState oldState = CurrentState;
            CurrentState = state;
            IsConnected = state == SessionState.Connected;
            OnSessionStateChanged?.Invoke(SessionStateChanged.Create(oldState, CurrentState, "mock-session"));
        }

        public void RaiseConnectionFailed(string code = SessionErrorCodes.ConnectionFailed,
            string message = "Mock connection failure")
        {
            SessionState oldState = CurrentState;
            CurrentState = SessionState.Error;
            var error = SessionError.Create(code, message, "mock-session");
            OnSessionStateChanged?.Invoke(SessionStateChanged.Create(oldState, CurrentState, "mock-session", error));
        }
    }
}
