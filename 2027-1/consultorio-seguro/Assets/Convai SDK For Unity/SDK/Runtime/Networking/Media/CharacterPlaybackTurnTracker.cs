using System;
using System.Collections.Generic;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Networking.Media
{
    /// <summary>
    ///     Names the reply a character's audible playback belongs to, and says when a reply's playback is over.
    ///     Local playback knows when sound starts and stops but not whose sound it is; the server knows which
    ///     reply it is sending and when that reply is complete, but not when the player hears the end of it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A reply's playback is over when both are true: the reply has completed, and its audio is no longer
    ///         playing. They arrive in either order, so the reply is reported at whichever comes last: at the
    ///         playback stop when the completion came first, or at the completion when playback had already
    ///         stopped.
    ///     </para>
    ///     <para>
    ///         The server's speech stops are not used. One reply can stop speaking and start again, between
    ///         sentences or around a tool call, with a pause long enough for playback to stop in between, so a
    ///         speech stop followed by a playback stop does not mean the reply ended.
    ///     </para>
    ///     <para>
    ///         Only a reply with audio counts: one the server reported speaking, whose speech started while
    ///         playback was running or was followed by a playback start.
    ///     </para>
    /// </remarks>
    internal sealed class CharacterPlaybackTurnTracker
    {
        private static readonly IReadOnlyList<string> s_none = Array.Empty<string>();

        private readonly Dictionary<string, CharacterState> _characters = new(StringComparer.Ordinal);
        private readonly object _lock = new();

        /// <summary>The server started or stopped sending speech for <paramref name="turnId" />.</summary>
        public void ObserveSpeech(string characterId, string turnId, bool isSpeaking)
        {
            // A stop is not evidence of an end; see the remarks.
            if (!isSpeaking || string.IsNullOrEmpty(characterId) || string.IsNullOrEmpty(turnId)) return;

            lock (_lock)
            {
                CharacterState state = GetState(characterId);
                state.Sending = turnId;
                if (IsAtOrBefore(turnId, state.LastCompleted)) return;

                Reply reply = state.FindOrAdd(turnId);
                if (state.Playing)
                {
                    // Its audio joins the playback already running.
                    reply.Heard = true;
                    state.Playback = turnId;
                }
                else
                {
                    reply.AwaitingPlayback = true;
                }
            }
        }

        /// <summary>
        ///     <paramref name="turnId" /> completed, including one cut short. Returns it when its playback is over
        ///     now, because its audio had already stopped; otherwise null, and the playback stop reports it.
        /// </summary>
        /// <remarks>
        ///     A reply the SDK closed because the connection ended (<paramref name="endedWithConnection" />) is
        ///     ignored: its audio went with the connection, and that closure arrives after the connection's state
        ///     was cleared.
        /// </remarks>
        public string ObserveTurnCompleted(string characterId, string turnId, bool endedWithConnection)
        {
            if (endedWithConnection) return null;
            if (string.IsNullOrEmpty(characterId) || string.IsNullOrEmpty(turnId)) return null;

            lock (_lock)
            {
                if (!_characters.TryGetValue(characterId, out CharacterState state)) return null;

                Reply reply = state.Find(turnId);
                if (reply == null) return null;

                reply.Completed = true;
                // Audio the server announced after the last stop has not played yet; its stop will report it.
                if (state.Playing || !reply.Heard || reply.AwaitingPlayback) return null;

                state.RemoveThrough(reply);
                state.LastCompleted = turnId;
                return turnId;
            }
        }

        /// <summary>Audible playback started: the reply the server is sending, or empty.</summary>
        public string PlaybackStarted(string characterId)
        {
            if (string.IsNullOrEmpty(characterId)) return string.Empty;

            lock (_lock)
            {
                CharacterState state = GetState(characterId);
                state.Playing = true;
                foreach (Reply reply in state.Replies)
                {
                    if (!reply.AwaitingPlayback) continue;
                    reply.AwaitingPlayback = false;
                    reply.Heard = true;
                }

                state.Playback = state.Sending;
                return state.Playback ?? string.Empty;
            }
        }

        /// <summary>
        ///     Audible playback stopped. <paramref name="turnId" /> is the reply whose audio was playing, or empty.
        ///     Returns the replies whose playback is over with this stop, oldest first: the completed ones.
        /// </summary>
        public IReadOnlyList<string> PlaybackStopped(string characterId, out string turnId)
        {
            turnId = string.Empty;
            if (string.IsNullOrEmpty(characterId)) return s_none;

            lock (_lock)
            {
                if (!_characters.TryGetValue(characterId, out CharacterState state)) return s_none;

                state.Playing = false;
                turnId = state.Playback ?? string.Empty;

                List<string> over = null;
                Reply last = null;
                foreach (Reply reply in state.Replies)
                {
                    if (!reply.Heard || !reply.Completed) continue;
                    (over ??= new List<string>()).Add(reply.TurnId);
                    last = reply;
                }

                if (last == null) return s_none;

                state.LastCompleted = last.TurnId;
                state.RemoveThrough(last);
                return over;
            }
        }

        /// <summary>Forgets every character, for a new connection.</summary>
        public void Reset()
        {
            lock (_lock) _characters.Clear();
        }

        private CharacterState GetState(string characterId)
        {
            if (!_characters.TryGetValue(characterId, out CharacterState state))
            {
                state = new CharacterState();
                _characters[characterId] = state;
            }

            return state;
        }

        private static bool IsAtOrBefore(string turnId, string than)
        {
            if (than == null) return false;
            if (turnId == than) return true;
            return CharacterResponseState.TryGetTurnNumber(turnId, out long number) &&
                   CharacterResponseState.TryGetTurnNumber(than, out long other) &&
                   number < other;
        }

        private sealed class Reply
        {
            public string TurnId;

            /// <summary>Playback ran while the server was sending this reply's speech.</summary>
            public bool Heard;

            /// <summary>The server announced speech while playback was stopped, and it has not started since.</summary>
            public bool AwaitingPlayback;

            public bool Completed;
        }

        private sealed class CharacterState
        {
            private const int MaxUnplayedReplies = 8;

            /// <summary>Replies the server reported speaking whose playback is not over yet, oldest first.</summary>
            public readonly List<Reply> Replies = new();

            public bool Playing;

            /// <summary>The reply the server last started sending.</summary>
            public string Sending;

            /// <summary>The reply the current or last playback belongs to.</summary>
            public string Playback;

            /// <summary>The latest reply reported as over; it and earlier replies are not tracked again.</summary>
            public string LastCompleted;

            public Reply Find(string turnId)
            {
                foreach (Reply reply in Replies)
                    if (reply.TurnId == turnId)
                        return reply;
                return null;
            }

            public Reply FindOrAdd(string turnId)
            {
                Reply reply = Find(turnId);
                if (reply != null) return reply;

                // Unplayed replies may never be reported, so bound that queue. Played replies must stay
                // until their terminal completion and playback stop can report them, even in a long interval.
                int unplayed = 0, oldestUnplayed = -1;
                for (int i = 0; i < Replies.Count; i++)
                {
                    if (Replies[i].Heard) continue;
                    if (oldestUnplayed < 0) oldestUnplayed = i;
                    unplayed++;
                }
                if (unplayed == MaxUnplayedReplies) Replies.RemoveAt(oldestUnplayed);
                reply = new Reply { TurnId = turnId };
                Replies.Add(reply);
                return reply;
            }

            /// <summary>Drops <paramref name="reply" /> and every older one: a later reply's end outdates them.</summary>
            public void RemoveThrough(Reply reply)
            {
                int index = Replies.IndexOf(reply);
                if (index >= 0) Replies.RemoveRange(0, index + 1);
            }
        }
    }
}
