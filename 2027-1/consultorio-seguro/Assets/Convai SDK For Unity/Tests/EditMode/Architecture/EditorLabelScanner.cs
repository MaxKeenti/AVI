using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>Reads editor label expressions without creating inspectors or executing their code.</summary>
    internal static class EditorLabelScanner
    {
        internal const char Hole = '\0';
        internal enum LabelRule { TitleCase, InspectorSubtitle, WindowSubtitle }

        internal readonly struct Label
        {
            internal Label(string file, int line, string text, string site, LabelRule rule)
            { File = file; Line = line; Text = text; Site = site; Rule = rule; }
            internal string File { get; }
            internal int Line { get; }
            internal string Text { get; }
            internal string Site { get; }
            internal LabelRule Rule { get; }
        }

        internal readonly struct Literal
        {
            internal Literal(string file, int line, string text) { File = file; Line = line; Text = text; }
            internal string File { get; }
            internal int Line { get; }
            internal string Text { get; }
        }

        internal static readonly string[] EditorUiAssemblies =
        {
            "Convai.Editor", "Convai.Editor.Embodiment", "Convai.Modules.BodyAnimation.Editor",
            "Convai.Modules.BodyLanguage.Editor", "Convai.Modules.Emotion.Editor",
            "Convai.Modules.Gaze.Editor", "Convai.Modules.LipSync.Editor"
        };

        /// <summary>Only the nearest assembly determines ownership; nested AI assemblies stay out.</summary>
        internal static Dictionary<string, string> EditorUiSources()
        {
            string root = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "SDK"), "*.cs", SearchOption.AllDirectories))
            {
                for (var folder = new DirectoryInfo(Path.GetDirectoryName(file)); folder != null; folder = folder.Parent)
                {
                    string assembly = Directory.EnumerateFiles(folder.FullName, "*.asmdef").FirstOrDefault();
                    if (assembly != null)
                    {
                        string name = Regex.Match(PackageFiles.ReadAllText(assembly), "\"name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                        if (EditorUiAssemblies.Contains(name))
                            result[Convai.Editor.ConvaiSdkLocation.AssetRoot + Path.GetRelativePath(root, file).Replace('\\', '/')] = PackageFiles.ReadAllText(file);
                        break;
                    }
                    if (folder.FullName == root) break;
                }
            }
            return result;
        }

        /// <summary>Explicit kit parameters in addition to declared title and label parameters.</summary>
        internal static readonly (Type Type, string Method, string Parameters)[] KitLabelTable =
        {
            (typeof(ConvaiEditorTheme), "PrimaryButton", "content"),
            (typeof(ConvaiEditorTheme), "GhostButton", "content"),
            (typeof(ConvaiEditorTheme), "PillButton", "content"),
            (typeof(ConvaiEditorTheme), "Pill", "content"),
            (typeof(ConvaiEditorTheme), "MenuButton", "content"),
            (typeof(ConvaiEditorTheme), "PrimaryMenuButton", "content"),
            (typeof(ConvaiEditorTheme), "PrimaryButtonLayout", "content"),
            (typeof(ConvaiEditorTheme), "GhostButtonLayout", "content"),
            (typeof(ConvaiEditorTheme), "GhostButtonInline", "content"),
            (typeof(ConvaiEditorTheme), "GhostButtonRow", "first second third"),
            (typeof(ConvaiEditorTheme), "FieldWithActions", "first second"),
            (typeof(ConvaiEditorTheme), "InfoBox", "buttonText"),
            (typeof(ConvaiEditorTheme), "WarningBox", "buttonText"),
            (typeof(ConvaiEditorTheme), "ErrorBox", "buttonText"),
            (typeof(ConvaiEditorTheme), "EmptyState", "actionLabel"),
            (typeof(ConvaiEditorTheme), "WindowEmptyState", "actionLabel"),
            (typeof(ConvaiEditorTheme), "ModeBar", "options"),
            (typeof(ConvaiEditorTheme), "SegmentedPicker", "options"),
            (typeof(ConvaiEditorTheme), "LabeledSegments", "options"),
            (typeof(ConvaiEditorTheme), "EnumSegments", "options"),
            (typeof(ConvaiEditorTheme), "PresetPicker", "caption options"),
            (typeof(ConvaiEditorTheme), "LiveCell", "label"),
            (typeof(ConvaiEditorFeedback), "Confirm", "confirmLabel"),
            (typeof(ConvaiEditorFeedback), "ConfirmThen", "confirmLabel"),
            (typeof(ConvaiEditorFeedback), "Choose", "firstLabel secondLabel"),
            (typeof(ConvaiEditorFeedback), "ChooseThen", "firstLabel secondLabel"),
            (typeof(GUI), "Toggle", "content text"),
            (typeof(GUILayout), "Toggle", "content text"),
            (typeof(GenericMenu), "AddItem", "content"),
            (typeof(GenericMenu), "AddDisabledItem", "content")
        };

        private sealed class Source
        {
            internal string File, Code, Mask;
            internal readonly Dictionary<string, string> Aliases = new();
            internal readonly List<(int Start, int End, string Name)> Types = new();
            internal string Owner(int position) => Types.Where(t => t.Start <= position && position <= t.End)
                .OrderByDescending(t => t.Start).Select(t => t.Name).FirstOrDefault() ?? string.Empty;
            internal string TypeName(string name)
            {
                if (Aliases.TryGetValue(name, out string full)) name = full;
                return name.Split('.').Last();
            }
            internal int Line(int position) => Code.Take(position).Count(c => c == '\n') + 1;
        }

        private sealed class Symbol
        {
            internal Source Source;
            internal string Owner, Name, Expression;
        }

        private sealed class Signature
        {
            internal string Owner, Name;
            internal readonly List<(string Type, string Name, bool Optional)> Parameters = new();
        }

        private sealed class Scan
        {
            internal readonly List<Source> Sources = new();
            private readonly List<Symbol> _symbols = new();
            private readonly List<Signature> _signatures = new();
            private readonly bool _literalGlyphs;

            internal Scan(IReadOnlyDictionary<string, string> input, bool literalGlyphs = false)
            {
                _literalGlyphs = literalGlyphs;
                foreach (var entry in input)
                {
                    string code = Blank(entry.Value, false);
                    var source = new Source { File = entry.Key, Code = code, Mask = Blank(code, true) };
                    Sources.Add(source);
                    foreach (Match match in Regex.Matches(source.Mask, @"\busing\s+(\w+)\s*=\s*([\w.]+)\s*;"))
                        source.Aliases[match.Groups[1].Value] = match.Groups[2].Value;
                    foreach (Match match in Regex.Matches(source.Mask, @"\b(?:class|struct)\s+(\w+)[^{;]*\{"))
                        source.Types.Add((match.Index, Close(code, match.Index + match.Length - 1), match.Groups[1].Value));
                    foreach (Match match in Regex.Matches(source.Mask, @"\b(?:string|GUIContent\s*\[\s*\]|GUIContent|ConvaiEditorChip)\s+(\w+)\s*(?:=>|=)"))
                    {
                        int start = match.Index + match.Length;
                        AddSymbol(source, match.Groups[1].Value, start, match.Index);
                        int end = ExpressionEnd(code, start);
                        while (end < code.Length && code[end] == ',')
                        {
                            var next = Regex.Match(source.Mask.Substring(end + 1), @"^\s*(\w+)\s*=");
                            if (!next.Success) break;
                            start = end + 1 + next.Length;
                            AddSymbol(source, next.Groups[1].Value, start, match.Index);
                            end = ExpressionEnd(code, start);
                        }
                    }
                    foreach (Match match in Regex.Matches(source.Mask,
                                 @"\b(?:(?:(?:public|private|protected|internal|static|virtual|override|sealed|readonly|new|async)\s+)+(?:[\w<>\[\],?.]+\s+)?|[\w<>\[\],?.]+\s+)(\w+)\s*\("))
                    {
                        int open = match.Index + match.Length - 1, close = Close(code, open);
                        string after = code.Substring(Math.Min(close + 1, code.Length)).TrimStart();
                        if (!after.StartsWith("{") && !after.StartsWith("=>") && !after.StartsWith(":") && !after.StartsWith("where")) continue;
                        var signature = new Signature { Owner = source.Owner(match.Index), Name = match.Groups[1].Value };
                        foreach (string argument in Split(code.Substring(open + 1, close - open - 1), ','))
                        {
                            var parameter = Regex.Match(argument.Trim(), @"^(?:(?:in|out|ref|this|params)\s+)?([\w<>\[\],?.]+)\s+(\w+)");
                            if (parameter.Success)
                                signature.Parameters.Add((parameter.Groups[1].Value, parameter.Groups[2].Value, argument.Contains("=") || argument.TrimStart().StartsWith("params ")));
                        }
                        _signatures.Add(signature);
                        if (after.StartsWith("=>") && Regex.IsMatch(match.Value, @"\b(?:string|GUIContent)\s+\w+\s*\("))
                        {
                            int arrow = code.IndexOf("=>", close, StringComparison.Ordinal);
                            AddSymbol(source, signature.Name, arrow + 2, match.Index);
                        }
                    }
                }
            }

            private void AddSymbol(Source source, string name, int start, int declaration) =>
                _symbols.Add(new Symbol { Source = source, Owner = source.Owner(declaration), Name = name,
                    Expression = source.Code.Substring(start, ExpressionEnd(source.Code, start) - start).Trim() });

            internal List<string> Evaluate(string expression, Source source, string owner, int depth = 0)
            {
                var empty = new List<string>();
                if (depth > 12) return empty;
                string e = Regex.Replace(expression.Trim(), @"^\w+\s*:(?!:)", "").Trim();
                while (e.StartsWith("(") && Close(e, 0) == e.Length - 1) e = e.Substring(1, e.Length - 2).Trim();
                if (e.Length == 0) return empty;
                int question = Top(e, "?");
                if (question >= 0)
                {
                    int colon = Top(e.Substring(question + 1), ":");
                    if (colon >= 0) return Evaluate(e.Substring(question + 1, colon), source, owner, depth + 1)
                        .Concat(Evaluate(e.Substring(question + colon + 2), source, owner, depth + 1)).Take(4).ToList();
                }
                int coalesce = Top(e, "??");
                if (coalesce >= 0) return Evaluate(e.Substring(0, coalesce), source, owner, depth + 1)
                    .Concat(Evaluate(e.Substring(coalesce + 2), source, owner, depth + 1)).Take(4).ToList();
                List<string> parts = Split(e, '+');
                if (parts.Count > 1)
                {
                    var values = new List<string> { string.Empty };
                    foreach (string part in parts)
                    {
                        var next = Evaluate(part, source, owner, depth + 1);
                        if (next.Count == 0) next.Add(Hole.ToString());
                        values = values.SelectMany(a => next.Select(b => a + b)).Take(4).ToList();
                    }
                    return values;
                }
                if (IsString(e, 0) && StringEnd(e, 0) == e.Length) return new List<string> { StringText(e) };
                var content = Regex.Match(e, @"^new\s*(?:GUIContent|ConvaiEditorChip)?\s*\(");
                if (content.Success)
                {
                    int open = content.Length - 1;
                    var args = Split(e.Substring(open + 1, Close(e, open) - open - 1), ',');
                    return args.Count == 0 ? empty : Evaluate(args[0], source, owner, depth + 1);
                }
                var array = Regex.Match(e, @"^(?:new\s*(?:GUIContent)?\s*\[\s*\]\s*)?\{");
                if (array.Success)
                {
                    int open = array.Length - 1;
                    return Split(e.Substring(open + 1, Close(e, open) - open - 1), ',')
                        .SelectMany(a => Evaluate(a, source, owner, depth + 1)).ToList();
                }
                e = Regex.Replace(e, @"\.(?:Content\.text|Content|text)$", "");
                var call = Regex.Match(e, @"^([\w.]+)\s*\(");
                if (call.Success && Close(e, call.Length - 1) == e.Length - 1) e = call.Groups[1].Value;
                if (!Regex.IsMatch(e, @"^[\w.]+$")) return empty;
                var names = e.Split('.');
                string type = names.Length > 1 ? source.TypeName(string.Join(".", names.Take(names.Length - 1))) : owner;
                if (source.TypeName(names[0]) == nameof(ConvaiEditorGlyphs))
                {
                    if (!_literalGlyphs) return new List<string> { Hole.ToString() };
                    Type glyphType = typeof(ConvaiEditorGlyphs);
                    for (int i = 1; i < names.Length - 1 && glyphType != null; i++)
                        glyphType = glyphType.GetNestedType(names[i], BindingFlags.Public | BindingFlags.NonPublic);
                    var field = glyphType?.GetField(names.Last(), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    return field?.GetValue(null) is string glyph ? new List<string> { glyph } : empty;
                }
                string name = names.Last();
                Symbol symbol = _symbols.FirstOrDefault(s => s.Name == name && s.Owner == type);
                if (symbol == null && names.Length == 1) symbol = _symbols.FirstOrDefault(s => s.Name == name && s.Source == source);
                return symbol == null ? empty : Evaluate(symbol.Expression, symbol.Source, symbol.Owner, depth + 1);
            }

            internal List<Label> Labels()
            {
                var result = new List<Label>();
                foreach (Source source in Sources)
                {
                    void Add(string expression, int position, string site, LabelRule rule)
                    {
                        foreach (string text in Evaluate(expression, source, source.Owner(position)))
                            if (text.Any(char.IsLetter)) result.Add(new Label(source.File, source.Line(position), text, site, rule));
                    }
                    foreach (Match match in Regex.Matches(source.Mask, @"(?<![\w.])(new\s+)?((?:\w+\.)*)(\w+)\s*\("))
                    {
                        int open = match.Index + match.Length - 1, close = Close(source.Code, open);
                        string after = source.Code.Substring(Math.Min(close + 1, source.Code.Length)).TrimStart();
                        if (after.StartsWith("=>") || after.StartsWith("{") && match.Groups[1].Length == 0) continue;
                        string method = match.Groups[3].Value;
                        string qualifier = match.Groups[2].Value.TrimEnd('.');
                        string owner = source.TypeName(qualifier);
                        if (match.Groups[1].Success) owner = method;
                        List<string> args = Split(source.Code.Substring(open + 1, close - open - 1), ',');
                        var positions = new HashSet<int>();
                        if (method == "AddItem" || method == "AddDisabledItem") positions.Add(0);
                        foreach (int index in UnityPositions(owner, method, args)) positions.Add(index);
                        var candidates = _signatures.Where(s => s.Name == method && s.Owner == (match.Groups[1].Success || qualifier.Length > 0 ? owner : source.Owner(match.Index))).ToList();
                        if (candidates.Count == 0 && qualifier.Length == 0) candidates = _signatures.Where(s => s.Name == method).ToList();
                        foreach (Signature signature in candidates)
                        {
                            if (args.Count > signature.Parameters.Count || args.Count < signature.Parameters.Count(p => !p.Optional)) continue;
                            if (!Fits(args, signature.Parameters.Select(p => p.Type).ToArray())) continue;
                            var kitNames = KitLabelTable.Where(row => row.Type.Name == signature.Owner && row.Method == method)
                                .SelectMany(row => row.Parameters.Split(' ')).ToArray();
                            for (int i = 0; i < args.Count; i++)
                            {
                                var p = signature.Parameters[i];
                                if (p.Name == "title" && (p.Type == "string" || p.Type == "GUIContent") ||
                                    p.Name == "label" && (p.Type == "GUIContent" || p.Type == "string" && method.StartsWith("Draw")) || kitNames.Contains(p.Name))
                                    positions.Add(i);
                            }
                        }
                        for (int i = 0; i < args.Count; i++)
                            if (Regex.IsMatch(args[i].Trim(), @"^(title|label)\s*:")) positions.Add(i);
                        foreach (int index in positions.Where(i => i < args.Count))
                            Add(args[index], match.Index, (owner.Length == 0 ? "" : owner + ".") + method, LabelRule.TitleCase);
                    }
                    foreach (Match match in Regex.Matches(source.Mask, @"\b(?:override|virtual)\s+(?:sealed\s+)?(?:string|GUIContent)\s+(\w*(?:Title|Subtitle|Caption))\s*=>"))
                    {
                        string name = match.Groups[1].Value;
                        int start = match.Index + match.Length;
                        string expression = source.Code.Substring(start, ExpressionEnd(source.Code, start) - start).Trim();
                        // A template's forwarding hook is the same subtitle, not a second inspector.
                        if (Regex.IsMatch(expression, @"^\w*(?:Title|Subtitle|Caption)$")) continue;
                        Add(expression, match.Index, name + " =>",
                            name == "HeroSubtitle" ? LabelRule.WindowSubtitle : name.EndsWith("Subtitle") ? LabelRule.InspectorSubtitle : LabelRule.TitleCase);
                    }
                    foreach (Match match in Regex.Matches(source.Mask, @"\bConvaiEditorChip\s+\w+\s*="))
                    {
                        int start = match.Index + match.Length;
                        Add(source.Code.Substring(start, ExpressionEnd(source.Code, start) - start), match.Index, "ConvaiEditorChip", LabelRule.TitleCase);
                    }
                }
                return result;
            }
        }

        private static bool Fits(IReadOnlyList<string> args, IReadOnlyList<string> types)
        {
            for (int i = 0; i < args.Count && i < types.Count; i++)
            {
                string a = args[i].Trim();
                if (a.Length > 0 && IsString(a, 0) && types[i] != "string" && types[i] != "String" && types[i] != "object" && types[i] != "Object") return false;
                if (Regex.IsMatch(a, @"^\w*(?:Severity|Id|Mode|Kind)\.\w+$") && types[i] == "string") return false;
            }
            return true;
        }

        private static IEnumerable<int> UnityPositions(string owner, string method, IReadOnlyList<string> args)
        {
            Type type = owner == "EditorGUI" ? typeof(EditorGUI) : owner == "EditorGUILayout" ? typeof(EditorGUILayout) :
                owner == "GUI" ? typeof(GUI) : owner == "GUILayout" ? typeof(GUILayout) : null;
            if (type == null || new[] { "LabelField", "SelectableLabel", "HelpBox", "Foldout", "FoldoutTitlebar", "InspectorTitlebar", "BeginFoldoutHeaderGroup", "DropdownButton" }.Contains(method)) yield break;
            foreach (MethodInfo candidate in type.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == method))
            {
                ParameterInfo[] parameters = candidate.GetParameters();
                if (args.Count > parameters.Length || args.Count < parameters.Count(p => !p.IsOptional && !p.IsDefined(typeof(ParamArrayAttribute), false))) continue;
                if (!Fits(args, parameters.Select(p => p.ParameterType.Name).ToArray())) continue;
                for (int i = 0; i < args.Count; i++)
                    if (parameters[i].Name == "label" || parameters[i].Name == "displayedOptions" ||
                        method == "Toggle" && (parameters[i].Name == "text" || parameters[i].Name == "content")) yield return i;
            }
        }

        internal static List<Label> Labels(IReadOnlyDictionary<string, string> sources) => new Scan(sources).Labels();

        internal static List<Literal> Literals(IReadOnlyDictionary<string, string> sources)
        {
            var scan = new Scan(sources, literalGlyphs: true);
            var result = new List<Literal>();
            foreach (Source source in scan.Sources)
            {
                for (int i = 0; i < source.Code.Length; i++)
                {
                    if (!IsString(source.Code, i)) continue;
                    int end = StringEnd(source.Code, i);
                    // Attribute arguments and the central path vocabulary are not prose destinations.
                    bool attribute = source.Mask.LastIndexOf('[', i) > source.Mask.LastIndexOf(']', i);
                    if (!attribute && source.Owner(i) != nameof(ConvaiEditorMenu))
                    {
                        int expressionEnd = ExpressionEnd(source.Code, i);
                        string expression = source.Code.Substring(i, expressionEnd - i);
                        List<string> values = scan.Evaluate(expression, source, source.Owner(i));
                        if (values.Count == 0) values.Add(StringText(source.Code.Substring(i, end - i)));
                        foreach (string value in values) result.Add(new Literal(source.File, source.Line(i), value));
                    }
                    i = end - 1;
                }
            }
            return result;
        }

        internal static List<Literal> TextAssignments(IReadOnlyDictionary<string, string> sources)
        {
            var scan = new Scan(sources);
            var result = new List<Literal>();
            foreach (Source source in scan.Sources)
            foreach (Match match in Regex.Matches(source.Mask, @"\.text\s*="))
            {
                int start = match.Index + match.Length;
                foreach (string value in scan.Evaluate(source.Code.Substring(start, ExpressionEnd(source.Code, start) - start), source, source.Owner(start)))
                    result.Add(new Literal(source.File, source.Line(start), value));
            }
            return result;
        }

        private static bool IsString(string text, int i) => i < text.Length &&
            (text[i] == '"' || (text[i] == '$' || text[i] == '@') && i + 1 < text.Length &&
                (text[i + 1] == '"' || i + 2 < text.Length && (text[i + 1] == '$' || text[i + 1] == '@') && text[i + 2] == '"'));

        private static int StringEnd(string text, int start)
        {
            int i = start;
            bool verbatim = false, interpolated = false;
            while (i < text.Length && text[i] != '"') { verbatim |= text[i] == '@'; interpolated |= text[i] == '$'; i++; }
            i++;
            while (i < text.Length)
            {
                if (!verbatim && text[i] == '\\') { i += 2; continue; }
                if (interpolated && text[i] == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{') { i += 2; continue; }
                    i = Close(text, i) + 1;
                    continue;
                }
                if (text[i] == '"')
                {
                    if (verbatim && i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
                    return i + 1;
                }
                i++;
            }
            return text.Length;
        }

        private static string StringText(string token)
        {
            int quote = token.IndexOf('"');
            string prefix = token.Substring(0, quote), body = token.Substring(quote + 1, token.Length - quote - 2);
            var value = new StringBuilder();
            for (int i = 0; i < body.Length; i++)
            {
                if (prefix.Contains("$") && i + 1 < body.Length && (body[i] == '{' || body[i] == '}') && body[i + 1] == body[i])
                { value.Append(body[i++]); continue; }
                if (prefix.Contains("$") && body[i] == '{') { value.Append(Hole); i = Close(body, i); continue; }
                value.Append(body[i]);
            }
            if (prefix.Contains("@")) return value.ToString().Replace("\"\"", "\"");
            return Regex.Replace(value.ToString(), @"\\(?:u[0-9a-fA-F]{4}|.)", m =>
                m.Value.StartsWith("\\u") ? ((char)Convert.ToInt32(m.Value.Substring(2), 16)).ToString() :
                m.Value == "\\n" ? "\n" : m.Value == "\\r" ? "\r" : m.Value == "\\t" ? "\t" :
                m.Value == "\\0" ? "\0" : m.Value.Substring(1));
        }

        private static int SkipChar(string text, int start)
        {
            int i = start + 1;
            while (i < text.Length) { if (text[i] == '\\') { i += 2; continue; } if (text[i++] == '\'') break; }
            return i;
        }

        private static int Close(string text, int open)
        {
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (IsString(text, i)) { i = StringEnd(text, i) - 1; continue; }
                if (text[i] == '\'') { i = SkipChar(text, i) - 1; continue; }
                if ("([{".Contains(text[i])) depth++;
                else if (")]}".Contains(text[i]) && --depth == 0) return i;
            }
            return text.Length - 1;
        }

        private static int Top(string text, string operation)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (IsString(text, i)) { i = StringEnd(text, i) - 1; continue; }
                if (text[i] == '\'') { i = SkipChar(text, i) - 1; continue; }
                if ("([{".Contains(text[i])) { i = Close(text, i); continue; }
                if (operation == "?" && text[i] == '?' && i + 1 < text.Length && (text[i + 1] == '?' || text[i + 1] == '.')) { i++; continue; }
                if (string.CompareOrdinal(text, i, operation, 0, operation.Length) == 0) return i;
            }
            return -1;
        }

        private static List<string> Split(string text, char separator)
        {
            var result = new List<string>();
            int start = 0;
            while (start < text.Length)
            {
                int next = Top(text.Substring(start), separator.ToString());
                if (next < 0) { result.Add(text.Substring(start)); break; }
                result.Add(text.Substring(start, next)); start += next + 1;
            }
            return result.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }

        private static int ExpressionEnd(string text, int start)
        {
            for (int i = start; i < text.Length; i++)
            {
                if (IsString(text, i)) { i = StringEnd(text, i) - 1; continue; }
                if (text[i] == '\'') { i = SkipChar(text, i) - 1; continue; }
                if ("([{".Contains(text[i])) { i = Close(text, i); continue; }
                if (",;)]}".Contains(text[i])) return i;
            }
            return text.Length;
        }

        private static string Blank(string text, bool strings)
        {
            char[] result = text.ToCharArray();
            for (int i = 0; i < text.Length; i++)
            {
                int end = i;
                if (IsString(text, i))
                {
                    end = StringEnd(text, i);
                    if (!strings) { i = end - 1; continue; }
                }
                else if (text[i] == '\'') end = SkipChar(text, i);
                else if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
                { end = text.IndexOf('\n', i); if (end < 0) end = text.Length; }
                else if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
                { end = text.IndexOf("*/", i + 2, StringComparison.Ordinal); end = end < 0 ? text.Length : end + 2; }
                for (int j = i; j < end; j++) if (result[j] != '\n' && result[j] != '\r') result[j] = ' ';
                if (end > i) i = end - 1;
            }
            return new string(result);
        }
    }

    /// <summary>Pure wording rules shared by the source guard and its positive and negative examples.</summary>
    internal static class EditorWordingRules
    {
        internal static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal)
            { "AI", "API", "CSV", "FPS", "HDRP", "HTTP", "ID", "JSON", "MCP", "REST", "SDK", "URL", "URP", "VR" };
        internal static readonly HashSet<string> LowercaseNames = new(StringComparer.Ordinal) { "iOS", "macOS" };
        internal static readonly HashSet<string> OutsideProperNouns = new(StringComparer.Ordinal) { "Convai", "Humanoid", "NavMesh" };
        private static string Core(string word) => word.Trim('(', ')', '"', '\'', '“', '‘', '”', '’', '+', '•', ':', ',', ';', '!', '?', '…', '.');

        internal static string TitleCaseProblem(string text)
        {
            text = text.Trim();
            if (text.EndsWith(".") && !text.EndsWith("...")) return "ends with a full stop";
            string[] words = Regex.Split(text, @"\s+");
            for (int i = 0; i < words.Length; i++)
            {
                string word = words[i], core = Core(word);
                if (word.Contains(EditorLabelScanner.Hole) || core.Length == 0 || !char.IsLetter(core[0])) continue;
                if (i == words.Length - 1 && ConvaiEditorUnits.Suffixes.Contains(word.TrimEnd(',', '.'))) continue;
                if (LowercaseNames.Contains(core)) continue;
                if (core == "to" && i > 0 && i + 1 < words.Length && words[i + 1].StartsWith("Fix") &&
                    (words[i - 1] == "Nothing" || words[i - 1].Contains(EditorLabelScanner.Hole) || int.TryParse(words[i - 1], out _))) continue;
                foreach (string piece in core.Split('-', '/'))
                {
                    string letters = new(piece.Where(char.IsLetter).ToArray());
                    if (letters.Length >= 2 && letters.All(char.IsUpper) && !Acronyms.Contains(piece) && !Acronyms.Contains(piece.TrimEnd('s')))
                        return $"'{piece}' is all capitals";
                }
                foreach (string piece in core.Split('-'))
                    if (piece.Length > 0 && char.IsLower(piece[0])) return $"'{piece}' is not capitalised";
                if (i == words.Length - 1 && words.Length > 1)
                    foreach (var unit in ConvaiEditorUnits.UnitWords)
                        if (core == unit.Word) return $"'{core}' is a unit: write the suffix {unit.Suffix}";
            }
            return null;
        }

        internal static string SentenceCaseProblem(string text, ISet<string> properNouns, int maxWords)
        {
            text = text.Trim();
            if (text.Length == 0) return null;
            if (text.EndsWith(".")) return "ends with a full stop";
            if (text.Contains(". ")) return "more than one sentence";
            string[] words = Regex.Split(text, @"\s+");
            string first = Core(words[0]);
            if (first.Length > 0 && char.IsLower(first[0])) return "first word not capitalised";
            for (int i = 1; i < words.Length; i++)
            {
                string core = Core(words[i]);
                if (core.Length == 0 || !char.IsUpper(core[0]) || words[i].Contains(EditorLabelScanner.Hole)) continue;
                int end = i + 1;
                while (end < words.Length && Core(words[end]).Length > 0 && char.IsUpper(Core(words[end])[0]) && !words[end].Contains(EditorLabelScanner.Hole)) end++;
                string run = string.Join(" ", words.Skip(i).Take(end - i).Select(Core));
                if (!properNouns.Contains(run) && !words.Skip(i).Take(end - i).All(w => Acronyms.Contains(Core(w)))) return $"'{run}' is capitalised";
                i = end - 1;
            }
            if (maxWords > 0 && (words.Length < 2 || words.Length > maxWords)) return $"{words.Length} words";
            return null;
        }
    }
}
