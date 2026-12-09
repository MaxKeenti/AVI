using System.Collections.Generic;
using Convai.Runtime.Actions;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>Resolves shared logical identity while retaining physical geometry and lifecycle.</summary>
    public static class ConvaiSceneObjectProjection
    {
        private static readonly List<Renderer> Renderers = new();
        public static bool Include(ConvaiWorldObject metadata)
        {
            if (!metadata || ConvaiLogicalObjectGroup.ForMember(metadata)) return false;
            ConvaiLogicalObjectGroup group = ActiveGroup(metadata.gameObject);
            return !group || group.HasActiveMembers;
        }
        /// <summary>
        ///     A disabled group has already left the member registry, so treating it as absent here keeps
        ///     the root and its members from being published twice with different identities.
        /// </summary>
        private static ConvaiLogicalObjectGroup ActiveGroup(GameObject owner)
        {
            return owner.TryGetComponent(out ConvaiLogicalObjectGroup group) && group.isActiveAndEnabled ? group : null;
        }
        public static ConvaiWorldObject Logical(ConvaiWorldObject metadata)
        {
            ConvaiLogicalObjectGroup group = ConvaiLogicalObjectGroup.ForMember(metadata);
            return group ? group.Metadata : metadata;
        }
        public static GameObject Physical(GameObject logical, Vector3 observer)
        {
            if (!logical) return null;
            ConvaiLogicalObjectGroup group = ActiveGroup(logical);
            return group ? group.ClosestMember(observer)?.gameObject : logical;
        }
        /// <summary>Uses the physical member's authored interaction point when present.</summary>
        public static Transform InteractionPoint(GameObject target)
        {
            if (!target) return null;
            Transform point = target.GetComponent<ConvaiActionTarget>()?.InteractionPoint;
            return point ? point : target.transform;
        }

        /// <summary>Resolves a logical target and its matching point, preserving explicit points for ordinary targets.</summary>
        public static Transform ResolveInteractionPoint(GameObject logical, Vector3 observer, Transform authoredPoint,
            out GameObject physical)
        {
            physical = Physical(logical, observer);
            if (!physical) return null;
            return physical == logical && authoredPoint ? authoredPoint : InteractionPoint(physical);
        }

        public static Vector3 AimPoint(GameObject target)
        {
            if (!target) return Vector3.zero;
            return TryGetAimBounds(target, out Bounds bounds) ? bounds.center : target.transform.position;
        }

        /// <summary>
        ///     The combined bounds of every enabled renderer on <paramref name="target" /> and its active
        ///     children. False when it draws nothing. Allocates nothing; main thread only.
        /// </summary>
        internal static bool TryGetAimBounds(GameObject target, out Bounds bounds)
        {
            bounds = default;
            if (!target) return false;
            Renderers.Clear();
            target.GetComponentsInChildren(Renderers);
            bool found = false;
            foreach (Renderer renderer in Renderers)
            {
                if (!renderer.enabled) continue;
                if (!found) { bounds = renderer.bounds; found = true; } else bounds.Encapsulate(renderer.bounds);
            }
            Renderers.Clear();
            return found;
        }
        public static void NotifyChanged() =>
            ConvaiWorldObjectUtility.ForEachCharacter(character =>
            {
                character.MarkPendingSceneMetadataSync();
                character.MarkPendingActionConfigSync();
            });
    }
}
