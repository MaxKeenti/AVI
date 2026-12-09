using UnityEditor;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The single store for collapsible-section expansion state across every Convai editor
    ///     surface.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Two lifetimes, deliberately distinct:
    ///     </para>
    ///     <list type="bullet">
    ///         <item>
    ///             <b>Persistent</b> (<see cref="Get" />/<see cref="Set" />, <see cref="EditorPrefs" />)
    ///             — how a user prefers a component laid out. Survives editor restarts, because
    ///             re-collapsing the same three sections on every launch is friction.
    ///         </item>
    ///         <item>
    ///             <b>Session</b> (<see cref="GetSession" />/<see cref="SetSession" />,
    ///             <see cref="SessionState" />) — transient disclosure such as an "Advanced" foldout,
    ///             which should return to its safe default in a fresh editor session.
    ///         </item>
    ///     </list>
    ///     <para>
    ///         Keys are namespaced by host (usually the editor type name) and section id, so two
    ///         editors that happen to name a section "Advanced" never share state.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorSectionState
    {
        /// <summary>Reads persisted expansion state for a section.</summary>
        internal static bool Get(string hostId, string sectionId, bool defaultValue) =>
            ConvaiEditorUiState.GetBool(hostId, ExpansionName(sectionId), defaultValue, ConvaiEditorUiScope.Machine);

        /// <summary>Reads persisted expansion state, and whether any is stored.</summary>
        internal static bool TryGet(string hostId, string sectionId, out bool value) =>
            ConvaiEditorUiState.TryGetBool(hostId, ExpansionName(sectionId), ConvaiEditorUiScope.Machine, out value);

        /// <summary>Persists expansion state for a section.</summary>
        internal static void Set(string hostId, string sectionId, bool value) =>
            ConvaiEditorUiState.SetBool(hostId, ExpansionName(sectionId), value, ConvaiEditorUiScope.Machine);

        /// <summary>Reads session-scoped expansion state for a section.</summary>
        internal static bool GetSession(string hostId, string sectionId, bool defaultValue) =>
            ConvaiEditorUiState.GetBool(hostId, ExpansionName(sectionId), defaultValue, ConvaiEditorUiScope.Session);

        /// <summary>Reads session-scoped expansion state, and whether any is stored.</summary>
        internal static bool TryGetSession(string hostId, string sectionId, out bool value) =>
            ConvaiEditorUiState.TryGetBool(hostId, ExpansionName(sectionId), ConvaiEditorUiScope.Session, out value);

        /// <summary>Stores session-scoped expansion state for a section.</summary>
        internal static void SetSession(string hostId, string sectionId, bool value) =>
            ConvaiEditorUiState.SetBool(hostId, ExpansionName(sectionId), value, ConvaiEditorUiScope.Session);

        /// <summary>Builds the storage key for a section. Internal so tests can assert the scheme.</summary>
        internal static string BuildKey(string hostId, string sectionId) =>
            ConvaiEditorUiState.BuildKey(hostId, ExpansionName(sectionId), ConvaiEditorUiScope.Machine);

        private static string ExpansionName(string sectionId) =>
            (string.IsNullOrWhiteSpace(sectionId) ? "Unknown" : sectionId.Trim()) + ".Expanded";
    }
}
