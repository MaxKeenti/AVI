using System;
using System.Collections.Generic;
using System.Text;
using Convai.Domain.Models;
using Convai.Runtime.Transcripts;

namespace Convai.Runtime.Protocol
{
    /// <summary>One line of a character's reply, published once the character is speaking it.</summary>
    internal readonly struct SpokenLine
    {
        public SpokenLine(string participantId, string turnId, string text, int index, TranscriptCaptionTiming timing)
        {
            ParticipantId = participantId ?? string.Empty;
            TurnId = turnId ?? string.Empty;
            Text = text ?? string.Empty;
            Index = index;
            Timing = timing;
        }

        public string ParticipantId { get; }

        /// <summary>The reply's local turn id.</summary>
        public string TurnId { get; }

        public string Text { get; }

        /// <summary>The line's position in its reply, from 0.</summary>
        public int Index { get; }

        /// <summary><see cref="TranscriptCaptionTiming.ServerProgress" /> when cut from the voice's word progress.</summary>
        public TranscriptCaptionTiming Timing { get; }
    }

    /// <summary>
    ///     Cuts each character reply into spoken lines, one per sentence, and releases a line only once the
    ///     character is speaking it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The server sends no text that follows the voice: <c>bot-tts-text</c> and sentence-level
    ///         <c>bot-output</c> never reach the client. Lines are built from what does arrive.
    ///     </para>
    ///     <para>
    ///         When the voice reports word timings, <c>bot-output</c> arrives as each word is played, and a line
    ///         is its sentence, published at the sentence's first word. Otherwise lines are cut from the reply's
    ///         generated text where the server's <c>bot-transcription</c> saw a sentence end, held until the
    ///         character starts speaking, then released. The text after the last sentence end becomes the last
    ///         line when the reply completes. An interrupted reply publishes nothing further, and a reply that
    ///         never spoke publishes nothing.
    ///     </para>
    ///     <para>
    ///         Which of the two applies is fixed per reply when it starts speaking, so a voice's first reply is
    ///         cut from generated text until its first word-timing update has been seen.
    ///     </para>
    /// </remarks>
    internal sealed class SpokenLineProjector
    {
        // The server's sentence ends (Pipecat SENTENCE_ENDING_PUNCTUATION). The Latin ones also end numbers
        // and abbreviations, so they only end a line before whitespace or at the end of the text. The non-Latin
        // ends and the closing marks that can trail them are shared with TranscriptTextMerge.
        private const string LatinSentenceEnds = ".!?;…";

        private static readonly SpokenLine[] NoLines = Array.Empty<SpokenLine>();

        private readonly Dictionary<string, Reply> _replies = new(StringComparer.Ordinal);

        /// <summary><c>bot-llm-text</c>.</summary>
        public void AppendGeneratedText(string participantId, string turnId, string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            lock (_replies)
            {
                Reply reply = Enter(participantId, turnId);
                if (reply.Closed || reply.ProgressMode) return;
                reply.Pending.Append(text);
            }
        }

        /// <summary>The server saw a sentence end in the reply's generated text.</summary>
        public IReadOnlyList<SpokenLine> EndSentence(string participantId)
        {
            lock (_replies)
            {
                if (!_replies.TryGetValue(participantId ?? string.Empty, out Reply reply) || reply.Closed ||
                    reply.ProgressMode)
                    return NoLines;

                string line = CutLine(reply.Pending);
                if (line == null) return NoLines;
                if (reply.Spoke) return new[] { reply.Line(participantId, line) };

                reply.Held.Add(line);
                return NoLines;
            }
        }

        /// <summary><c>bot-started-speaking</c> for the reply.</summary>
        public IReadOnlyList<SpokenLine> StartSpeech(string participantId, string turnId)
        {
            lock (_replies)
            {
                Reply reply = Enter(participantId, turnId);
                if (reply.Closed || reply.Spoke) return NoLines;

                reply.Spoke = true;
                reply.ProgressMode = reply.ReportsProgress;
                if (reply.ProgressMode || reply.Held.Count == 0)
                {
                    reply.Held.Clear();
                    if (reply.ProgressMode) reply.Pending.Clear();
                    return NoLines;
                }

                var lines = new SpokenLine[reply.Held.Count];
                for (int i = 0; i < lines.Length; i++)
                    lines[i] = reply.Line(participantId, reply.Held[i]);
                reply.Held.Clear();
                return lines;
            }
        }

        /// <summary>A <c>bot-output</c> word-timing update: the voice is inside the segment it names.</summary>
        public IReadOnlyList<SpokenLine> ObserveSpokenSegment(string participantId, string turnId, long segmentId,
            string segmentText)
        {
            lock (_replies)
            {
                Reply reply = Enter(participantId, turnId);
                if (reply.Closed) return NoLines;

                reply.ReportsProgress = true;
                if (!reply.Spoke)
                {
                    // Progress is sent as the word plays, so the reply is being spoken.
                    reply.Spoke = true;
                    reply.ProgressMode = true;
                    reply.Pending.Clear();
                    reply.Held.Clear();
                }

                if (!reply.ProgressMode || segmentId == reply.SegmentId) return NoLines;

                reply.SegmentId = segmentId;
                string line = segmentText?.Trim();
                return string.IsNullOrEmpty(line) ? NoLines : new[] { reply.Line(participantId, line) };
            }
        }

        /// <summary>
        ///     The reply closed. A completed reply that spoke publishes the text after its last sentence end;
        ///     nothing else is published for the reply afterwards.
        /// </summary>
        public IReadOnlyList<SpokenLine> CloseReply(string participantId, string turnId, bool cutShort)
        {
            lock (_replies)
            {
                if (!_replies.TryGetValue(participantId ?? string.Empty, out Reply reply) || reply.Closed ||
                    !string.Equals(reply.TurnId, turnId ?? string.Empty, StringComparison.Ordinal))
                    return NoLines;

                reply.Closed = true;
                // A completed reply that played without one word-timing update: this voice no longer sends them.
                if (reply.ProgressMode && !cutShort && reply.NextIndex == 0) reply.ReportsProgress = false;
                string tail = reply.Spoke && !cutShort && !reply.ProgressMode
                    ? reply.Pending.ToString().Trim()
                    : string.Empty;
                reply.Pending.Clear();
                reply.Held.Clear();
                return tail.Length == 0 ? NoLines : new[] { reply.Line(participantId, tail) };
            }
        }

        private Reply Enter(string participantId, string turnId)
        {
            Reply reply = GetOrAdd(participantId);
            if (!string.IsNullOrEmpty(turnId) && !string.Equals(reply.TurnId, turnId, StringComparison.Ordinal))
                reply.Start(turnId);
            return reply;
        }

        private Reply GetOrAdd(string participantId)
        {
            string key = participantId ?? string.Empty;
            if (!_replies.TryGetValue(key, out Reply reply)) _replies[key] = reply = new Reply();
            return reply;
        }

        // Takes the text up to the last sentence end, or all of it when it holds none.
        private static string CutLine(StringBuilder pending)
        {
            if (pending.Length == 0) return null;

            string text = pending.ToString();
            int end = FindLineEnd(text);
            if (end == 0) end = text.Length;
            pending.Clear();
            if (end < text.Length) pending.Append(text, end, text.Length - end);

            string line = text.Substring(0, end).Trim();
            return line.Length == 0 ? null : line;
        }

        private static int FindLineEnd(string text)
        {
            for (int i = text.Length - 1; i >= 0; i--)
            {
                char c = text[i];
                bool latin = LatinSentenceEnds.IndexOf(c) >= 0;
                if (!latin && SentencePunctuation.OtherSentenceEnds.IndexOf(c) < 0) continue;

                int end = i + 1;
                while (end < text.Length && SentencePunctuation.ClosingMarks.IndexOf(text[end]) >= 0) end++;
                if (!latin || end == text.Length || char.IsWhiteSpace(text[end])) return end;
            }

            return 0;
        }

        private sealed class Reply
        {
            public readonly List<string> Held = new();
            public readonly StringBuilder Pending = new();
            public bool Closed;
            public int NextIndex;
            public bool ProgressMode;

            // Sticky for the participant: its voice sends word timings.
            public bool ReportsProgress;
            public long? SegmentId;
            public bool Spoke;
            public string TurnId = string.Empty;

            public void Start(string turnId)
            {
                TurnId = turnId;
                Held.Clear();
                Pending.Clear();
                Closed = false;
                NextIndex = 0;
                ProgressMode = false;
                SegmentId = null;
                Spoke = false;
            }

            public SpokenLine Line(string participantId, string text) =>
                new(participantId, TurnId, text, NextIndex++,
                    ProgressMode ? TranscriptCaptionTiming.ServerProgress : TranscriptCaptionTiming.SpeechActivity);
        }
    }
}
