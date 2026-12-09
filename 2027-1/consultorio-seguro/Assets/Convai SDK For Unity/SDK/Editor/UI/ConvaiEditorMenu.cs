using System;
using System.Reflection;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The <c>Convai</c> menu: every row the SDK ships, its path and its position, in one place.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The menu is written for someone building a game with the SDK. It reads top to bottom as
    ///         start here, build, fix, read:
    ///     </para>
    ///     <code>
    ///         Home                    setup status, account, AI coding, memory, help
    ///         Settings                Project Settings &gt; Convai SDK
    ///         ----
    ///         Actions Editor
    ///         Body Animation Editor
    ///         Emotion Editor
    ///         Gaze Editor
    ///         Embodiment Editor
    ///         Scene Auto Tagger
    ///         ----
    ///         Troubleshooter
    ///         Platform Support  &gt;   Download Native Libraries (Current Platform)
    ///                                 Download Native Libraries (Active Build Target)
    ///                                 Download Native Libraries (All Platforms)
    ///                                 ----
    ///                                 Clear Native Libraries
    ///         ----
    ///         Documentation
    ///
    ///         Scene (GameObject menu)
    ///         Add Required Components
    ///         Validate Scene Setup
    ///     </code>
    ///     <para>
    ///         Unity orders rows by priority and draws a separator wherever consecutive priorities
    ///         differ by 11 or more, so the gaps between the groups below are what draw the lines.
    ///         A window's <c>MenuItem</c> names a path and a priority from this file and nothing
    ///         else; <c>ConvaiEditorMenuGuardTests</c> fails a row that spells its own.
    ///     </para>
    ///     <para>
    ///         <b>What earns a row.</b> A row is a destination, not a table of contents. Before adding
    ///         one, check that it opens something that is not already open, that it does not need a
    ///         selection the user has not made yet, and that no other row leads to it. Pages of the
    ///         Home window and tools that need a character or an asset are reached from where their
    ///         subject lives.
    ///     </para>
    ///     <para>
    ///         <b>What never goes here.</b> Tools for people working on the SDK itself live under the
    ///         separate top-level <c>Convai Internal</c> menu, in <c>Assets/</c>, and never ship. A
    ///         shipped sample that needs a command adds it under <c>Convai/Samples/</c>, which exists
    ///         only while that sample is imported.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorMenu
    {
        private const string Root = "Convai/";

        #region Scene (GameObject menu)

        private const string GameObjectRoot = "GameObject/Convai/";
        /// <summary>Adds the required scene managers.</summary>
        internal const string AddRequiredComponents = GameObjectRoot + "Add Required Components";
        internal const int AddRequiredComponentsPriority = 10;
        /// <summary>Checks the open scene setup.</summary>
        internal const string ValidateSceneSetup = GameObjectRoot + "Validate Scene Setup";
        internal const int ValidateSceneSetupPriority = 11;

        #endregion

        #region Destinations named in text

        /// <summary>The page opened by Settings.</summary>
        internal const string SettingsPage = "Project Settings > Convai SDK";
        internal const string SettingsPageCredentials = SettingsPage + " > Credentials";

        /// <summary>Formats a menu path for a sentence. Cache the result outside draw methods.</summary>
        internal static string InText(string path) => path.Replace("/", " > ");

        /// <summary>Reads the component's own menu path. Cache the result outside draw methods.</summary>
        internal static string AddComponentPath(Type component)
        {
            var menu = component?.GetCustomAttribute<AddComponentMenu>();
            if (menu == null)
                throw new ArgumentException("The component has no AddComponentMenu attribute.", nameof(component));
            return "Add Component > " + InText(menu.componentMenu);
        }

        #endregion

        #region Start here

        /// <summary>The Home window: setup status, account, AI coding, memory and help.</summary>
        internal const string Home = Root + "Home";

        internal const int HomePriority = 1;

        /// <summary>Project Settings &gt; Convai SDK.</summary>
        internal const string Settings = Root + "Settings";

        internal const int SettingsPriority = 2;

        #endregion

        #region Build

        internal const string ActionsEditor = Root + "Actions Editor";
        internal const int ActionsEditorPriority = 20;

        internal const string BodyAnimationEditor = Root + "Body Animation Editor";
        internal const int BodyAnimationEditorPriority = 21;

        internal const string EmotionEditor = Root + "Emotion Editor";
        internal const int EmotionEditorPriority = 22;

        internal const string GazeEditor = Root + "Gaze Editor";
        internal const int GazeEditorPriority = 23;

        internal const string EmbodimentEditor = Root + "Embodiment Editor";
        internal const int EmbodimentEditorPriority = 24;

        internal const string SceneAutoTagger = Root + "Scene Auto Tagger";
        internal const int SceneAutoTaggerPriority = 25;

        #endregion

        #region Fix

        internal const string Troubleshooter = Root + "Troubleshooter";
        internal const int TroubleshooterPriority = 40;

        #endregion

        #region Fix: native libraries

        // The commands belong to the installer in the vendored LiveKit plugin, which declares no menu
        // rows of its own; ConvaiPlatformSupportMenu gives them these. A submenu sits where its first
        // row's priority puts it, so the group follows Troubleshooter, and the gap before Clear draws
        // a separator inside the submenu.
        private const string PlatformSupport = Root + "Platform Support/";

        internal const string DownloadNativeLibrariesCurrentPlatform =
            PlatformSupport + "Download Native Libraries (Current Platform)";

        internal const int DownloadNativeLibrariesCurrentPlatformPriority = 41;

        internal const string DownloadNativeLibrariesActiveBuildTarget =
            PlatformSupport + "Download Native Libraries (Active Build Target)";

        internal const int DownloadNativeLibrariesActiveBuildTargetPriority = 42;

        internal const string DownloadNativeLibrariesAllPlatforms =
            PlatformSupport + "Download Native Libraries (All Platforms)";

        internal const int DownloadNativeLibrariesAllPlatformsPriority = 43;

        internal const string ClearNativeLibraries = PlatformSupport + "Clear Native Libraries";

        internal const int ClearNativeLibrariesPriority = 55;

        #endregion

        #region Read

        internal const string Documentation = Root + "Documentation";
        internal const int DocumentationPriority = 60;

        #endregion
    }
}
