using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Modules.LipSync;
using NUnit.Framework;

namespace Convai.Tests.EditMode.LipSync
{
    [TestFixture]
    public class LipSyncTransportDefaultsTests
    {
        [Test]
        public void TryBuildForProfile_WithUnknownProfile_ReturnsFalseAndDisabledOptions()
        {
            bool built = LipSyncTransportDefaults.TryBuildForProfile(
                new LipSyncProfileId("unknown_profile"),
                out LipSyncTransportOptions options);

            Assert.IsFalse(built);
            Assert.IsFalse(options.Enabled);
        }

        [Test]
        public void TryBuildForProfile_WithKnownBuiltInProfile_UsesCanonicalSourceChannelOrder()
        {
            bool built = LipSyncTransportDefaults.TryBuildForProfile(
                LipSyncProfileId.ARKit,
                out LipSyncTransportOptions options);

            Assert.IsTrue(built);
            Assert.AreEqual(61, options.SourceBlendshapeNames.Count);
            Assert.AreEqual("EyeBlinkLeft", options.SourceBlendshapeNames[0]);
            Assert.AreEqual("EyeBlinkRight", options.SourceBlendshapeNames[7]);
        }

        [Test]
        public void TryBuildForProfile_WithValidProfile_ProducesValidEnabledContract()
        {
            bool built = LipSyncTransportDefaults.TryBuildForProfile(
                LipSyncProfileId.MetaHuman,
                out LipSyncTransportOptions options);

            Assert.IsTrue(built);
            Assert.IsTrue(options.IsValid);
            Assert.AreEqual("mha", options.Format);
            Assert.AreEqual(60, options.OutputFps);
        }
    }
}
