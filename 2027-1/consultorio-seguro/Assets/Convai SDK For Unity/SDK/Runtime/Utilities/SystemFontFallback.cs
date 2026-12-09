using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Permissions;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace Convai.Runtime.Utilities
{
    /// <summary>
    ///     Adds fonts installed on the device as fallbacks to TextMesh Pro font assets, so text in scripts a
    ///     bundled font lacks renders instead of showing boxes. The SDK ships no fonts for this, to stay small.
    /// </summary>
    /// <remarks>
    ///     No single system font covers every script: Android keeps each script in its own Noto file, and
    ///     Windows splits them across Segoe UI, Nirmala UI and the CJK fonts. Each platform therefore has a
    ///     short, ordered list of font file names, and every one the device has becomes a fallback. When none
    ///     is installed, the first installed font is used. WebGL has no system fonts, so nothing is added there.
    /// </remarks>
    internal static class SystemFontFallback
    {
        // TextMesh Pro's defaults for font assets created at runtime.
        private const int SamplingPointSize = 90;
        private const int AtlasPadding = 9;
        private const int AtlasSize = 1024;

        private static readonly string[] AndroidFonts =
        {
            "Roboto", "NotoSansBengali", "NotoSansDevanagari", "NotoSansTamil", "NotoSansTelugu",
            "NotoNaskhArabic", "NotoSansHebrew", "NotoSansThai", "NotoSansCJK"
        };

        private static readonly string[] IosFonts =
        {
            "SFUI", "KohinoorBangla", "KohinoorDevanagari", "GeezaPro", "Thonburi", "PingFang", "AppleSDGothicNeo"
        };

        private static readonly string[] MacFonts = { "Arial Unicode" };

        private static readonly string[] WindowsFonts = { "segoeui", "Nirmala", "LeelawUI", "msyh", "YuGothR", "malgun" };

        private static readonly string[] LinuxFonts = { "DejaVuSans", "NotoSansBengali", "NotoSansDevanagari", "NotoSansCJK" };

        private static readonly List<TMP_FontAsset> Fallbacks = new();
        private static readonly List<TMP_FontAsset> ExtendedFonts = new();
        private static bool _created;

        /// <summary>
        ///     Adds the system fallbacks to <paramref name="font" />'s fallback table. They are created on the
        ///     first call and shared; calling again for the same font adds nothing.
        /// </summary>
        internal static void Ensure(TMP_FontAsset font)
        {
            if (font == null || ConvaiPlatform.IsBrowserPlayer) return;

            if (!_created)
            {
                _created = true;
                CreateFallbacks();
                // Leaving Play mode in the Editor raises quitting. The fallbacks live only for this session, so
                // they come out of the font assets before anything can save them there.
                UnityEngine.Application.quitting += Release;
            }

            font.fallbackFontAssetTable ??= new List<TMP_FontAsset>();
            foreach (TMP_FontAsset fallback in Fallbacks)
                if (!font.fallbackFontAssetTable.Contains(fallback))
                    font.fallbackFontAssetTable.Add(fallback);

            if (!ExtendedFonts.Contains(font)) ExtendedFonts.Add(font);
        }

        /// <summary>Removes the fallbacks from every font they were added to, and destroys them.</summary>
        internal static void Release()
        {
            UnityEngine.Application.quitting -= Release;

            foreach (TMP_FontAsset font in ExtendedFonts)
                if (font != null)
                    font.fallbackFontAssetTable?.RemoveAll(Fallbacks.Contains);

            foreach (TMP_FontAsset fallback in Fallbacks)
            {
                if (fallback == null) continue;
                if (fallback.atlasTextures != null)
                    foreach (Texture2D atlas in fallback.atlasTextures)
                        if (atlas != null)
                            Object.DestroyImmediate(atlas);
                if (fallback.material != null) Object.DestroyImmediate(fallback.material);
                Object.DestroyImmediate(fallback);
            }

            Fallbacks.Clear();
            ExtendedFonts.Clear();
            _created = false;
        }

        /// <summary>
        ///     Picks fonts from <paramref name="installedPaths" /> in the platform's preference order. For each
        ///     preferred name, the installed file whose name starts with it wins, favouring a regular face and then
        ///     the shortest name (the family's base face). With no match at all, the first installed font.
        /// </summary>
        internal static List<string> SelectFontPaths(RuntimePlatform platform, IReadOnlyList<string> installedPaths)
        {
            var selected = new List<string>();
            if (installedPaths == null || installedPaths.Count == 0) return selected;

            foreach (string preferred in PreferredFonts(platform))
            {
                string best = null;
                foreach (string path in installedPaths)
                    if (FileStem(path).StartsWith(preferred, StringComparison.OrdinalIgnoreCase) &&
                        (best == null || IsBetterFace(FileStem(path), FileStem(best))))
                        best = path;

                if (best != null) selected.Add(best);
            }

            if (selected.Count == 0) selected.Add(installedPaths[0]);
            return selected;
        }

        private static void CreateFallbacks()
        {
            foreach (string path in SelectFontPaths(UnityEngine.Application.platform, Font.GetPathsToOSFonts()))
            {
                TMP_FontAsset fallback = TMP_FontAsset.CreateFontAsset(
                    path, 0, SamplingPointSize, AtlasPadding, GlyphRenderMode.SDFAA, AtlasSize, AtlasSize);
                if (fallback == null) continue;

                fallback.name = FileStem(path);
                fallback.hideFlags = HideFlags.DontSave;
                Fallbacks.Add(fallback);
            }

            ConvaiLogger.Info(
                $"Added {Fallbacks.Count} system font fallbacks: {string.Join(", ", Fallbacks.ConvertAll(font => font.name))}",
                LogCategory.UI);
        }

        private static string[] PreferredFonts(RuntimePlatform platform) => platform switch
        {
            RuntimePlatform.Android => AndroidFonts,
            RuntimePlatform.IPhonePlayer => IosFonts,
            RuntimePlatform.OSXEditor or RuntimePlatform.OSXPlayer => MacFonts,
            RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer => WindowsFonts,
            RuntimePlatform.LinuxEditor or RuntimePlatform.LinuxPlayer => LinuxFonts,
            _ => Array.Empty<string>()
        };

        // A regular face beats bold or italic ones; otherwise the shorter name, which is the family's base face.
        private static bool IsBetterFace(string candidate, string current)
        {
            bool candidateRegular = candidate.IndexOf("Regular", StringComparison.OrdinalIgnoreCase) >= 0;
            bool currentRegular = current.IndexOf("Regular", StringComparison.OrdinalIgnoreCase) >= 0;
            return candidateRegular != currentRegular ? candidateRegular : candidate.Length < current.Length;
        }

        // File name without folder or extension, for '/' and '\' paths alike.
        private static string FileStem(string path)
        {
            int start = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
            int dot = path.LastIndexOf('.');
            return dot > start ? path.Substring(start, dot - start) : path.Substring(start);
        }
    }
}
