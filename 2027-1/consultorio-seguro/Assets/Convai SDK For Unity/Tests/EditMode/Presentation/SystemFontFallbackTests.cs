using System.Collections.Generic;
using Convai.Runtime.Utilities;
using NUnit.Framework;
using TMPro;
using UnityEngine;

namespace Convai.Tests.EditMode.Presentation
{
    public class SystemFontFallbackTests
    {
        [Test]
        public void Android_PicksEachPreferredScriptFont_InPreferenceOrder()
        {
            string[] installed =
            {
                "/system/fonts/AndroidClock.ttf",
                "/system/fonts/NotoSansBengaliUI-VF.ttf",
                "/system/fonts/NotoSansBengali-VF.ttf",
                "/system/fonts/RobotoStatic-Regular.ttf",
                "/system/fonts/Roboto-Regular.ttf",
                "/system/fonts/NotoSansCJK-Regular.ttc",
                "/system/fonts/NotoSansDevanagari-Bold.ttf",
                "/system/fonts/notosansdevanagari-regular.ttf"
            };

            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.Android, installed), Is.EqualTo(new[]
            {
                "/system/fonts/Roboto-Regular.ttf",
                "/system/fonts/NotoSansBengali-VF.ttf",
                "/system/fonts/notosansdevanagari-regular.ttf",
                "/system/fonts/NotoSansCJK-Regular.ttc"
            }));
        }

        [Test]
        public void Windows_PicksTheBaseFaceOfEachPreferredFamily()
        {
            string[] installed =
            {
                @"C:\Windows\Fonts\arial.ttf",
                @"C:\Windows\Fonts\segoeuib.ttf",
                @"C:\Windows\Fonts\segoeui.ttf",
                @"C:\Windows\Fonts\NirmalaB.ttf",
                @"C:\Windows\Fonts\Nirmala.ttc",
                @"C:\Windows\Fonts\msyhbd.ttc",
                @"C:\Windows\Fonts\msyh.ttc"
            };

            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.WindowsEditor, installed), Is.EqualTo(new[]
            {
                @"C:\Windows\Fonts\segoeui.ttf",
                @"C:\Windows\Fonts\Nirmala.ttc",
                @"C:\Windows\Fonts\msyh.ttc"
            }));
        }

        [Test]
        public void Mac_PicksArialUnicode()
        {
            string[] installed =
            {
                "/System/Library/Fonts/Helvetica.ttc",
                "/System/Library/Fonts/Supplemental/Arial Unicode.ttf"
            };

            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.OSXPlayer, installed),
                Is.EqualTo(new[] { "/System/Library/Fonts/Supplemental/Arial Unicode.ttf" }));
        }

        [Test]
        public void NoPreferredFontInstalled_FallsBackToTheFirstInstalledFont()
        {
            string[] installed = { "/system/fonts/OemSans-Regular.ttf", "/system/fonts/OemSerif-Regular.ttf" };

            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.Android, installed),
                Is.EqualTo(new[] { "/system/fonts/OemSans-Regular.ttf" }));
        }

        [Test]
        public void NoInstalledFonts_SelectsNothing()
        {
            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.WebGLPlayer, new string[0]), Is.Empty);
        }

        [Test]
        public void UnmappedPlatform_WithInstalledFonts_FallsBackToTheFirstInstalledFont()
        {
            string[] installed = { "/usr/share/fonts/Custom-Regular.ttf", "/usr/share/fonts/Custom-Bold.ttf" };

            Assert.That(SystemFontFallback.SelectFontPaths(RuntimePlatform.PS5, installed),
                Is.EqualTo(new[] { "/usr/share/fonts/Custom-Regular.ttf" }));
        }

        [Test]
        public void Ensure_AddsEachFallbackOnce_AndReleaseRemovesThem()
        {
            TMP_FontAsset primary = ScriptableObject.CreateInstance<TMP_FontAsset>();
            try
            {
                SystemFontFallback.Ensure(primary);
                var added = new List<TMP_FontAsset>(primary.fallbackFontAssetTable);
                SystemFontFallback.Ensure(primary);

                Assert.That(primary.fallbackFontAssetTable, Is.EqualTo(added), "A second call adds nothing.");
                Assert.That(added, Is.All.Matches<TMP_FontAsset>(font =>
                    (font.hideFlags & HideFlags.DontSave) == HideFlags.DontSave));

                SystemFontFallback.Release();

                Assert.That(primary.fallbackFontAssetTable, Is.Empty);
                Assert.That(added, Is.All.Matches<TMP_FontAsset>(font => font == null), "Released fallbacks are destroyed.");
            }
            finally
            {
                SystemFontFallback.Release();
                Object.DestroyImmediate(primary);
            }
        }
    }
}
