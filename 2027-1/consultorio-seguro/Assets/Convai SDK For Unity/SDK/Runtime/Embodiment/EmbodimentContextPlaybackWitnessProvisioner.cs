using System;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;

namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     The seam through which the optional LipSync module teaches <see cref="EmbodimentContext" />
    ///     how to supply a speech playback witness to a character that carries lip sync but no witness.
    /// </summary>
    /// <remarks>
    ///     Static for the same reason as <see cref="EmbodimentContextConversationFlowProvisioner" />:
    ///     <c>Convai.Runtime</c> must not reference a module assembly, so the module registers its
    ///     factory at load time. The factory is write-once; a second, different registration is
    ///     refused and logged.
    /// </remarks>
    internal static class EmbodimentContextPlaybackWitnessProvisioner
    {
        private static Func<EmbodimentContext, bool> _factory;
        private static string _installedBy;

        /// <summary>
        ///     Installs the factory invoked by <see cref="TryProvide" />. Called once, at module load
        ///     time, by the LipSync module.
        /// </summary>
        public static void RegisterFactory(Func<EmbodimentContext, bool> factory, string installerName = null)
        {
            if (factory == null) return;

            if (_factory != null)
            {
                if (_factory == factory) return;

                ConvaiLogger.Warning(
                    "[EmbodimentContext] A playback-witness provisioner is already installed by " +
                    $"'{_installedBy ?? "an earlier caller"}'; the registration from " +
                    $"'{installerName ?? "an unnamed caller"}' was refused. Only one may be active.",
                    LogCategory.Character);
                return;
            }

            _factory = factory;
            _installedBy = installerName;
        }

        /// <summary>
        ///     Invokes the installed factory for <paramref name="context" />. Returns <c>false</c> when
        ///     the LipSync module is not present or it found nothing to provide.
        /// </summary>
        public static bool TryProvide(EmbodimentContext context) =>
            context != null && _factory != null && _factory(context);

        /// <summary>Whether a provisioner is installed — i.e. whether the module is present.</summary>
        internal static bool HasFactory => _factory != null;
    }
}
