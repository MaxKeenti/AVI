using System;
using System.Collections.Generic;
using Convai.Shared.Actions;

namespace Convai.Runtime.Actions
{
    /// <summary>
    ///     The action state one connection settled for a character. Set whole at connect, replaced
    ///     only by an acknowledged runtime action-config patch, and dropped at disconnect.
    /// </summary>
    internal sealed class ConvaiActionSession
    {
        /// <param name="wireConfig">The <c>action_config</c> sent at connect, or null when none was sent.</param>
        /// <param name="localResolutionConfig">
        ///     The wider local name-to-scene-object base, never sent. It keeps disabled actions, so a stale
        ///     command for a disabled action is still classified. Null falls back to
        ///     <paramref name="wireConfig" />.
        /// </param>
        /// <param name="catalog">Every executable definition, available or not.</param>
        internal ConvaiActionSession(
            ConvaiActionConfig wireConfig,
            ConvaiActionConfig localResolutionConfig,
            IReadOnlyList<ConvaiActionDefinition> catalog)
        {
            LocalResolutionConfig = localResolutionConfig?.Clone();
            Catalog = ConvaiActionDefinition.CloneList(catalog);
            SetWireConfig(wireConfig);
        }

        /// <summary>What the backend has been told this character can do.</summary>
        internal ConvaiActionConfig WireConfig { get; private set; }

        internal ConvaiActionConfig LocalResolutionConfig { get; }

        internal IReadOnlyList<ConvaiActionDefinition> Catalog { get; }

        /// <summary>The catalog narrowed to the actions in <see cref="WireConfig" />.</summary>
        internal IReadOnlyList<ConvaiActionDefinition> ActiveDefinitions { get; private set; }

        /// <summary>Replaces the wire config with an acknowledged snapshot and narrows the active definitions to it.</summary>
        internal void CommitAcknowledged(ConvaiActionConfig snapshot) => SetWireConfig(snapshot);

        private void SetWireConfig(ConvaiActionConfig wireConfig)
        {
            WireConfig = wireConfig?.Clone();
            ActiveDefinitions = WireConfig?.Actions == null || WireConfig.Actions.Count == 0
                ? Array.Empty<ConvaiActionDefinition>()
                : ConvaiActionDefinition.FilterAndClone(Catalog, WireConfig.Actions, requireExecutable: true);
        }
    }
}
