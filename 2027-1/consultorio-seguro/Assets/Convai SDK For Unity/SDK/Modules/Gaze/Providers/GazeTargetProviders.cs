using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;

namespace Convai.Modules.Gaze.Providers
{
    /// <summary>
    ///     Scene-wide target providers every gaze controller polls: each enabled
    ///     <see cref="ConvaiGazeTarget" />, and the adapter over every published
    ///     <see cref="CharacterGazePresence" />. Per-character providers stay on their
    ///     controller.
    /// </summary>
    internal static class GazeTargetProviders
    {
        private static readonly List<IGazeTargetProvider> Providers = new(16) { CharacterGazePresence.Provider };

        internal static IReadOnlyList<IGazeTargetProvider> All => Providers;

        internal static void Register(IGazeTargetProvider provider)
        {
            if (provider == null || Providers.Contains(provider)) return;
            // The character adapter stays last, so world targets keep coming before characters
            // and the arbiter's first-wins tie-break is unchanged.
            Providers.Insert(Providers.Count - 1, provider);
        }

        internal static void Unregister(IGazeTargetProvider provider)
        {
            if (provider != null && provider != CharacterGazePresence.Provider) Providers.Remove(provider);
        }

        /// <summary>
        ///     Adds the world-object candidates every scene-wide provider offers
        ///     <paramref name="observer" /> to <paramref name="into" />.
        /// </summary>
        internal static void CollectWorldObjects(in GazeObserver observer, List<GazeTargetCandidate> into)
        {
            int start = into.Count;
            for (int i = 0; i < Providers.Count; i++)
                Providers[i].CollectCandidates(in observer, into);

            for (int i = into.Count - 1; i >= start; i--)
                if (into[i].Kind != GazeTargetKind.WorldObject)
                    into.RemoveAt(i);
        }
    }
}
