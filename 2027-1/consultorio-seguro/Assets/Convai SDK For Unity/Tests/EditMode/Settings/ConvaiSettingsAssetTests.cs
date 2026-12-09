using System.IO;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Settings
{
    public class ConvaiSettingsAssetTests
    {
        private const string Folder = "Assets/ConvaiSettingsAssetTests";
        private const string AssetPath = Folder + "/ConvaiSettings.asset";

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(Folder);
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            if (File.Exists(Folder + ".meta")) File.Delete(Folder + ".meta");
            // Point the settings singleton back at the project's own asset.
            ConvaiSettings.EnsureSettingsAssetExists();
        }

        [Test]
        public void EnsureSettingsAssetExists_WhenTheFileIsNotImportedYet_LeavesItUnchanged()
        {
            // A fresh clone or a deleted Library: the settings file is on disk before the asset database
            // has imported it, which is when the editor first asks for the settings.
            Directory.CreateDirectory(Folder);
            const string contents = "%YAML 1.1\n# A project's settings, holding its API key, not imported yet.\n";
            File.WriteAllText(AssetPath, contents);
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<ConvaiSettings>(AssetPath), "Precondition: not imported.");

            ConvaiSettings.EnsureSettingsAssetExists(AssetPath);

            Assert.That(File.ReadAllText(AssetPath), Is.EqualTo(contents),
                "An existing settings file must never be replaced by a new, empty one.");
        }

        [Test]
        public void EnsureSettingsAssetExists_WhenThereIsNoFile_CreatesTheAsset()
        {
            ConvaiSettings.EnsureSettingsAssetExists(AssetPath);

            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<ConvaiSettings>(AssetPath));
        }
    }
}
