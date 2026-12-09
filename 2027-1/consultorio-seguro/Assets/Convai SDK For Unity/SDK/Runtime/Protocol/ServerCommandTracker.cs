using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Core.Async;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Matches the server's answers to the commands this client sent. Each command type has one key, the id its
    ///     answer repeats: <c>extras.command_id</c> (the envelope id) for group conversation commands, whichever
    ///     participant relays the answer; <c>update_id</c> for <c>context-update</c> and vision; <c>trigger_name</c>
    ///     for a saved trigger; <c>stop_id</c> for <c>force-user-stopped-speaking</c>; <c>modality</c> for
    ///     <c>respond-mode-update</c>. The others repeat none. An answer that repeats its key completes the command
    ///     sent with that key. One without it completes the oldest waiting command of its kind to the character that
    ///     answered, except a vision answer, which every client receives and so completes nothing.
    ///     <c>interaction-target</c> and <c>character-roster-update</c> are not tracked here: their answers carry the
    ///     room's route and roster, so <see cref="MultiCharacterRoomSession" /> matches them by <c>command_id</c>
    ///     beside the routing state each command holds, and applies another player's answer too.
    /// </summary>
    internal sealed class ServerCommandTracker : IDisposable
    {
        /// <summary>How long a sent command waits for its answer before it is sent once more or given up.</summary>
        internal const int AnswerTimeoutMs = 5000;

        /// <summary>
        ///     How long a narrative trigger waits for its answer: the server answers it only after a usage check and a
        ///     call to the narrative service.
        /// </summary>
        internal const int TriggerAnswerTimeoutMs = 15000;

        /// <summary>How long a group conversation command waits for its answer, which the room's coordinator gives.</summary>
        internal const int GroupAnswerTimeoutMs = 15000;

        private enum KeyPolicy
        {
            None,
            CommandId,
            UpdateId,
            TriggerName,
            StopId,
            Modality
        }

        private sealed class Pending
        {
            public string CommandType;
            public string ParticipantId;
            public string CharacterId;
            public string Key;
            public ServerCommandResult Refusal;
            public PendingCommandCore<ServerCommandResult>.Pending Command;
        }

        private readonly List<Pending> _pending = new();
        private readonly PendingCommandCore<ServerCommandResult> _core;
        private readonly Action<string> _warn;

        public ServerCommandTracker(Func<int, CancellationToken, Task> delay = null, Action<string> warn = null)
        {
            _core = new PendingCommandCore<ServerCommandResult>(delay);
            _warn = warn;
        }

        /// <summary>
        ///     Waits for the answer to a command just sent. <paramref name="participantId" /> is the character's transport
        ///     id, empty when unknown (any character's answer then counts); <paramref name="key" /> is the id the answer
        ///     repeats, or <c>null</c>. <paramref name="resend" />, when given, sends the command once more after the
        ///     first timeout and completes with whether it went out: pass it only for a command safe to apply twice.
        ///     <paramref name="ended" /> runs with the result before the returned task completes, or with null when
        ///     <paramref name="cancellationToken" /> stops the wait. On a disposed tracker the command is reported
        ///     unanswered at once.
        /// </summary>
        public Task<ServerCommandResult> Track(string commandType, string participantId, string characterId,
            string key, Func<Task<bool>> resend = null, Action<ServerCommandResult> ended = null,
            CancellationToken cancellationToken = default)
        {
            var pending = new Pending
            {
                CommandType = commandType ?? string.Empty,
                ParticipantId = participantId ?? string.Empty,
                CharacterId = characterId ?? string.Empty,
                Key = string.IsNullOrEmpty(key) ? null : key
            };
            int timeoutMs = pending.CommandType == "trigger-message" ? TriggerAnswerTimeoutMs
                : GroupConversationMessageTypes.IsGroupCommand(pending.CommandType) ? GroupAnswerTimeoutMs
                : AnswerTimeoutMs;
            // Under the lock, so a Dispose racing this call ends the command only after it is listed.
            lock (_pending)
            {
                pending.Command = _core.Add(() => TimedOut(pending, timeoutMs), () => Unanswered(pending), result =>
                {
                    lock (_pending) _pending.Remove(pending);
                    ended?.Invoke(result);
                });
                if (!pending.Command.Task.IsCompleted) _pending.Add(pending);
            }

            // A resend goes out at the first timeout and waits a timeout of its own.
            if (resend == null) _core.Schedule(pending.Command, timeoutMs);
            else
                _core.Schedule(pending.Command, 2 * timeoutMs,
                    new PendingCommandCore<ServerCommandResult>.SendSchedule(_ => resend(), new[] { timeoutMs }));
            if (cancellationToken.CanBeCanceled) cancellationToken.Register(() => _core.Cancel(pending.Command));
            return pending.Command.Task;
        }

        /// <summary>
        ///     Completes the command an answer belongs to; false when none was waiting for it. The first answer ends a
        ///     command sent twice: when its first send was dropped, as the server drops a command sent while the
        ///     conversation target changes, no second answer comes.
        /// </summary>
        public bool Receive(ServerCommandResultReceived answer)
        {
            KeyPolicy policy = PolicyOf(answer.CommandType);
            string key = KeyOf(policy, answer);
            // Vision answers are broadcast to every client. An uncorrelated error cannot safely complete
            // this client's request; it remains visible as an event and the operation times out unanswered.
            if (key == null && answer.CommandType is "vision-status" or "vision-trigger") return false;
            // core-service does not record a stop it refuses as stt_finalization_pending: a push-to-talk release
            // sends the same stop_id again and is answered then, and a manual stop that gets it ends unanswered.
            if (policy == KeyPolicy.StopId && answer.Reason == "stt_finalization_pending") return false;

            bool groupCommand = GroupConversationMessageTypes.IsGroupCommand(answer.CommandType);
            bool refused = false;
            Pending match = null;
            ServerCommandResult result;
            lock (_pending)
            {
                if (key != null) match = _pending.Find(pending => IsFor(pending, answer, policy) && pending.Key == key);
                // An id that names the exact command (an envelope id, update id or stop id) is only ever that one's.
                if (key == null || policy is KeyPolicy.TriggerName or KeyPolicy.Modality)
                    match ??= _pending.Find(pending =>
                        IsFor(pending, answer, policy) && (key == null || pending.Key == null));
                if (match == null) return false;

                // A group command's answer may be relayed by any member, so its sender is not the character asked.
                result = new ServerCommandResult(
                    match.CommandType,
                    answer.Succeeded ? ServerCommandStatus.Succeeded : ServerCommandStatus.Failed,
                    answer.Reason,
                    groupCommand
                        ? match.CharacterId.Length > 0 ? match.CharacterId : answer.CharacterId
                        : answer.CharacterId.Length > 0 ? answer.CharacterId : match.CharacterId,
                    answer.ParticipantId,
                    answer.RawExtras);
                if (groupCommand && !answer.Succeeded)
                {
                    // Every member forwards a group command, and another may still report it accepted.
                    if (match.Refusal != null) return true;
                    match.Refusal = result;
                    refused = true;
                }
                else _pending.Remove(match);
            }

            if (refused)
                _core.Schedule(match.Command, (int)(GroupConversationSession.PressRefusalWindowSeconds * 1000));
            else _core.Complete(match.Command, result);
            return true;
        }

        /// <summary>Reports every waiting command unanswered: a closed connection brings no answers.</summary>
        public void Dispose() => _core.Dispose();

        // An envelope id is the client's own, so its answer counts whichever participant relays it.
        private static bool IsFor(Pending pending, ServerCommandResultReceived answer, KeyPolicy policy) =>
            pending.CommandType == answer.CommandType &&
            (policy == KeyPolicy.CommandId || pending.ParticipantId.Length == 0 || answer.ParticipantId.Length == 0 ||
             pending.ParticipantId == answer.ParticipantId);

        // The extras field in which core-service repeats each command's key.
        private static KeyPolicy PolicyOf(string commandType) => commandType switch
        {
            "context-update" or "vision-status" or "vision-trigger" => KeyPolicy.UpdateId,
            "trigger-message" => KeyPolicy.TriggerName,
            "force-user-stopped-speaking" => KeyPolicy.StopId,
            "respond-mode-update" => KeyPolicy.Modality,
            _ => GroupConversationMessageTypes.IsGroupCommand(commandType) ? KeyPolicy.CommandId : KeyPolicy.None
        };

        // The id an answer repeats from its command, or null when it repeats none: the server leaves it out of some
        // refusals.
        private static string KeyOf(KeyPolicy policy, ServerCommandResultReceived answer)
        {
            string key = policy switch
            {
                KeyPolicy.CommandId => answer.CommandId,
                KeyPolicy.UpdateId => answer.UpdateId,
                KeyPolicy.TriggerName => answer.TriggerName,
                KeyPolicy.StopId => answer.StopId,
                KeyPolicy.Modality => ExtrasReader.ReadString(answer.RawExtras, "modality"),
                _ => null
            };
            return string.IsNullOrEmpty(key) ? null : key;
        }

        // Also ends a command whose resend could not go out or went unanswered, and a group command refused with no
        // member reporting it accepted.
        private ServerCommandResult TimedOut(Pending pending, int timeoutMs)
        {
            if (pending.Refusal != null) return pending.Refusal;

            _warn?.Invoke($"No answer from the server to {pending.CommandType} (characterId={pending.CharacterId}) " +
                          $"within {timeoutMs / 1000} s.");
            return Unanswered(pending,
                GroupConversationMessageTypes.IsGroupCommand(pending.CommandType) ? "command_timeout" : null);
        }

        private static ServerCommandResult Unanswered(Pending pending, string reason = null) =>
            new(pending.CommandType, ServerCommandStatus.Unanswered, reason, pending.CharacterId,
                pending.ParticipantId);
    }
}
