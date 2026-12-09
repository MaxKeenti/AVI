using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Runtime.TextMatching;

namespace Convai.Modules.BodyAnimation.Core.Policy
{
    /// <summary>
    ///     The one transcript-to-gesture classifier. Given a spoken line, decides whether it
    ///     contains a second-person word, a first-person word, an ordinal/number word, the name
    ///     of a registered scene object, and/or a semantic word (greeting, negative, affirmative,
    ///     uncertain). A single tokenize pass feeds every check; a plain POCO so it is
    ///     unit-testable without a scene, character, or metadata registry.
    /// </summary>
    /// <remarks>
    ///     Shares word tokenization and contiguous object-name matching with Gaze through
    ///     the runtime scene-metadata utilities. Each module owns its response policy.
    /// </remarks>
    internal static class ReferentialGestureMatcher
    {
        /// <summary>Longest registered object name (in words) that is matched — keeps matching cheap and sane.</summary>
        internal const int DefaultMaxObjectMentionWords = 4;

        private static readonly string[] SecondPersonWords = { "you", "your", "yours", "yourself" };
        private static readonly string[] FirstPersonWords = { "i", "me", "my", "mine", "myself" };

        private static readonly string[] OrdinalWords =
        {
            "first", "second", "third", "fourth", "fifth",
            "one", "two", "three", "four", "five"
        };

        private static readonly string[] GreetingWords = { "hello", "hi", "welcome", "bye", "goodbye" };
        private static readonly string[] NegativeWords = { "no", "never", "not" };
        private static readonly string[] AffirmativeWords = { "yes", "sure", "certainly" };
        private static readonly string[] UncertainWords = { "maybe", "perhaps", "possibly" };

        /// <summary>Which gesture classes a spoken line matched. Zero-alloc value type.</summary>
        internal readonly struct MatchResult
        {
            /// <summary>The line contains a whole-word second-person pronoun (you/your/yours/yourself).</summary>
            public readonly bool SecondPerson;

            /// <summary>The line contains a whole-word first-person pronoun (I/me/my/mine/myself).</summary>
            public readonly bool FirstPerson;

            /// <summary>The line contains a whole-word ordinal or number word (first..fifth, one..five).</summary>
            public readonly bool Ordinal;

            /// <summary>
            ///     The registered object name mentioned in the line (longest match wins), or
            ///     <c>null</c> when no registered object was mentioned.
            /// </summary>
            public readonly string ObjectName;

            /// <summary>
            ///     The highest-priority semantic class in the line (Greeting &gt; Negative &gt;
            ///     Affirmative &gt; Uncertain), or <see cref="GestureCueKind.None" />.
            /// </summary>
            public readonly GestureCueKind SemanticCue;

            public MatchResult(
                bool secondPerson, bool firstPerson, bool ordinal, string objectName, GestureCueKind semanticCue)
            {
                SecondPerson = secondPerson;
                FirstPerson = firstPerson;
                Ordinal = ordinal;
                ObjectName = objectName;
                SemanticCue = semanticCue;
            }

            /// <summary>True when a registered scene object was mentioned.</summary>
            public bool HasObjectMention => ObjectName != null;

            /// <summary>True when at least one class matched.</summary>
            public bool HasMatch =>
                SecondPerson || FirstPerson || Ordinal || HasObjectMention || SemanticCue != GestureCueKind.None;

            /// <summary>
            ///     The cue the co-speech planner performs for a line the referential director did
            ///     not claim: the semantic cue first, then Enumerate &gt; PalmToPlayer &gt;
            ///     HandToChest. Object mentions are left to the director.
            /// </summary>
            public GestureCueKind PlannerCue
            {
                get
                {
                    if (SemanticCue != GestureCueKind.None) return SemanticCue;
                    if (Ordinal) return GestureCueKind.Enumerate;
                    if (SecondPerson) return GestureCueKind.PalmToPlayer;
                    if (FirstPerson) return GestureCueKind.HandToChest;
                    return GestureCueKind.None;
                }
            }

            /// <summary>The no-match result: every class false, no object.</summary>
            internal static readonly MatchResult None = new(false, false, false, null, GestureCueKind.None);
        }

        /// <summary>
        ///     Matches <paramref name="utterance" /> against the built-in word lists and, when
        ///     supplied, the registered object names — same source
        ///     (<c>ConvaiWorldObjectRegistry.GetValidMetadata()</c>) the Gaze referential-glance
        ///     precedent reads. <paramref name="objectNames" /> may be null/empty (no object
        ///     check performed).
        /// </summary>
        internal static MatchResult Match(
            string utterance, IReadOnlyList<string> objectNames, int maxObjectMentionWords = DefaultMaxObjectMentionWords)
        {
            if (string.IsNullOrWhiteSpace(utterance)) return MatchResult.None;

            List<string> words = ReferentialText.Tokenize(utterance);
            if (words.Count == 0) return MatchResult.None;

            bool secondPerson = ContainsAny(words, SecondPersonWords);
            bool firstPerson = ContainsAny(words, FirstPersonWords);
            bool ordinal = ContainsAny(words, OrdinalWords);

            string objectName = null;
            if (objectNames != null && objectNames.Count > 0)
                ReferentialText.TryMatchObjectMention(words, objectNames, maxObjectMentionWords, out objectName);

            GestureCueKind semanticCue =
                ContainsAny(words, GreetingWords) ? GestureCueKind.Greeting :
                ContainsAny(words, NegativeWords) ? GestureCueKind.Negative :
                ContainsAny(words, AffirmativeWords) ? GestureCueKind.Affirmative :
                ContainsAny(words, UncertainWords) ? GestureCueKind.Uncertain :
                GestureCueKind.None;

            return new MatchResult(secondPerson, firstPerson, ordinal, objectName, semanticCue);
        }

        private static bool ContainsAny(List<string> words, string[] set)
        {
            for (int i = 0; i < words.Count; i++)
            {
                for (int j = 0; j < set.Length; j++)
                {
                    if (string.Equals(words[i], set[j], StringComparison.Ordinal))
                        return true;
                }
            }

            return false;
        }
    }
}
