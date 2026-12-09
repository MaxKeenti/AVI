using Convai.Editor.Build;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Settings
{
    [TestFixture]
    public sealed class ConvaiApiKeyStripBuildProcessorTests
    {
        private string _assetPath;
        private ConvaiSettings _settings;

        [SetUp]
        public void SetUp()
        {
            Assert.That(
                ConvaiApiKeyStripBuildProcessor.RestorePendingBackup("before the build-strip test"),
                Is.True,
                "A stale credential backup must be recoverable before this test can run safely.");

            _assetPath = AssetDatabase.GenerateUniqueAssetPath(TestAssetSandbox.Path(
                nameof(ConvaiApiKeyStripBuildProcessorTests), "Settings.asset"));
            _settings = ScriptableObject.CreateInstance<ConvaiSettings>();
            AssetDatabase.CreateAsset(_settings, _assetPath);
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiApiKeyStripBuildProcessor.RestorePendingBackup("after the build-strip test");
            if (!string.IsNullOrEmpty(_assetPath))
            {
                AssetDatabase.DeleteAsset(_assetPath);
                TestAssetSandbox.Clear(nameof(ConvaiApiKeyStripBuildProcessorTests));
            }
        }

        [Test]
        public void AuthTokenMode_PostprocessRestore_RoundTripsTheStoredKey()
        {
            SetCredentials(ConvaiAuthMode.AuthToken, "obfuscated-key");
            var processor = new ConvaiApiKeyStripBuildProcessor();

            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(_settings);

            AssertCredentials(string.Empty);
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.True);

            processor.OnPostprocessBuild(null);

            AssertCredentials("obfuscated-key");
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.False);
        }

        [Test]
        public void AuthTokenMode_InterruptedBuildRecovery_RestoresPendingBackup()
        {
            SetCredentials(ConvaiAuthMode.AuthToken, "obfuscated-key");
            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(_settings);
            AssertCredentials(string.Empty);

            ConvaiApiKeyStripBuildProcessor.RestoreAfterBuildIfNeeded();

            AssertCredentials("obfuscated-key");
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.False);
        }

        [Test]
        public void AuthTokenMode_EditorCrashRecovery_RestoresPersistentBackup()
        {
            SetCredentials(ConvaiAuthMode.AuthToken, "obfuscated-key");
            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(_settings);
            AssertCredentials(string.Empty);

            ConvaiApiKeyStripBuildProcessor.ClearSessionStateBackupForTests();
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.True,
                "The Library-backed safety copy must survive loss of Editor SessionState.");

            Assert.That(
                ConvaiApiKeyStripBuildProcessor.RestorePendingBackup("after a simulated Editor crash"),
                Is.True);

            AssertCredentials("obfuscated-key");
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.False);
        }

        [Test]
        public void ApiKeyMode_DoesNotModifyStoredCredentials()
        {
            SetCredentials(ConvaiAuthMode.ApiKey, "obfuscated-key");

            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(_settings);

            AssertCredentials("obfuscated-key");
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.False);
        }

        [Test]
        public void AuthTokenMode_BuildStoppedForItsBuildTarget_KeepsTheStoredKey()
        {
            SetCredentials(ConvaiAuthMode.AuthToken, "obfuscated-key");

            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(
                _settings, BuildTarget.StandaloneWindows64, BuildTarget.WebGL);

            AssertCredentials("obfuscated-key");
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.False);
        }

        [Test]
        public void AuthTokenMode_BuildForTheActiveBuildTarget_StripsTheStoredKey()
        {
            SetCredentials(ConvaiAuthMode.AuthToken, "obfuscated-key");

            ConvaiApiKeyStripBuildProcessor.StripCredentialsForBuild(_settings, BuildTarget.WebGL, BuildTarget.WebGL);

            AssertCredentials(string.Empty);
            Assert.That(ConvaiApiKeyStripBuildProcessor.HasPendingBackup, Is.True);
        }

        private void SetCredentials(ConvaiAuthMode authMode, string obfuscatedKey)
        {
            var serializedSettings = new SerializedObject(_settings);
            serializedSettings.FindProperty("_authMode").enumValueIndex = (int)authMode;
            serializedSettings.FindProperty("_apiKeyObfuscated").stringValue = obfuscatedKey;
            serializedSettings.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_settings);
        }

        private void AssertCredentials(string expectedObfuscatedKey)
        {
            var serializedSettings = new SerializedObject(_settings);
            serializedSettings.Update();
            Assert.That(
                serializedSettings.FindProperty("_apiKeyObfuscated").stringValue,
                Is.EqualTo(expectedObfuscatedKey));
        }
    }
}
