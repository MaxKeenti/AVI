using System.Collections.Generic;
using Convai.Runtime.Actions;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     GUI-free helpers backing <c>ConvaiActionTargetEditor</c>'s "Check a phrase" mini-tool
    ///     and the Actions Editor's dry-run step labels: runs the runtime ladder's steps (exact,
    ///     alias, normalized, contains) against a single target's own name/aliases and describes
    ///     the result in plain English.
    /// </summary>
    internal static class ConvaiActionTargetPhraseMatcher
    {
        /// <summary>Which ladder step matched a checked phrase; each value is the runtime rung plus one.</summary>
        internal enum MatchStep
        {
            /// <summary>Nothing matched.</summary>
            None = 0,

            /// <summary>The phrase is exactly the target's name (ladder step 1).</summary>
            Exact = 1,

            /// <summary>The phrase is exactly one of the target's aliases (ladder step 2).</summary>
            Alias = 2,

            /// <summary>
            ///     The phrase matches once "the"/"a"/"an" and extra spacing are ignored
            ///     (ladder step 3).
            /// </summary>
            Normalized = 3,

            /// <summary>The phrase is a partial (contains) match against the name (ladder step 4).</summary>
            Contains = 4
        }

        /// <summary>Result of checking one phrase against one target's name/aliases.</summary>
        internal readonly struct MatchResult
        {
            /// <summary>Which step matched, or <see cref="MatchStep.None" />.</summary>
            internal MatchStep Step { get; }

            /// <summary>The name/alias text that matched; null when <see cref="Step" /> is <see cref="MatchStep.None" />.</summary>
            internal string MatchedText { get; }

            internal MatchResult(MatchStep step, string matchedText)
            {
                Step = step;
                MatchedText = matchedText;
            }
        }

        /// <summary>
        ///     Checks <paramref name="phrase" /> against <paramref name="targetName" /> and
        ///     <paramref name="aliases" /> through the runtime ladder's own rungs
        ///     (<see cref="ConvaiResolvedActionTarget.MatchSingle" />).
        /// </summary>
        internal static MatchResult Match(string phrase, string targetName, IReadOnlyList<string> aliases)
        {
            int rung = ConvaiResolvedActionTarget.MatchSingle(phrase, targetName, aliases, out string matchedText);
            return new MatchResult((MatchStep)(rung + 1), matchedText);
        }

        /// <summary>Beginner-language description of a <see cref="MatchResult" />, for the mini-tool's result line.</summary>
        internal static string Describe(MatchResult result) =>
            result.Step switch
            {
                MatchStep.Exact => "Matches: exact name (step 1 — Exact Name).",
                MatchStep.Alias => $"Matches: alias '{result.MatchedText}' (step 2 — Alias).",
                MatchStep.Normalized =>
                    "Matches: normalized match, ignoring \"the\"/\"a\"/\"an\" and extra spaces (step 3 — Normalized).",
                MatchStep.Contains => $"Matches: partial match with '{result.MatchedText}' (step 4 — Contains).",
                _ => "No match — try the exact name or one of the aliases."
            };

        /// <summary>
        ///     The name the resolution ladder actually uses for a target: the authored name when
        ///     set, otherwise the owning GameObject's name (mirrors
        ///     <c>Convai.Runtime.Actions.ConvaiActionTarget.TargetName</c>).
        /// </summary>
        internal static string EffectiveName(string authoredName, string gameObjectName) =>
            string.IsNullOrWhiteSpace(authoredName) ? gameObjectName ?? string.Empty : authoredName;
    }
}
