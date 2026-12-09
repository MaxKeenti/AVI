using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Guards the one way to draw a collapsible section and the one owner of the Live section.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Six mechanisms used to draw a section — a Unity foldout among them, whose state reset on
    ///         every selection change — and fifteen inspectors drew their own Play-mode block under six
    ///         different titles. <c>ConvaiEditorSections</c> (SDK/Editor/UI) now draws every section,
    ///         reached from an inspector through the template's <c>DrawSection</c>, and the template
    ///         draws the Live section from <c>HasLiveRows</c> and <c>DrawLiveRows</c>.
    ///     </para>
    ///     <para>
    ///         Every rule is unconditional. Assembling a section from its parts needs no rule:
    ///         <c>DrawHeader</c> is gone and <c>BeginBody</c> / <c>EndBody</c> are private, so the
    ///         compiler refuses it.
    ///     </para>
    /// </remarks>
    public class EditorSectionGuardTests
    {
        private const string Sections =
            "Draw sections with ConvaiInspectorEditor.DrawSection in an inspector, or " +
            "ConvaiEditorSections.Draw / Begin / Fixed in a window (SDK/Editor/UI).";

        [Test]
        public void EditorSourceFiles_UseNoUnityFoldouts() =>
            AssertRule(
                new Regex(@"\bEditorGUILayout\.Foldout\s*\(", RegexOptions.Compiled),
                "Unity foldout",
                Sections);

        [Test]
        public void EditorSourceFiles_UseNoFoldoutHeaderGroups() =>
            AssertRule(
                new Regex(@"\bBeginFoldoutHeaderGroup\b", RegexOptions.Compiled),
                "foldout header group",
                Sections);

        [Test]
        public void EditorSourceFiles_UseNoCollapsibleSectionHeader() =>
            AssertRule(
                new Regex(@"\bCollapsibleSectionHeader\s*\(", RegexOptions.Compiled),
                "CollapsibleSectionHeader call",
                Sections);

        [Test]
        public void EditorSourceFiles_UseNoSectionHeaderRow() =>
            AssertRule(
                new Regex(@"\bSectionHeaderRow\s*\(", RegexOptions.Compiled),
                "SectionHeaderRow call",
                Sections);

        [Test]
        public void EditorSourceFiles_LeaveConstantRepaintToTheTemplate() =>
            AssertRule(
                new Regex(@"\boverride\s+bool\s+RequiresConstantRepaint\b", RegexOptions.Compiled),
                "RequiresConstantRepaint override",
                "Derive from ConvaiInspectorEditor, which seals it, and override HasLiveRows and DrawLiveRows: " +
                "the template draws the Live section and repaints while it is shown.");

        /// <summary>Fails on any file that matches <paramref name="pattern" />.</summary>
        private static void AssertRule(Regex pattern, string what, string remedy)
        {
            var offenders = new List<string>();

            foreach (string path in SourceFiles())
            {
                int count = pattern.Matches(PackageFiles.ReadAllText(path)).Count;
                if (count > 0)
                    offenders.Add($"{Path.GetFileName(path)} ({count})");
            }

            Assert.IsEmpty(
                offenders,
                $"A {what} appeared in a Convai editor source file. {remedy}\n" + string.Join("\n", offenders));
        }

        /// <summary>
        ///     Every first-party editor source file outside the design system's own folder and the
        ///     inspector template, which are where the section parts are legitimately put together.
        /// </summary>
        private static IEnumerable<string> SourceFiles()
        {
            string packageRoot = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            if (!Directory.Exists(packageRoot))
                Assert.Ignore($"Package root not found at {packageRoot}.");

            foreach (string path in Directory.EnumerateFiles(packageRoot, "*.cs", SearchOption.AllDirectories))
            {
                string normalized = path.Replace('\\', '/');
                if (!normalized.Contains("/Editor/", StringComparison.Ordinal))
                    continue;
                if (normalized.Contains("/Plugins/", StringComparison.Ordinal) ||
                    normalized.Contains("/Tests/", StringComparison.Ordinal) ||
                    normalized.Contains("/SDK/Editor/UI/", StringComparison.Ordinal) ||
                    normalized.EndsWith("/SDK/Editor/Inspectors/Framework/ConvaiInspectorEditor.cs", StringComparison.Ordinal))
                    continue;

                yield return path;
            }
        }
    }
}
