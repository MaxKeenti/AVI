using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Modules.LipSync.Profiles;

namespace Convai.Modules.LipSync
{
    internal static class LipSyncTransportDefaults
    {
        public const string Provider = "neurosync";
        public const int OutputFps = 60;

        /// <summary>
        ///     Builds the transport request for a built-in profile. Source names always come from the
        ///     profile, in the backend's channel order, whatever map the character uses.
        /// </summary>
        public static bool TryBuildForProfile(LipSyncProfileId profileId, out LipSyncTransportOptions options)
        {
            if (!LipSyncProfileCatalog.TryGetProfile(profileId, out ConvaiLipSyncProfile profile))
            {
                options = LipSyncTransportOptions.Disabled;
                return false;
            }

            options = new LipSyncTransportOptions(
                true,
                Provider,
                profile.ProfileId,
                profile.TransportFormat,
                profile.SourceBlendshapeNames,
                OutputFps,
                LipSyncTransportOptions.DefaultFramesBufferDuration);
            return options.IsValid;
        }
    }
}
