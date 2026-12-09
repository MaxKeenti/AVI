using System;
using System.Collections.Generic;

namespace Convai.Runtime.TextMatching
{
    internal static class ReferentialText
    {
        internal static List<string> Tokenize(string text)
        {
            var result = new List<string>(16);
            TokenizeInto(text, result);
            return result;
        }

        internal static void TokenizeInto(string text, List<string> into)
        {
            if (string.IsNullOrEmpty(text)) return;

            int start = -1;
            for (int i = 0; i < text.Length; i++)
            {
                bool alphanumeric = char.IsLetterOrDigit(text[i]);
                if (alphanumeric && start < 0)
                {
                    start = i;
                }
                else if (!alphanumeric && start >= 0)
                {
                    into.Add(text.Substring(start, i - start).ToLowerInvariant());
                    start = -1;
                }
            }

            if (start >= 0) into.Add(text.Substring(start).ToLowerInvariant());
        }

        /// <summary>
        ///     Finds the longest registered object name that appears as a whole-word,
        ///     contiguous run in <paramref name="utterance" /> (case-insensitive,
        ///     punctuation-agnostic). "Greedy" = the longest matching name wins, so
        ///     "magic painting" beats a bare "painting".
        /// </summary>
        internal static bool TryMatchObjectMention(
            string utterance, IReadOnlyList<string> objectNames, int maxMentionWords, out string matchedName)
        {
            matchedName = null;
            if (string.IsNullOrWhiteSpace(utterance) || objectNames == null || objectNames.Count == 0)
                return false;

            List<string> words = Tokenize(utterance);
            if (words.Count == 0) return false;

            return TryMatchObjectMention(words, objectNames, maxMentionWords, out matchedName);
        }

        /// <summary>Matches the nonempty words and names already checked by the caller.</summary>
        internal static bool TryMatchObjectMention(
            List<string> words, IReadOnlyList<string> objectNames, int maxMentionWords, out string matchedName)
        {
            matchedName = null;
            int limit = Math.Max(1, maxMentionWords);
            int bestWordCount = 0;
            var nameWords = new List<string>(8);

            for (int i = 0; i < objectNames.Count; i++)
            {
                string objName = objectNames[i];
                if (string.IsNullOrWhiteSpace(objName)) continue;

                nameWords.Clear();
                TokenizeInto(objName, nameWords);
                if (nameWords.Count == 0 || nameWords.Count > limit) continue;

                if (nameWords.Count > bestWordCount && ContainsSequence(words, nameWords))
                {
                    bestWordCount = nameWords.Count;
                    matchedName = objName;
                }
            }

            return matchedName != null;
        }

        internal static bool ContainsSequence(List<string> haystack, List<string> needle)
        {
            if (needle.Count == 0 || needle.Count > haystack.Count) return false;

            for (int i = 0; i <= haystack.Count - needle.Count; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Count; j++)
                {
                    if (!string.Equals(haystack[i + j], needle[j], StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }

                if (match) return true;
            }

            return false;
        }
    }
}
