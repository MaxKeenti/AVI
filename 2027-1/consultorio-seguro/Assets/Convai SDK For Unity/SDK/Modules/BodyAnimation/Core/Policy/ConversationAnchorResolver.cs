using Convai.Runtime.Components;
using Convai.Runtime.Diagnostics;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Core.Policy
{
    /// <summary>
    ///     The single conversation-anchor resolution for a character, shared by social spacing,
    ///     proximity expressiveness and ambient suppression: an explicit override, then the
    ///     player's view from <see cref="ConvaiPlayerView" />.
    /// </summary>
    internal sealed class ConversationAnchorResolver
    {
        private Transform _explicitAnchor;
        private bool _degradationLogged;

        /// <summary>Sets an explicit anchor override — the VR/split-screen/multiplayer answer.</summary>
        internal void SetExplicitAnchor(Transform anchor) => _explicitAnchor = anchor;

        /// <summary>Clears the explicit override; resolution falls back to the player's view.</summary>
        internal void Clear() => _explicitAnchor = null;

        /// <summary>
        ///     Resolves the current anchor position. Returns <c>false</c> (logging the degradation
        ///     once, through <paramref name="trace" />) when nothing is resolvable. The trace is
        ///     handed in per call rather than stored, since the owning controller replaces its
        ///     <c>ModuleTrace</c> instance every rebuild while this resolver survives across them.
        /// </summary>
        internal bool TryResolve(ModuleTrace trace, out Vector3 position)
        {
            Transform anchor = ConvaiPlayerView.ResolveView(_explicitAnchor);
            if (anchor == null)
            {
                position = default;
                if (!_degradationLogged)
                {
                    _degradationLogged = true;
                    trace?.Detail(
                        "Conversation anchor: no explicit override, camera or Convai Player — " +
                        "anchor-dependent features (social spacing, proximity expressiveness, " +
                        "ambient suppression) stay neutral/inert.");
                }
                return false;
            }

            position = anchor.position;
            return true;
        }

        /// <summary>
        ///     Re-arms the log-once latch: a genuine post-rebuild anchor regression must be able
        ///     to log again.
        /// </summary>
        internal void Reset() => _degradationLogged = false;
    }
}
