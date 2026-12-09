using Convai.Domain.Logging;
using Convai.Editor.Settings.Services;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Settings
{
    public class LogOverrideEditingTests
    {
        private ConvaiSettings _settings;
        private SerializedObject _serialized;

        [SetUp]
        public void SetUp()
        {
            _settings = ScriptableObject.CreateInstance<ConvaiSettings>();
            _serialized = new SerializedObject(_settings);
        }

        [TearDown]
        public void TearDown()
        {
            _serialized.Dispose();
            Object.DestroyImmediate(_settings);
        }

        [Test]
        public void SetOverride_AddsUpdatesAndRemoves()
        {
            Assert.IsFalse(LogOverrideEditing.GetOverridesSnapshot(_serialized).ContainsKey(LogCategory.Audio));

            LogOverrideEditing.SetOverride(_serialized, LogCategory.Audio, LogLevel.Debug);
            Assert.AreEqual(LogLevel.Debug, LogOverrideEditing.GetOverridesSnapshot(_serialized)[LogCategory.Audio]);
            Assert.AreEqual(1, LogOverrideEditing.GetOverrideCount(_serialized));

            LogOverrideEditing.SetOverride(_serialized, LogCategory.Audio, LogLevel.Error);
            Assert.AreEqual(LogLevel.Error, LogOverrideEditing.GetOverridesSnapshot(_serialized)[LogCategory.Audio]);
            Assert.AreEqual(1, LogOverrideEditing.GetOverrideCount(_serialized));

            LogOverrideEditing.SetOverride(_serialized, LogCategory.Audio, null);
            Assert.IsFalse(LogOverrideEditing.GetOverridesSnapshot(_serialized).ContainsKey(LogCategory.Audio));
            Assert.AreEqual(0, LogOverrideEditing.GetOverrideCount(_serialized));
        }

        [Test]
        public void SetOverride_AppliedProperties_ReachTheAsset()
        {
            LogOverrideEditing.SetOverride(_serialized, LogCategory.Transport, LogLevel.Trace);
            _serialized.ApplyModifiedProperties();

            Assert.AreEqual(LogLevel.Trace, _settings.GetLogLevel(LogCategory.Transport));
            Assert.AreEqual(_settings.GlobalLogLevel, _settings.GetLogLevel(LogCategory.Audio));
        }

        [Test]
        public void GetOverridesSnapshot_ReturnsAllConfiguredOverrides()
        {
            LogOverrideEditing.SetOverride(_serialized, LogCategory.Audio, LogLevel.Debug);
            LogOverrideEditing.SetOverride(_serialized, LogCategory.REST, LogLevel.Off);

            var snapshot = LogOverrideEditing.GetOverridesSnapshot(_serialized);

            Assert.AreEqual(2, snapshot.Count);
            Assert.AreEqual(LogLevel.Debug, snapshot[LogCategory.Audio]);
            Assert.AreEqual(LogLevel.Off, snapshot[LogCategory.REST]);
        }

        [Test]
        public void ApplyPreset_SetsGlobals_AndClearsOverrides()
        {
            LogOverrideEditing.SetOverride(_serialized, LogCategory.Audio, LogLevel.Debug);

            LogOverrideEditing.ApplyPreset(_serialized, LogLevel.Error, LogStackTraceLevels.Warning, false);
            _serialized.ApplyModifiedProperties();

            Assert.AreEqual(LogLevel.Error, _settings.GlobalLogLevel);
            Assert.AreEqual(LogStackTraceLevels.Warning, _settings.StackTraceLevels);
            Assert.IsFalse(_settings.ColoredOutput);
            Assert.AreEqual(0, _settings.CategoryOverrides.Count);
        }

        [Test]
        public void ResetToDefaults_RestoresSdkDefaults()
        {
            LogOverrideEditing.ApplyPreset(_serialized, LogLevel.Trace, LogStackTraceLevels.None, false);
            LogOverrideEditing.SetOverride(_serialized, LogCategory.UI, LogLevel.Off);

            LogOverrideEditing.ResetToDefaults(_serialized);
            _serialized.ApplyModifiedProperties();

            Assert.AreEqual(LogLevel.Info, _settings.GlobalLogLevel);
            Assert.AreEqual(LogStackTraceLevels.Error, _settings.StackTraceLevels);
            Assert.IsTrue(_settings.ColoredOutput);
            Assert.AreEqual(0, _settings.CategoryOverrides.Count);
        }
    }
}
