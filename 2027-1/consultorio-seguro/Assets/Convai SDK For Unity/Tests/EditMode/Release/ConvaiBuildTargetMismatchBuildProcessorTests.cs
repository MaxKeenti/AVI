using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Convai.Editor.Build;
using Convai.Tests.EditMode.Architecture;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Release
{
    public sealed class ConvaiBuildTargetMismatchBuildProcessorTests
    {
        private static readonly Regex _startupMethod =
            new(@"^\s*\[RuntimeInitializeOnLoadMethod\b", RegexOptions.Compiled | RegexOptions.Multiline);

        [TestCase(BuildTarget.StandaloneWindows64, BuildTarget.WebGL, "StandaloneWindows64", "WebGL")]
        [TestCase(BuildTarget.Android, BuildTarget.WebGL, "Android", "WebGL")]
        [TestCase(BuildTarget.iOS, BuildTarget.WebGL, "iOS", "WebGL")]
        [TestCase(BuildTarget.WebGL, BuildTarget.StandaloneWindows64, "WebGL", "StandaloneWindows64")]
        [TestCase(BuildTarget.WebGL, BuildTarget.Android, "WebGL", "Android")]
        [TestCase(BuildTarget.WebGL, BuildTarget.iOS, "WebGL", "iOS")]
        public void BuildAcrossTheWebGLBoundary_IsAMismatch(
            BuildTarget activeTarget, BuildTarget playerTarget, string activeName, string playerName)
        {
            bool mismatch = ConvaiBuildTargetMismatchBuildProcessor.TryDescribeMismatch(
                activeTarget, playerTarget, out string message);

            Assert.That(mismatch, Is.True);
            Assert.That(message, Does.StartWith(
                $"Convai stopped this {playerName} build because the Editor's active build target is {activeName}. "));
        }

        [TestCase(BuildTarget.WebGL, BuildTarget.WebGL)]
        [TestCase(BuildTarget.StandaloneWindows64, BuildTarget.StandaloneWindows64)]
        [TestCase(BuildTarget.StandaloneWindows64, BuildTarget.Android)]
        [TestCase(BuildTarget.StandaloneOSX, BuildTarget.iOS)]
        [TestCase(BuildTarget.Android, BuildTarget.StandaloneWindows64)]
        public void BuildOnOneSideOfTheWebGLBoundary_IsNotAMismatch(BuildTarget activeTarget, BuildTarget playerTarget)
        {
            bool mismatch = ConvaiBuildTargetMismatchBuildProcessor.TryDescribeMismatch(
                activeTarget, playerTarget, out string message);

            Assert.That(mismatch, Is.False);
            Assert.That(message, Is.Null);
        }

        // The names are written out because several enum values also have an obsolete name that no longer
        // compiles (BuildTargetGroup.iPhone, BuildTargetGroup.Metro), and that is the one ToString gives.
        [TestCase(BuildTarget.StandaloneWindows64, BuildTarget.WebGL, "WebGL", "BuildTargetGroup.WebGL, BuildTarget.WebGL")]
        [TestCase(BuildTarget.WebGL, BuildTarget.StandaloneWindows64, "StandaloneWindows64",
            "BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64")]
        [TestCase(BuildTarget.WebGL, BuildTarget.StandaloneOSX, "StandaloneOSX",
            "BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX")]
        [TestCase(BuildTarget.WebGL, BuildTarget.Android, "Android", "BuildTargetGroup.Android, BuildTarget.Android")]
        [TestCase(BuildTarget.WebGL, BuildTarget.iOS, "iOS", "BuildTargetGroup.iOS, BuildTarget.iOS")]
        [TestCase(BuildTarget.WebGL, BuildTarget.WSAPlayer, "WSAPlayer", "BuildTargetGroup.WSA, BuildTarget.WSAPlayer")]
        public void MismatchMessage_GivesBothWaysToBuildForThePlayerTarget(
            BuildTarget activeTarget, BuildTarget playerTarget, string commandLineName, string switchArguments)
        {
            ConvaiBuildTargetMismatchBuildProcessor.TryDescribeMismatch(activeTarget, playerTarget, out string message);

            Assert.That(message, Does.Contain($"Start the Editor with -buildTarget {commandLineName}, or call "));
            Assert.That(message, Does.Contain(
                $"EditorUserBuildSettings.SwitchActiveBuildTarget({switchArguments}) before BuildPipeline.BuildPlayer."));
        }

        /// <summary>
        ///     The processor stops builds across the WebGL boundary only, which is enough while every
        ///     platform-limited player assembly with a start-up method is limited to one side of exactly that
        ///     boundary. An assembly limited any other way (Android only, for one) loses its start-up method in
        ///     builds the processor lets through, so it has to widen the processor's rule first.
        /// </summary>
        [Test]
        public void EveryPlatformLimitedAssemblyWithAStartupMethod_IsLimitedByTheWebGLBoundary()
        {
            string packageRoot = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            Dictionary<string, AssemblyDefinition> definitions = Directory
                .EnumerateFiles(packageRoot, "*.asmdef", SearchOption.AllDirectories)
                .ToDictionary(
                    path => Path.GetDirectoryName(path),
                    path => JsonUtility.FromJson<AssemblyDefinition>(PackageFiles.ReadAllText(path)),
                    StringComparer.OrdinalIgnoreCase);

            var withStartupMethod = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(packageRoot, "*.cs", SearchOption.AllDirectories))
            {
                AssemblyDefinition owner = OwnerOf(file, packageRoot, definitions);
                if (owner != null && owner.IsPlatformLimitedPlayerAssembly &&
                    _startupMethod.IsMatch(PackageFiles.ReadAllText(file)))
                {
                    withStartupMethod.Add(owner.name);
                }
            }

            Assert.That(withStartupMethod, Is.SupersetOf(new[] { "LiveKit", "LiveKitBridge" }),
                "The scan no longer finds the two transports' start-up methods, so it proves nothing.");

            string[] uncovered = definitions.Values
                .Where(definition => withStartupMethod.Contains(definition.name) && !definition.IsLimitedByWebGLBoundary)
                .Select(definition =>
                    $"{definition.name} (include: {string.Join(", ", definition.includePlatforms)}; " +
                    $"exclude: {string.Join(", ", definition.excludePlatforms)})")
                .ToArray();

            Assert.That(uncovered, Is.Empty,
                "These assemblies have a RuntimeInitializeOnLoadMethod and a platform limit that " +
                "ConvaiBuildTargetMismatchBuildProcessor does not stop builds for. Widen its rule to cover them.");
        }

        private static AssemblyDefinition OwnerOf(
            string file, string packageRoot, Dictionary<string, AssemblyDefinition> definitions)
        {
            for (string directory = Path.GetDirectoryName(file);
                 directory != null && directory.Length >= packageRoot.Length;
                 directory = Path.GetDirectoryName(directory))
            {
                if (definitions.TryGetValue(directory, out AssemblyDefinition definition))
                    return definition;
            }

            return null;
        }

        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string name;
            public string[] includePlatforms = Array.Empty<string>();
            public string[] excludePlatforms = Array.Empty<string>();
            public string[] defineConstraints = Array.Empty<string>();

            public bool IsPlatformLimitedPlayerAssembly =>
                (includePlatforms.Length > 0 || excludePlatforms.Length > 0) &&
                !(includePlatforms.Length == 1 && includePlatforms[0] == "Editor") &&
                !defineConstraints.Contains("UNITY_INCLUDE_TESTS");

            public bool IsLimitedByWebGLBoundary =>
                (excludePlatforms.Length == 0 && includePlatforms.OrderBy(platform => platform, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "Editor", "WebGL" })) ||
                (includePlatforms.Length == 0 && excludePlatforms.SequenceEqual(new[] { "WebGL" }));
        }
    }
}
