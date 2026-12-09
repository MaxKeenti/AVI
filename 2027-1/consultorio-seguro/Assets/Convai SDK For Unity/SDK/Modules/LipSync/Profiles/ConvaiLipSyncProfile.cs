using System;
using System.Collections.Generic;
using Convai.Domain.Models.LipSync;

namespace Convai.Modules.LipSync.Profiles
{
    /// <summary>
    ///     One built-in lip sync profile: the profile id, the inspector label, the transport format
    ///     requested on the wire, and the source blendshape names in the backend's channel order.
    /// </summary>
    public sealed class ConvaiLipSyncProfile
    {
        internal ConvaiLipSyncProfile(
            string profileId, string displayName, string transportFormat, string[] sourceBlendshapeNames)
        {
            ProfileId = new LipSyncProfileId(profileId);
            DisplayName = displayName;
            TransportFormat = LipSyncProfileId.Normalize(transportFormat);
            SourceBlendshapeNames = Array.AsReadOnly(sourceBlendshapeNames);
        }

        public LipSyncProfileId ProfileId { get; }
        public string DisplayName { get; }
        public string TransportFormat { get; }
        public IReadOnlyList<string> SourceBlendshapeNames { get; }
    }
}
