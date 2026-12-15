using System;
using System.Diagnostics;
using System.IO;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Convai.Editor.Build
{
    /// <summary>Packages LiveKit's downloaded native libraries for the selected Mac player architecture.</summary>
    public sealed class ConvaiMacNativePluginBuildProcessor : IPreprocessBuildWithReport
    {
        // Mirrors LiveKitFFIDownloader's private PluginsPath; LiveKitFfiPluginPathGuardTests catches drift.
        internal const string PluginRoot = ConvaiProjectAssetFolder.ConvaiRoot + "/Plugins/client-sdk-unity-livekit/Runtime/Plugins";
        private const string ArmLibrary = PluginRoot + "/ffi-macos-arm64/liblivekit_ffi.dylib";
        private const string IntelLibrary = PluginRoot + "/ffi-macos-x86_64/liblivekit_ffi.dylib";
        internal const string UniversalLibrary = PluginRoot + "/ConvaiGenerated/macOS/liblivekit_ffi.dylib";

        public int callbackOrder => -20000;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.StandaloneOSX)
                PrepareNativeLibrary();
        }

        internal static void PrepareNativeLibrary()
        {
            string architecture = EditorUserBuildSettings.GetPlatformSettings("Standalone", "OSXUniversal", "Architecture");
            bool universal = string.Equals(architecture, "x64ARM64", StringComparison.OrdinalIgnoreCase);
            bool arm = string.Equals(architecture, "ARM64", StringComparison.OrdinalIgnoreCase);
            bool intel = string.Equals(architecture, "x64", StringComparison.OrdinalIgnoreCase);
            if (!universal && !arm && !intel)
                throw new BuildFailedException($"Convai cannot prepare LiveKit for unknown Mac architecture '{architecture}'.");

            if (universal || arm) RequireLibrary(ArmLibrary);
            if (universal || intel) RequireLibrary(IntelLibrary);

            if (universal)
            {
                if (!File.Exists("/usr/bin/lipo"))
                    throw new BuildFailedException("Convai universal Mac builds require macOS with the lipo tool installed.");

                string stagingDirectory = Path.GetFullPath("Library/Convai/MacNativePlugin");
                Directory.CreateDirectory(stagingDirectory);
                string stagedLibrary = Path.Combine(stagingDirectory, "liblivekit_ffi.dylib");
                RunLipo($"-create {Quote(Path.GetFullPath(ArmLibrary))} {Quote(Path.GetFullPath(IntelLibrary))} -output {Quote(stagedLibrary)}");
                // Some Apple toolchains accept only one architecture per verification call.
                RunLipo($"{Quote(stagedLibrary)} -verify_arch arm64");
                RunLipo($"{Quote(stagedLibrary)} -verify_arch x86_64");

                Directory.CreateDirectory(Path.GetDirectoryName(UniversalLibrary));
                File.Copy(stagedLibrary, UniversalLibrary, true);
                WriteUniversalImportSettings();
                AssetDatabase.ImportAsset(UniversalLibrary, ImportAssetOptions.ForceSynchronousImport);
            }

            // Keep the host-specific Editor library, but include only one library in the player.
            SetMacCompatibility(ArmLibrary, arm);
            SetMacCompatibility(IntelLibrary, intel);
            SetMacCompatibility(UniversalLibrary, universal);
        }

        private static void RequireLibrary(string path)
        {
            if (!File.Exists(path))
                throw new BuildFailedException($"LiveKit native library is missing: {path}. " +
                    "Run " + ConvaiEditorMenu.InText(ConvaiEditorMenu.DownloadNativeLibrariesAllPlatforms) + " " +
                    "to fetch both Intel and Apple silicon Mac libraries, wait for the download to finish, then rebuild.");
        }

        private static void SetMacCompatibility(string path, bool enabled)
        {
            var importer = AssetImporter.GetAtPath(path) as PluginImporter;
            if (importer == null)
            {
                if (enabled)
                    throw new BuildFailedException($"Unity did not import the required LiveKit library: {path}");
                return;
            }

            if (importer.GetCompatibleWithPlatform(BuildTarget.StandaloneOSX) == enabled)
                return;
            importer.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, enabled);
            importer.SaveAndReimport();
        }

        private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static void WriteUniversalImportSettings()
        {
            string guid = AssetDatabase.AssetPathToGUID(UniversalLibrary);
            if (string.IsNullOrEmpty(guid)) guid = Guid.NewGuid().ToString("N");
            // This is a generated build artifact. Supply its metadata before the first import so
            // Unity never tries to load it alongside the host-specific Editor library.
            File.WriteAllText(UniversalLibrary + ".meta",
                "fileFormatVersion: 2\nguid: " + guid + "\nPluginImporter:\n" +
                "  externalObjects: {}\n  serializedVersion: 3\n  iconMap: {}\n  executionOrder: {}\n" +
                "  defineConstraints: []\n  isPreloaded: 0\n  isOverridable: 0\n" +
                "  isExplicitlyReferenced: 0\n  validateReferences: 1\n  platformData:\n" +
                "    Any:\n      enabled: 0\n      settings: {}\n" +
                "    Editor:\n      enabled: 0\n      settings:\n        DefaultValueInitialized: true\n" +
                "    OSXUniversal:\n      enabled: 1\n      settings:\n        CPU: AnyCPU\n" +
                "  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
        }

        private static void RunLipo(string arguments)
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/bin/lipo", arguments)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (process == null)
                throw new BuildFailedException("Could not start lipo to prepare the LiveKit Mac library.");
            if (!process.WaitForExit(30000))
            {
                process.Kill();
                throw new BuildFailedException("Timed out preparing the LiveKit Mac library.");
            }
            if (process.ExitCode != 0)
                throw new BuildFailedException("Could not prepare the LiveKit Mac library: " + process.StandardError.ReadToEnd());
        }
    }
}
