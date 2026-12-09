using System.Collections.Generic;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Data;
using Convai.Modules.BodyLanguage.Editor;
using Convai.Modules.ConversationFlow.Profiles;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Editor;
using Convai.Editor.Ownership;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Embodiment
{
    /// <summary>
    ///     The regression red-line for shipped-asset ownership: a character must never be handed a
    ///     package asset it cannot edit.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         These invariants are what made the fix possible at all: every module already runs on
    ///         code-defined defaults, so the package-resident tuning assets the setup services used
    ///         to hand out were never load-bearing. If one of these ever goes red, the design's
    ///         premise is gone and the design has to be revisited, not the test.
    ///     </para>
    ///     <para>
    ///         What setup does now is pinned in each module's own suite:
    ///         <c>BodyAnimationEmbodimentContractTests</c>, <c>GazeReleaseSurfaceTests</c> and
    ///         <c>BodyLanguageEmbodimentContractTests</c>.
    ///     </para>
    /// </remarks>
    public class ShippedDefaultsOwnershipBaselineTests
    {
        private readonly List<Object> _created = new();
        private QuietConsole _quiet;

        [TearDown]
        public void TearDown()
        {
            _quiet?.Dispose();
            _quiet = null;
            for (int i = 0; i < _created.Count; i++)
                if (_created[i] != null)
                    Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        /// <summary>
        ///     A bare GameObject carrying <typeparamref name="T" />, tracked for cleanup.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         These tests deliberately add a controller to a GameObject that is <em>not</em> a
        ///         Convai character, because that is the shortest way to ask a setup service what it
        ///         assigns. Each controller answers with a one-shot error and goes inert — the
        ///         documented, correct degradation. Failing the test on it would be failing it for
        ///         behaving properly, so the errors are ignored from here: the helper that provokes
        ///         them is the one that declares them.
        ///     </para>
        ///     <para>
        ///         Set here rather than in a <c>[SetUp]</c>, which is where it used to live and where
        ///         it silently did nothing. The test framework runs every setup and teardown method
        ///         inside a <c>LogScope</c> of its own, and that scope is disposed the moment the
        ///         method returns — while a fresh scope starts with the flag back at false. So a
        ///         <c>[SetUp]</c> can only ever set it on a scope the test body never sees. The
        ///         matching reset in <c>[TearDown]</c> is gone for the same reason: each test body
        ///         gets its own scope, so nothing leaks into the next test to reset.
        ///     </para>
        /// </remarks>
        private T NewCharacter<T>(string name) where T : Component
        {
            // Kept out of the console until TearDown, so errors logged later in the test stay quiet too.
            _quiet ??= QuietConsole.HideAll();

            var go = new GameObject(name);
            _created.Add(go);
            return go.AddComponent<T>();
        }

        private static bool IsPackageResident(Object asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            return !string.IsNullOrEmpty(path) &&
                   Convai.Editor.ConvaiSdkLocation.Contains(path);
        }

        // ------------------------------------------------------------------ invariants

        [Test]
        public void Invariant_EveryTunableModuleHasACodeDefinedDefault()
        {
            // The whole plan rests on this: a character with no asset assigned is a working
            // character. If any of these returned null, "assign nothing at setup" would be a
            // regression rather than a fix.
            Assert.That(ConvaiBodyAnimationConfig.CreateDefault(), Is.Not.Null, "Body Animation config");
            Assert.That(ConvaiBodyAnimationProfile.CreateDefault(), Is.Not.Null, "Body Animation profile");
            Assert.That(ConvaiGazeProfile.CreateDefault(), Is.Not.Null, "Gaze profile");
            Assert.That(ConvaiBodyLanguageProfile.CreateDefault(), Is.Not.Null, "Body Language profile");
            Assert.That(ConvaiEmotionProfile.CreateDefault(), Is.Not.Null, "Emotion profile");
            Assert.That(ConvaiConversationFlowProfile.CreateDefault(), Is.Not.Null, "Conversation Flow profile");
        }

        [Test]
        public void Invariant_AFreshControllerResolvesNoAssetAtAll()
        {
            // Nothing is assigned by merely adding the component — every assignment in this
            // codebase is a deliberate setup step, which is what makes those steps fixable.
            Assert.That(
                BodyAnimationSetupService.ResolveAssignedConfig(NewCharacter<ConvaiBodyAnimationController>("BA")),
                Is.Null);
            Assert.That(
                GazeSetupService.ResolveAssignedProfile(NewCharacter<ConvaiGazeController>("Gaze")),
                Is.Null);
            Assert.That(
                BodyLanguageSetupService.ResolveAssignedProfile(NewCharacter<ConvaiBodyLanguageController>("BL")),
                Is.Null);
        }

        [Test]
        public void Invariant_APackageAssetIsNeverAnEditableProjectAsset()
        {
            ConvaiBodyAnimationProfile shipped = BodyAnimationSetupService.TryLoadDefaultProfile();
            if (shipped == null || !IsPackageResident(shipped))
                Assert.Ignore("No package-resident default profile in this project; nothing to assert.");

            Assert.That(ConvaiAssetOwnership.IsProjectAsset(shipped), Is.False);
        }

        /// <summary>
        ///     Sharing and SDK-ownership stay separate verdicts. Collapsing them is what made the
        ///     original notice tell a user their own shared asset was untouchable, and it is the one
        ///     distinction the whole vocabulary rests on.
        /// </summary>
        [Test]
        public void Invariant_SharingAndSdkOwnershipAreDifferentVerdicts()
        {
            ConvaiBodyAnimationProfile shipped = BodyAnimationSetupService.TryLoadDefaultProfile();
            if (shipped == null || shipped.Config == null || !IsPackageResident(shipped.Config))
                Assert.Ignore("No package-resident shipped config in this project.");

            ConvaiAssetOwnership sdkOwned = BodyAnimationPersonality.OwnershipOf(shipped.Config);

            Assert.That(sdkOwned.Kind, Is.EqualTo(ConvaiAssetOwnershipKind.SdkOwned));
            Assert.That(sdkOwned.RequiresProjectCopy, Is.True, "an SDK asset always needs a copy");
            Assert.That(sdkOwned.IsWritable, Is.False, "an SDK asset is never writable");
            Assert.That(
                sdkOwned.EditingAffectsOthers, Is.True,
                "an unattended caller must still take consent before touching an SDK asset");
        }
    }
}
