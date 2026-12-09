using System;
using System.Collections.Generic;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;

namespace Convai.Editor.Actions
{
    /// <summary>Traffic-light health of one action row in <see cref="ConvaiActionsEditorWindow" />'s left pane.</summary>
    internal enum ConvaiActionRowStatus
    {
        /// <summary>Executable and no validator warning/error refers to it.</summary>
        Ready = 0,

        /// <summary>Executable, but a validator warning refers to it.</summary>
        NeedsAttention = 1,

        /// <summary>A validator error refers to it, or it has no executor.</summary>
        Broken = 2
    }

    /// <summary>One row in the Actions Editor window's left-pane action list.</summary>
    internal readonly struct ConvaiActionRow
    {
        internal ConvaiActionRow(
            ConvaiActionDefinition definition,
            ConvaiActionRowStatus status,
            int ownerIndex,
            string displayName)
        {
            Definition = definition;
            Status = status;
            OwnerIndex = ownerIndex;
            DisplayName = displayName;
        }

        /// <summary>The underlying inline definition.</summary>
        internal ConvaiActionDefinition Definition { get; }

        /// <summary>Computed traffic-light health for this row.</summary>
        internal ConvaiActionRowStatus Status { get; }

        /// <summary>
        ///     Index of this definition inside the character's inline <c>Definitions</c>. Always the
        ///     true authored index, never the post-filter display position, so reorder/remove stay
        ///     correct while a search filter is active.
        /// </summary>
        internal int OwnerIndex { get; }

        /// <summary>Display name for the card ("(unnamed action)" fallback for a blank <c>ActionName</c>).</summary>
        internal string DisplayName { get; }
    }

    /// <summary>What a left-pane group is grouping by — which is also what its header can offer.</summary>
    internal enum ConvaiActionGroupKind
    {
        /// <summary>The character's own inline definitions.</summary>
        ThisCharacter = 0,

        /// <summary>One authoring category the user filed actions under (empty name = uncategorized).</summary>
        Category = 2,

        /// <summary>One traffic-light status bucket.</summary>
        Status = 3,

        /// <summary>One behavior family (the module that powers the action).</summary>
        Behavior = 4
    }

    /// <summary>
    ///     One left-pane group. Along the default Source axis that is "This Character"; along the
    ///     other axes it is one category, one status bucket, or one behavior family — see <see cref="ConvaiActionsGrouping" />.
    /// </summary>
    internal sealed class ConvaiActionGroup
    {
        /// <summary>Group header text ("This Character", the category name, …).</summary>
        internal string Title;

        /// <summary>Rows in this group, in authored order.</summary>
        internal List<ConvaiActionRow> Rows = new();

        /// <summary>What this group groups by.</summary>
        internal ConvaiActionGroupKind Kind = ConvaiActionGroupKind.ThisCharacter;

        /// <summary>
        ///     Stable identity for this group across draw passes and editor sessions — what collapse
        ///     state is remembered against. Deliberately not the title: a category renamed from "Tour"
        ///     to "Tours" is the same group and must not silently spring open.
        /// </summary>
        internal string Key = string.Empty;

        /// <summary>
        ///     The authoring category this group collects when <see cref="Kind" /> is
        ///     <see cref="ConvaiActionGroupKind.Category" />; <see cref="string.Empty" /> is the
        ///     uncategorized bucket. Empty for every other kind.
        /// </summary>
        internal string CategoryName = string.Empty;

        /// <summary>Worst row status in the group — what a collapsed header reports.</summary>
        internal ConvaiActionRowStatus WorstStatus = ConvaiActionRowStatus.Ready;

        /// <summary>How many rows in the group are not <see cref="ConvaiActionRowStatus.Ready" />.</summary>
        internal int UnhealthyCount;

        /// <summary>
        ///     Recomputes the health rollup from <see cref="Rows" />. Called once per build rather than
        ///     per repaint: a collapsed header still reports what is wrong inside it, and paying for
        ///     that on every mouse move over the window would not be free.
        /// </summary>
        internal void RefreshRollup()
        {
            WorstStatus = ConvaiActionRowStatus.Ready;
            UnhealthyCount = 0;
            for (int i = 0; i < Rows.Count; i++)
            {
                ConvaiActionRowStatus status = Rows[i].Status;
                if (status == ConvaiActionRowStatus.Ready)
                    continue;

                UnhealthyCount++;
                if (status > WorstStatus)
                    WorstStatus = status;
            }
        }
    }

    /// <summary>
    ///     Pure, scene-free logic backing <see cref="ConvaiActionsEditorWindow" />: building the
    ///     grouped/filtered left-pane row list, computing each row's traffic-light status from
    ///     <see cref="ConvaiActionConfigValidator" /> diagnostics, and summarizing diagnostics for the
    ///     toolbar troubleshooter chip and the bottom status strip. No <c>UnityEditor</c>/GUI dependency, so
    ///     it is directly unit-testable.
    /// </summary>
    internal static class ConvaiActionsEditorModel
    {
        /// <summary>Group key of the character's own inline definitions.</summary>
        internal const string ThisCharacterGroupKey = "source:this-character";

        /// <summary>
        ///     Whether a definition matches a free-text search filter against its name, description or
        ///     category (case-insensitive, substring).
        /// </summary>
        /// <remarks>
        ///     The category counts as searchable text on purpose: once a user files actions under
        ///     "Tour", typing "tour" has to find that group, or the label they maintain is worth less
        ///     than the words they happened to type into an action's name.
        /// </remarks>
        internal static bool MatchesFilter(ConvaiActionDefinition definition, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
                return true;

            if (definition == null)
                return false;

            string needle = filter.Trim();
            if (!string.IsNullOrEmpty(definition.ActionName) &&
                definition.ActionName.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (!string.IsNullOrEmpty(definition.Description) &&
                definition.Description.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            return definition.Category.Length > 0 &&
                   definition.Category.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        ///     Computes a row's traffic-light status: <see cref="ConvaiActionRowStatus.Broken" /> when
        ///     any diagnostic matching <paramref name="contextKey" />/the action's name is an Error;
        ///     otherwise <see cref="ConvaiActionRowStatus.Ready" /> for an executable definition with
        ///     no matching Warning, <see cref="ConvaiActionRowStatus.NeedsAttention" /> for an
        ///     executable definition with a matching Warning, and
        ///     <see cref="ConvaiActionRowStatus.Broken" /> otherwise.
        /// </summary>
        internal static ConvaiActionRowStatus ComputeStatus(
            ConvaiActionDefinition definition,
            IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics,
            string contextKey)
        {
            if (definition == null)
                return ConvaiActionRowStatus.Broken;

            bool hasError = false;
            bool hasWarning = false;
            if (diagnostics != null)
            {
                for (int i = 0; i < diagnostics.Count; i++)
                {
                    ConvaiActionConfigDiagnostic diagnostic = diagnostics[i];
                    if (!DiagnosticMatches(diagnostic, contextKey, definition.ActionName))
                        continue;

                    if (diagnostic.Severity == ConvaiActionConfigDiagnosticSeverity.Error)
                        hasError = true;
                    else if (diagnostic.Severity == ConvaiActionConfigDiagnosticSeverity.Warning)
                        hasWarning = true;
                }
            }

            if (hasError)
                return ConvaiActionRowStatus.Broken;

            if (!ConvaiActionConfigValidator.IsExecutableDefinition(definition))
                return ConvaiActionRowStatus.Broken;

            return hasWarning ? ConvaiActionRowStatus.NeedsAttention : ConvaiActionRowStatus.Ready;
        }

        /// <summary>
        ///     Diagnostic-to-row match: an exact <see cref="ConvaiActionConfigDiagnostic.Context" />
        ///     match against the row's positional context key (for example <c>"Action definition #2"</c>),
        ///     or the diagnostic's <see cref="ConvaiActionConfigDiagnostic.ActionName" /> naming this
        ///     action (covers per-parameter and catalog diagnostics, which carry no positional context).
        /// </summary>
        private static bool DiagnosticMatches(ConvaiActionConfigDiagnostic diagnostic, string contextKey, string actionName)
        {
            if (diagnostic == null)
                return false;

            if (!string.IsNullOrEmpty(contextKey) &&
                string.Equals(diagnostic.Context, contextKey, StringComparison.Ordinal))
                return true;

            string normalized = ConvaiActionDefinition.NormalizeActionName(actionName);
            return !string.IsNullOrEmpty(normalized) &&
                   string.Equals(diagnostic.ActionName, normalized, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     Builds the left-pane group: "This Character" (inline definitions, in list order). Rows
        ///     respect <paramref name="searchFilter" />
        ///     and the scope <paramref name="listFilter" /> (a row must pass both).
        /// </summary>
        internal static List<ConvaiActionGroup> BuildGroups(
            ConvaiActionConfigSource source,
            IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics,
            string searchFilter,
            ConvaiActionsListFilter listFilter = ConvaiActionsListFilter.All)
        {
            var groups = new List<ConvaiActionGroup>();
            if (source == null)
                return groups;

            var thisCharacter = new ConvaiActionGroup
            {
                Title = "This Character",
                Kind = ConvaiActionGroupKind.ThisCharacter,
                Key = ThisCharacterGroupKey
            };
            IReadOnlyList<ConvaiActionDefinition> inline = source.Definitions;
            if (inline != null)
            {
                for (int i = 0; i < inline.Count; i++)
                {
                    ConvaiActionDefinition definition = inline[i];
                    if (!MatchesFilter(definition, searchFilter))
                        continue;

                    string contextKey = $"Action definition #{i + 1}";
                    ConvaiActionRowStatus status = ComputeStatus(definition, diagnostics, contextKey);
                    if (!ConvaiActionsProductivityModel.MatchesListFilter(
                            listFilter, status, definition == null || definition.Enabled))
                        continue;

                    string displayName = string.IsNullOrWhiteSpace(definition?.ActionName) ? "(unnamed action)" : definition.ActionName;
                    thisCharacter.Rows.Add(new ConvaiActionRow(definition, status, i, displayName));
                }
            }

            thisCharacter.RefreshRollup();
            groups.Add(thisCharacter);

            return groups;
        }

        /// <summary>
        ///     Rebuilds a row's validator context key (the same positional convention
        ///     <see cref="BuildGroups" /> uses), so panels outside the group builder — e.g. the
        ///     Try It card's findings list — can match diagnostics to one selected row.
        /// </summary>
        internal static string BuildRowContextKey(ConvaiActionRow row) =>
            $"Action definition #{row.OwnerIndex + 1}";

        /// <summary>Counts errors and warnings across a diagnostic list (never null in the result).</summary>
        internal static (int errorCount, int warningCount) Summarize(IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics)
        {
            int errors = 0;
            int warnings = 0;
            if (diagnostics != null)
            {
                for (int i = 0; i < diagnostics.Count; i++)
                {
                    switch (diagnostics[i]?.Severity)
                    {
                        case ConvaiActionConfigDiagnosticSeverity.Error:
                            errors++;
                            break;
                        case ConvaiActionConfigDiagnosticSeverity.Warning:
                            warnings++;
                            break;
                    }
                }
            }

            return (errors, warnings);
        }

        /// <summary>Whether the character has at least one inline definition to show in the action list.</summary>
        internal static bool HasAuthoredContent(ConvaiActionConfigSource source) =>
            source != null && source.Definitions != null && source.Definitions.Count > 0;
    }
}
