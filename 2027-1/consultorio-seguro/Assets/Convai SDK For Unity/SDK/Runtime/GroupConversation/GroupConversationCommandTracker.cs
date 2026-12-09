using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Sends group commands, holding one asked for before client-ready until <see cref="Send" />. A
    ///     <see cref="ServerCommandTracker" /> matches each sent command's answer by its envelope id.
    /// </summary>
    internal sealed class GroupConversationCommandTracker
    {
        private const int CompletedCapacity = 256;
        private const string LogPrefix = "[Convai Group Conversation]";

        private sealed class Pending
        {
            public RTVISendMessageBase Message;
            public string CharacterId;
            public PendingCommandCore<ServerCommandResult>.Pending Command;
            public CancellationTokenRegistration Cancellation;
            // Ends the wait for the answer when the command ends another way, so a resend under the same id is the
            // one its answer completes.
            public readonly CancellationTokenSource AnswerWait = new();
            public bool Sent;
        }

        private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _completed = new(StringComparer.Ordinal);
        private readonly Queue<string> _completedOrder = new();
        private readonly Func<RTVISendMessageBase, Task> _send;
        private readonly ILogger _logger;
        private readonly PendingCommandCore<ServerCommandResult> _core;
        private readonly ServerCommandTracker _answers;

        internal GroupConversationCommandTracker(Func<RTVISendMessageBase, Task> send, ILogger logger,
            Func<int, CancellationToken, Task> delay = null)
        {
            _send = send;
            _logger = logger;
            _core = new PendingCommandCore<ServerCommandResult>(delay);
            _answers = new ServerCommandTracker(delay);
        }

        internal IConvaiOperation<ServerCommandResult> Track(RTVISendMessageBase message, bool sendImmediately) =>
            Track(message, sendImmediately, null, out _);

        /// <param name="characterId">The character the command is for, which its result names.</param>
        /// <param name="sent">The transport send; it reports a failure on the operation, never by throwing.</param>
        internal IConvaiOperation<ServerCommandResult> Track(RTVISendMessageBase message, bool sendImmediately,
            string characterId, out Task sent)
        {
            sent = Task.CompletedTask;
            var pending = new Pending { Message = message, CharacterId = characterId };
            lock (_pending) _pending.Add(message.Id, pending);
            pending.Command = _core.Add(() => TimedOut(pending), () => Result(pending,
                    pending.Sent ? ServerCommandStatus.Unanswered : ServerCommandStatus.NotConnected, "session_closed"),
                result => Ended(pending, result));
            if (pending.Command.Task.IsCompleted) return ConvaiOperation<ServerCommandResult>.FromTask(pending.Command.Task);

            var cancellation = new CancellationTokenSource();
            pending.Cancellation = cancellation.Token.Register(() => _core.Cancel(pending.Command));
            if (sendImmediately) sent = Send(message.Id);
            else _core.Schedule(pending.Command, ServerCommandTracker.GroupAnswerTimeoutMs +
                                                 (int)(GroupConversationSession.ClientReadyTimeoutSeconds * 1000));
            return ConvaiOperation<ServerCommandResult>.FromTask(pending.Command.Task, cancellation);
        }

        internal Task Send(string id)
        {
            Pending pending;
            CancellationToken answerWait;
            lock (_pending)
            {
                if (!_pending.TryGetValue(id, out pending) || pending.Sent) return Task.CompletedTask;
                pending.Sent = true;
                answerWait = pending.AnswerWait.Token;
            }

            // Sent, it ends with its answer, or without one when the answer's wait runs out.
            _core.Schedule(pending.Command, Timeout.Infinite);
            _answers.Track(pending.Message.Type, string.Empty, pending.CharacterId, pending.Message.Id,
                ended: result =>
                {
                    if (result != null) _core.Complete(pending.Command, result);
                }, cancellationToken: answerWait);
            return SendAsync(pending);
        }

        private async Task SendAsync(Pending pending)
        {
            try { await _send(pending.Message); }
            catch (Exception ex)
            {
                _logger?.Warning($"Group conversation {pending.Message.Type} was not sent: {ex.GetType().Name}.");
                // The room sender throws ArgumentException for a message it can never send: over the data limit or
                // unserializable. Anything else may go through after a reconnect.
                (ServerCommandStatus status, string reason) = ex switch
                {
                    ArgumentException => (ServerCommandStatus.Refused, "payload_too_large"),
                    ObjectDisposedException => (ServerCommandStatus.NotConnected, "session_closed"),
                    _ => (ServerCommandStatus.NotConnected, "send_failed")
                };
                _core.Complete(pending.Command, Result(pending, status, reason));
            }
        }

        /// <summary>Whether the answer is to one of this session's commands, including one that already ended.</summary>
        internal bool Receive(ServerCommandResultReceived answer)
        {
            if (_answers.Receive(answer)) return true;

            string id = answer.CommandId;
            lock (_pending)
                return !string.IsNullOrEmpty(id) && _completed.TryGetValue(id, out string type) && type == answer.CommandType;
        }

        internal void CompleteLocal(string id, ServerCommandStatus status, string reason)
        {
            Pending pending;
            lock (_pending)
                if (!_pending.TryGetValue(id, out pending)) return;
            _core.Complete(pending.Command, Result(pending, status, reason));
        }

        internal void Dispose()
        {
            _core.Dispose();
            _answers.Dispose();
        }

        // Only a held command waits on this core, so its timeout means client-ready never came.
        private static ServerCommandResult TimedOut(Pending pending) =>
            pending.Sent
                ? Result(pending, ServerCommandStatus.Unanswered, "command_timeout")
                : Result(pending, ServerCommandStatus.Refused, "conversation_not_started");

        private static ServerCommandResult Result(Pending pending, ServerCommandStatus status, string reason) =>
            new(pending.Message.Type, status, reason, pending.CharacterId);

        // A caller may not await the command, so a refusal or a missing answer is logged here, by its code only.
        private void Ended(Pending pending, ServerCommandResult result)
        {
            Remove(pending);
            pending.Cancellation.Dispose();
            pending.AnswerWait.Cancel();
            pending.AnswerWait.Dispose();
            if (result?.Status is ServerCommandStatus.Failed or ServerCommandStatus.Unanswered &&
                _logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                _logger.Warning(result.Status == ServerCommandStatus.Failed
                    ? $"{LogPrefix} The server refused {result.CommandType}: code={result.Reason}."
                    : $"{LogPrefix} {result.CommandType} got no answer: code={result.Reason}.");
        }

        private void Remove(Pending pending)
        {
            lock (_pending)
            {
                if (!_pending.Remove(pending.Message.Id)) return;
                _completed[pending.Message.Id] = pending.Message.Type;
                _completedOrder.Enqueue(pending.Message.Id);
                if (_completedOrder.Count > CompletedCapacity) _completed.Remove(_completedOrder.Dequeue());
            }
        }
    }
}
