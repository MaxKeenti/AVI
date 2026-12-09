using System;
using Convai.Domain.Models;

namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Joins transcript text without adding whitespace when either boundary already contains it.
    /// </summary>
    internal static class TranscriptTextMerge
    {
        internal static string Append(string existing, string incoming)
        {
            bool hasExisting = !string.IsNullOrWhiteSpace(existing);
            bool hasIncoming = !string.IsNullOrWhiteSpace(incoming);

            if (!hasExisting) return incoming ?? string.Empty;
            if (!hasIncoming) return existing ?? string.Empty;

            char lastChar = existing[existing.Length - 1];
            char firstIncomingChar = incoming[0];
            if (char.IsWhiteSpace(lastChar) || char.IsWhiteSpace(firstIncomingChar))
                return existing + incoming;

            // A closing mark (a quote, a bracket) can trail a non-Latin sentence end, so the no-space check
            // looks past it instead of only at the literal last character.
            char lastMeaningfulChar = LastCharBeforeClosingMarks(existing);
            return SentencePunctuation.OtherSentenceEnds.IndexOf(lastMeaningfulChar) >= 0
                ? existing + incoming
                : existing + " " + incoming;
        }

        private static char LastCharBeforeClosingMarks(string text)
        {
            int i = text.Length - 1;
            while (i > 0 && SentencePunctuation.ClosingMarks.IndexOf(text[i]) >= 0) i--;
            return text[i];
        }

        internal static string Merge(string existing, string incoming)
        {
            if (string.IsNullOrWhiteSpace(existing)) return incoming ?? string.Empty;
            if (string.IsNullOrWhiteSpace(incoming)) return existing ?? string.Empty;

            if (incoming.Length > existing.Length && incoming.StartsWith(existing, StringComparison.Ordinal))
                return incoming;

            return Append(existing, incoming);
        }
    }
}
