using System;
using System.Collections.Generic;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     Shared world-object helpers: identity from scene transforms, and the characters world objects update.
    /// </summary>
    public static class ConvaiWorldObjectUtility
    {
        /// <summary>
        ///     Attempts to resolve a Convai object name from a transform hierarchy.
        /// </summary>
        public static bool TryResolveObjectName(Transform target, out string objectName)
        {
            objectName = null;
            if (target == null) return false;

            ConvaiWorldObject metadata = target.GetComponentInParent<ConvaiWorldObject>();
            if (metadata == null || !metadata.IsValid)
                return false;

            objectName = ConvaiSceneObjectProjection.Logical(metadata).ObjectName;
            return !string.IsNullOrWhiteSpace(objectName);
        }

        // The attached manager's agent registry; null while no manager is attached.
        internal static IAgentRegistry ResolveAgentRegistry() => ConvaiSceneComponents.Services?.AgentRegistry;

        internal static void ForEachCharacter(Action<ConvaiCharacter> action) =>
            ForEachCharacter(ResolveAgentRegistry(), action);

        internal static void ForEachCharacter(IAgentRegistry registry, Action<ConvaiCharacter> action)
        {
            IReadOnlyList<IConvaiCharacterAgent> characters = registry?.Characters;
            if (characters == null) return;

            for (int i = 0; i < characters.Count; i++)
            {
                if (characters[i] is ConvaiCharacter character)
                    action(character);
            }
        }
    }
}
