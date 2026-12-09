using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Fails when package source carries a compatibility attribute: <c>[FormerlySerializedAs]</c>,
    ///     <c>[MovedFrom]</c> or <c>[Obsolete]</c>. A rename re-saves the shipped assets and gets a CHANGELOG
    ///     note instead.
    /// </summary>
    /// <remarks>
    ///     Scans source text rather than loaded types, so Samples and platform-only scripts the Editor does not
    ///     compile are covered too. The LiveKit fork and the tests themselves are excluded.
    /// </remarks>
    public sealed class CompatibilityShimGuardTests
    {
        private const string PackageName = "com.convai.convai-sdk-for-unity";

        private static readonly Regex StringLiteral = new(@"""(?:[^""\\]|\\.)*""", RegexOptions.Compiled);

        private static readonly Regex ShimAttribute =
            new(@"\b(?:FormerlySerializedAs|MovedFrom|Obsolete)(?:Attribute)?\b", RegexOptions.Compiled);

        internal static bool IsShimAttributeLine(string line)
        {
            string code = StringLiteral.Replace(line, "\"\"");
            int comment = code.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) code = code.Substring(0, comment);
            code = code.Trim();
            return code.StartsWith("[", StringComparison.Ordinal) && ShimAttribute.IsMatch(code);
        }

        [Test]
        [Category("Architecture")]
        public void PackageSource_CarriesNoCompatibilityAttributes()
        {
            string root = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            Assert.IsNotNull(root, $"Could not resolve the {PackageName} package.");

            string[] excluded =
            {
                Path.Combine(root, "Plugins", "client-sdk-unity-livekit") + Path.DirectorySeparatorChar,
                Path.Combine(root, "Tests") + Path.DirectorySeparatorChar
            };

            var violations = new List<string>();
            int scanned = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (excluded.Any(prefix => file.StartsWith(prefix, StringComparison.Ordinal))) continue;

                scanned++;
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    if (IsShimAttributeLine(lines[i]))
                        violations.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {lines[i].Trim()}");
            }

            Assert.Greater(scanned, 100, "The scan found too few source files; the package root is wrong.");
            Assert.IsEmpty(violations,
                "Rename without a compatibility attribute: re-save the shipped assets and add a CHANGELOG " +
                "note instead.\n  " + string.Join("\n  ", violations));
        }

        [TestCase("[FormerlySerializedAs(\"_old\")]")]
        [TestCase("[SerializeField, FormerlySerializedAs(\"_old\")] private float _value;")]
        [TestCase("[field: FormerlySerializedAs(\"<Old>k__BackingField\")]")]
        [TestCase("[UnityEngine.Serialization.FormerlySerializedAsAttribute(\"_old\")]")]
        [TestCase("[MovedFrom(true, \"Old.Namespace\")]")]
        [TestCase("[UnityEngine.Scripting.APIUpdating.MovedFrom(false, null, null, \"OldName\")]")]
        [TestCase("    [Obsolete(\"Use X\")]")]
        [TestCase("[System.Obsolete]")]
        [TestCase("[Tooltip(\"x\"), ObsoleteAttribute]")]
        public void Matcher_FlagsEveryAttributeForm(string line)
        {
            Assert.IsTrue(IsShimAttributeLine(line), line);
        }

        [TestCase("if (!field.IsDefined(typeof(ObsoleteAttribute), false))")]
        [TestCase("// [Obsolete] was removed in 5.0")]
        [TestCase("[Tooltip(\"Obsolete settings are dropped\")]")]
        [TestCase("[SerializeField] private bool _obsoleteFlag; // [Obsolete]")]
        [TestCase("[SerializeField] private float _movedFromCache;")]
        public void Matcher_IgnoresCodeCommentsAndStrings(string line)
        {
            Assert.IsFalse(IsShimAttributeLine(line), line);
        }
    }
}
