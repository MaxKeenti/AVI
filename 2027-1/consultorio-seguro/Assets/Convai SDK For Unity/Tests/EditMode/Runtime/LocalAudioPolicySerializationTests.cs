using System.Collections.Generic;
using System.IO;
using System.Linq;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     <see cref="LocalAudioPolicy.AllowMicrophone" /> defaults to true, and saved data without the field
    ///     has to load that way: a scene that silently became text-only would lose its microphone without a
    ///     word. A text-only choice that was saved has to stay.
    /// </summary>
    [TestFixture]
    public class LocalAudioPolicySerializationTests
    {
        private const string AllowMicrophoneField = "<AllowMicrophone>k__BackingField";
        private const string NoiseSuppressionField = "<EnableNoiseSuppression>k__BackingField";
        private const string AutomaticGainControlField = "<EnableAutomaticGainControl>k__BackingField";

        [TearDown]
        public void TearDown() => TestAssetSandbox.Clear(nameof(LocalAudioPolicySerializationTests));

        [Test]
        public void ASavedTextOnlyChoice_SurvivesSaveAndReload()
        {
            string saved = JsonUtility.ToJson(new LocalAudioPolicy { AllowMicrophone = false });
            Assert.That(saved, Does.Contain($"\"{AllowMicrophoneField}\":false"));

            LocalAudioPolicy restored = JsonUtility.FromJson<LocalAudioPolicy>(saved);
            Assert.That(restored.AllowMicrophone, Is.False);

            LocalAudioPolicy restoredAgain = JsonUtility.FromJson<LocalAudioPolicy>(JsonUtility.ToJson(restored));
            Assert.That(restoredAgain.AllowMicrophone, Is.False, "A second save and load keeps it too.");
        }

        /// <summary>
        ///     Unity's asset loader leaves a field that is missing from the file at its initializer. A Room
        ///     Manager prefab without the policy fields, reimported the way opening the project reads it,
        ///     loads with the microphone allowed and the native processing defaults.
        /// </summary>
        [Test]
        public void ARoomManagerPrefab_WithNoPolicyFields_LoadsWithTheMicrophoneAllowedAndNativeDefaults()
        {
            string path = TestAssetSandbox.Path(nameof(LocalAudioPolicySerializationTests), "RoomManager.prefab");
            var source = new GameObject("Room Manager");
            try
            {
                source.AddComponent<ConvaiRoomManager>();
                PrefabUtility.SaveAsPrefabAsset(source, path);
            }
            finally
            {
                Object.DestroyImmediate(source);
            }

            string[] policyFields = { AllowMicrophoneField, NoiseSuppressionField, AutomaticGainControlField };
            string[] saved = File.ReadAllLines(path);
            foreach (string field in policyFields)
                Assert.That(saved, Has.Some.Contains(field), "The prefab is saved as text with the field in it.");

            List<string> stripped = saved.Where(line => !policyFields.Any(line.Contains)).ToList();
            File.WriteAllLines(path, stripped);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<GameObject>(path)?.GetComponent<ConvaiRoomManager>();

            Assert.That(reloaded, Is.Not.Null);
            LocalAudioPolicy policy = reloaded.EffectiveTurnTakingOptions.LocalAudioPolicy;
            Assert.That(policy.AllowMicrophone, Is.True);
            Assert.That(policy.EnableNoiseSuppression, Is.True);
            Assert.That(policy.EnableAutomaticGainControl, Is.False);
            Assert.That(reloaded.IsMicrophoneAllowed, Is.True);
        }
    }
}
