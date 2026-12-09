using Convai.Domain.Logging;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Logging;
using UnityEngine;
using UnityEngine.Scripting;

namespace Convai.Modules.LipSync
{
    /// <summary>
    ///     Announces this module as the supplier of a character's speech playback witness. A character
    ///     with a <see cref="ConvaiLipSyncComponent" /> whose embodiment asks for one gets a
    ///     <see cref="ConvaiLipSyncPlaybackWitness" />, and a log line says it was added.
    /// </summary>
    internal static class ConvaiLipSyncPlaybackWitnessInstaller
    {
        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterFactory()
        {
            EmbodimentContext.RegisterPlaybackWitnessFactory(
                EnsureWitness,
                nameof(ConvaiLipSyncPlaybackWitnessInstaller));
        }

        /// <summary>
        ///     Enables an existing witness, or adds one when the character carries lip sync. Returns
        ///     <c>false</c> when there is no lip sync to read from.
        /// </summary>
        /// <remarks>
        ///     The witness's own <c>OnEnable</c> registers it, so this only makes sure <c>OnEnable</c>
        ///     runs.
        /// </remarks>
        internal static bool EnsureWitness(EmbodimentContext context)
        {
            if (context == null) return false;

            var existing = context.GetComponentInChildren<ConvaiLipSyncPlaybackWitness>(true);
            if (existing != null)
            {
                if (!existing.enabled) existing.enabled = true;
                return true;
            }

            if (context.GetComponentInChildren<ConvaiLipSyncComponent>(true) == null)
                return false;

            var witness = context.gameObject.AddComponent<ConvaiLipSyncPlaybackWitness>();
            witness.hideFlags = EmbodimentContext.RuntimeInfrastructureHideFlags();

            ConvaiLogger.Info(
                $"[{nameof(ConvaiLipSyncPlaybackWitness)}] Added to '{context.gameObject.name}' so " +
                "embodiment modules can follow where this character's lip-synced speech ends.",
                LogCategory.Character);

            return true;
        }
    }
}
