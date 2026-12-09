using System;
using Convai.Runtime.Actions;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     The present-progressive phrase an <c>activity-started</c> event describes a batch with ("walking to Valve 2").
    ///     The server tells the other characters "Ryan is walking to Valve 2", so it must read as the rest of that
    ///     sentence.
    /// </summary>
    internal static class ActivityPhrase
    {
        /// <summary>Describes a batch by its first step.</summary>
        internal static string For(ConvaiActionInvocation invocation) =>
            For(invocation?.Definition?.ActionName ?? invocation?.Command?.Name,
                invocation?.ResolvedTarget?.Name ?? invocation?.Command?.Target);

        /// <param name="target">Kept as authored: it is usually a name.</param>
        internal static string For(string actionName, string target)
        {
            string action = (actionName ?? string.Empty).Trim().ToLowerInvariant();
            target = (target ?? string.Empty).Trim();
            bool hasTarget = target.Length > 0;

            switch (action)
            {
                case "walk to" when hasTarget: return "walking to " + target;
                case "return to start": return "returning to their post";
                case "follow the player": return "following the player";
                case "lead player" when hasTarget: return "leading the player to " + target;
            }

            string[] words = action.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return hasTarget ? "busy with " + target : "busy";

            words[0] = Gerund(words[0]);
            string phrase = string.Join(" ", words);
            return hasTarget ? phrase + " " + target : phrase;
        }

        private static string Gerund(string verb)
        {
            int n = verb.Length;
            // A silent final e goes ("wave", "waving"); "see" and "be" keep theirs.
            if (n > 2 && verb[n - 1] == 'e' && verb[n - 2] != 'e') return verb.Substring(0, n - 1) + "ing";
            // A one-syllable verb ending consonant-vowel-consonant doubles its last letter ("scan", "scanning").
            if (n >= 3 && !IsVowel(verb[n - 1]) && "wxy".IndexOf(verb[n - 1]) < 0 && IsVowel(verb[n - 2]) &&
                verb.Substring(0, n - 2).IndexOfAny(Vowels) < 0)
                return verb + verb[n - 1] + "ing";
            return verb + "ing";
        }

        private static readonly char[] Vowels = { 'a', 'e', 'i', 'o', 'u' };

        private static bool IsVowel(char c) => Array.IndexOf(Vowels, c) >= 0;
    }
}
