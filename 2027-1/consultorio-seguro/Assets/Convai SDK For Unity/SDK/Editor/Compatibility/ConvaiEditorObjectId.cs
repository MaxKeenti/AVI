using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Editor.Compatibility
{
    /// <summary>
    ///     The editor half of Convai's object-identity seam. Resolves an id produced by
    ///     <c>ConvaiObjectId.Of</c> back to its object, and up to 6000.5 additionally resolves
    ///     <b><c>int</c> instance IDs</b> through <see cref="EditorUtility" /> where the runtime
    ///     half cannot.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>This is narrower than it looks, and the narrowness is the point.</b> The obvious
    ///         story — that editor code can load unloaded assets where runtime code cannot — is
    ///         <i>false</i> on the supported floor. Measured on 6000.4: once Unity has unloaded an
    ///         asset, its current id resolves through neither <c>Resources.EntityIdToObject</c> nor
    ///         <see cref="EditorUtility.EntityIdToObject" />. The two behave identically, so for a
    ///         current id this class adds nothing at all.
    ///     </para>
    ///     <para>
    ///         <b>What it does add</b> is the <c>int</c> path. Below 6000.4 an <c>int</c> instance ID
    ///         is the native identity, and <see cref="EditorUtility.InstanceIDToObject" /> loads such
    ///         an object from the asset database where <c>Resources.InstanceIDToObject</c> does not.
    ///         On 6000.4 and 6000.5 the same retry covers <c>int</c> ids that still arrive from
    ///         outside the seam: <c>ConvaiMcpEntityRef.Resolve</c> takes MCP ids, and the Scene
    ///         Tagger reads <c>instanceID</c> values from <c>EditorJsonUtility</c> output. MCP and
    ///         editor ids are session-scoped like every other id here. From 6000.6 Unity offers no
    ///         way to resolve a 32-bit instance ID, so this class and the runtime seam both resolve
    ///         such an id to nothing.
    ///     </para>
    ///     <para>
    ///         <b>Editor code must call this, not the runtime seam directly.</b> A guard test enforces
    ///         it. The two differ only for <c>int</c> ids of objects the runtime lookup cannot reach,
    ///         so a call site on the runtime path works every time it is tried by hand and fails
    ///         only for the rare caller that hits that case.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorObjectId
    {
        /// <summary>
        ///     Resolves <paramref name="id" /> to its object. Up to 6000.5 this includes an
        ///     <c>int</c> instance ID that the runtime seam cannot reach; from 6000.6 such an id
        ///     resolves to nothing. Returns <c>false</c> when the id is <c>0</c>, unknown, or names
        ///     an object that no longer exists.
        /// </summary>
        internal static bool TryResolve(long id, out Object value)
        {
            if (ConvaiObjectId.TryResolve(id, out value)) return true;
            if (id == 0L) return false;

            // Repeats ConvaiObjectId.TryResolve's branches against EditorUtility rather than
            // Resources; EditorUtility.EntityIdToObject arrives one minor later, hence the different
            // gate. The packed form comes first: from 6000.4 an id is a packed 64-bit value, so
            // testing the int range before trying it rejects every current id.
#if UNITY_6000_4_OR_NEWER
            value = EditorUtility.EntityIdToObject(EntityId.FromULong(unchecked((ulong)id)));
            if (value != null) return true;
#endif
#if UNITY_6000_6_OR_NEWER
            // 6000.6 can no longer turn a 32-bit instance ID into an object; see ConvaiObjectId.
            return false;
#else
            if (id < int.MinValue || id > int.MaxValue) return false;

#if UNITY_6000_3_OR_NEWER
#pragma warning disable CS0618 // Deprecated from 6000.4, but the only int-to-object path that is not an error on 6000.5.
            value = EditorUtility.EntityIdToObject((EntityId)(int)id);
#pragma warning restore CS0618
#else
            value = EditorUtility.InstanceIDToObject((int)id);
#endif

            return value != null;
#endif
        }

        /// <summary>
        ///     Resolves <paramref name="id" /> to a specific type, unwrapping the usual
        ///     GameObject/Component relationship the same way the runtime seam does.
        /// </summary>
        internal static bool TryResolve<T>(long id, out T value) where T : Object
        {
            value = null;
            return TryResolve(id, out Object resolved) && ConvaiObjectId.TryUnwrap(resolved, out value);
        }
    }
}
