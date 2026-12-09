using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     The one notice a character-scoped Convai component shows when it is not on a Convai
    ///     character: what will happen, and the two ways to fix it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         There is exactly one of these because the notice has to keep matching the runtime it
    ///         describes. A misplaced character-scoped component is <em>disabled</em> — the
    ///         composition root refuses to grow a context on a non-character object — and this is the
    ///         one message the user sees at the moment they make that mistake, so it must say that
    ///         and not something the runtime no longer does.
    ///     </para>
    ///     <para>
    ///         It lives in <c>Convai.Editor</c> rather than beside the embodiment inspectors because
    ///         the module inspectors are spread across several editor assemblies and every one of
    ///         them already references this one. It is a static helper rather than a base class, so
    ///         that embodiment vocabulary stays off the shared inspector base.
    ///     </para>
    /// </remarks>
    internal static class ConvaiCharacterScopeNotice
    {
        /// <summary>Whether this component can use a context on itself or a parent.</summary>
        /// <remarks>Uses the runtime placement rule in <see cref="EmbodimentContext.CanResolve" />.</remarks>
        internal static bool IsPlaced(Component component) => EmbodimentContext.CanResolve(component);

        /// <summary>The placement blocker and its fix for a character-scoped feature.</summary>
        internal static ConvaiSetupFinding Finding(Component component, string id, string featureName) =>
            new(id, ConvaiModuleFindingSeverity.Error, "Convai Character",
                $"not on a Convai character — {featureName} switches itself off; move it onto the character, or add a Convai Character here",
                "Add Convai Character", () => AddCharacterIfNeeded(component),
                $"Adds a Convai Character to '{component.gameObject.name}'.", locate: component);

        private static void AddCharacterIfNeeded(Component component)
        {
            if (component != null && !IsPlaced(component)) Undo.AddComponent<ConvaiCharacter>(component.gameObject);
        }

        /// <summary>
        ///     Draws the misplacement notice, or nothing when the component is placed correctly.
        /// </summary>
        /// <remarks>
        ///     Silent on the healthy path on purpose: a correctly configured scene must never carry a
        ///     permanent complaint. Drawn as an error rather than a warning because the consequence
        ///     is total — the component disables itself and does nothing at all.
        /// </remarks>
        /// <param name="component">The inspected component.</param>
        /// <param name="featureName">
        ///     What the user calls this feature — "Body Language", not the class name.
        /// </param>
        internal static void DrawIfMisplaced(Component component, string featureName, bool? placed = null)
        {
            if (component == null || (placed ?? IsPlaced(component))) return;

            string feature = string.IsNullOrWhiteSpace(featureName) ? "This component" : featureName;
            GameObject owner = component.gameObject;

            ConvaiEditorTheme.ErrorBox(
                "Not On A Convai Character",
                $"{feature} has nothing to drive here, so it switches itself off. Move it onto the " +
                "object that has the Convai Character component (or one of that object's children) — " +
                $"or add a Convai Character to '{owner.name}' if this is meant to be one.",
                "Add Convai Character",
                () => EditorApplication.delayCall += () => AddCharacterIfNeeded(component));
        }
    }
}
