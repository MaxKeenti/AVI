using Convai.Editor.UI;
using LiveKit.Editor;
using UnityEditor;

namespace Convai.Editor.Build
{
    /// <summary>
    ///     The <c>Convai &gt; Platform Support</c> rows: download or clear the native libraries the
    ///     conversation transport needs on each platform.
    /// </summary>
    /// <remarks>
    ///     The commands are the installer's, in the vendored LiveKit plugin, which downloads the
    ///     libraries by itself on import and when the build target changes. These rows are the manual
    ///     way in: after a failed download, or to fetch the libraries for platforms other than the
    ///     Editor's before a build. The plugin declares no menu rows, so the Convai menu has one
    ///     owner, <see cref="ConvaiEditorMenu" />.
    /// </remarks>
    internal static class ConvaiPlatformSupportMenu
    {
        [MenuItem(
            ConvaiEditorMenu.DownloadNativeLibrariesCurrentPlatform, false,
            ConvaiEditorMenu.DownloadNativeLibrariesCurrentPlatformPriority)]
        private static void DownloadForCurrentPlatform() => LiveKitFFIDownloader.DownloadCurrentPlatformFFI();

        [MenuItem(
            ConvaiEditorMenu.DownloadNativeLibrariesActiveBuildTarget, false,
            ConvaiEditorMenu.DownloadNativeLibrariesActiveBuildTargetPriority)]
        private static void DownloadForActiveBuildTarget() => LiveKitFFIDownloader.DownloadActiveBuildTargetFFI();

        [MenuItem(
            ConvaiEditorMenu.DownloadNativeLibrariesAllPlatforms, false,
            ConvaiEditorMenu.DownloadNativeLibrariesAllPlatformsPriority)]
        private static void DownloadForAllPlatforms() => LiveKitFFIDownloader.DownloadAllPlatformsFFI();

        [MenuItem(ConvaiEditorMenu.ClearNativeLibraries, false, ConvaiEditorMenu.ClearNativeLibrariesPriority)]
        private static void Clear() => LiveKitFFIDownloader.ClearFFILibraries();
    }
}
