using Convai.Domain.Types;

namespace Convai.Modules.LipSync
{
    internal static class LipSyncCapabilityResolver
    {
        public static ConvaiLipSyncMapAsset ResolveEffectiveMapping(in LipSyncRuntimeConfig config) =>
            ResolveEffectiveMapping(config, out _);

        /// <param name="fallbackWarning">
        ///     Why the result is not the assigned map or a real default map, or null when it is.
        /// </param>
        public static ConvaiLipSyncMapAsset ResolveEffectiveMapping(
            in LipSyncRuntimeConfig config, out string fallbackWarning)
        {
            ConvaiLipSyncMapAsset assigned = config.Mapping;
            ConvaiLipSyncMapAsset effective = LipSyncDefaultMappingResolver.ResolveEffective(
                assigned, config.ProfileId, out bool usedSafeDisabledFallback);

            bool assignedRejected = assigned != null && effective != assigned;
            if (!assignedRejected && !usedSafeDisabledFallback)
            {
                fallbackWarning = null;
                return effective;
            }

            string rejection = assignedRejected
                ? $"Mapping '{assigned.name}' targets profile '{assigned.TargetProfileId}', not '{config.ProfileId}', so it is ignored. "
                : string.Empty;
            fallbackWarning = usedSafeDisabledFallback
                ? rejection +
                  $"No default mapping is registered for profile '{config.ProfileId}', so lip sync drives no blendshapes."
                : rejection + $"Using the default mapping for profile '{config.ProfileId}' instead.";
            return effective;
        }

        public static bool TryGetTransportOptions(in LipSyncRuntimeConfig config,
            out LipSyncTransportOptions options) =>
            LipSyncTransportDefaults.TryBuildForProfile(config.ProfileId, out options);
    }
}
