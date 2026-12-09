using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Convai.Editor.UI;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>Checks editor wording without constructing windows or inspecting scene objects.</summary>
    public class EditorWordingGuardTests
    {
        private static readonly Lazy<Dictionary<string, string>> Sources = new(EditorLabelScanner.EditorUiSources);
        private static readonly Lazy<List<EditorLabelScanner.Label>> Labels = new(() => EditorLabelScanner.Labels(Sources.Value));
        private static readonly Lazy<List<EditorLabelScanner.Literal>> Literals = new(() => EditorLabelScanner.Literals(Sources.Value));
        private static readonly Lazy<HashSet<string>> ProperNouns = new(() => new HashSet<string>(
            Labels.Value.Where(l => IsTitle(l.Site) && !l.Text.Contains(EditorLabelScanner.Hole)).Select(l => l.Text)
                .Concat(EditorWordingRules.OutsideProperNouns), StringComparer.Ordinal));

        // Global Title Case and menu-destination rules are intentionally absent. Protected AI Coding
        // labels and messages shared with MCP callers currently violate those rules. Do not hide those
        // files behind an allow-list; enable the rules when their owners resolve the conflicting text.
        private static bool IsTitle(string site) => site == "Title =>" || site == "HeaderTitle =>" ||
            site == "DisplayTitle =>" || site == "WindowTitle =>";
        private static string Show(EditorLabelScanner.Label label, string problem) =>
            $"{label.File}:{label.Line}  {label.Site}  \"{label.Text.Replace(EditorLabelScanner.Hole.ToString(), "{…}")}\"  {problem}";

        [Test]
        public void EveryInspectorSubtitle_IsAShortUniqueSentenceCasePhrase()
        {
            var subtitles = Labels.Value.Where(l => l.Rule == EditorLabelScanner.LabelRule.InspectorSubtitle).ToList();
            Assert.That(subtitles, Is.Not.Empty, "No inspector subtitles were read.");
            var problems = subtitles.Select(l => (Label: l, Problem: EditorWordingRules.SentenceCaseProblem(l.Text, ProperNouns.Value, 5)))
                .Where(p => p.Problem != null).Select(p => Show(p.Label, p.Problem)).ToList();
            problems.AddRange(subtitles.GroupBy(l => l.Text).Where(g => g.Count() > 1)
                .SelectMany(g => g.Select(l => Show(l, "subtitle is also used by another inspector"))));
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void EveryWindowSubtitle_IsOneSentenceCaseFragment()
        {
            var subtitles = Labels.Value.Where(l => l.Rule == EditorLabelScanner.LabelRule.WindowSubtitle).ToList();
            Assert.That(subtitles, Is.Not.Empty, "No window subtitles were read.");
            var problems = subtitles.Select(l => (Label: l, Problem: EditorWordingRules.SentenceCaseProblem(l.Text, ProperNouns.Value, 0)))
                .Where(p => p.Problem != null).Select(p => Show(p.Label, p.Problem)).ToArray();
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        private static bool Retired(string text) => Regex.IsMatch(text.Trim(), @"^(OK|Valid|Issues|Attention|Needs Work)$", RegexOptions.IgnoreCase);
        private static bool WrongToFix(string text) => Regex.IsMatch(text, @"\bto fix\b", RegexOptions.IgnoreCase) &&
            !text.Contains("to Fix") && text != ConvaiEditorChips.ToFixLabel;

        [Test]
        public void NoLabel_SaysARetiredStatusWord()
        {
            var problems = Labels.Value.Where(l => Retired(l.Text) ||
                l.Rule == EditorLabelScanner.LabelRule.TitleCase && WrongToFix(l.Text))
                .Select(l => Show(l, "retired status wording")).ToList();
            problems.AddRange(EditorLabelScanner.TextAssignments(Sources.Value).Where(l => Retired(l.Text))
                .Select(l => $"{l.File}:{l.Line}  .text =  \"{l.Text}\"  retired status wording"));
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        private static bool HasDropdownText(string text) => text.Contains(ConvaiEditorGlyphs.Affordance.Dropdown) && text.Any(char.IsLetter);

        [Test]
        public void NoText_TypesTheDropdownMark()
        {
            var problems = Literals.Value.Where(l => HasDropdownText(l.Text))
                .Select(l => $"{l.File}:{l.Line}  literal  \"{l.Text}\"  types the dropdown mark").ToArray();
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void InspectorTitles_KeepConvaiOnlyOnTheCoreComponents()
        {
            string[] coreTitles = { "Convai Character", "Convai Manager", "Convai Room Manager", "Convai Player", "Convai SDK" };
            var titles = Labels.Value.Where(l => IsTitle(l.Site) && l.Site != "WindowTitle =>" && l.Text.StartsWith("Convai ")).ToList();
            var problems = titles.Where(l => !coreTitles.Contains(l.Text)).Select(l => Show(l, "non-core component prefix")).ToArray();
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            CollectionAssert.AreEquivalent(coreTitles, titles.Select(l => l.Text).Distinct().ToArray());
        }

        [Test]
        public void WordingExceptions_AreStillInUse()
        {
            var problems = new List<string>();
            foreach (string word in EditorWordingRules.Acronyms.Concat(EditorWordingRules.LowercaseNames))
                if (!Labels.Value.Any(l => Regex.IsMatch(l.Text, @"\b" + Regex.Escape(word) + @"s?\b"))) problems.Add(word + " is unused in labels");
            foreach (string word in EditorWordingRules.OutsideProperNouns)
                if (!Labels.Value.Any(l => l.Rule != EditorLabelScanner.LabelRule.TitleCase && l.Text.Contains(word))) problems.Add(word + " is unused in subtitles");
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void TheKitLabelTable_NamesRealMethodsAndParameters()
        {
            foreach (var row in EditorLabelScanner.KitLabelTable)
            foreach (string parameter in row.Parameters.Split(' '))
                Assert.That(row.Type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                    .Where(m => m.Name == row.Method).Any(m => m.GetParameters().Any(p => p.Name == parameter)), Is.True,
                    $"{row.Type.Name}.{row.Method} has no parameter named {parameter}.");
        }

        [Test]
        public void TheScanner_FindsLabelsInEveryForm()
        {
            var sources = new Dictionary<string, string>
            {
                ["Window.cs"] = @"
using Theme = Convai.Editor.UI.ConvaiEditorTheme;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
class Window
{
    const string ErrorTitle = ""Settings unavailable"";
    static GUIContent Field = new(""Ready Timeout (s)"", ""Not a label"");
    static GUIContent A = new(""First Choice""), B = new(""Second Choice"");
    static GUIContent[] Options = { new(""Option One""), new(""Option Two"") };
    static GUIContent Hero = new(""Teach your Convai Character what it can do"");
    protected override string Subtitle => ""Generated Content Record"";
    protected override GUIContent HeroSubtitle => Hero;
    static GUIContent BuildPill(int n) => new($""{n} on character"");
    void Row(string id, string title, string message) { }
    void Draw()
    {
        Theme.InfoBox(""NEEDS WORK"", ""Sentence body stays outside the label rule."");
        ConvaiEditorTheme.ErrorBox(ErrorTitle, ""Body"");
        EditorGUILayout.PropertyField(property, Field);
        EditorGUILayout.PropertyField(property, Strings.Field);
        EditorGUILayout.PropertyField(property, B);
        Theme.Pill(new GUIContent($""{n} to Fix""));
        Theme.Pill(new GUIContent(flag ? ""Ready"" : ""Off""));
        Theme.Pill(BuildPill(n));
        Theme.Pill(new GUIContent(unknown ?? ""Fallback""));
        Theme.ModeBar(Options, 0);
        Row(""not a label"", ""Local Heading"", ""not a label"");
        GUI.Toggle(rect, false, ""Toggle Label"");
        menu.AddItem(new GUIContent(""Menu Choice""), false, null);
        Row(""id"", @""Quoted """"Label"""""", ""body"");
        Row(""id"", $@""Value {n} With {{Braces}}"", ""body"");
        Row(""id"", ""Escaped \u0041 \""Quote\"" \\ Path"", ""body"");
        new RowModel(""Constructed Heading"");
        Theme.Pill(new GUIContent(""Pick "" + Glyphs.Affordance.Dropdown));
        content.text = ""Issues"";
        string path = ""Project "" + ""Settings → Convai SDK"";
        // Theme.InfoBox(""Comment Label"", ""Body"");
    }
}
class RowModel { internal RowModel(string title) { } }
class Proxy
{
    protected virtual string HeaderSubtitle => ""Shared forwarding subtitle"";
    protected override string Subtitle => HeaderSubtitle;
}
class ConvaiEditorTheme
{
    internal static void InfoBox(string title, string message) { }
    internal static void ErrorBox(string title, string message) { }
    internal static void Pill(GUIContent content) { }
    internal static void ModeBar(GUIContent[] options, int selected) { }
}",
                ["Strings.cs"] = @"class Strings { internal static readonly GUIContent Field = new(""Cross-File Label""); }"
            };
            var labels = EditorLabelScanner.Labels(sources);
            string[] expected = { "NEEDS WORK", "Settings unavailable", "Ready Timeout (s)", "Cross-File Label", "Second Choice",
                EditorLabelScanner.Hole + " to Fix", "Ready", "Off", EditorLabelScanner.Hole + " on character", "Fallback",
                "Option One", "Option Two", "Local Heading", "Toggle Label", "Menu Choice", "Quoted \"Label\"",
                "Value " + EditorLabelScanner.Hole + " With {Braces}", "Escaped A \"Quote\" \\ Path", "Constructed Heading" };
            foreach (string text in expected)
                Assert.That(labels.Any(l => l.Text == text && l.Rule == EditorLabelScanner.LabelRule.TitleCase), Is.True, text);
            Assert.That(labels.Any(l => l.Text == "Generated Content Record" && l.Rule == EditorLabelScanner.LabelRule.InspectorSubtitle), Is.True);
            Assert.That(labels.Any(l => l.Text == "Teach your Convai Character what it can do" && l.Rule == EditorLabelScanner.LabelRule.WindowSubtitle), Is.True);
            Assert.That(labels.Count(l => l.Text == "Shared forwarding subtitle"), Is.EqualTo(1));
            Assert.That(labels.Any(l => l.Text == "Comment Label" || l.Text == "Not a label" || l.Text == "not a label"), Is.False);
            var literals = EditorLabelScanner.Literals(sources);
            Assert.That(literals.Any(l => l.Text == "Project Settings → Convai SDK"), Is.True);
            Assert.That(literals.Any(l => HasDropdownText(l.Text)), Is.True, "A glyph constant concatenated into text must still fail.");
            Assert.That(EditorLabelScanner.TextAssignments(sources).Any(l => Retired(l.Text)), Is.True);
            Assert.That(EditorWordingRules.TitleCaseProblem(labels.First(l => l.Text == "Settings unavailable").Text), Is.Not.Null);
            Assert.That(EditorWordingRules.TitleCaseProblem(labels.First(l => l.Text == "NEEDS WORK").Text), Is.Not.Null);
            Assert.That(EditorWordingRules.SentenceCaseProblem(labels.First(l => l.Text == "Generated Content Record").Text,
                new HashSet<string>(), 5), Is.Not.Null);
        }
    }
}
