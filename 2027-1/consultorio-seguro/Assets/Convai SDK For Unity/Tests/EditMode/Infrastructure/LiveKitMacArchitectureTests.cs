using System;
using System.Collections.Generic;
using System.Reflection;
using LiveKit.Editor;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    /// Installer architecture guard: the selected native archives must cover the user's build,
    /// including an Intel Editor building ARM64/universal. Reflection avoids widening the installer API.
    /// </summary>
    [TestFixture]
    public sealed class LiveKitMacArchitectureTests
    {
        private sealed class CurrentSettings
        { public static string Value; public static string architecture => Value; }
        private sealed class LegacySettings
        { public static string Value; public static string macOSArchitecture => Value; }
        private sealed class BrokenCurrentSettings
        { public static string architecture => throw new InvalidOperationException("Build module is unavailable"); }
        private sealed class MissingPropertySettings { }

        private static bool Resolve(Type current, Type legacy, out string[] architectures)
        {
            MethodInfo method = typeof(LiveKitFFIDownloader).GetMethod("TryGetMacOSBuildArchitectures",
                BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(Type), typeof(Type), typeof(string[]).MakeByRefType() }, null);
            Assert.That(method, Is.Not.Null);
            object[] arguments = { current, legacy, null };
            bool success = (bool)method.Invoke(null, arguments);
            architectures = (string[])arguments[2];
            return success;
        }

        [TestCase("ARM64", new[] { "arm64" })]
        [TestCase("x64", new[] { "x86_64" })]
        [TestCase("x64ARM64", new[] { "arm64", "x86_64" })]
        public void CurrentMacBuildSelection_DownloadsTheRequiredArchivesForAnIntelEditor(string selected, string[] expected)
        {
            CurrentSettings.Value = selected;
            LegacySettings.Value = "x86_64";
            Assert.That(Resolve(typeof(CurrentSettings), typeof(LegacySettings), out string[] architectures), Is.True);
            Assert.That(architectures, Is.EquivalentTo(expected), "The current build-module selection wins over a stale legacy value.");

            const string tag = "livekit-ffi/v0.12.80";
            var hashes = new Dictionary<string, string> { ["ffi-macos-x86_64"] = "intel", ["ffi-macos-arm64"] = "arm" };
            var installed = new FfiLockFile { ffiTag = tag };
            installed.Record("ffi-macos-x86_64", "intel");
            var required = new HashSet<string> { "ffi-macos-x86_64" }; // Running Intel Editor remains covered.
            foreach (string architecture in architectures) required.Add("ffi-macos-" + architecture);
            FfiInstallPlan plan = FfiInstallPlanner.Plan(tag, hashes, installed, required, new[] { "ffi-macos-x86_64" });
            Assert.That(plan.Downloads, selected == "x64" ? Is.Empty : Is.EquivalentTo(new[] { "ffi-macos-arm64" }));
        }

        [TestCase(null)]
        [TestCase(typeof(MissingPropertySettings))]
        [TestCase(typeof(BrokenCurrentSettings))]
        public void MissingOrUnavailableMacModule_UsesLegacyBuildSelection(Type current)
        {
            LegacySettings.Value = "x86_64ARM64";
            Assert.That(Resolve(current, typeof(LegacySettings), out string[] architectures), Is.True);
            Assert.That(architectures, Is.EquivalentTo(new[] { "arm64", "x86_64" }));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("Unknown")]
        public void UnrecognizedCurrentSelection_DoesNotOverrideAValidLegacyArchitecture(string selected)
        {
            CurrentSettings.Value = selected;
            LegacySettings.Value = "ARM64";
            Assert.That(Resolve(typeof(CurrentSettings), typeof(LegacySettings), out string[] architectures), Is.True);
            Assert.That(architectures, Is.EqualTo(new[] { "arm64" }));
        }

        [Test]
        public void NoSupportedArchitectureSetting_ReportsUnavailableWithoutAPlatformModuleDependency()
        {
            Assert.That(Resolve(null, typeof(MissingPropertySettings), out string[] architectures), Is.False);
            Assert.That(architectures, Is.Empty);
        }

        [Test]
        public void ActualInstalledMacModuleSelection_MatchesTheInstallerArchitectureDetection()
        {
            Type settings = Type.GetType("UnityEditor.OSXStandalone.UserBuildSettings, UnityEditor.OSXStandalone.Extensions", false);
            if (settings == null) Assert.Ignore("The macOS standalone build module is not installed in this Editor.");
            string configured = settings.GetProperty("architecture", BindingFlags.Public | BindingFlags.Static)
                ?.GetValue(null, null)?.ToString();
            string[] expected = configured switch
            {
                "ARM64" => new[] { "arm64" },
                "x64" => new[] { "x86_64" },
                "x64ARM64" => new[] { "arm64", "x86_64" },
                _ => throw new AssertionException("Unrecognized installed macOS build architecture: " + configured)
            };
            MethodInfo method = typeof(LiveKitFFIDownloader).GetMethod("TryGetMacOSBuildArchitectures",
                BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string[]).MakeByRefType() }, null);
            object[] arguments = { null };
            Assert.That((bool)method.Invoke(null, arguments), Is.True);
            Assert.That((string[])arguments[0], Is.EquivalentTo(expected));
        }
    }
}
