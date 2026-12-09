using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Convai.Domain.Types;
using Convai.Runtime.Actions;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Pure, GUI-free command building for local runs: turns typed parameter inputs into the
    ///     same wire-shaped text the backend would send. The dispatcher's ingress read does all
    ///     parsing, coercion, choice validation and reference resolution, exactly as it does for a
    ///     live conversation command. No <c>UnityEditor</c>/GUI types, so it is unit-testable
    ///     without a scene.
    /// </summary>
    internal static class ConvaiActionTestRunModel
    {
        /// <summary>
        ///     Renders parameter input texts as a brace-wrapped value blob (<c>"{a} {b}"</c>) in the
        ///     given parameter order — the wire shape the ingress read splits first and
        ///     most robustly (values may contain spaces). Blank/omitted optional inputs render as
        ///     empty braces so positional order is preserved.
        /// </summary>
        internal static string BuildParameterBlob(
            IReadOnlyList<ConvaiActionParameterDefinition> parameters,
            IReadOnlyList<string> texts)
        {
            if (parameters == null || parameters.Count == 0)
                return string.Empty;

            var builder = new StringBuilder(parameters.Count * 12);
            for (int i = 0; i < parameters.Count; i++)
            {
                if (i > 0)
                    builder.Append(' ');

                string text = texts != null && i < texts.Count ? texts[i]?.Trim() ?? string.Empty : string.Empty;
                builder.Append('{').Append(text).Append('}');
            }

            return builder.ToString();
        }

        /// <summary>
        ///     Whether a Number parameter's input text will coerce to a number: empty is fine
        ///     (optional, omitted), otherwise it must parse as an invariant-culture float — the
        ///     exact parse the ingress read's coercion applies.
        /// </summary>
        internal static bool IsNumberTextValid(string text) =>
            string.IsNullOrWhiteSpace(text) ||
            float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        /// <summary>
        ///     Builds the raw, wire-shaped command for one run; the dispatcher's ingress read parses
        ///     and coerces it. A parameterless action carries <paramref name="targetName" /> as its
        ///     target. A parameterized one carries its values glued to the action name as one brace
        ///     group per slot the template renders, in slot order, the way the backend sends them.
        ///     The target fills the action's target slot (its implicit one, or the first blank
        ///     Auto/Reference parameter) when the action takes a target, and otherwise stays in the
        ///     target field, or is dropped for a one-slot action. <paramref name="slotTexts" /> is indexed by
        ///     <see cref="ConvaiActionWireGrammar.SlotsOf" />. Returns null when the definition is
        ///     unusable (null or unnamed).
        /// </summary>
        internal static ConvaiActionCommand BuildCommand(
            ConvaiActionDefinition definition,
            string targetName,
            IReadOnlyList<string> slotTexts)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.ActionName))
                return null;

            string target = targetName?.Trim() ?? string.Empty;
            if (definition.Parameters == null || definition.Parameters.Count == 0)
                return new ConvaiActionCommand(definition.ActionName, target);

            IReadOnlyList<ConvaiActionParameterDefinition> slots = ConvaiActionWireGrammar.SlotsOf(definition);
            var texts = new string[slots.Count];
            for (int i = 0; i < slots.Count; i++)
                texts[i] = slotTexts != null && i < slotTexts.Count ? slotTexts[i]?.Trim() ?? string.Empty : string.Empty;

            if (target.Length > 0 && definition.TargetRequirement != ConvaiActionTargetRequirement.None)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    if (texts[i].Length == 0 &&
                        slots[i]?.Type is ConvaiActionParameterType.Auto or ConvaiActionParameterType.Reference)
                    {
                        texts[i] = target;
                        target = string.Empty;
                        break;
                    }
                }
            }

            // The read joins the target field onto the text after the name. A one-slot action reads
            // all of that text as its one value, so a target left over here would corrupt it.
            if (slots.Count == 1)
                target = string.Empty;

            return new ConvaiActionCommand($"{definition.ActionName.Trim()} {BuildParameterBlob(slots, texts)}", target);
        }
    }
}
