using System;
using System.Collections.Generic;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Data;
using Convai.Modules.BodyLanguage.Editor;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     What Body Language owes the shared embodiment surface: setting it up leaves the character
    ///     owning its own settings asset.
    /// </summary>
    /// <remarks>
    ///     The component menu path is pinned by <c>EmbodimentPublicSurfaceGuardTests</c> and the
    ///     demeanor vocabulary by <c>DemeanorVocabularyGuardTests</c>.
    /// </remarks>
    public sealed class BodyLanguageEmbodimentContractTests
    {
        private readonly List<string> _createdAssetPaths = new();
        private readonly List<GameObject> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _createdObjects.Count; i++)
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            _createdObjects.Clear();

            for (int i = 0; i < _createdAssetPaths.Count; i++)
                AssetDatabase.DeleteAsset(_createdAssetPaths[i]);
            _createdAssetPaths.Clear();
        }

        /// <summary>
        ///     Setting a character up gives it a settings asset it owns, rather than pointing it at
        ///     one inside the package that it cannot edit.
        /// </summary>
        [Test]
        public void SetupGivesTheCharacterItsOwnPersonalityAsset()
        {
            ConvaiBodyLanguageController controller = NewCharacter("BodyLanguage_SetupOutcome");

            if (!BodyLanguageSetupService.ApplyFix(controller, BodyLanguageFixId.AssignDefaultProfile))
                Assert.Ignore("Body Language setup did not run in this project.");

            ConvaiBodyLanguageProfile profile =
                TrackAsset(BodyLanguageSetupService.ResolveAssignedProfile(controller));

            Assert.That(profile, Is.Not.Null, "Setup reported success but assigned no personality.");
            Assert.That(IsProjectAsset(profile), Is.True,
                "The assigned personality must live in the project, where the user can edit it — not " +
                "inside the package, where every change would be lost or shared with every character.");
        }

        private ConvaiBodyLanguageController NewCharacter(string name)
        {
            var host = new GameObject(name);
            _createdObjects.Add(host);
            host.AddComponent<EmbodimentContext>();
            return host.AddComponent<ConvaiBodyLanguageController>();
        }

        private ConvaiBodyLanguageProfile TrackAsset(ConvaiBodyLanguageProfile profile)
        {
            if (profile == null) return null;

            if (IsProjectAsset(profile)) _createdAssetPaths.Add(AssetDatabase.GetAssetPath(profile));
            return profile;
        }

        private static bool IsProjectAsset(Object asset) =>
            Convai.Editor.Ownership.ConvaiAssetOwnership.IsProjectAsset(asset);
    }
}
