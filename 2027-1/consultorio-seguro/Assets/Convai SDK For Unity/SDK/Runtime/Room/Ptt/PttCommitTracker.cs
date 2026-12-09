using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Core.Async;
using Newtonsoft.Json.Linq;

namespace Convai.Runtime.Room
{
    internal sealed class PttCommitTracker : IDisposable
    {
        /// <summary>The reason of a release no answer came for, after every resend.</summary>
        internal const string CommitTimeoutReason = "ptt_commit_timeout";

        // A release is sent at once and again 2 s and 4 s later, each send bounded, until its 10 s window ends.
        private const int CommitWindowMs = 10000;
        private const int SendTimeoutMs = 5000;
        private static readonly int[] SendOffsetsMs = { 0, 2000, 4000 };

        private sealed class Pending
        {
            public string ParticipantId;
            public PendingCommandCore<PttCommitResult>.Pending Command;
        }
        private readonly Dictionary<string, Pending> _requests = new(StringComparer.Ordinal);
        private readonly Queue<string> _completed = new();
        private readonly PendingCommandCore<PttCommitResult> _core;
        private readonly Func<string, string, CancellationToken, Task> _send;
        private string _activeRelease;
        // Set once the server answers a release without its id; every copy of a release ends another player turn
        // on such a server, so it gets each release once.
        private bool _idlessAnswers;
        private bool _disposed;

        public PttCommitTracker(Func<string, string, CancellationToken, Task> send,
            Func<int, CancellationToken, Task> delay = null)
        {
            _send = send;
            _core = new PendingCommandCore<PttCommitResult>(delay);
        }

        public Task<PttCommitResult> CommitAsync(string releaseId, string participantId, CancellationToken waitToken)
        {
            if (_disposed) return Task.FromException<PttCommitResult>(new ObjectDisposedException(nameof(PttCommitTracker)));
            if (string.IsNullOrWhiteSpace(releaseId) || string.IsNullOrWhiteSpace(participantId))
                return Task.FromException<PttCommitResult>(new ArgumentException("Release ID and target participant are required."));
            if (!_requests.TryGetValue(releaseId, out Pending request))
            {
                if (_activeRelease != null && !_requests[_activeRelease].Command.Task.IsCompleted)
                    return Task.FromException<PttCommitResult>(new InvalidOperationException("A Push To Talk release is already pending."));
                request = new Pending { ParticipantId = participantId };
                request.Command = _core.Add(() => Failed(releaseId, CommitTimeoutReason),
                    () => Failed(releaseId, "session_closed"), _ => Retire(releaseId));
                _requests.Add(releaseId, request); // Before publication: in-process replies are legal.
                _activeRelease = releaseId;
                _core.Schedule(request.Command, CommitWindowMs, new PendingCommandCore<PttCommitResult>.SendSchedule(
                    async token =>
                    {
                        await _send(releaseId, participantId, token);
                        return true;
                    },
                    SendOffsetsMs, attempt => attempt == 0 || !_idlessAnswers, SendTimeoutMs,
                    error => Failed(releaseId,
                        error is OperationCanceledException ? CommitTimeoutReason : "ptt_send_failed")));
            }
            else if (request.ParticipantId != participantId)
                return Task.FromException<PttCommitResult>(new InvalidOperationException("A release ID cannot change target."));
            return ConvaiTimers.WithCancellation(request.Command.Task, waitToken);
        }

        private static PttCommitResult Failed(string releaseId, string reason) =>
            new(releaseId, PttCommitStatus.Failed, reason: reason, reconnectRequired: true);

        private void Retire(string releaseId)
        {
            if (_activeRelease == releaseId) _activeRelease = null;
            _completed.Enqueue(releaseId);
            while (_completed.Count > 256) _requests.Remove(_completed.Dequeue());
        }

        /// <summary>
        ///     The newly accepted acknowledgement, with its local release id, for a <c>force-user-stopped-speaking</c>
        ///     answer no tracked command claimed; null for duplicates or unrelated replies.
        /// </summary>
        public PttCommitResult Receive(ServerCommandResult answer)
        {
            JObject extras = answer.Extras;
            string id = extras.Value<string>("stop_id");
            // A server whose speech-to-text cannot finalize on request queues the stop and answers success without
            // the release id. That answer is for the one release pending with the same character.
            bool idless = id == null;
            if (idless)
            {
                if (answer.Status != ServerCommandStatus.Succeeded) return null;
                id = _activeRelease;
            }
            if (id == null || !_requests.TryGetValue(id, out Pending request) ||
                request.ParticipantId != answer.ParticipantId) return null;
            string reason = answer.Reason.Length > 0 ? answer.Reason : null;
            if (reason == "stt_finalization_pending") return null;
            string status = extras.Value<string>("status") ?? (idless ? "committed" : null);
            if (status != "committed" && status != "empty" && status != "failed")
            {
                if (answer.Status != ServerCommandStatus.Failed) return null;
                status = "failed";
            }
            if (idless) _idlessAnswers = true;
            bool reconnect = extras.Value<bool?>("reconnect_required") == true ||
                reason is "stt_reset_failed" or "stt_reconnect_failed" or "user_input_commit_timeout";
            var result = new PttCommitResult(id,
                status == "committed" ? PttCommitStatus.Committed : status == "empty" ? PttCommitStatus.Empty : PttCommitStatus.Failed,
                extras.Value<string>("response_id"), reason, reconnect);
            return _core.Complete(request.Command, result) ? result : null;
        }

        /// <summary>
        ///     Settles a pending release from other evidence that the server resolved it, such as a group
        ///     conversation's <c>player-utterance</c> for the press, so a lost answer does not hold the next press.
        ///     A release not pending, or already answered, is left alone.
        /// </summary>
        public void Complete(string releaseId, PttCommitStatus status)
        {
            if (releaseId != null && _requests.TryGetValue(releaseId, out Pending request))
                _core.Complete(request.Command, new PttCommitResult(releaseId, status));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _core.Dispose();
            _requests.Clear();
        }
    }
}
