using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Keeps <c>ConvaiManager.ActiveManager</c> an accessor for integrators and samples. SDK runtime code gets
    ///     its manager from an injected bundle: scene components from <c>ConvaiSceneComponents</c>, components
    ///     under a character from <c>IConvaiCharacterDependencies</c>.
    /// </summary>
    /// <remarks>
    ///     The manager's own partials own the property. <c>ConvaiCharacter</c> keeps it for its lifecycle
    ///     notifications to the manager, its connection-selection queries, its setup validation and the static
    ///     <c>ActiveGroupConversation</c>: those are how the manager discovers characters that spawn late.
    ///     Editor code is outside the rule.
    /// </remarks>
    public sealed class ActiveManagerUsageGuardTests
    {
        private static readonly Regex ActiveManager = new(@"\bActiveManager(Changed)?\b", RegexOptions.Compiled);
        private static readonly Regex ManagerPartial = new(@"^SDK/Runtime/Components/ConvaiManager(\.\w+)?\.cs$",
            RegexOptions.Compiled);
        private const string CharacterFile = "SDK/Runtime/Components/ConvaiCharacter.cs";

        [Test]
        [Category("Architecture")]
        public void SdkRuntimeCode_ReadsTheManagerFromItsInjectedBundle()
        {
            string packageRoot = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            string sdkRoot = packageRoot == null ? null : Path.Combine(packageRoot, "SDK");
            if (sdkRoot == null || !Directory.Exists(sdkRoot))
                Assert.Ignore("Package sources are not available in this installation.");

            var violations = new List<string>();
            foreach (string file in Directory.EnumerateFiles(sdkRoot, "*.cs", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                if (relativePath.Contains("/Editor/") || relativePath == CharacterFile ||
                    ManagerPartial.IsMatch(relativePath))
                    continue;

                string[] lines = PackageFiles.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!IsComment(lines[i]) && ActiveManager.IsMatch(lines[i]))
                        violations.Add($"{relativePath}:{i + 1}");
                }
            }

            Assert.IsEmpty(violations,
                "Register a scene component with ConvaiSceneComponents (or implement " +
                "IInjectable<IConvaiCharacterDependencies> under a character) instead of reading " +
                "ConvaiManager.ActiveManager:\n" + string.Join("\n", violations));
        }

        private static bool IsComment(string line)
        {
            string trimmed = line.TrimStart();
            return trimmed.StartsWith("//") || trimmed.StartsWith("*");
        }
    }
}
