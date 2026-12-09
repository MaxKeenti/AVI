using Convai.Editor;
using Convai.Editor.Ownership;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Ownership has to give the same answer in the Asset Store layout, where the SDK sits under
    ///     <c>Assets/</c> beside the user's own files, and in the UPM layout. These use the pure path
    ///     rule so both layouts are covered without moving the SDK.
    /// </summary>
    public class ConvaiAssetOwnershipLayoutTests
    {
        private const string StoreRoot = "Assets/Convai SDK For Unity/";
        private const string MovedStoreRoot = "Assets/ThirdParty/Convai/";
        private const string PackageRoot = "Packages/com.convai.convai-sdk-for-unity/";

        [TestCase(StoreRoot, "Assets/Convai SDK For Unity/Defaults/Embodiment/Gaze/ConvaiGazeProfile_Default.asset")]
        [TestCase(MovedStoreRoot, "Assets/ThirdParty/Convai/Defaults/Embodiment/Gaze/ConvaiGazeProfile_Default.asset")]
        [TestCase(PackageRoot, "Packages/com.convai.convai-sdk-for-unity/Defaults/Embodiment/Gaze/ConvaiGazeProfile_Default.asset")]
        public void AnSdkDefaultIsNotTheProjects(string sdkRoot, string assetPath)
        {
            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath(assetPath, sdkRoot), Is.False);
            Assert.That(ConvaiSdkLocation.Contains(assetPath, sdkRoot), Is.True, "It ships with Convai.");
        }

        [TestCase(StoreRoot)]
        [TestCase(MovedStoreRoot)]
        [TestCase(PackageRoot)]
        public void AUserAssetUnderAssetsConvaiIsTheProjects(string sdkRoot)
        {
            const string assetPath = "Assets/Convai/Gaze/Nova_Gaze.asset";

            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath(assetPath, sdkRoot), Is.True);
            Assert.That(ConvaiSdkLocation.Contains(assetPath, sdkRoot), Is.False);
        }

        [Test]
        public void APackageCacheAssetIsNeverTheProjects() =>
            Assert.That(
                ConvaiAssetOwnership.IsProjectAssetPath(
                    "Packages/com.convai.convai-sdk-for-unity/Defaults/Embodiment/Gaze/ConvaiGazeProfile_Default.asset",
                    StoreRoot),
                Is.False);

        [Test]
        public void AnotherPackagesAssetIsNotTheProjectsButDoesNotShipWithConvai()
        {
            const string assetPath = "Packages/com.studio.settings/Gaze.asset";

            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath(assetPath, StoreRoot), Is.False);
            Assert.That(ConvaiSdkLocation.Contains(assetPath, PackageRoot), Is.False);
        }

        [Test]
        public void AFolderThatOnlySharesThePrefixIsTheProjects() =>
            Assert.That(
                ConvaiAssetOwnership.IsProjectAssetPath("Assets/Convai SDK For Unity Backup/Gaze.asset", StoreRoot),
                Is.True);

        [TestCase(null)]
        [TestCase("")]
        public void AnUnsavedAssetIsNotTheProjects(string assetPath) =>
            Assert.That(ConvaiAssetOwnership.IsProjectAssetPath(assetPath, StoreRoot), Is.False);
    }
}
