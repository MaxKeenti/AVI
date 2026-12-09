using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync.Profiles;
using NUnit.Framework;

namespace Convai.Tests.EditMode.LipSync
{
    [TestFixture]
    public class LipSyncProfileCatalogTests
    {
        [TestCase("arkit", 61)]
        [TestCase("cc4_extended", 170)]
        [TestCase("metahuman", 251)]
        public void TryGetProfile_ForEachBuiltIn_CarriesItsSourceBlendshapeNames(string profileId, int expectedCount)
        {
            Assert.IsTrue(LipSyncProfileCatalog.TryGetProfile(profileId, out ConvaiLipSyncProfile profile));

            Assert.AreEqual(expectedCount, profile.SourceBlendshapeNames.Count);
            Assert.AreSame(profile.SourceBlendshapeNames,
                LipSyncProfileCatalog.GetSourceBlendshapeNamesOrEmpty(new LipSyncProfileId(profileId)));
        }

        [Test]
        public void TryGetProfile_WithUnknownId_ReturnsFalseAndNoSourceNames()
        {
            Assert.IsFalse(LipSyncProfileCatalog.TryGetProfile("cc5_hd", out _));
            Assert.IsEmpty(LipSyncProfileCatalog.GetSourceBlendshapeNamesOrEmpty(new LipSyncProfileId("cc5_hd")));
        }
    }
}
