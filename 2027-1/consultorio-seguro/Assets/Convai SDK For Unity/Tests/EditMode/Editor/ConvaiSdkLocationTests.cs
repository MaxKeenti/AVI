using Convai.Editor;
using Convai.Editor.Ownership;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     The SDK root comes from where the editor asmdef sits, so it has to come out right for the
    ///     Asset Store folder, a moved copy of it, and the UPM package, without moving any files.
    /// </summary>
    public class ConvaiSdkLocationTests
    {
        [TestCase(
            "Assets/Convai SDK For Unity/SDK/Editor/Convai.Editor.asmdef",
            "Assets/Convai SDK For Unity/")]
        [TestCase(
            "Packages/com.convai.convai-sdk-for-unity/SDK/Editor/Convai.Editor.asmdef",
            "Packages/com.convai.convai-sdk-for-unity/")]
        [TestCase(
            "Assets/ThirdParty/Convai/SDK/Editor/Convai.Editor.asmdef",
            "Assets/ThirdParty/Convai/")]
        public void RootIsThreeLevelsAboveTheEditorAsmdef(string asmdefPath, string expectedRoot) =>
            Assert.AreEqual(expectedRoot, ConvaiSdkLocation.RootFromAsmdefPath(asmdefPath));

        [Test]
        public void BackslashesAreNormalized() =>
            Assert.AreEqual(
                "Assets/Convai SDK For Unity/",
                ConvaiSdkLocation.RootFromAsmdefPath(@"Assets\Convai SDK For Unity\SDK\Editor\Convai.Editor.asmdef"));

        [TestCase(null)]
        [TestCase("")]
        [TestCase("Convai.Editor.asmdef")]
        public void AMissingOrShortPathFallsBackToThePackageRoot(string asmdefPath) =>
            Assert.AreEqual(
                "Packages/" + ConvaiSdkLocation.PackageName + "/",
                ConvaiSdkLocation.RootFromAsmdefPath(asmdefPath));

        [Test]
        public void AssetsSdkFolderNameMatchesTheStoreLayout() =>
            Assert.AreEqual("Convai SDK For Unity", ConvaiSdkLocation.AssetsSdkFolderName);

        [Test]
        public void AssetRootIsProjectRelativeWithATrailingSlash()
        {
            string root = ConvaiSdkLocation.AssetRoot;

            Assert.That(root, Does.StartWith("Assets/").Or.StartWith("Packages/"));
            Assert.That(root, Does.EndWith("/"));
            Assert.That(root, Does.Not.Contain("\\"));
        }

        [TestCase("Assets/Convai SDK For Unity/Defaults/Gaze.asset", true)]
        [TestCase("assets/convai sdk for unity/Defaults/Gaze.asset", true)]
        [TestCase("Assets/Convai SDK For Unity", true)]
        [TestCase("Assets/Convai SDK For Unity Extras/Gaze.asset", false)]
        [TestCase("Assets/Convai/Gaze/Nova_Gaze.asset", false)]
        [TestCase("Packages/com.convai.convai-sdk-for-unity/Defaults/Gaze.asset", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ContainsMatchesOnlyPathsInsideTheRoot(string assetPath, bool expected) =>
            Assert.AreEqual(expected, ConvaiSdkLocation.Contains(assetPath, "Assets/Convai SDK For Unity/"));

        [Test]
        public void AssetRootIsWhereThisAssemblysAsmdefReallyIs()
        {
            string asmdefPath = ConvaiSdkLocation.AssetRoot + "SDK/Editor/Convai.Editor.asmdef";

            Assert.AreEqual(
                asmdefPath,
                UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("Convai.Editor"),
                "The root must come from the asmdef lookup, not from the fallback.");
            Assert.That(
                UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(asmdefPath),
                Is.Not.Null,
                "The AssetDatabase must be able to load an asset addressed through AssetRoot.");
        }

        [Test]
        public void AStoreRootIsRecognisedAsLyingUnderAssets()
        {
            // The SDK decides which layout it is in with this exact question, so it must stay true.
            Assert.That(ConvaiSdkLocation.Contains("Assets/Convai SDK For Unity/", "Assets/"), Is.True);
            Assert.That(ConvaiSdkLocation.Contains("Packages/com.convai.convai-sdk-for-unity/", "Assets/"), Is.False);
        }

        [Test]
        public void SdkRootIsTheFolderThatHoldsThisAssemblysAsmdef()
        {
            string sdkRoot = ConvaiSdkLocation.SdkRoot;

            Assert.That(sdkRoot, Is.Not.Null.And.Not.Empty, "The SDK must find its own folder in either layout.");
            Assert.That(
                System.IO.File.Exists(System.IO.Path.Combine(sdkRoot, "SDK", "Editor", "Convai.Editor.asmdef")),
                Is.True,
                sdkRoot);
        }

        [Test]
        public void SdkContentsDroppedStraightIntoAssetsLeaveEveryAssetWithTheProject()
        {
            Assert.AreEqual("Assets/", ConvaiSdkLocation.RootFromAsmdefPath("Assets/SDK/Editor/Convai.Editor.asmdef"));
            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath("Assets/MyGame/Hero.prefab", "Assets/"), Is.True);
            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath("Assets/SDK/Defaults/Gaze.asset", "Assets/"), Is.True);
        }

        [Test]
        public void ContainsUsesTheLiveRoot()
        {
            string root = ConvaiSdkLocation.AssetRoot;

            Assert.That(ConvaiSdkLocation.Contains(root + "SDK/Editor/Convai.Editor.asmdef"), Is.True);
            Assert.That(ConvaiSdkLocation.Contains("ProjectSettings/ProjectSettings.asset"), Is.False);
        }
    }
}
