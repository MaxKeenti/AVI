using System.Collections.Generic;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The rule every Convai window that works on one character at a time uses to decide which
    ///     one: pure functions, so the rule is tested without a window.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A window that follows the Hierarchy selection has to answer the same three questions
    ///         each time: what does this selected object mean, what do I show when I open, and what
    ///         do I do when the selection moves to something that is not a character. Each window
    ///         used to answer them a little differently, so selecting a light emptied one window and
    ///         left the next where it was.
    ///     </para>
    ///     <para>
    ///         Picking and following only accept a target in the scanned target list the window
    ///         passes in. Selecting a character prefab in the Project window resolves to the prefab
    ///         asset's component, and a window that followed it would send its edits to the asset;
    ///         an object in an open prefab stage is not in the scene's list either.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorTargetSelection
    {
        /// <summary>
        ///     The target a selected object stands for: the component on it or on one of its parents
        ///     first, then one on its children. Null when it stands for none.
        /// </summary>
        internal static T Resolve<T>(GameObject selected) where T : Component
        {
            if (selected == null)
                return null;

            T target = selected.GetComponentInParent<T>(true);
            return target != null ? target : selected.GetComponentInChildren<T>(true);
        }

        /// <summary>
        ///     The target a window opens on: the Hierarchy selection's target, when it is one of
        ///     <paramref name="targets" />; otherwise the previous target if it is still alive;
        ///     otherwise the only target in the scene; otherwise none.
        /// </summary>
        internal static T InitialPick<T>(GameObject selected, T previous, IReadOnlyList<T> targets)
            where T : Component
        {
            T fromSelection = ResolveListed(selected, targets);
            if (fromSelection != null)
                return fromSelection;

            if (previous != null)
                return previous;

            return targets != null && targets.Count == 1 ? targets[0] : null;
        }

        /// <summary>
        ///     The target after the Hierarchy selection changes: the selection's target when it is
        ///     one of <paramref name="targets" />, otherwise <paramref name="current" />, so
        ///     selecting a light or a prefab asset does not empty or retarget the window.
        /// </summary>
        internal static T FollowSelection<T>(GameObject selected, T current, IReadOnlyList<T> targets)
            where T : Component
        {
            T fromSelection = ResolveListed(selected, targets);
            return fromSelection != null ? fromSelection : current;
        }

        /// <summary>Follows a listed character or a plain loaded-scene object, never a prefab asset or stage.</summary>
        internal static GameObject FollowAnyObject<T>(GameObject selected, GameObject current, IReadOnlyList<T> targets)
            where T : Component
        {
            T target = ResolveListed(selected, targets);
            if (target != null) return target.gameObject;
            return selected != null && selected.scene.IsValid() && selected.scene.isLoaded &&
                   !UnityEditor.EditorUtility.IsPersistent(selected) &&
                   !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewSceneObject(selected) ? selected : current;
        }

        /// <summary>A setup window keeps a plain scene subject ahead of the only-character fallback.</summary>
        internal static GameObject InitialAnyObjectPick<T>(GameObject selected, GameObject previous,
            IReadOnlyList<T> targets, bool followSelection) where T : Component
        {
            GameObject subject = followSelection ? FollowAnyObject(selected, previous, targets) : previous;
            if (subject != null) return subject;
            T target = InitialPick(selected, null, targets);
            return target != null ? target.gameObject : null;
        }

        /// <summary>The selection's target when it is one of <paramref name="targets" />, otherwise null.</summary>
        private static T ResolveListed<T>(GameObject selected, IReadOnlyList<T> targets) where T : Component
        {
            T target = Resolve<T>(selected);
            if (target == null || targets == null)
                return null;

            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i] == target)
                    return target;
            }

            return null;
        }
    }
}
