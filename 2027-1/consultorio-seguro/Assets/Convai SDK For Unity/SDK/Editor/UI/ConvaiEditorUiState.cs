using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>How long, and for which projects, a remembered editor choice lives.</summary>
    internal enum ConvaiEditorUiScope
    {
        /// <summary>Until the Editor closes. Survives a script reload.</summary>
        Session,

        /// <summary>This project on this machine.</summary>
        Project,

        /// <summary>Every project on this machine. Rare: a choice about the person, not the project.</summary>
        Machine
    }

    /// <summary>
    ///     The one store for choices the editor UI remembers: which mode a window was in, which
    ///     filter a list had, what was dismissed. A caller names an owner, a name and how long the
    ///     choice should live; the key scheme and the store behind each scope are decided here.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Choose the scope by meaning.</b> A choice about a scene or a character belongs to
    ///         the project, and the store behind <see cref="ConvaiEditorUiScope.Machine" /> is shared
    ///         by every project on the machine, so a project choice kept there leaks into the next
    ///         project the user opens.
    ///     </para>
    ///     <para>
    ///         <b>What does not belong here.</b> Caches and first-run or consent markers: API key
    ///         validation caches, AI coding setup markers, pipeline timestamps, auth-token build
    ///         backups and Scene Auto Tagger consent stay with the services that manage them.
    ///     </para>
    ///     <para>
    ///         Reading is cheap enough for a draw pass (the key is built once and remembered), but
    ///         the persistent scopes read the operating system's preference store, so read on enable
    ///         and keep the value in a field where a pass would otherwise read it every frame.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorUiState
    {
        /// <summary>
        ///     Built keys by what they were built from, so a lookup allocates nothing after the first.
        ///     Bounded: section ids can come from data, and an unbounded static table is a leak that
        ///     lasts until the next script reload.
        /// </summary>
        private static readonly Dictionary<(string owner, string name, ConvaiEditorUiScope scope), string> Keys = new();

        private const int KeyCapacity = 1024;

        internal static bool GetBool(string owner, string name, bool defaultValue, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            return scope == ConvaiEditorUiScope.Session
                ? SessionState.GetBool(key, defaultValue)
                : EditorPrefs.GetBool(key, defaultValue);
        }

        /// <summary>
        ///     Reads a stored bool and reports whether one is stored at all, so a caller can tell a
        ///     stored value from its own default.
        /// </summary>
        /// <remarks>
        ///     <see cref="SessionState" /> has no key test, so the session scope reads twice with
        ///     opposite defaults: a stored value answers both reads the same, a missing one does not.
        /// </remarks>
        internal static bool TryGetBool(string owner, string name, ConvaiEditorUiScope scope, out bool value)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session)
            {
                value = SessionState.GetBool(key, false);
                return value == SessionState.GetBool(key, true);
            }

            bool stored = EditorPrefs.HasKey(key);
            value = stored && EditorPrefs.GetBool(key, false);
            return stored;
        }

        internal static void SetBool(string owner, string name, bool value, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session) SessionState.SetBool(key, value);
            else EditorPrefs.SetBool(key, value);
        }

        internal static int GetInt(string owner, string name, int defaultValue, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            return scope == ConvaiEditorUiScope.Session
                ? SessionState.GetInt(key, defaultValue)
                : EditorPrefs.GetInt(key, defaultValue);
        }

        internal static void SetInt(string owner, string name, int value, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session) SessionState.SetInt(key, value);
            else EditorPrefs.SetInt(key, value);
        }

        internal static float GetFloat(string owner, string name, float defaultValue, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            return scope == ConvaiEditorUiScope.Session
                ? SessionState.GetFloat(key, defaultValue)
                : EditorPrefs.GetFloat(key, defaultValue);
        }

        internal static void SetFloat(string owner, string name, float value, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session) SessionState.SetFloat(key, value);
            else EditorPrefs.SetFloat(key, value);
        }

        internal static string GetString(string owner, string name, string defaultValue, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            return scope == ConvaiEditorUiScope.Session
                ? SessionState.GetString(key, defaultValue)
                : EditorPrefs.GetString(key, defaultValue);
        }

        internal static void SetString(string owner, string name, string value, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session) SessionState.SetString(key, value);
            else EditorPrefs.SetString(key, value);
        }

        internal static void Delete(string owner, string name, ConvaiEditorUiScope scope)
        {
            string key = BuildKey(owner, name, scope);
            if (scope == ConvaiEditorUiScope.Session)
            {
                // SessionState exposes a separate erase operation for each supported type.
                SessionState.EraseBool(key);
                SessionState.EraseInt(key);
                SessionState.EraseFloat(key);
                SessionState.EraseString(key);
            }
            else EditorPrefs.DeleteKey(key);
        }

        /// <summary>
        ///     <c>Convai.Editor.{Owner}.{Name}</c>, with <c>@{hash of the project path}</c> appended
        ///     for <see cref="ConvaiEditorUiScope.Project" />.
        /// </summary>
        internal static string BuildKey(string owner, string name, ConvaiEditorUiScope scope)
        {
            if (Keys.TryGetValue((owner, name, scope), out string cached))
                return cached;

            string key = $"Convai.Editor.{Normalize(owner)}.{Normalize(name)}";
            if (scope == ConvaiEditorUiScope.Project)
                key = $"{key}@{Hash128.Compute(UnityEngine.Application.dataPath)}";

            if (Keys.Count >= KeyCapacity)
                Keys.Clear();
            Keys[(owner, name, scope)] = key;
            return key;
        }

        private static string Normalize(string raw) =>
            string.IsNullOrWhiteSpace(raw) ? "Unknown" : raw.Trim().Replace(" ", string.Empty);
    }
}
