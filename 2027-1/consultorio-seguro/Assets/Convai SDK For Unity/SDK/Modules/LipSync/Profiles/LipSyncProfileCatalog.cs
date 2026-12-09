using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Convai.Domain.Models.LipSync;

namespace Convai.Modules.LipSync.Profiles
{
    /// <summary>
    ///     Looks up the built-in lip sync profiles by id.
    /// </summary>
    public static class LipSyncProfileCatalog
    {
        private static readonly ReadOnlyCollection<ConvaiLipSyncProfile> Profiles = Array.AsReadOnly(
            LipSyncBuiltInProfiles.All
                .OrderBy(profile => profile.ProfileId.Value, StringComparer.Ordinal)
                .ToArray());

        private static readonly Dictionary<string, ConvaiLipSyncProfile> ProfilesById =
            LipSyncBuiltInProfiles.All.ToDictionary(profile => profile.ProfileId.Value, StringComparer.Ordinal);

        public static IReadOnlyList<ConvaiLipSyncProfile> GetProfiles() => Profiles;

        public static bool TryGetProfile(LipSyncProfileId profileId, out ConvaiLipSyncProfile profile) =>
            ProfilesById.TryGetValue(profileId.Value, out profile);

        public static bool TryGetProfile(string rawProfileId, out ConvaiLipSyncProfile profile) =>
            TryGetProfile(new LipSyncProfileId(rawProfileId), out profile);

        public static IReadOnlyList<string> GetSourceBlendshapeNamesOrEmpty(LipSyncProfileId profileId) =>
            TryGetProfile(profileId, out ConvaiLipSyncProfile profile)
                ? profile.SourceBlendshapeNames
                : Array.Empty<string>();
    }
}
