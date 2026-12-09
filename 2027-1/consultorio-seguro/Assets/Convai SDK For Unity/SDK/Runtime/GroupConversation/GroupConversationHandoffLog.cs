using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Times each handoff from one line to the next: the previous line's audible end, the next line's
    ///     <c>conversation-line-started</c> arrival, its bot-started arrival, and the next speaker's audible start.
    ///     The silence the player hears splits into the wait for the line-started (the server's turn-taking), the
    ///     start from it to audio (release, remaining generation, lip-sync processing, transport and playback),
    ///     and the client share from bot-started to audio. Preparation before line-started is not included in start;
    ///     an unprepared line can still include its full generation time. Logs one Info line per handoff and keeps
    ///     the newest <see cref="SampleCapacity" /> of each in memory. Also logs one Info line per line, the answer to
    ///     a press included: its start when first heard, or its status when it ends or is superseded unheard, and
    ///     whether a press muted its speaker. That tells audio lost at the start of a line from room events that
    ///     arrive late. Never logs what was said.
    /// </summary>
    /// <remarks>
    ///     A speaker's bot-started, first valid lip-sync frame and audible start go to their newest line until it ends;
    ///     ones that arrive before the line-started wait for it, so audio heard first gives a negative start. A press
    ///     ends the chain: the answer to it is a player turn, not a handoff. A handoff across a line that was never
    ///     heard (declined, failed or lost) is logged as excluded. An inferred line has no real line-started time, so
    ///     it counts towards neither wait nor start. Times are the session clock when the event reached the main
    ///     thread. Native playback reports a stop <see cref="PlaybackStopDelaySeconds" /> after the last audible
    ///     sample, so the audible end is the stop's arrival minus that delay. A stop the SDK forces comes at once: a
    ///     press ends the chain anyway, but a stream that closes mid-line reads its end that much early.
    ///     Client line events do not identify preparation attempts; backend metrics count prepared releases and
    ///     discarded drafts. A completed line can end before it is heard, so its heard line can follow its unheard one.
    /// </remarks>
    internal sealed class GroupConversationHandoffLog
    {
        internal const int SampleCapacity = 256;

        // LiveKit.AudioStream.StopTimeoutSeconds: native playback stops after this long without an audible sample.
        internal const double PlaybackStopDelaySeconds = 0.5d;

        private const string LogPrefix = "[Convai Group Conversation]";

        private readonly GroupConversationSession _session;
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly Func<double> _clock;
        private readonly SubscriptionToken _playbackToken;
        private readonly SubscriptionToken _speechToken;
        private readonly SubscriptionToken _lipSyncToken;
        // One per member, by character id.
        private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
        private readonly Samples _silence = new();
        private readonly Samples _wait = new();
        private readonly Samples _start = new();
        private readonly Samples _client = new();
        private LineTimes _lastHeard;
        private LineTimes _newest;
        private bool _disposed;

        internal GroupConversationHandoffLog(GroupConversationSession session, IEventHub eventHub, ILogger logger,
            Func<double> clock)
        {
            _session = session;
            _eventHub = eventHub;
            _logger = logger;
            _clock = clock;
            foreach (GroupMember member in session.Members)
                if (!string.IsNullOrEmpty(member.CharacterId))
                    _tracks[member.CharacterId] = new Track(member.CharacterId,
                        member.Character != null ? member.Character.CharacterName : member.MembershipId);
            _playbackToken = eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(OnPlayback);
            _speechToken = eventHub.Subscribe<CharacterSpeechStateChanged>(OnSpeech);
            _lipSyncToken = eventHub.Subscribe<LipSyncPackedDataReceived>(OnLipSync);
        }

        /// <summary>Previous line's audible end to the next line's audible start, in ms.</summary>
        internal LatencyStats Silence => _silence.Stats();

        /// <summary>Previous line's audible end to the next line's line-started arrival, in ms.</summary>
        internal LatencyStats Wait => _wait.Stats();

        /// <summary>Line-started arrival to the speaker's audible start, in ms; negative if audio came first.</summary>
        internal LatencyStats Start => _start.Stats();

        /// <summary>The speaker's bot-started arrival to its audible start, in ms: the client's share.</summary>
        internal LatencyStats Client => _client.Stats();

        /// <summary>Handoffs logged but left out of the stats because a line between them was never heard.</summary>
        internal int ExcludedCount { get; private set; }

        /// <param name="speakerWasMuted">Whether a press muted the speaker when the line-started arrived.</param>
        internal void OnLineStarted(ConversationLine line, bool speakerWasMuted)
        {
            if (_disposed || !TryGetTrack(line.SpeakerMembershipId, out Track track)) return;

            LineTimes times = track.Current;
            if (times is not { Line: null })
            {
                // The speaker's previous line can no longer be heard.
                if (times is { LineEnded: null, AudibleStart: null }) LogUnheard(times, "superseded");
                times = track.Current = new LineTimes(track);
            }

            times.Line = line;
            times.LineStarted = _clock();
            times.MutedAtLineStart = speakerWasMuted;
            times.Previous = _lastHeard;
            // A line between the two was never heard: declined, failed, or its audio was lost.
            if (_newest != null && _newest != _lastHeard && !_newest.AudibleStart.HasValue)
                times.Excluded = _newest.Line.Status is ConversationLineStatus.Declined or ConversationLineStatus.Failed
                    ? StatusName(_newest.Line.Status)
                    : "unheard";
            _newest = times;
            // Only the newest handoff can still wait for its previous line to fall silent.
            if (_lastHeard != null) _lastHeard.Previous = null;
            if (times.AudibleStart.HasValue) OnHeard(times);
        }

        internal void OnLineEnded(ConversationLine line)
        {
            if (_disposed || !TryGetTrack(line.SpeakerMembershipId, out Track track)) return;

            LineTimes times = Find(track.Current, line) ?? Find(track.Audible, line) ?? Find(track.Speaking, line);
            if (times == null) return;

            times.LineEnded = _clock();
            // A declined line never had audio, and one no longer current was logged when it was superseded.
            if (times == track.Current && !times.AudibleStart.HasValue && line.Status != ConversationLineStatus.Declined)
                LogUnheard(times, StatusName(line.Status));
        }

        /// <summary>A press silences everyone: what follows answers the player, so no open handoff completes.</summary>
        internal void OnPress()
        {
            if (_disposed) return;

            if (_newest != null) _newest.Previous = null;
            if (_lastHeard != null) _lastHeard.Previous = null;
            _lastHeard = null;
            foreach (Track track in _tracks.Values)
                if (track.Current is { Line: null }) track.Current = null;
        }

        internal void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            _eventHub.Unsubscribe(_playbackToken);
            _eventHub.Unsubscribe(_speechToken);
            _eventHub.Unsubscribe(_lipSyncToken);
            _tracks.Clear();
            _lastHeard = _newest = null;
        }

        private void OnPlayback(CharacterAudioPlaybackStateChanged change)
        {
            if (_disposed || !TryGetTrackByCharacter(change.CharacterId, out Track track)) return;

            double now = _clock();
            if (!change.IsPlaying)
            {
                LineTimes stopped = track.Audible;
                track.Audible = null;
                if (stopped == null) return;
                stopped.AudibleEnd = now - PlaybackStopDelaySeconds;
                if (_lastHeard?.Previous == stopped) TryLog(_lastHeard);
                return;
            }

            LineTimes times = Target(track);
            track.Audible = times;
            if (times.AudibleStart.HasValue)
            {
                // Audio resumed after a gap inside the line.
                times.AudibleEnd = null;
                return;
            }

            times.AudibleStart = now;
            times.MutedAtAudio = _session.IsSuppressed(change.CharacterId);
            if (times.Line != null) OnHeard(times);
        }

        private void OnSpeech(CharacterSpeechStateChanged change)
        {
            if (_disposed || !TryGetTrackByCharacter(change.CharacterId, out Track track)) return;

            if (!change.IsSpeaking)
            {
                // A stop can be a pause between sentences; the last one counts.
                if (track.Speaking != null) track.Speaking.BotStopped = _clock();
                return;
            }

            LineTimes times = Target(track);
            times.BotStarted ??= _clock();
            track.Speaking = times;
        }

        private void OnLipSync(LipSyncPackedDataReceived data)
        {
            if (_disposed || !data.IsValid || !TryGetTrackByCharacter(data.CharacterId, out Track track)) return;

            LineTimes times = Target(track);
            times.FirstLipSync ??= _clock();
        }

        // The speaker's newest line takes its events until it ends; a completed line can end before it is heard.
        // Anything later belongs to the speaker's next line, which has not started yet.
        private static LineTimes Target(Track track)
        {
            LineTimes current = track.Current;
            if (current != null && (current.Line == null || !current.LineEnded.HasValue ||
                                    (!current.AudibleStart.HasValue &&
                                     current.Line.Status == ConversationLineStatus.Completed)))
                return current;

            return track.Current = new LineTimes(track);
        }

        private void OnHeard(LineTimes times)
        {
            _lastHeard = times;
            LogHeard(times);
            TryLog(times);
        }

        private void LogHeard(LineTimes times)
        {
            if (_logger?.IsEnabled(LogLevel.Info, LogCategory.SDK) != true) return;

            StringBuilder text = DescribeLine(times)
                .Append(" start_ms=").Append(Ms(times.AudibleStart.Value - times.LineStarted)
                    .ToString(CultureInfo.InvariantCulture))
                .Append(" mutedAtLineStart=").Append(YesNo(times.MutedAtLineStart))
                .Append(" mutedAtAudio=").Append(YesNo(times.MutedAtAudio));
            _logger.Info(text.ToString(), LogCategory.SDK);
        }

        // The status as the log names it: "declined", "unknown" and so on.
        private static string StatusName(ConversationLineStatus status) => status.ToString().ToLowerInvariant();

        private void LogUnheard(LineTimes times, string status)
        {
            if (_logger?.IsEnabled(LogLevel.Info, LogCategory.SDK) != true) return;

            StringBuilder text = DescribeLine(times)
                .Append(" unheard=").Append(status)
                .Append(" after_ms=").Append(Ms(_clock() - times.LineStarted).ToString(CultureInfo.InvariantCulture))
                .Append(" mutedAtLineStart=").Append(YesNo(times.MutedAtLineStart))
                .Append(" mutedAtEnd=").Append(YesNo(_session.IsSuppressed(times.Track.CharacterId)));
            _logger.Info(text.ToString(), LogCategory.SDK);
        }

        private static StringBuilder DescribeLine(LineTimes times)
        {
            StringBuilder text = new StringBuilder(LogPrefix)
                .Append(" Line: line=").Append(times.Line.LineId).Append(" speaker='").Append(times.Track.Name)
                .Append("' gen=").Append(times.Line.Generation.ToString(CultureInfo.InvariantCulture));
            if (times.Line.IsInferred) text.Append(" inferred");
            return text;
        }

        private void TryLog(LineTimes next)
        {
            LineTimes previous = next.Previous;
            if (previous?.AudibleEnd == null || !next.AudibleStart.HasValue) return;

            next.Previous = null;
            double origin = previous.AudibleEnd.Value;
            double silence = next.AudibleStart.Value - origin;
            double wait = next.LineStarted - origin;
            double start = next.AudibleStart.Value - next.LineStarted;
            double? client = next.AudibleStart - next.BotStarted;
            if (next.Excluded != null)
                ExcludedCount++;
            else
            {
                _silence.Add(Ms(silence));
                if (client.HasValue) _client.Add(Ms(client.Value));
                if (!next.Line.IsInferred)
                {
                    _wait.Add(Ms(wait));
                    _start.Add(Ms(start));
                }
            }

            if (_logger?.IsEnabled(LogLevel.Info, LogCategory.SDK) != true) return;

            var text = new StringBuilder(LogPrefix)
                .Append(" Handoff: from='").Append(previous.Track.Name).Append("' to='").Append(next.Track.Name)
                .Append("' silence_ms=").Append(Ms(silence).ToString(CultureInfo.InvariantCulture))
                .Append(" wait_ms=").Append(Ms(wait).ToString(CultureInfo.InvariantCulture))
                .Append(" start_ms=").Append(Ms(start).ToString(CultureInfo.InvariantCulture));
            if (client.HasValue)
                text.Append(" client_ms=").Append(Ms(client.Value).ToString(CultureInfo.InvariantCulture));
            AppendSince(text, "prevBotStopped_ms", previous.BotStopped, origin);
            AppendSince(text, "prevLineEnded_ms", previous.LineEnded, origin);
            AppendSince(text, "botStarted_ms", next.BotStarted, origin);
            AppendSince(text, "lipSync_ms", next.FirstLipSync, origin);
            text.Append(" line=").Append(next.Line.LineId).Append(" prevLine=").Append(previous.Line.LineId);
            if (next.Line.IsInferred) text.Append(" inferred");
            if (previous.Track == next.Track) text.Append(" sameSpeaker");
            if (next.Excluded != null) text.Append(" excluded=").Append(next.Excluded);
            _logger.Info(text.ToString(), LogCategory.SDK);
        }

        private bool TryGetTrack(string membershipId, out Track track)
        {
            track = null;
            return _session.TryGetMember(membershipId, out GroupMember member) &&
                   TryGetTrackByCharacter(member.CharacterId, out track);
        }

        private bool TryGetTrackByCharacter(string characterId, out Track track)
        {
            track = null;
            return !string.IsNullOrEmpty(characterId) && _tracks.TryGetValue(characterId, out track);
        }

        private static LineTimes Find(LineTimes times, ConversationLine line) =>
            times != null && ReferenceEquals(times.Line, line) ? times : null;

        private static void AppendSince(StringBuilder text, string name, double? at, double origin)
        {
            if (at.HasValue)
                text.Append(' ').Append(name).Append('=')
                    .Append(Ms(at.Value - origin).ToString(CultureInfo.InvariantCulture));
        }

        private static long Ms(double seconds) => (long)Math.Round(seconds * 1000d, MidpointRounding.AwayFromZero);

        private static string YesNo(bool value) => value ? "yes" : "no";

        /// <summary>Order statistics of the newest samples, in ms. Percentiles interpolate between ranks.</summary>
        internal readonly struct LatencyStats
        {
            public LatencyStats(int count, double median, double p10, double p90, double min, double max)
            {
                Count = count;
                Median = median;
                Percentile10 = p10;
                Percentile90 = p90;
                Min = min;
                Max = max;
            }

            public int Count { get; }
            public double Median { get; }
            public double Percentile10 { get; }
            public double Percentile90 { get; }
            public double Min { get; }
            public double Max { get; }
        }

        private sealed class Samples
        {
            private readonly double[] _values = new double[SampleCapacity];
            private int _count;
            private int _next;

            public void Add(double value)
            {
                _values[_next] = value;
                _next = (_next + 1) % _values.Length;
                if (_count < _values.Length) _count++;
            }

            public LatencyStats Stats()
            {
                if (_count == 0) return default;

                var sorted = new double[_count];
                Array.Copy(_values, sorted, _count);
                Array.Sort(sorted);
                return new LatencyStats(_count, Quantile(sorted, 0.5d), Quantile(sorted, 0.1d), Quantile(sorted, 0.9d),
                    sorted[0], sorted[_count - 1]);
            }

            private static double Quantile(double[] sorted, double q)
            {
                double rank = q * (sorted.Length - 1);
                int low = (int)Math.Floor(rank);
                int high = Math.Min(low + 1, sorted.Length - 1);
                return sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
            }
        }

        private sealed class Track
        {
            public Track(string characterId, string name)
            {
                CharacterId = characterId;
                Name = name;
            }

            public string CharacterId { get; }
            public string Name { get; }

            // The speaker's newest line, or events still waiting for its line-started.
            public LineTimes Current { get; set; }

            // Where the newest bot-started went, and what is being heard while it is.
            public LineTimes Speaking { get; set; }
            public LineTimes Audible { get; set; }
        }

        // Session clock seconds. Line is null while the events wait for their line-started.
        private sealed class LineTimes
        {
            public LineTimes(Track track) => Track = track;

            public Track Track { get; }
            public ConversationLine Line { get; set; }
            public double LineStarted { get; set; }
            public double? BotStarted { get; set; }
            public double? FirstLipSync { get; set; }
            public double? AudibleStart { get; set; }
            public double? BotStopped { get; set; }
            public double? LineEnded { get; set; }
            public double? AudibleEnd { get; set; }
            public bool MutedAtLineStart { get; set; }
            public bool MutedAtAudio { get; set; }

            // The line heard before this one started, until the handoff is logged.
            public LineTimes Previous { get; set; }
            public string Excluded { get; set; }
        }
    }
}
