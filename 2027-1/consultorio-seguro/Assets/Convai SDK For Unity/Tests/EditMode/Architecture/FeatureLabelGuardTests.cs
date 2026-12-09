using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Modules.BodyLanguage.Editor;
using Convai.Modules.Emotion.Editor;
using Convai.Modules.Gaze.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>Keep personality, inspector and assistant-facing labels on their shared sources.</summary>
    public class FeatureLabelGuardTests
    {
        private static readonly Regex InlineControlLabel = new(
            @"EditorGUILayout\.(Slider|IntSlider|Toggle|ToggleLeft|Popup|IntPopup|FloatField|IntField|PropertyField)\s*\((?:[^;]*?,\s*)?new\s+GUIContent\s*\(\s*\$?""",
            RegexOptions.Singleline);

        private static readonly Regex[] LiteralChangeLabels =
        {
            new(@"\b(AddFloatChange|AddBoolChange|Change)\(\s*(\w+\s*,\s*)?\$?""[A-Z]"),
            new(@"\bAddFloat\(\s*\w+\s*,\s*[^,]+,\s*""[^""]*""\s*,\s*\$?""[A-Z]"),
            new(@"new\s+FieldWrite\(\s*""[^""]*""\s*,\s*\$?""[A-Z]"),
            new(@"changes\.Add\(\s*\$""(Set|Turn) [A-Z]")
        };

        private static readonly Regex StringLiteral = new(@"""((?:[^""\\\r\n]|\\.)*)""");
        private static readonly Regex DialogueRow = new(
            @"(LiveCell|KeyValueRow)\s*\(\s*([^,]+?)\s*,\s*ConvaiDialogueStateLabels\.Name\(",
            RegexOptions.Singleline);

        [Test]
        public void PersonalityControls_TakeEveryFieldLabelFromTheTable()
        {
            var offenders = new List<string>();
            foreach (string path in Sources("SDK/Modules"))
                if (path.Replace('\\', '/').Contains("/Editor/") && path.EndsWith("Personality.cs", StringComparison.Ordinal) &&
                    InlineControlLabel.IsMatch(Source(path))) offenders.Add(path);
            Assert.IsEmpty(offenders, "Read control content from the feature's config-label table:\n" + string.Join("\n", offenders));
        }

        [Test]
        public void PersonalityAndMcpText_SpellNoTableLabel()
        {
            var tables = new (string Feature, IEnumerable<string> Labels)[]
            {
                ("Emotion", EmotionConfigLabels.AllLabels),
                ("BodyAnimation", BodyAnimationConfigLabels.AllLabels),
                ("Gaze", GazeProfileLabels.AllLabels),
                ("BodyLanguage", BodyLanguageLabels.Fields.Values.Concat(BodyLanguageLabels.Rows.Values))
            };
            var offenders = new List<string>();
            foreach (var table in tables)
            {
                string[] labels = table.Labels.Where(label => label.Contains(" ")).Distinct().ToArray();
                foreach (string path in Sources($"SDK/Modules/{table.Feature}/Editor"))
                {
                    bool ai = path.Replace('\\', '/').Contains("/AI/");
                    if (!ai && !path.EndsWith("Personality.cs", StringComparison.Ordinal) &&
                        !path.EndsWith("GazeProfileSections.cs", StringComparison.Ordinal)) continue;
                    string source = Source(path);
                    foreach (Match literal in StringLiteral.Matches(source))
                        foreach (string label in labels)
                            if (literal.Groups[1].Value.Contains(label, StringComparison.Ordinal))
                                offenders.Add($"{path}: copied table label '{label}'");
                    if (ai)
                        foreach (Regex pattern in LiteralChangeLabels)
                            foreach (Match match in pattern.Matches(source))
                                offenders.Add($"{path}: literal change label {match.Value}");
                }
            }
            Assert.IsEmpty(offenders, "Use table/field content instead of repeating labels:\n" + string.Join("\n", offenders));
        }

        [Test]
        public void DialogueStateRows_UseTheSharedLabel()
        {
            var offenders = new List<string>();
            foreach (string path in Sources("SDK"))
                foreach (Match match in DialogueRow.Matches(Source(path)))
                {
                    string label = match.Groups[2].Value.Trim();
                    if (label != "ConvaiDialogueStateLabels.RowLabel" && label != "ConvaiDialogueStateLabels.RowContent")
                        offenders.Add($"{path}: {label}");
                }
            Assert.IsEmpty(offenders, string.Join("\n", offenders));
        }

        [Test]
        public void OnlyThePersonalityBlockDrawsTheNoticeAndReceipt()
        {
            var offenders = new List<string>();
            foreach (string path in Sources("SDK"))
            {
                if (path.Replace('\\', '/').Contains("/SDK/Editor/Ownership/")) continue;
                string source = Source(path);
                if (source.Contains("ConvaiOwnershipNotice.Draw(") || source.Contains("ConvaiCopyReceipts.Draw("))
                    offenders.Add(path);
            }
            Assert.IsEmpty(offenders, "Draw ownership through the personality block:\n" + string.Join("\n", offenders));
        }

        [TestCase("AddFloatChange(changed, \"How Fast It Reacts\", value, next);")]
        [TestCase("AddFloat(fields, value, \"_distance\", \"Distance\", \"m\");")]
        [TestCase("new FieldWrite(\"profile\", $\"Personality: {name}\");")]
        [TestCase("changes.Add($\"Set How Often to {value}\");")]
        public void LiteralChangeGuard_RejectsDriftedLabels(string source) =>
            Assert.IsTrue(LiteralChangeLabels.Any(pattern => pattern.IsMatch(source)));

        [Test]
        public void ControlGuard_RejectsInlineLabels_ButAcceptsTheTable()
        {
            Assert.IsTrue(InlineControlLabel.IsMatch("EditorGUILayout.Slider(new GUIContent(\"Drift\"), value, 0, 1);"));
            Assert.IsFalse(InlineControlLabel.IsMatch("EditorGUILayout.Slider(EmotionConfigLabels.For(property), value, 0, 1);"));
        }

        private static string Source(string path) =>
            string.Join("\n", File.ReadLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        private static string[] Sources(string relative) => Directory.GetFiles(
            Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, relative),
            "*.cs", SearchOption.AllDirectories);
    }
}
