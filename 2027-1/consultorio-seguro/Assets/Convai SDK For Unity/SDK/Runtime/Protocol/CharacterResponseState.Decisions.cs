using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models.LipSync;

namespace Convai.Runtime.Protocol
{
    internal sealed partial class CharacterResponseState
    {
        // Internal only for the remaining unique algorithm tests. Production enters through observations.
        /// <summary>
        ///     Tracks one response slot per character participant: the local turn id every event of one reply
        ///     shares, the server response ids seen for it, and its speech owner.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Turn ids are local and come from a process-wide counter. The handler, and with it this state, is
        ///         created per connection, while the room transcript lives for the runtime host; a per-connection
        ///         counter reused the id of a reply the transcript had already closed. Server response ids only
        ///         become aliases of the current slot and never start a new turn.
        ///     </para>
        ///     <para>
        ///         A closed slot keeps its turn id until the next <c>bot-llm-started</c>, so text that arrives after
        ///         the reply ended lands on the finished turn instead of opening a new one.
        ///     </para>
        ///     <para>
        ///         A reply that calls a tool stays one slot across the model's rounds: a <c>bot-llm-started</c> while a
        ///         tool call of the reply was announced, is running or returned is the reply's next round. The server
        ///         completes a reply once, after its last round (a round that continues the reply sends no
        ///         completion), and that completion is held while a tool call runs or the model's next round is still
        ///         likely.
        ///     </para>
        ///     <para>
        ///         OpenAI-backed characters send two <c>bot-llm-started</c> per model round. A second one before
        ///         anything else of the round arrived (text, speech, a tool call or the model's stop) is the same
        ///         start, so it neither closes the open reply nor opens a new one.
        ///     </para>
        ///     <para>
        ///         A reply that closes while it is still marked speaking reports that its speech ended with it, so a
        ///         lost <c>bot-stopped-speaking</c> does not leave the character speaking. A reply whose
        ///         <c>bot-turn-completed</c> was lost is closed by <see cref="CloseIfStale" /> once nothing has
        ///         happened to it for a while.
        ///     </para>
        /// </remarks>
        internal sealed class Decisions
        {
            /// <summary>
            ///     An interruption the server detects stops the bot at once. A stop later than this after the player
            ///     started speaking is a pause between sentences.
            /// </summary>
            internal const int ServerVoiceInterruptionWindowMs = 500;

            /// <summary>Why a completion was not published: the reply may still get the model's next round.</summary>
            internal const string HeldForNextRoundReason = "held for the reply's next tool-call round";

            private const string TurnIdMarker = "character-response-";
            private static long s_lastTurnNumber;
            private static long s_lastActivityVersion;

            /// <summary>
            ///     The number in the latest turn id handed out in this process. Every reply that opens later has a
            ///     higher number; push-to-talk reads it when the player lets go and takes the first reply after it as
            ///     the answer.
            /// </summary>
            internal static long LatestTurnNumber => Interlocked.Read(ref s_lastTurnNumber);

            /// <summary>Whether <paramref name="turnId" /> is a turn id handed out after <paramref name="turnNumber" />.</summary>
            internal static bool IsTurnAfter(string turnId, long turnNumber) =>
                TryGetTurnNumber(turnId, out long number) && number > turnNumber;

            /// <summary>The process-wide number in a turn id this state handed out; false for any other string.</summary>
            internal static bool TryGetTurnNumber(string turnId, out long number)
            {
                number = 0;
                int marker = turnId?.LastIndexOf(TurnIdMarker, StringComparison.Ordinal) ?? -1;
                return marker >= 0 &&
                       long.TryParse(turnId.Substring(marker + TurnIdMarker.Length), NumberStyles.None,
                           CultureInfo.InvariantCulture, out number);
            }

            private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
            private readonly object _stateLock = new();
            private readonly Func<DateTime> _utcNow;

            public Decisions(Func<DateTime> utcNow = null) =>
                _utcNow = utcNow ?? (() => DateTime.UtcNow);

            /// <summary>
            ///     <c>bot-llm-started</c>. On a reply whose tool call was announced, is running or returned, it is the
            ///     model's next round of that reply: the reply keeps its turn id and stays open. Otherwise it is a new
            ///     reply, and a reply still open here was replaced before the server completed it, so it is closed once:
            ///     as interrupted when the player or a local interrupt cut it short, otherwise as completed (the server
            ///     moving on). A repeat of the reply's latest start, with nothing of the reply in between, changes
            ///     nothing.
            /// </summary>
            public TurnCompletion? ObserveLlmStarted(string participantId) => ObserveLlmStarted(participantId, out _);

            /// <summary>
            ///     Overload of <see cref="ObserveLlmStarted(string)" /> that also reports the reply's round number in
            ///     <paramref name="continuedRoundNumber" /> when this call continues it, for diagnostics only. Left at
            ///     0 for a new reply and for a repeated start.
            /// </summary>
            public TurnCompletion? ObserveLlmStarted(string participantId, out int continuedRoundNumber)
            {
                continuedRoundNumber = 0;
                string key = participantId ?? string.Empty;
                lock (_stateLock)
                {
                    _slots.TryGetValue(key, out Slot slot);
                    // OpenAI-backed characters send two starts per round. Closing the empty first one published a
                    // completion for a turn nothing was shown for.
                    if (slot is { Closed: false, Progressed: false } && !slot.Superseded)
                    {
                        slot.MarkActive();
                        return null;
                    }

                    if (slot is { Closed: false } && !slot.Superseded && slot.AwaitsNextRound)
                    {
                        slot.MarkActive();
                        slot.StartNextRound();
                        continuedRoundNumber = slot.RoundsStarted;
                        return null;
                    }

                    TurnCompletion? replaced =
                        slot is { Closed: false } ? slot.Close(slot.Superseded, isSynthesized: true) : null;
                    OpenSlotLocked(key);
                    return replaced;
                }
            }

            /// <summary>
            ///     <c>bot-llm-stopped</c>: the model's round ended, so a <c>bot-llm-started</c> after it is not a repeat
            ///     of the round's start.
            /// </summary>
            public void ObserveLlmStopped(string participantId)
            {
                lock (_stateLock)
                    if (_slots.TryGetValue(participantId ?? string.Empty, out Slot slot))
                    {
                        slot.Progressed = true;
                        slot.MarkActive();
                    }
            }

            /// <summary>
            ///     <c>bot-started-speaking</c> or <c>bot-stopped-speaking</c>. Server ids on either become aliases of
            ///     the current slot. A stop naming another owner than the one speaking is stale. A stop that ends a
            ///     reply the player interrupted, when the server will not complete it, closes the slot. A stop after
            ///     the reply closed while speaking was already reported with that close.
            /// </summary>
            public SpeechObservation ObserveSpeech(
                string participantId,
                in LipSyncResponseOwner incoming,
                bool isSpeaking)
            {
                string key = participantId ?? string.Empty;
                DateTime now = _utcNow();
                lock (_stateLock)
                {
                    _slots.TryGetValue(key, out Slot slot);
                    if (isSpeaking)
                    {
                        // Speech after the reply closed, with no bot-llm-started in between, is a reply of its own.
                        if (slot == null || slot.Closed) slot = OpenSlotLocked(key);
                        slot.MarkActive();
                        slot.Progressed = true;
                        slot.Spoke = true;
                        slot.Speaking = true;
                        // The server interrupts by stopping the bot; speaking again means the player's start did
                        // not. It always stops the bot after interrupt-bot, so a start after one was in flight.
                        slot.SupersededByPlayer = false;
                        slot.StopAwaitsInterruptAnswer = false;
                        // The server completes an interrupted reply itself when its audio carried an id.
                        slot.SpeechHadIds |= incoming.HasIdentity || incoming.Epoch.HasValue;
                        slot.SpeechOwner = incoming.HasIdentity ? incoming : default;
                        slot.Alias(incoming.ResponseId);
                        // Speech on a held reply is the model's next round talking before its bot-llm-started
                        // arrived (NeuroSync can send audio ahead of that control message). The 1 s release must not
                        // end a reply that is speaking, so give up the hold; the completion then comes from the next
                        // server completion or close.
                        if (slot.CompletionHeld)
                        {
                            slot.ClearHold();
                            slot.Touch();
                        }
                        return new SpeechObservation(slot.SpeechOwner, slot.TurnId, slot.ResponseId);
                    }

                    if (slot == null) return new SpeechObservation(incoming, string.Empty, incoming.ResponseId);

                    // A stop naming an owner other than the one speaking belongs to a different reply. Matches, not
                    // equality: the server numbers start and stop messages separately, so their sequence differs.
                    if (incoming.HasIdentity && slot.SpeechOwner.HasIdentity && !slot.SpeechOwner.Matches(incoming))
                        return new SpeechObservation(incoming, slot.TurnId, incoming.ResponseId, isStale: true);

                    LipSyncResponseOwner owner = incoming.HasIdentity ? incoming : slot.SpeechOwner;
                    // The reply's close already reported that its speech ended; this is that speech's late stop.
                    bool stopAlreadyReported = slot.Closed && slot.EndedOpenSpeech;
                    slot.MarkActive();
                    slot.Progressed = true;
                    slot.Alias(incoming.ResponseId);
                    slot.SpeechOwner = default;
                    slot.Speaking = false;
                    bool endsInterrupted = EndsInterruptedReply(slot, now);
                    // A pause between sentences can cross an interrupt-bot still waiting for its answer, which then
                    // decides whether this stop ended the reply. A stop right after the player started is the server's.
                    slot.StopAwaitsInterruptAnswer =
                        endsInterrupted && slot.InterruptAnswersPending > 0 && !IsStopForPlayer(slot, now);
                    TurnCompletion? interrupted = endsInterrupted && !slot.StopAwaitsInterruptAnswer
                        ? slot.Close(true, isSynthesized: true)
                        : null;
                    return new SpeechObservation(owner, slot.TurnId, slot.ResponseId, completion: interrupted,
                        stopAlreadyReported: stopAlreadyReported);
                }
            }

            /// <summary>
            ///     <c>user-started-speaking</c> from the character's participant: the reply may be interrupted.
            /// </summary>
            public void ObserveUserStartedSpeaking(string participantId)
            {
                DateTime now = _utcNow();
                lock (_stateLock)
                    if (_slots.TryGetValue(participantId ?? string.Empty, out Slot slot))
                        slot.SupersedeByPlayer(now);
            }

            /// <summary>
            ///     <c>user-stopped-speaking</c>. Closes an interrupted reply nothing else closed, unless it is still
            ///     speaking: an interruption stops the bot at once, so a reply still speaking was not interrupted.
            /// </summary>
            public TurnCompletion? ObserveUserStoppedSpeaking(string participantId)
            {
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) ||
                        slot.Closed || !slot.Superseded || slot.Speaking)
                        return null;
                    return slot.Close(true, isSynthesized: true);
                }
            }

            /// <summary>
            ///     A local <c>interrupt-bot</c>: marks the open replies of the participants it reaches. Returns the
            ///     undo for a send that failed, so a reply the server never heard about is not closed at its next pause.
            ///     With <paramref name="awaitsAnswer" /> the server answers it (<see cref="ObserveInterruptAnswer" />),
            ///     and until then a pause or a held completion does not end the reply.
            /// </summary>
            public Action ObserveLocalInterrupt(Func<string, bool> isTarget, bool awaitsAnswer = false)
            {
                var open = new List<KeyValuePair<string, Slot>>();
                lock (_stateLock)
                    foreach (KeyValuePair<string, Slot> pair in _slots)
                        if (!pair.Value.Closed) open.Add(pair);

                // isTarget reads the room's routing, so it runs outside the lock.
                var marked = new List<Slot>();
                foreach (KeyValuePair<string, Slot> pair in open)
                    if (isTarget(pair.Key)) marked.Add(pair.Value);

                int answers = awaitsAnswer ? 1 : 0;
                lock (_stateLock)
                    foreach (Slot slot in marked)
                    {
                        slot.LocalInterrupts++;
                        slot.InterruptAnswersPending += answers;
                    }

                return () =>
                {
                    lock (_stateLock)
                        foreach (Slot slot in marked)
                        {
                            slot.LocalInterrupts--;
                            slot.InterruptAnswersPending -= answers;
                        }
                };
            }

            /// <summary>
            ///     The server answered a local <c>interrupt-bot</c> for the participant. A refusal keeps the reply going,
            ///     so the interrupt's mark on it is taken back and the reply does not close at its next pause. Once no
            ///     answer is pending, a stop that crossed the interrupt closes the reply as interrupted when the server
            ///     did stop it. A wait for the reply's next tool-call round that began before the answer does nothing.
            /// </summary>
            public TurnCompletion? ObserveInterruptAnswer(string participantId, bool refused)
            {
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) || slot.Closed ||
                        slot.InterruptAnswersPending == 0)
                        return null;

                    slot.InterruptAnswersPending--;
                    if (refused) slot.LocalInterrupts--;
                    slot.Touch();
                    if (slot.InterruptAnswersPending > 0 || !slot.StopAwaitsInterruptAnswer) return null;

                    slot.StopAwaitsInterruptAnswer = false;
                    return slot.SupersededLocally ? slot.Close(true, isSynthesized: true) : null;
                }
            }

            /// <summary>
            ///     Completes a reply that never spoke when the server will send no completion for it: its text ended
            ///     with character speech off. A round that called a tool is followed by the model's next round, so its
            ///     close is held like a server completion.
            /// </summary>
            public TurnCompletion? CloseUnspokenReply(string participantId) => CloseUnspokenReply(participantId, out _);

            /// <summary>
            ///     Overload of <see cref="CloseUnspokenReply(string)" /> that also reports in <paramref name="held" />
            ///     whether this call held the reply's completion, for diagnostics only.
            /// </summary>
            public TurnCompletion? CloseUnspokenReply(string participantId, out bool held)
            {
                held = false;
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) || slot.Closed || slot.Spoke)
                        return null;
                    if (slot.AwaitsNextRound)
                    {
                        slot.Hold(isSynthesized: true);
                        held = true;
                        return null;
                    }

                    return slot.Close(false, isSynthesized: true);
                }
            }

            /// <summary>
            ///     The connection ended, so the server completes none of the open replies. Closes each once as aborted
            ///     and returns its completion with the participant it belongs to.
            /// </summary>
            public List<(string ParticipantId, TurnCompletion Completion)> CloseOpenRepliesOnDisconnect()
            {
                var closed = new List<(string, TurnCompletion)>();
                lock (_stateLock)
                    foreach (KeyValuePair<string, Slot> pair in _slots)
                        if (!pair.Value.Closed)
                            closed.Add((pair.Key, pair.Value.Close(false, isSynthesized: true, wasAborted: true,
                                abortReason: CharacterTurnCompleted.DisconnectedAbortReason)));
                return closed;
            }

            /// <summary>
            ///     The reply an emotion or action batch of the participant belongs to: its current reply, or the one
            ///     that ended last until the next reply opens. <paramref name="replyCutShort" /> is true when that
            ///     reply closed cut short (interrupted or aborted), so the effect arrived after the reply ended early.
            /// </summary>
            public string ResolveReplyForEffect(string participantId, out bool replyCutShort)
            {
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot))
                    {
                        replyCutShort = false;
                        return string.Empty;
                    }

                    replyCutShort = slot.Closed && slot.ClosedCutShort;
                    return slot.TurnId;
                }
            }

            /// <summary>
            ///     The turn id of the participant's reply while it is open; empty when none is. Unlike
            ///     <see cref="ResolveReplyForEffect" /> a reply that already ended does not count: a failure reported
            ///     after it is not that reply's.
            /// </summary>
            public string OpenReplyTurnId(string participantId)
            {
                lock (_stateLock)
                    return _slots.TryGetValue(participantId ?? string.Empty, out Slot slot) && !slot.Closed
                        ? slot.TurnId
                        : string.Empty;
            }

            // With ids the server completes an interrupted reply itself. A local interrupt always stops the bot;
            // after the server's own detection only a stop right after the player started is one.
            private static bool EndsInterruptedReply(Slot slot, DateTime now) =>
                !slot.Closed && !slot.SpeechHadIds && (slot.SupersededLocally || IsStopForPlayer(slot, now));

            private static bool IsStopForPlayer(Slot slot, DateTime now) =>
                slot.SupersededByPlayer &&
                (now - slot.PlayerStartedAtUtc).TotalMilliseconds <= ServerVoiceInterruptionWindowMs;

            /// <summary>
            ///     <c>bot-turn-completed</c>. Returns the completion to publish, or <c>null</c> with the reason when it
            ///     belongs to a reply that already closed or to another reply.
            /// </summary>
            public TurnCompletion? ObserveTurnCompleted(
                string participantId,
                string responseId,
                bool wasInterrupted,
                bool wasAborted,
                string abortReason,
                out string dropReason)
            {
                string key = participantId ?? string.Empty;
                string serverId = responseId?.Trim() ?? string.Empty;
                lock (_stateLock)
                {
                    _slots.TryGetValue(key, out Slot slot);
                    dropReason = slot == null ? null : StaleCompletionReason(slot, serverId);
                    // An earlier reply's interrupted completion can trail the next reply's bot-llm-started: the turn
                    // tracker's has no id, and the transport's can name an id the earlier reply never showed.
                    if (dropReason == null && wasInterrupted && slot?.Spoke != true &&
                        slot?.ServerIds.Contains(serverId) != true)
                        dropReason = slot == null
                            ? "interrupted completion for a reply the SDK never saw"
                            : "interrupted completion for another reply before this reply spoke";
                    if (dropReason != null) return null;

                    slot ??= OpenSlotLocked(key);
                    slot.Alias(serverId);
                    slot.MarkActive();
                    // The server completes a reply once, however many rounds it took: a tool-call round that
                    // continues the reply sends no completion (core-service docs/VOICE_TURN_BOUNDARIES.md). So a
                    // completion ends the reply, except while a tool call runs or the next round is likely.
                    if (!wasInterrupted && !wasAborted && slot.AwaitsNextRound)
                    {
                        slot.Hold(isSynthesized: false);
                        dropReason = HeldForNextRoundReason;
                        return null;
                    }

                    return slot.Close(wasInterrupted, isSynthesized: false, wasAborted, abortReason);
                }
            }

            private static string StaleCompletionReason(Slot slot, string serverId)
            {
                if (serverId.Length > 0 && !slot.ServerIds.Contains(serverId))
                {
                    if (slot.RetiredServerIds.Contains(serverId)) return "completion for an earlier reply";
                    // The rounds of a reply that calls a tool can carry different server ids (core-service gives a tool
                    // continuation its fallback response owner), so the reply's one completion can name an id that no
                    // speech or text of the reply showed.
                    if (slot.ServerIds.Count > 0 && slot.RoundsStarted < 2) return "completion for another reply";
                }

                return slot.Closed ? "reply already completed" : null;
            }

            /// <summary>
            ///     A tool-call message of the participant's reply. <c>llm-function-call-started</c> carries no id and
            ///     counts a call the model asked for; <c>-in-progress</c> names it; <c>-stopped</c> ends it, and a call
            ///     that returned makes the model's next round likely. Returns the reply's turn id, and in
            ///     <paramref name="completion" /> the reply's held completion when nothing is left to wait for.
            /// </summary>
            public string ObserveToolCall(string participantId, CharacterToolCallStage stage, string toolCallId,
                bool cancelled, out TurnCompletion? completion)
            {
                completion = null;
                string id = toolCallId?.Trim() ?? string.Empty;
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot)) return string.Empty;
                    if (slot.Closed) return slot.TurnId;
                    slot.MarkActive();
                    slot.Progressed = true;

                    switch (stage)
                    {
                        case CharacterToolCallStage.Started:
                            slot.ToolCallsStarting++;
                            break;
                        case CharacterToolCallStage.InProgress:
                            if (slot.ToolCallsStarting > 0) slot.ToolCallsStarting--;
                            if (id.Length > 0) slot.ToolCallsRunning.Add(id);
                            break;
                        case CharacterToolCallStage.Stopped:
                            // After the server's backstop timeout reported a call stopped, its late result arrives as a
                            // second stop for a call no longer running, which changes nothing.
                            bool known = slot.ToolCallsRunning.Remove(id);
                            if (!known && slot.ToolCallsStarting > 0)
                            {
                                slot.ToolCallsStarting--;
                                known = true;
                            }

                            if (known && !cancelled) slot.NextRoundExpected = true;
                            break;
                    }

                    slot.Touch();
                    if (!slot.AwaitsNextRound) completion = CloseHeldLocked(slot);
                    return slot.TurnId;
                }
            }

            /// <summary>
            ///     <c>llm-no-response</c>: the model declined through a tool that asks for no next round. Returns the
            ///     reply's held completion when nothing else is left to wait for.
            /// </summary>
            public TurnCompletion? ObserveNoResponse(string participantId)
            {
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) || slot.Closed) return null;
                    slot.MarkActive();
                    slot.Progressed = true;
                    slot.NoNextRound = true;
                    slot.Touch();
                    return slot.AwaitsNextRound ? null : CloseHeldLocked(slot);
                }
            }

            /// <summary>
            ///     Whether the participant's reply holds a completion that only the model's next round can still
            ///     replace, and the version to hand back to <see cref="ReleaseHeldCompletion" /> after the wait.
            /// </summary>
            public bool TryGetReleasableHold(string participantId, out long holdVersion)
            {
                lock (_stateLock)
                {
                    holdVersion = 0;
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) || slot.Closed ||
                        !slot.CompletionHeld || slot.ToolCallsPending || slot.SupersededByPlayer)
                        return false;
                    holdVersion = slot.HoldVersion;
                    return true;
                }
            }

            /// <summary>
            ///     No next round started: the held completion ends the reply, unless anything happened to the reply
            ///     since <paramref name="holdVersion" />, or the player is interrupting it and the interruption closes
            ///     it instead.
            /// </summary>
            public TurnCompletion? ReleaseHeldCompletion(string participantId, long holdVersion)
            {
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) || slot.Closed ||
                        slot.HoldVersion != holdVersion || slot.ToolCallsPending)
                        return null;
                    return CloseHeldLocked(slot);
                }
            }

            // A held reply is silent, so no bot-stopped-speaking or user-stopped-speaking ever arrives for it. It
            // defers only to the player's own interruption, which the server (or ObserveUserStoppedSpeaking) still
            // closes; a local interrupt-bot has no such follow-up, so it closes the reply here instead, once the server
            // answered it: a refused one leaves the reply waiting for its next round.
            private static TurnCompletion? CloseHeldLocked(Slot slot)
            {
                if (!slot.CompletionHeld || slot.SupersededByPlayer || slot.InterruptAnswersPending > 0) return null;
                return slot.SupersededLocally
                    ? slot.Close(true, isSynthesized: true)
                    : slot.Close(false, slot.HeldCompletionIsSynthesized);
            }

            /// <summary>
            ///     Identity for character text. Explicit <c>turn_id</c> and <c>message_id</c> fields win; otherwise
            ///     the text belongs to the current slot. A <c>response_id</c> on the text aliases the slot. Text after
            ///     <see cref="ExpectNewReply" /> on a closed reply opens a new one.
            /// </summary>
            public TranscriptIdentity ResolveTranscriptIdentity(
                string participantId,
                string responseId,
                string messageId,
                string turnId)
            {
                string key = participantId ?? string.Empty;
                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(key, out Slot slot) || (slot.Closed && slot.NewReplyExpected))
                        slot = OpenSlotLocked(key);
                    slot.MarkActive();
                    slot.Progressed = true;
                    slot.Alias(responseId);
                    return new TranscriptIdentity(
                        ResolveFirstNonEmpty(turnId, slot.TurnId),
                        ResolveFirstNonEmpty(messageId, turnId, responseId, slot.TurnId),
                        ResolveFirstNonEmpty(responseId, slot.ResponseId),
                        slot.TurnId,
                        slot.RoundsStarted);
                }
            }

            /// <summary>
            ///     A group conversation gave the participant's member a new line. Its <c>bot-llm-started</c> can be
            ///     lost, so its first text opens a new reply instead of landing on the closed one before it. Only a
            ///     closed reply is marked: an open one is either this line's already, or ends by its own completion,
            ///     and a relayed copy of the line's start changes nothing. The reply's <c>bot-llm-started</c> or
            ///     speech opens the new reply anyway; <see cref="ObserveLineEnded" /> takes the mark back.
            /// </summary>
            public void ExpectNewReply(string participantId)
            {
                lock (_stateLock)
                    if (_slots.TryGetValue(participantId ?? string.Empty, out Slot slot) && slot.Closed)
                        slot.NewReplyExpected = true;
            }

            /// <summary>
            ///     A group conversation line of the participant's member ended. A new reply the line announced and
            ///     never started is no longer expected. Returns whether the participant has a reply that only its
            ///     completion can still end, with the version to hand to <see cref="CloseIfStale" />.
            /// </summary>
            public bool ObserveLineEnded(string participantId, out long activityVersion)
            {
                lock (_stateLock)
                {
                    if (_slots.TryGetValue(participantId ?? string.Empty, out Slot slot)) slot.NewReplyExpected = false;
                    return TryGetIdleReplyLocked(slot, out activityVersion);
                }
            }

            /// <summary>
            ///     Whether the participant's reply is open with nothing left to come but its completion: no tool call
            ///     or next round, and no interruption by the player, whose stop closes it. The version goes to
            ///     <see cref="CloseIfStale" /> after the wait.
            /// </summary>
            public bool TryGetIdleReply(string participantId, out long activityVersion)
            {
                lock (_stateLock)
                {
                    _slots.TryGetValue(participantId ?? string.Empty, out Slot slot);
                    return TryGetIdleReplyLocked(slot, out activityVersion);
                }
            }

            /// <summary>
            ///     The reply's <c>bot-turn-completed</c> was lost: closes it once as synthesized, unless anything
            ///     happened to it since <paramref name="activityVersion" /> or it now waits for something other than
            ///     its completion. A reply a local interrupt or press reached closes as interrupted.
            /// </summary>
            public TurnCompletion? CloseIfStale(string participantId, long activityVersion, bool interrupted)
            {
                lock (_stateLock)
                {
                    _slots.TryGetValue(participantId ?? string.Empty, out Slot slot);
                    if (!TryGetIdleReplyLocked(slot, out long current) || current != activityVersion) return null;
                    return slot.Close(interrupted || slot.SupersededLocally, isSynthesized: true);
                }
            }

            private static bool TryGetIdleReplyLocked(Slot slot, out long activityVersion)
            {
                activityVersion = slot?.ActivityVersion ?? 0;
                return slot is
                    { Closed: false, AwaitsNextRound: false, ToolCallsPending: false, SupersededByPlayer: false };
            }

            /// <summary>
            ///     Moves the reply seen before the participant's identity was known to that participant, unless the
            ///     participant has an open reply of its own. A closed reply it replaces passes on its server ids, so
            ///     their late completions are still recognised.
            /// </summary>
            public void PromoteAnonymousParticipant(string participantId)
            {
                if (string.IsNullOrWhiteSpace(participantId)) return;

                lock (_stateLock)
                {
                    if (!_slots.TryGetValue(string.Empty, out Slot anonymous)) return;
                    if (_slots.TryGetValue(participantId, out Slot own))
                    {
                        if (!own.Closed) return;
                        anonymous.Retire(own);
                    }

                    _slots[participantId] = anonymous;
                    _slots.Remove(string.Empty);
                }
            }

            internal bool IsSpeaking(string participantId)
            {
                lock (_stateLock)
                    return _slots.TryGetValue(participantId ?? string.Empty, out Slot slot) && slot.Speaking;
            }

            private Slot OpenSlotLocked(string key)
            {
                _slots.TryGetValue(key, out Slot previous);
                var slot = new Slot(NewTurnId(key), previous);
                _slots[key] = slot;
                return slot;
            }

            private static string NewTurnId(string participantId)
            {
                long number = Interlocked.Increment(ref s_lastTurnNumber);
                return string.IsNullOrWhiteSpace(participantId)
                    ? $"{TurnIdMarker}{number:D6}"
                    : $"{participantId}:{TurnIdMarker}{number:D6}";
            }

            private static string ResolveFirstNonEmpty(params string[] values)
            {
                if (values == null) return string.Empty;

                foreach (string value in values)
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;

                return string.Empty;
            }

            internal readonly struct SpeechObservation
            {
                public SpeechObservation(in LipSyncResponseOwner owner, string turnId, string responseId,
                    bool isStale = false, TurnCompletion? completion = null, bool stopAlreadyReported = false)
                {
                    Owner = owner;
                    TurnId = turnId ?? string.Empty;
                    ResponseId = responseId ?? string.Empty;
                    IsStale = isStale;
                    Completion = completion;
                    StopAlreadyReported = stopAlreadyReported;
                }

                /// <summary>The server owner reported to lip-sync.</summary>
                public LipSyncResponseOwner Owner { get; }

                /// <summary>The reply's local turn id; empty when the speech belongs to no known reply.</summary>
                public string TurnId { get; }

                /// <summary>The reply's latest server response id, or its turn id when the server sent none.</summary>
                public string ResponseId { get; }

                /// <summary>Whether this stop names another reply's owner than the one speaking.</summary>
                public bool IsStale { get; }

                /// <summary>The completion to publish after this stop, when the stop ends an interrupted reply.</summary>
                public TurnCompletion? Completion { get; }

                /// <summary>
                ///     Whether this stop arrived after its reply closed while speaking, which already reported the
                ///     character stopped (<see cref="TurnCompletion.EndedOpenSpeech" />).
                /// </summary>
                public bool StopAlreadyReported { get; }
            }

            internal readonly struct TranscriptIdentity
            {
                public TranscriptIdentity(string turnId, string messageId, string responseId, string slotTurnId,
                    int roundNumber)
                {
                    TurnId = turnId ?? string.Empty;
                    MessageId = messageId ?? string.Empty;
                    ResponseId = responseId ?? string.Empty;
                    SlotTurnId = slotTurnId ?? string.Empty;
                    RoundNumber = roundNumber;
                }

                public string TurnId { get; }
                public string MessageId { get; }
                public string ResponseId { get; }

                /// <summary>
                ///     The reply slot's own turn id, unaffected by an explicit <c>turn_id</c> on the text. Speech and
                ///     completion events key the spoken-line projector by this id, so text feeding the projector must
                ///     use the same id space instead of <see cref="TurnId" />.
                /// </summary>
                public string SlotTurnId { get; }

                /// <summary>The reply's current model round, 1 for the first.</summary>
                public int RoundNumber { get; }
            }

            internal readonly struct TurnCompletion
            {
                public TurnCompletion(string turnId, string responseId, bool wasInterrupted, bool wasAborted,
                    string abortReason, bool isSynthesized, bool endedOpenSpeech = false,
                    LipSyncResponseOwner speechOwner = default)
                {
                    TurnId = turnId ?? string.Empty;
                    ResponseId = responseId ?? string.Empty;
                    WasInterrupted = wasInterrupted;
                    WasAborted = wasAborted;
                    AbortReason = abortReason ?? string.Empty;
                    IsSynthesized = isSynthesized;
                    EndedOpenSpeech = endedOpenSpeech;
                    SpeechOwner = speechOwner;
                }

                public string TurnId { get; }
                public string ResponseId { get; }
                public bool WasInterrupted { get; }
                public bool WasAborted { get; }
                public string AbortReason { get; }
                public bool IsSynthesized { get; }

                /// <summary>
                ///     The reply was still marked speaking when it closed: its <c>bot-stopped-speaking</c> was lost or
                ///     comes later, so the character's speech is reported stopped with the completion.
                /// </summary>
                public bool EndedOpenSpeech { get; }

                /// <summary>The server owner of the speech still open at close, reported to lip sync with the stop.</summary>
                public LipSyncResponseOwner SpeechOwner { get; }
            }

            private sealed class Slot
            {
                private const int RetiredServerIdLimit = 64;
                private string _latestServerId = string.Empty;

                public Slot(string turnId, Slot previous)
                {
                    TurnId = turnId;
                    MarkActive();
                    RetiredServerIds = previous?.RetiredServerIds ?? new HashSet<string>(StringComparer.Ordinal);
                    if (previous != null) Retire(previous);
                }

                public string TurnId { get; }
                public string ResponseId => _latestServerId.Length > 0 ? _latestServerId : TurnId;
                public HashSet<string> ServerIds { get; } = new(StringComparer.Ordinal);

                /// <summary>Server ids of this participant's earlier replies.</summary>
                public HashSet<string> RetiredServerIds { get; }

                public LipSyncResponseOwner SpeechOwner { get; set; }
                public bool Spoke { get; set; }
                public bool Speaking { get; set; }
                public bool SpeechHadIds { get; set; }
                public bool Superseded => SupersededByPlayer || SupersededLocally;
                public bool SupersededByPlayer { get; set; }
                public DateTime PlayerStartedAtUtc { get; private set; }

                /// <summary>Local <c>interrupt-bot</c> sends that reached this reply and have not failed.</summary>
                public int LocalInterrupts { get; set; }
                public bool SupersededLocally => LocalInterrupts > 0;

                /// <summary>Local <c>interrupt-bot</c> sends that reached this reply and the server has not answered.</summary>
                public int InterruptAnswersPending { get; set; }

                /// <summary>The reply stopped speaking while an interrupt awaited its answer, which decides how it ends.</summary>
                public bool StopAwaitsInterruptAnswer { get; set; }

                /// <summary>A later start while the reply is speaking restarts the interruption window.</summary>
                public void SupersedeByPlayer(DateTime nowUtc)
                {
                    if (Closed || (SupersededByPlayer && !Speaking)) return;
                    SupersededByPlayer = true;
                    PlayerStartedAtUtc = nowUtc;
                }

                public bool Closed { get; private set; }

                /// <summary>Whether the reply closed cut short: interrupted or aborted.</summary>
                public bool ClosedCutShort { get; private set; }

                // Every bot-llm-started of the reply is a round. A slot opened by speech, text or a completion
                // instead of bot-llm-started still counts as that reply's first round.
                public int RoundsStarted { get; set; } = 1;

                /// <summary>
                ///     Text, speech, a tool call or the model's stop arrived since the round's <c>bot-llm-started</c>,
                ///     so another start is not a repeat of it.
                /// </summary>
                public bool Progressed { get; set; }

                /// <summary>Tool calls the model asked for that the server has not reported running yet.</summary>
                public int ToolCallsStarting { get; set; }

                /// <summary>Ids of the reply's tool calls that are running.</summary>
                public HashSet<string> ToolCallsRunning { get; } = new(StringComparer.Ordinal);

                /// <summary>A tool call returned, so the model's next round is likely.</summary>
                public bool NextRoundExpected { get; set; }

                /// <summary>The model declined through a tool that asks for no next round.</summary>
                public bool NoNextRound { get; set; }

                public bool ToolCallsPending => ToolCallsStarting > 0 || ToolCallsRunning.Count > 0;

                /// <summary>Whether a <c>bot-llm-started</c> now is the reply's next round rather than a new reply.</summary>
                public bool AwaitsNextRound => !NoNextRound && (ToolCallsPending || NextRoundExpected);

                /// <summary>The reply's completion arrived while it awaited its next round.</summary>
                public bool CompletionHeld { get; private set; }

                public bool HeldCompletionIsSynthesized { get; private set; }

                /// <summary>Changes on every tool-call message, hold and round, so a release decided earlier does nothing.</summary>
                public long HoldVersion { get; private set; }

                public void Hold(bool isSynthesized)
                {
                    CompletionHeld = true;
                    HeldCompletionIsSynthesized = isSynthesized;
                    HoldVersion++;
                }

                /// <summary>Gives up a held completion without closing the reply.</summary>
                public void ClearHold() => CompletionHeld = false;

                public void StartNextRound()
                {
                    RoundsStarted++;
                    Progressed = false;
                    ToolCallsStarting = 0;
                    NextRoundExpected = false;
                    CompletionHeld = false;
                    HoldVersion++;
                }

                public void Touch() => HoldVersion++;

                /// <summary>
                ///     Changes on every text, speech, tool-call or model message of the reply, so a close for a lost
                ///     completion decided earlier does nothing. Unique across replies, including participant promotion. Separate from <see cref="HoldVersion" />.
                /// </summary>
                public long ActivityVersion { get; private set; }

                public void MarkActive() => ActivityVersion = Interlocked.Increment(ref s_lastActivityVersion);

                /// <summary>The reply was closed while still marked speaking.</summary>
                public bool EndedOpenSpeech { get; private set; }

                /// <summary>
                ///     The member's next line started after this reply closed; see <see cref="ExpectNewReply" />.
                /// </summary>
                public bool NewReplyExpected { get; set; }

                /// <summary>Takes on an earlier reply's server ids, its own and those it retired.</summary>
                public void Retire(Slot earlier)
                {
                    if (RetiredServerIds.Count > RetiredServerIdLimit) RetiredServerIds.Clear();
                    if (earlier.RetiredServerIds != RetiredServerIds) RetiredServerIds.UnionWith(earlier.RetiredServerIds);
                    RetiredServerIds.UnionWith(earlier.ServerIds);
                }

                public void Alias(string serverId)
                {
                    if (string.IsNullOrWhiteSpace(serverId)) return;
                    ServerIds.Add(serverId);
                    _latestServerId = serverId;
                }

                public TurnCompletion Close(bool wasInterrupted, bool isSynthesized, bool wasAborted = false,
                    string abortReason = null)
                {
                    Closed = true;
                    CompletionHeld = false;
                    ClosedCutShort = wasInterrupted || wasAborted;
                    LipSyncResponseOwner openSpeechOwner = SpeechOwner;
                    SpeechOwner = default;
                    EndedOpenSpeech = Speaking;
                    Speaking = false;
                    return new TurnCompletion(TurnId, ResponseId, wasInterrupted, wasAborted, abortReason, isSynthesized,
                        EndedOpenSpeech, openSpeechOwner);
                }
            }
        }
    }
}
