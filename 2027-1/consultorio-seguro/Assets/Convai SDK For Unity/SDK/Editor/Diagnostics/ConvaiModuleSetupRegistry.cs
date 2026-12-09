using System;
using System.Collections.Generic;
using UnityEngine;

namespace Convai.Editor.Diagnostics
{
    /// <summary>
    ///     The setup each module runs when a shared surface adds it to a character — the Embodiment
    ///     window's Add button and <c>Convai.ConfigureEmbodiment</c>. A module registers here from
    ///     <c>[InitializeOnLoad]</c>, the same way it registers with
    ///     <see cref="ConvaiSetupHealthRegistry" />, so the surfaces need no reference to it.
    /// </summary>
    internal static class ConvaiModuleSetupRegistry
    {
        private static readonly Dictionary<string, Func<GameObject, Component>> Setups =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        ///     Registers the function that adds <paramref name="moduleId" />'s component to a character
        ///     and configures it, replacing any previous one for the same id.
        /// </summary>
        internal static void Register(string moduleId, Func<GameObject, Component> addAndSetUp)
        {
            if (string.IsNullOrWhiteSpace(moduleId) || addAndSetUp == null) return;
            Setups[moduleId] = addAndSetUp;
        }

        internal static bool TryGet(string moduleId, out Func<GameObject, Component> addAndSetUp)
        {
            addAndSetUp = null;
            return !string.IsNullOrWhiteSpace(moduleId) && Setups.TryGetValue(moduleId, out addAndSetUp);
        }
    }
}
