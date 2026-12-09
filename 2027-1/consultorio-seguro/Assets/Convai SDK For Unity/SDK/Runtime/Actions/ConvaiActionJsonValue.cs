using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Convai.Domain.Types;
using Convai.Shared.Actions;

namespace Convai.Runtime.Actions
{
    /// <summary>
    ///     Recognizes a parameter value that is a JSON object or array, so the reader can hand it on
    ///     whole instead of taking it for template decoration.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>What this is fixing.</b> An action with a String parameter that holds a plan —
    ///         <c>draft_procedure {steps: string}</c>, asked for "a JSON object with a steps array" —
    ///         was answered with exactly that, and the parameter arrived empty. Every repair the reader
    ///         makes takes JSON's punctuation for the template's: the bracket-noise strip removed the
    ///         whole array as if it were <c>[reference]</c>, the slot-label drop took <c>"steps":</c>
    ///         for the slot's own name, and the brace splitter ended the value at its first inner
    ///         <c>}</c>. Measured on 24 October 2026 against the live service, on every draft a
    ///         Convai Character sent.
    ///     </para>
    ///     <para>
    ///         <b>Strict JSON only, and that is the whole safety argument.</b> The template's own
    ///         slots look like objects — <c>{target: "The Rooms"}</c>, <c>{step: 4, target: "Bench"}</c>
    ///         — and those must keep being repaired. A model filling a slot does not quote the slot's
    ///         name in double quotes and write nothing else; a model writing JSON does. So the grammar
    ///         here is RFC 8259's and nothing looser: double-quoted keys and strings, no comments, no
    ///         trailing commas, no <c>NaN</c>, no hexadecimal, nothing after the value, and only an
    ///         object or an array counts — a bare <c>"wave"</c> or <c>20</c> is an ordinary value and
    ///         is read as before.
    ///     </para>
    ///     <para>
    ///         <b>Why it does not use Newtonsoft.</b> This runs on the name, target and slots of every
    ///         action command in a live conversation, including WebGL. A JSON library answers "not
    ///         JSON" by throwing, and template text such as <c>{20} {80}</c> is not JSON, so it threw on
    ///         ordinary commands; it is also looser than the rule above (single quotes, unquoted keys,
    ///         comments, <c>NaN</c>) and reads numbers into types that cannot hold every JSON number.
    ///         The scanner below never throws, never allocates for text that cannot be JSON, stops at
    ///         a nesting depth of 64, and hands values back as the exact text that was sent.
    ///     </para>
    /// </remarks>
    internal static class ConvaiActionJsonValue
    {
        private const int MaxDepth = 64;

        /// <summary>
        ///     Whether a slot can be given JSON as its value: a String slot, or an Auto one.
        /// </summary>
        /// <remarks>
        ///     Auto is what a parameter is unless its author chose otherwise, and it infers a
        ///     reference, a number, a bool or else text. A JSON object or array is none of the first
        ///     three, so in an Auto slot it can only be text — and leaving Auto out would leave the
        ///     default parameter with the bug this type exists to fix.
        /// </remarks>
        internal static bool CanHold(ConvaiActionParameterDefinition slot) =>
            slot?.Type is ConvaiActionParameterType.String or ConvaiActionParameterType.Auto;

        /// <summary>
        ///     Whether <paramref name="text" /> is one complete JSON object or array, written strictly.
        /// </summary>
        internal static bool IsContainer(string text) =>
            TryScan(ConvaiActionText.Normalize(text), null, out _);

        /// <summary>
        ///     Whether <paramref name="text" /> is JSON that is the value of <paramref name="slot" />,
        ///     rather than slots of the action written as labelled fields.
        /// </summary>
        /// <param name="text">The text to judge.</param>
        /// <param name="slot">The slot it would be the value of.</param>
        /// <param name="slots">Every slot the action's template presented.</param>
        /// <remarks>
        ///     <para>
        ///         <b>An object whose every key names a slot of this action is labelled fields</b>, not
        ///         a value. Shown <c>{gesture: string}</c>, a model may answer <c>{"gesture": "wave"}</c>,
        ///         and the value is <c>wave</c> (measured). Shown <c>give {item: reference}
        ///         {note: string}</c> and answering <c>{"item": "Lid"}</c>, it named the item; taking
        ///         that object for the note's value left the item empty and the action was dropped for
        ///         naming nothing. Such objects are left to the label repairs, which read them as
        ///         before.
        ///     </para>
        ///     <para>
        ///         <b>The one exception is the slot's own key holding an object or an array.</b> Asked
        ///         for "a JSON object with a steps array", a Convai Character answers
        ///         <c>{"steps": [...]}</c> for a slot called <c>steps</c>, and that object is what the
        ///         author asked for. Keeping it loses nothing an Action Behavior could not take off
        ///         itself; unwrapping it would hand on an array the author's own parser never
        ///         expected.
        ///     </para>
        ///     <para>
        ///         <c>{}</c> is the template's own empty slot — the Action Test Run window writes a blank
        ///         parameter that way — so it says "nothing here", as it always did. An empty array is
        ///         a value: a list with nothing in it.
        ///     </para>
        /// </remarks>
        internal static bool IsValueFor(
            string text,
            ConvaiActionParameterDefinition slot,
            IReadOnlyList<ConvaiActionParameterDefinition> slots)
        {
            text = ConvaiActionText.Normalize(text);
            if (!LooksLikeContainer(text))
                return false;

            var members = new List<Member>();
            if (!TryScan(text, members, out bool isObject))
                return false;

            // An Auto slot is also where a reference, a number or a bool goes, and each of those is
            // one value: ["Lid"], {"target": "Lid"} and {"value": 5} wrap one scalar, which the
            // cleaner reads as before. Only JSON with structure — more than one member, or a
            // container inside — can only be text there.
            if (slot?.Type == ConvaiActionParameterType.Auto && members.Count == 1 && !members[0].IsContainer)
                return false;

            if (!isObject)
                return true;

            // {} falls through the loop and fails the last test: the empty slot is no value.
            for (int i = 0; i < members.Count; i++)
            {
                if (!NamesASlot(slots, members[i].Name))
                    return true;
            }

            return members.Count == 1 &&
                   string.Equals(members[0].Name, ConvaiActionParameterDefinition.Normalize(slot?.Name),
                       StringComparison.OrdinalIgnoreCase) &&
                   members[0].IsContainer;
        }

        /// <summary>
        ///     Finds the JSON a String or Auto slot was given, however the template's slot was wrapped
        ///     around it.
        /// </summary>
        /// <param name="value">One slot's text, as the splitter carved it.</param>
        /// <param name="slot">The slot it was carved for.</param>
        /// <param name="slots">Every slot the action's template presented.</param>
        /// <param name="vocabulary">What this character can act on. Required — see R-3.</param>
        /// <param name="json">The JSON text, exactly as it arrived.</param>
        /// <remarks>
        ///     <para>
        ///         Three shapes, all measured or produced by this SDK: the JSON alone; the slot label
        ///         in front of it (<c>steps: {...}</c>, which is how a brace group reads once its
        ///         braces are off); and the slot filled in place (<c>{steps: {...}}</c>, which is also
        ///         what <see cref="ConvaiActionSplitCommandRejoin" /> writes). The label and the slot
        ///         braces are the template's; the JSON inside them is the Convai Character's and is
        ///         not touched.
        ///     </para>
        ///     <para>
        ///         Taking the label and braces off is a repair, so it is bounded like every other:
        ///         text that is already the name of something this character has is not read as JSON
        ///         at all, and the ordinary reading keeps it whole.
        ///     </para>
        /// </remarks>
        internal static bool TryReadSlotValue(
            string value,
            ConvaiActionParameterDefinition slot,
            IReadOnlyList<ConvaiActionParameterDefinition> slots,
            ConvaiActionConfig vocabulary,
            out string json)
        {
            json = null;
            value = ConvaiActionText.Normalize(value);
            if (value.Length < 2 || ConvaiActionWireText.NamesSomething(vocabulary, value))
                return false;

            string unquoted = UnquoteJson(value);
            if (IsValueFor(unquoted, slot, slots))
            {
                json = unquoted;
                return true;
            }

            if (TryReadLoose(unquoted, out string loose) && IsStructuredValueFor(loose, slot, slots))
            {
                json = loose;
                return true;
            }

            string inner = value;
            if (inner[0] == ConvaiActionWireGrammar.SlotOpen && inner[inner.Length - 1] == ConvaiActionWireGrammar.SlotClose)
                inner = inner.Substring(1, inner.Length - 2).Trim();

            string parameterName = ConvaiActionParameterDefinition.Normalize(slot?.Name);
            if (!TryDropLabel(inner, parameterName, out string labelled) ||
                !TryReadLabelledContainer(labelled, out json))
                return false;

            // In an Auto slot a wrapper round one value is that value, labelled or not:
            // {object: ["Lid"]} names the object and {level: [5]} is the number five.
            if (slot?.Type == ConvaiActionParameterType.Auto && TryUnwrapOneScalar(json, out string scalar))
                json = scalar;

            return true;
        }

        /// <summary>The one value a container holds, when it holds exactly one and it is no container.</summary>
        private static bool TryUnwrapOneScalar(string json, out string scalar)
        {
            scalar = null;
            var members = new List<Member>(1);
            if (!TryScan(json, members, out _) || members.Count != 1 || members[0].IsContainer)
                return false;

            scalar = members[0].Value;
            return true;
        }

        /// <summary>
        ///     Reads a stray action-list entry as the value of <paramref name="slot" />, for
        ///     <see cref="ConvaiActionSplitCommandRejoin" />.
        /// </summary>
        /// <param name="sent">The entry as it was sent.</param>
        /// <param name="slot">A still-empty String or Auto slot of the action before the entry.</param>
        /// <param name="slots">Every slot the action's template presented.</param>
        /// <param name="vocabulary">What this character can act on. Required — see R-3.</param>
        /// <param name="soleOpenTextSlot">Whether this is the only String or Auto slot still empty.</param>
        /// <param name="value">The value to place: JSON as sent or read strictly, or the labelled text.</param>
        /// <remarks>
        ///     <para>
        ///         <b>An entry that starts with the slot's own label says where it goes</b>, so it is
        ///         placed whatever else is open: measured live on 24 October 2026, a plan arrived as
        ///         <c>["draft_procedure", "steps: {\"steps\": [...]}"]</c> and the second entry was
        ///         dropped as an unknown action.
        ///     </para>
        ///     <para>
        ///         Without a label, only JSON that is the slot's value is placed, and only when one
        ///         String or Auto slot is open — nothing else in the batch says which slot it was for.
        ///     </para>
        /// </remarks>
        internal static bool TryReadStrayEntry(
            string sent,
            ConvaiActionParameterDefinition slot,
            IReadOnlyList<ConvaiActionParameterDefinition> slots,
            ConvaiActionConfig vocabulary,
            bool soleOpenTextSlot,
            out string value)
        {
            value = null;
            sent = ConvaiActionText.Normalize(sent);
            if (!CanHold(slot) || sent.Length < 2 || ConvaiActionWireText.NamesSomething(vocabulary, sent))
                return false;

            if (TryDropLabel(sent, ConvaiActionParameterDefinition.Normalize(slot.Name), out string labelled))
            {
                if (TryReadLabelledContainer(labelled, out value))
                    return true;

                // Plain text is written back into the slot grammar ({note: ...}), where a brace of
                // its own would end or nest the slot: "use {x}" came back as "{note:use {x}}". Such
                // an entry is left to be dropped and explained rather than placed as text the
                // reader then mangles.
                value = ConvaiActionWireText.Clean(labelled, vocabulary);
                return value.Length > 0 &&
                       value.IndexOf(ConvaiActionWireGrammar.SlotOpen) < 0 &&
                       value.IndexOf(ConvaiActionWireGrammar.SlotClose) < 0;
            }

            if (!soleOpenTextSlot)
                return false;

            string candidate = UnquoteJson(sent);
            if (IsValueFor(candidate, slot, slots))
            {
                value = candidate;
                return true;
            }

            if (TryReadLoose(candidate, out string loose) && IsStructuredValueFor(loose, slot, slots))
            {
                value = loose;
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Whether loosely written JSON is this slot's value: it has structure (two or more
        ///     members, or a container inside), and it is not the action's slots as labelled fields.
        /// </summary>
        /// <remarks>
        ///     Loose notation is also how the template's own slots look — <c>{note: hello}</c>,
        ///     <c>{target: "The Rooms"}</c>, <c>{steps: {...}}</c> — so one plain value in it is read
        ///     the ordinary way, only a structure counts as data, and an object keyed only by this
        ///     action's slots is always the slots, even the slot's own key holding a container: that
        ///     exception is for strict JSON, which a model writes when it means JSON.
        /// </remarks>
        internal static bool IsStructuredValueFor(
            string json,
            ConvaiActionParameterDefinition slot,
            IReadOnlyList<ConvaiActionParameterDefinition> slots)
        {
            var members = new List<Member>();
            if (!TryScan(json, members, out bool isObject))
                return false;

            bool structured = members.Count >= 2;
            for (int i = 0; i < members.Count && !structured; i++)
                structured = members[i].IsContainer;

            if (!structured)
                return false;

            if (isObject)
            {
                bool onlySlots = true;
                for (int i = 0; i < members.Count && onlySlots; i++)
                    onlySlots = NamesASlot(slots, members[i].Name);

                if (onlySlots)
                    return false;
            }

            return IsValueFor(json, slot, slots);
        }

        /// <summary>
        ///     Reads the JSON after a slot's own label: strict JSON as sent, loose notation as the
        ///     strict JSON it means, either one after taking off quotes a model wrapped round it.
        /// </summary>
        private static bool TryReadLabelledContainer(string labelled, out string json)
        {
            json = UnquoteJson(labelled);
            if (IsContainer(json))
                return true;

            if (TryReadLoose(json, out string loose))
            {
                json = loose;
                return true;
            }

            json = null;
            return false;
        }

        /// <summary>
        ///     Reads JavaScript object notation — single-quoted strings, unquoted keys — and writes it
        ///     out as strict JSON.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Measured live on 24 October 2026: asked for "a JSON object with a title and an items
        ///         array", a Convai Character answered <c>{plan: {title: 'Morning', items: ['stretch',
        ///         'coffee', 'email']}}</c>. That is the JSON the author asked for in a JavaScript
        ///         spelling, and the bracket strip deleted the whole array from it.
        ///     </para>
        ///     <para>
        ///         Exactly two relaxations and nothing else: a string may be single-quoted, and a key
        ///         may be a bare identifier. A bare word as a value (<c>{name: Ada}</c>) is not JSON in
        ///         any spelling, so template text is refused at once, and like the strict scanner this
        ///         never throws. The JSON written out is the same data, double-quoted.
        ///     </para>
        /// </remarks>
        internal static bool TryReadLoose(string text, out string json)
        {
            json = null;
            text = ConvaiActionText.Normalize(text);
            if (!LooksLikeContainer(text))
                return false;

            // Without a single quote or a key there is nothing loose to read: strict or nothing,
            // and no allocation for the template's ordinary {20} {80}.
            if (text.IndexOf('\'') < 0 && text.IndexOf(':') < 0)
            {
                if (!IsContainer(text))
                    return false;

                json = text;
                return true;
            }

            var builder = new StringBuilder(text.Length + 16);
            int index = 0;
            if (!TryLooseValue(text, ref index, 0, builder))
                return false;

            SkipWhitespace(text, ref index);
            if (index != text.Length)
                return false;

            json = builder.ToString();
            return true;
        }

        /// <summary>
        ///     Takes off a pair of quotes a model wrapped round JSON, when what they wrap is JSON.
        /// </summary>
        /// <remarks>
        ///     Measured live on 24 October 2026: <c>annotate {note: '{"color": "red", "size": "large"}'}</c>.
        ///     The model quoted the value the way it quotes any string, and the JSON inside was read as
        ///     the slot's text, quotes and all. Only one pair, only round a whole container: a quoted
        ///     word stays the ordinary value it is and is cleaned as before.
        /// </remarks>
        private static string UnquoteJson(string text)
        {
            if (text.Length < 4)
                return text;

            char open = text[0];
            if (open is not ('\'' or '"' or '`') || text[text.Length - 1] != open)
                return text;

            string inner = text.Substring(1, text.Length - 2).Trim();
            return LooksLikeContainer(inner) && IsContainer(inner) ? inner : text;
        }

        /// <summary>
        ///     Reads a blob that is one JSON object keyed by every slot of the action.
        /// </summary>
        /// <returns>
        ///     One value per slot in template order — a string's own text, or anything else exactly as
        ///     it was written — or <c>null</c> when the blob is not such an object.
        /// </returns>
        /// <remarks>
        ///     <para>
        ///         Every slot must be a key, and every key a slot. An object that names only some of
        ///         them is not evidence of which slot the others' text was meant for — a guided tour
        ///         sent only <c>{"steps": [...]}</c> may be the value of <c>steps</c> rather than a
        ///         labelled field — so it is left to the stages that keep it whole.
        ///     </para>
        ///     <para>
        ///         A JSON <c>null</c> comes back as the text <c>null</c>: the Convai Character wrote it,
        ///         as <c>model: null</c> would be, and C# null is what the reader takes for a slot
        ///         nothing reached.
        ///     </para>
        /// </remarks>
        internal static List<string> TryReadKeyedObject(
            string blob,
            IReadOnlyList<ConvaiActionParameterDefinition> slots)
        {
            blob = ConvaiActionText.Normalize(blob);
            if (slots == null || slots.Count < 2 || blob.Length < 2 || blob[0] != '{')
                return null;

            var members = new List<Member>(slots.Count);
            if (!TryScan(blob, members, out bool isObject))
            {
                // Loosely written ({low: 20, high: 80}) it is the same keyed object.
                members.Clear();
                if (!TryReadLoose(blob, out string strict) || !TryScan(strict, members, out isObject))
                    return null;
            }

            if (!isObject || members.Count != slots.Count)
                return null;

            var values = new List<string>(slots.Count);
            for (int i = 0; i < slots.Count; i++)
            {
                string name = ConvaiActionParameterDefinition.Normalize(slots[i]?.Name);
                int found = -1;
                for (int j = 0; j < members.Count && found < 0 && name.Length > 0; j++)
                {
                    if (string.Equals(members[j].Name, name, StringComparison.OrdinalIgnoreCase))
                        found = j;
                }

                if (found < 0)
                    return null;

                values.Add(members[found].Value);
            }

            return values;
        }

        private static bool NamesASlot(IReadOnlyList<ConvaiActionParameterDefinition> slots, string name)
        {
            for (int i = 0; slots != null && i < slots.Count; i++)
            {
                if (string.Equals(ConvaiActionParameterDefinition.Normalize(slots[i]?.Name), name,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool TryDropLabel(string text, string parameterName, out string rest)
        {
            rest = null;
            if (string.IsNullOrEmpty(parameterName))
                return false;

            int index = 0;
            if (index < text.Length && ConvaiActionWireText.IsQuote(text[index]))
                index++;

            if (string.Compare(text, index, parameterName, 0, parameterName.Length, StringComparison.OrdinalIgnoreCase) != 0)
                return false;

            index += parameterName.Length;
            if (index < text.Length && ConvaiActionWireText.IsQuote(text[index]))
                index++;

            while (index < text.Length && char.IsWhiteSpace(text[index]))
                index++;

            if (index >= text.Length || (text[index] != ':' && text[index] != '='))
                return false;

            rest = text.Substring(index + 1).Trim();
            return true;
        }

        // ── The scanner ──────────────────────────────────────────────────────────────────
        // RFC 8259, recursive descent, bounded at MaxDepth. Every method answers false rather than
        // throwing, and the only allocation is the member list a caller asked for.

        /// <summary>One top-level member of a scanned object.</summary>
        private readonly struct Member
        {
            internal Member(string name, string value, bool isContainer)
            {
                Name = name;
                Value = value;
                IsContainer = isContainer;
            }

            /// <summary>The key, unescaped.</summary>
            internal string Name { get; }

            /// <summary>A string's unescaped text, or any other value exactly as written.</summary>
            internal string Value { get; }

            /// <summary>Whether the value is an object or an array.</summary>
            internal bool IsContainer { get; }
        }

        private static bool LooksLikeContainer(string text) =>
            text.Length >= 2 && (text[0] == '{' || text[0] == '[');

        private static bool TryScan(string text, List<Member> members, out bool isObject)
        {
            isObject = false;
            if (!LooksLikeContainer(text))
                return false;

            isObject = text[0] == '{';
            int index = 0;
            if (!TryValue(text, ref index, 0, members))
                return false;

            SkipWhitespace(text, ref index);
            return index == text.Length;
        }

        private static bool TryValue(string text, ref int index, int depth, List<Member> members)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length)
                return false;

            switch (text[index])
            {
                case '{':
                    return depth < MaxDepth && TryObject(text, ref index, depth + 1, members);
                case '[':
                    return depth < MaxDepth && TryArray(text, ref index, depth + 1, members);
                case '"':
                    return TrySkipString(text, ref index);
                case 't':
                    return TryLiteral(text, ref index, "true");
                case 'f':
                    return TryLiteral(text, ref index, "false");
                case 'n':
                    return TryLiteral(text, ref index, "null");
                default:
                    return TryNumber(text, ref index);
            }
        }

        private static bool TryObject(string text, ref int index, int depth, List<Member> members)
        {
            index++;
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == '}')
            {
                index++;
                return true;
            }

            while (true)
            {
                SkipWhitespace(text, ref index);
                int nameStart = index;
                if (index >= text.Length || text[index] != '"' || !TrySkipString(text, ref index))
                    return false;

                int nameEnd = index;
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != ':')
                    return false;

                index++;
                SkipWhitespace(text, ref index);
                int valueStart = index;
                char first = index < text.Length ? text[index] : '\0';
                if (!TryValue(text, ref index, depth, null))
                    return false;

                // Only the top level's members are wanted, and only when the caller asked.
                members?.Add(new Member(
                    Unescape(text, nameStart, nameEnd),
                    first == '"'
                        ? Unescape(text, valueStart, index)
                        : text.Substring(valueStart, index - valueStart),
                    first is '{' or '['));

                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                    return false;

                if (text[index] == ',')
                {
                    index++;
                    continue;
                }

                if (text[index] != '}')
                    return false;

                index++;
                return true;
            }
        }

        private static bool TryArray(string text, ref int index, int depth, List<Member> elements)
        {
            index++;
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']')
            {
                index++;
                return true;
            }

            while (true)
            {
                SkipWhitespace(text, ref index);
                int valueStart = index;
                char first = index < text.Length ? text[index] : '\0';
                if (!TryValue(text, ref index, depth, null))
                    return false;

                // Elements are members without a name; only the shape of the top level is used.
                elements?.Add(new Member(
                    null,
                    first == '"'
                        ? Unescape(text, valueStart, index)
                        : text.Substring(valueStart, index - valueStart),
                    first is '{' or '['));

                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                    return false;

                if (text[index] == ',')
                {
                    index++;
                    continue;
                }

                if (text[index] != ']')
                    return false;

                index++;
                return true;
            }
        }

        private static bool TrySkipString(string text, ref int index)
        {
            index++;
            while (index < text.Length)
            {
                char c = text[index];
                if (c == '"')
                {
                    index++;
                    return true;
                }

                if (c < ' ')
                    return false;

                if (c != '\\')
                {
                    index++;
                    continue;
                }

                index++;
                if (index >= text.Length)
                    return false;

                char escape = text[index];
                if (escape == 'u')
                {
                    for (int i = 1; i <= 4; i++)
                    {
                        if (index + i >= text.Length || !IsHexDigit(text[index + i]))
                            return false;
                    }

                    index += 5;
                    continue;
                }

                if (escape is not ('"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't'))
                    return false;

                index++;
            }

            return false;
        }

        private static bool TryNumber(string text, ref int index)
        {
            int start = index;
            if (index < text.Length && text[index] == '-')
                index++;

            if (index >= text.Length || !IsDigit(text[index]))
                return false;

            // A leading zero stands alone: 012 is not a JSON number.
            if (text[index] == '0')
                index++;
            else
                SkipDigits(text, ref index);

            if (index < text.Length && text[index] == '.')
            {
                index++;
                if (index >= text.Length || !IsDigit(text[index]))
                    return false;

                SkipDigits(text, ref index);
            }

            if (index < text.Length && (text[index] == 'e' || text[index] == 'E'))
            {
                index++;
                if (index < text.Length && (text[index] == '+' || text[index] == '-'))
                    index++;

                if (index >= text.Length || !IsDigit(text[index]))
                    return false;

                SkipDigits(text, ref index);
            }

            return index > start;
        }

        private static bool TryLiteral(string text, ref int index, string literal)
        {
            if (string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0)
                return false;

            index += literal.Length;
            return true;
        }

        // ── The loose reader ─────────────────────────────────────────────────────────────
        // The strict grammar plus single-quoted strings and bare-identifier keys, written out as
        // strict JSON while it is read. Bounded at the same depth; answers false, never throws.

        private static bool TryLooseValue(string text, ref int index, int depth, StringBuilder json)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length)
                return false;

            char c = text[index];
            switch (c)
            {
                case '{':
                    return depth < MaxDepth && TryLooseObject(text, ref index, depth + 1, json);
                case '[':
                    return depth < MaxDepth && TryLooseArray(text, ref index, depth + 1, json);
                case '"':
                case '\'':
                    return TryLooseString(text, ref index, json);
            }

            int start = index;
            bool scalar = c switch
            {
                't' => TryLiteral(text, ref index, "true"),
                'f' => TryLiteral(text, ref index, "false"),
                'n' => TryLiteral(text, ref index, "null"),
                _ => TryNumber(text, ref index)
            };

            // "nullable" or "4px" fail after this, where a delimiter must follow the value.
            if (!scalar)
                return false;

            json.Append(text, start, index - start);
            return true;
        }

        private static bool TryLooseObject(string text, ref int index, int depth, StringBuilder json)
        {
            index++;
            json.Append('{');
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == '}')
            {
                index++;
                json.Append('}');
                return true;
            }

            while (true)
            {
                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                    return false;

                if (text[index] is '"' or '\'')
                {
                    if (!TryLooseString(text, ref index, json))
                        return false;
                }
                else if (!TryLooseIdentifier(text, ref index, json))
                {
                    return false;
                }

                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != ':')
                    return false;

                index++;
                json.Append(':');
                if (!TryLooseValue(text, ref index, depth, json))
                    return false;

                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                    return false;

                if (text[index] == ',')
                {
                    index++;
                    json.Append(',');
                    continue;
                }

                if (text[index] != '}')
                    return false;

                index++;
                json.Append('}');
                return true;
            }
        }

        private static bool TryLooseArray(string text, ref int index, int depth, StringBuilder json)
        {
            index++;
            json.Append('[');
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']')
            {
                index++;
                json.Append(']');
                return true;
            }

            while (true)
            {
                if (!TryLooseValue(text, ref index, depth, json))
                    return false;

                SkipWhitespace(text, ref index);
                if (index >= text.Length)
                    return false;

                if (text[index] == ',')
                {
                    index++;
                    json.Append(',');
                    continue;
                }

                if (text[index] != ']')
                    return false;

                index++;
                json.Append(']');
                return true;
            }
        }

        /// <summary>Reads a string in either quote and writes it double-quoted, escaped for JSON.</summary>
        private static bool TryLooseString(string text, ref int index, StringBuilder json)
        {
            char quote = text[index++];
            json.Append('"');
            while (index < text.Length)
            {
                char c = text[index++];
                if (c == quote)
                {
                    json.Append('"');
                    return true;
                }

                if (c < ' ')
                    return false;

                if (c == '"')
                {
                    json.Append("\\\"");
                    continue;
                }

                if (c != '\\')
                {
                    json.Append(c);
                    continue;
                }

                if (index >= text.Length)
                    return false;

                char escape = text[index++];
                switch (escape)
                {
                    case '\'':
                        json.Append('\'');
                        break;
                    case '"':
                    case '\\':
                    case '/':
                    case 'b':
                    case 'f':
                    case 'n':
                    case 'r':
                    case 't':
                        json.Append('\\').Append(escape);
                        break;
                    case 'u':
                        for (int i = 0; i < 4; i++)
                        {
                            if (index + i >= text.Length || !IsHexDigit(text[index + i]))
                                return false;
                        }

                        json.Append("\\u").Append(text, index, 4);
                        index += 4;
                        break;
                    default:
                        return false;
                }
            }

            return false;
        }

        /// <summary>Reads a bare key — a letter, <c>_</c> or <c>$</c>, then letters, digits, <c>_</c>, <c>$</c> or <c>-</c>.</summary>
        private static bool TryLooseIdentifier(string text, ref int index, StringBuilder json)
        {
            if (index >= text.Length || !(char.IsLetter(text[index]) || text[index] is '_' or '$'))
                return false;

            int start = index;
            while (index < text.Length && IsIdentifierPart(text[index]))
                index++;

            json.Append('"').Append(text, start, index - start).Append('"');
            return true;
        }

        private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '-';

        /// <summary>The text of a scanned string, from its opening quote to just past its closing one.</summary>
        private static string Unescape(string text, int start, int end)
        {
            int contentStart = start + 1;
            int contentEnd = end - 1;
            int backslash = text.IndexOf('\\', contentStart, contentEnd - contentStart);
            if (backslash < 0)
                return text.Substring(contentStart, contentEnd - contentStart);

            var builder = new StringBuilder(contentEnd - contentStart);
            builder.Append(text, contentStart, backslash - contentStart);
            for (int i = backslash; i < contentEnd; i++)
            {
                char c = text[i];
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                char escape = text[++i];
                switch (escape)
                {
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        builder.Append((char)int.Parse(
                            text.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: builder.Append(escape); break;
                }
            }

            return builder.ToString();
        }

        private static void SkipWhitespace(string text, ref int index)
        {
            while (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\r')
                index++;
        }

        private static void SkipDigits(string text, ref int index)
        {
            while (index < text.Length && IsDigit(text[index]))
                index++;
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static bool IsHexDigit(char c) =>
            IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
    }
}
