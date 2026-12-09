using System;
using System.Collections.Generic;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     The Actions Editor window's list scope filter (the row's list-mode/type/kind bucket).
    ///     Combined with the free-text search: a row must pass both to stay visible. Persisted per
    ///     editor session via <c>SessionState</c>.
    /// </summary>
    internal enum ConvaiActionsListFilter
    {
        /// <summary>No scope filtering — every action passes.</summary>
        All = 0,

        /// <summary>Only rows whose computed status is not Ready (needs attention or broken).</summary>
        NeedsAttention = 1,

        /// <summary>Only rows whose action is unticked (not offered to the Convai Character).</summary>
        NotOffered = 2
    }

    /// <summary>
    ///     Copy/paste clipboard for action definitions, backing the list's row-menu Copy/Paste.
    ///     Holds one <em>detached snapshot</em> — a deep clone with the scene
    ///     <see cref="ConvaiActionDefinition.Executor" /> reference dropped — plus that executor's
    ///     type, so a copied action can be pasted onto a different Convai Character (or after the
    ///     source character is gone) without ever aliasing a live definition or leaking a scene
    ///     reference. Static so the clipboard survives window reloads within one editor session.
    /// </summary>
    internal static class ConvaiActionsClipboard
    {
        private static ConvaiActionDefinition s_snapshot;

        /// <summary>Whether a copied action is available to paste.</summary>
        internal static bool HasContent => s_snapshot != null;

        /// <summary>
        ///     The copied action's behavior type, which paste binds to a matching component on the
        ///     target character. Null when the copied action had no bound behavior.
        /// </summary>
        internal static Type BehaviorType { get; private set; }

        /// <summary>Stores a detached snapshot of <paramref name="definition" /> and its behavior type.</summary>
        internal static void Copy(ConvaiActionDefinition definition)
        {
            BehaviorType = definition?.Executor != null ? definition.Executor.GetType() : null;
            s_snapshot = definition?.Clone();
            if (s_snapshot != null)
                s_snapshot.Executor = null;
        }

        /// <summary>
        ///     A fresh clone of the held snapshot (each paste gets its own instance, so pasting
        ///     twice never produces two rows sharing one definition). Null when empty.
        /// </summary>
        internal static ConvaiActionDefinition CreatePasteClone() => s_snapshot?.Clone();

        /// <summary>Test seam: clears the clipboard.</summary>
        internal static void Clear()
        {
            s_snapshot = null;
            BehaviorType = null;
        }
    }

    /// <summary>
    ///     Pure, GUI-free logic behind the Actions Editor window's productivity pack:
    ///     collision-safe action naming and the list scope filter predicate. No
    ///     <c>UnityEditor</c> dependency, so all of it is unit-testable without a window instance.
    /// </summary>
    internal static class ConvaiActionsProductivityModel
    {
        private const string FallbackActionName = "New Action";
        private const string CopySuffix = " Copy";

        /// <summary>
        ///     Collision-safe action name: returns <paramref name="desiredName" /> unchanged when it
        ///     is free, otherwise appends " Copy" (then " Copy 2", " Copy 3", …) until unique.
        ///     Comparison is case-insensitive, matching runtime action-name matching. A blank
        ///     desired name falls back to "New Action" first.
        /// </summary>
        internal static string MakeUniqueActionName(string desiredName, ICollection<string> existingNames)
        {
            string baseName = string.IsNullOrWhiteSpace(desiredName) ? FallbackActionName : desiredName.Trim();
            if (!ContainsName(existingNames, baseName))
                return baseName;

            return AppendCopySuffix(baseName, existingNames);
        }

        /// <summary>
        ///     Name for a duplicate row: always carries the " Copy" suffix (then " Copy 2", …), so a
        ///     duplicate is never mistaken for the original even in lists that would tolerate the
        ///     collision. Case-insensitive, like <see cref="MakeUniqueActionName" />.
        /// </summary>
        internal static string MakeDuplicateActionName(string originalName, ICollection<string> existingNames)
        {
            string baseName = string.IsNullOrWhiteSpace(originalName) ? FallbackActionName : originalName.Trim();
            return AppendCopySuffix(baseName, existingNames);
        }

        private static string AppendCopySuffix(string baseName, ICollection<string> existingNames)
        {
            string candidate = baseName + CopySuffix;
            int counter = 2;
            while (ContainsName(existingNames, candidate))
            {
                candidate = baseName + CopySuffix + " " + counter;
                counter++;
            }

            return candidate;
        }

        private static bool ContainsName(ICollection<string> existingNames, string candidate)
        {
            if (existingNames == null)
                return false;

            foreach (string existing in existingNames)
            {
                if (!string.IsNullOrEmpty(existing) &&
                    string.Equals(existing.Trim(), candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        ///     Every action name currently authored on <paramref name="source" /> — the collision
        ///     domain for paste and duplicate naming.
        /// </summary>
        internal static List<string> CollectEffectiveActionNames(ConvaiActionConfigSource source)
        {
            var names = new List<string>();
            if (source == null)
                return names;

            AppendNames(names, source.Definitions);
            return names;
        }

        private static void AppendNames(List<string> names, IReadOnlyList<ConvaiActionDefinition> definitions)
        {
            if (definitions == null)
                return;

            for (int i = 0; i < definitions.Count; i++)
            {
                string name = definitions[i]?.ActionName;
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name.Trim());
            }
        }

        /// <summary>
        ///     Scope filter predicate for one row. Pure so the truth table is directly testable:
        ///     status feeds Needs Attention, and the authored availability flag feeds Not Offered.
        /// </summary>
        internal static bool MatchesListFilter(
            ConvaiActionsListFilter filter,
            ConvaiActionRowStatus status,
            bool enabled) =>
            filter switch
            {
                ConvaiActionsListFilter.NeedsAttention => status != ConvaiActionRowStatus.Ready,
                ConvaiActionsListFilter.NotOffered => !enabled,
                _ => true
            };

        /// <summary>
        ///     Maps every definition authored on <paramref name="source" /> to its validator context key — the same positional key
        ///     <see cref="ConvaiActionsEditorModel.BuildRowContextKey" /> produces — so a persisted
        ///     multi-selection can be restored across domain reloads. Later duplicates of a key keep
        ///     the first mapping (positional keys are unique in practice).
        /// </summary>
        internal static void CollectDefinitionsByContextKey(
            ConvaiActionConfigSource source,
            Dictionary<string, ConvaiActionDefinition> map)
        {
            if (source == null || map == null)
                return;

            IReadOnlyList<ConvaiActionDefinition> inline = source.Definitions;
            if (inline != null)
            {
                for (int i = 0; i < inline.Count; i++)
                {
                    if (inline[i] == null)
                        continue;

                    var row = new ConvaiActionRow(inline[i], ConvaiActionRowStatus.Ready, i, string.Empty);
                    string key = ConvaiActionsEditorModel.BuildRowContextKey(row);
                    if (!map.ContainsKey(key))
                        map.Add(key, inline[i]);
                }
            }
        }

        /// <summary>
        ///     Whether <paramref name="definition" /> is still authored on <paramref name="source" /> —
        ///     the multi-selection pruning check after removals and undo.
        /// </summary>
        internal static bool IsDefinitionAuthored(ConvaiActionConfigSource source, ConvaiActionDefinition definition) =>
            source != null && definition != null && IndexOf(source.Definitions, definition) >= 0;

        private static int IndexOf(IReadOnlyList<ConvaiActionDefinition> definitions, ConvaiActionDefinition definition)
        {
            if (definitions == null)
                return -1;

            for (int i = 0; i < definitions.Count; i++)
            {
                if (ReferenceEquals(definitions[i], definition))
                    return i;
            }

            return -1;
        }
    }
}
