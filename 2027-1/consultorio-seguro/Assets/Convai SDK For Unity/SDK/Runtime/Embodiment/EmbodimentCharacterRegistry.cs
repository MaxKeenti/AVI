using System.Collections.Generic;
using UnityEngine;

namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     Every enabled <see cref="EmbodimentContext" /> in the loaded scenes. A context registers
    ///     itself on enable and unregisters on disable, so modules that look at other characters
    ///     (emotional contagion, mutual gaze) read this list and the services each context
    ///     publishes instead of scanning the scene.
    /// </summary>
    internal static class EmbodimentCharacterRegistry
    {
        private static readonly List<EmbodimentContext> Contexts = new(8);

        internal static IReadOnlyList<EmbodimentContext> All => Contexts;

        internal static void Register(EmbodimentContext context)
        {
            if (context == null || Contexts.Contains(context)) return;
            Contexts.Add(context);
        }

        internal static void Unregister(EmbodimentContext context)
        {
            if (context != null) Contexts.Remove(context);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => Contexts.Clear();
    }
}
