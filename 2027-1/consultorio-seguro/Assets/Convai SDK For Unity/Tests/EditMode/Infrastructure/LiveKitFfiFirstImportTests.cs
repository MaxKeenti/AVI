using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using LiveKit.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public sealed class LiveKitFfiFirstImportTests
    {
        private const string PluginRoot = "Assets/Convai/Plugins/client-sdk-unity-livekit/Runtime/Plugins/";

        [Test]
        public void DownloadedMacPair_IsDisabledBeforeImport_ThenSelectsRunningEditor()
        {
            if (Application.platform != RuntimePlatform.OSXEditor)
                Assert.Ignore("This regression exercises native macOS plugin import.");

            string[] architectures = { "arm64", "x86_64" };
            foreach (string arch in architectures)
                if (!File.Exists(PluginRoot + "ffi-macos-" + arch + "/liblivekit_ffi.dylib"))
                    Assert.Ignore("Install both macOS FFI architectures before running this import regression.");

            string editorArch = RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x86_64";
            string fileName = "convai_ffi_import_test_" + Guid.NewGuid().ToString("N") + ".dylib";
            var paths = new List<string>();
            string archives = Path.Combine(Path.GetTempPath(), "convai-ffi-import-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(archives);
            try
            {
                // The same library name in both architecture folders reproduces a fresh universal install.
                // Only these unique copies are imported or modified; the installed libraries stay untouched.
                foreach (string arch in architectures)
                {
                    string folder = PluginRoot + "ffi-macos-" + arch + "/";
                    string path = folder + fileName;
                    paths.Add(path);
                    string zip = Path.Combine(archives, arch + ".zip");
                    using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                        archive.CreateEntryFromFile(folder + "liblivekit_ffi.dylib", fileName, System.IO.Compression.CompressionLevel.NoCompression);
                    FfiArchiveInstallResult result = FfiArchiveInstaller.Install(zip, folder, "macos", includeSharedAndroidJar: false);
                    Assert.That(result.Success, Is.True, string.Join("; ", result.FailedEntries));
                    Assert.That(File.Exists(path + ".meta"), Is.True, "Settings must exist before Unity discovers the new binary.");
                }

                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                for (int i = 0; i < paths.Count; i++)
                {
                    var importer = AssetImporter.GetAtPath(paths[i]) as PluginImporter;
                    Assert.That(importer, Is.Not.Null, paths[i]);
                    Assert.That(importer.GetCompatibleWithAnyPlatform(), Is.False, paths[i]);
                    Assert.That(importer.GetCompatibleWithEditor(), Is.False,
                        "Freshly extracted binaries must remain disabled until the downloader applies platform settings.");
                    Assert.That(importer.GetCompatibleWithPlatform(BuildTarget.StandaloneOSX), Is.False, paths[i]);
                    PluginImportSettingsUtil.ApplyNativePluginImportSettings(importer, "macos", architectures[i]);
                    importer.SaveAndReimport();
                    Assert.That(importer.GetCompatibleWithEditor(), Is.EqualTo(architectures[i] == editorArch), paths[i]);
                    Assert.That(importer.GetCompatibleWithPlatform(BuildTarget.StandaloneOSX), Is.True, paths[i]);
                    Assert.That(importer.GetPlatformData(BuildTarget.StandaloneOSX, "CPU"),
                        Is.EqualTo(architectures[i] == "arm64" ? "ARM64" : "x86_64"), paths[i]);
                }

                string currentEditorPath = paths[Array.IndexOf(architectures, editorArch)];
                var currentEditorImporter = (PluginImporter)AssetImporter.GetAtPath(currentEditorPath);
                currentEditorImporter.SetCompatibleWithEditor(false);
                currentEditorImporter.SaveAndReimport();
                Assert.That(((PluginImporter)AssetImporter.GetAtPath(currentEditorPath)).GetCompatibleWithEditor(),
                    Is.False, "A later reimport must preserve explicit importer changes, including build-time overrides.");
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                foreach (string path in paths)
                {
                    if (!AssetDatabase.DeleteAsset(path) && File.Exists(path))
                        File.Delete(path);
                    if (File.Exists(path + ".meta"))
                        File.Delete(path + ".meta");
                }
                Directory.Delete(archives, recursive: true);
            }
        }
    }
}
