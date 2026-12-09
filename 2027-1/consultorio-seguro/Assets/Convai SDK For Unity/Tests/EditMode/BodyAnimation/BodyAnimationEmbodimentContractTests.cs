using System.Collections.Generic;
using Convai.Editor.Ownership;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.BodyAnimation
{
    /// <summary>
    ///     The promise Body Animation makes to the embodiment layer around it: setting it up leaves
    ///     the character owning its own profile rather than editing an asset inside the package.
    /// </summary>
    /// <remarks>
    ///     Assembly independence is enforced for every module by
    ///     <c>ArchitectureGuardTests.AssemblyDefinitions_ReferenceInward</c>, and the shared demeanor
    ///     vocabulary by <c>DemeanorVocabularyGuardTests</c>.
    /// </remarks>
    [TestFixture]
    [Category("Architecture")]
    public sealed class BodyAnimationEmbodimentContractTests
    {
        private readonly List<Object> _created = new();
        private readonly List<string> _createdAssetPaths = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _created)
                if (o != null)
                    Object.DestroyImmediate(o);
            _created.Clear();

            foreach (string path in _createdAssetPaths)
                if (!string.IsNullOrEmpty(path))
                    AssetDatabase.DeleteAsset(path);
            _createdAssetPaths.Clear();
        }

        // ------------------------------------------------------------------ asset ownership

        /// <summary>
        ///     Setting the module up must leave the character pointing at a profile in the user's own
        ///     project. A shipped asset inside the package cannot be edited, so a setup that assigned
        ///     one would hand the user a character they cannot tune.
        /// </summary>
        [Test]
        public void Outcome_BodyAnimationSetupGivesTheCharacterItsOwnProfile()
        {
            ConvaiBodyAnimationController controller = NewCharacter();
            Assert.That(
                BodyAnimationSetupService.ApplyFix(controller, BodyAnimationFixId.AssignDefaultContent),
                Is.True,
                "setup could not assign the shipped animation content");

            ConvaiBodyAnimationSet set = BodyAnimationSetupService.ResolveAssignedSet(controller);
            Assert.That(set, Is.Not.Null, "setup assigned no animation content");

            var serialized = new SerializedObject(controller);
            var profile = serialized.FindProperty("profile").objectReferenceValue as ConvaiBodyAnimationProfile;
            Assert.That(profile, Is.Not.Null, "setup assigned no profile");
            TrackAsset(profile);

            Assert.That(
                ConvaiAssetOwnership.IsProjectAsset(profile), Is.True,
                "the character's profile must live in the project, not in the package");

            // The animation set is content — clips are consumed, not tuned — so it rightly stays in
            // the package and is referenced. Only the tuning half has to move.
            Assert.That(
                BodyAnimationSetupService.ResolveAssignedConfig(controller), Is.Null,
                "no config asset should exist until the user actually tunes something");
        }

        // ------------------------------------------------------------------ helpers

        private ConvaiBodyAnimationController NewCharacter()
        {
            var go = new GameObject("BodyAnimationContractTests");
            _created.Add(go);
            go.AddComponent<EmbodimentContext>();
            go.AddComponent<Animator>();
            return go.AddComponent<ConvaiBodyAnimationController>();
        }

        private T TrackAsset<T>(T asset) where T : Object
        {
            if (asset == null) return null;
            if (ConvaiAssetOwnership.IsProjectAsset(asset))
                _createdAssetPaths.Add(AssetDatabase.GetAssetPath(asset));
            return asset;
        }
    }
}
