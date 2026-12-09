using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Guards that every Convai editor window draws in <see cref="ConvaiEditorWindow" />, the frame
    ///     that owns the tab identity, backdrop, hero, padding and repaint rules.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Sixteen windows had each decided those things for themselves, so they differed in ways
    ///         invisible inside one window and obvious switching between two. The frame decides them
    ///         once; this test keeps a new window from opting out by deriving from
    ///         <see cref="EditorWindow" /> directly, and keeps a migrated one from taking the pass
    ///         back by declaring its own <c>OnGUI</c>.
    ///     </para>
    ///     <para>
    ///         <b>Scope.</b> The windows in the assemblies whose asmdef is under <c>SDK/</c>. The
    ///         tools for people working on the SDK live in <c>Assets/</c> and never ship.
    ///     </para>
    /// </remarks>
    public class EditorWindowFrameGuardTests
    {
        private static readonly Regex AsmdefName = new(
            @"""name""\s*:\s*""(?<name>[^""]+)""", RegexOptions.CultureInvariant);

        /// <summary>Every type in an SDK editor assembly.</summary>
        private static IEnumerable<Type> ConvaiEditorTypes()
        {
            HashSet<string> sdkAssemblies = SdkAssemblyNames();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (!sdkAssemblies.Contains(name)) continue;
                if (!name.Contains(".Editor", StringComparison.Ordinal)) continue;

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                    yield return type;
            }
        }

        /// <summary>The assemblies whose asmdef is under <c>SDK/</c>.</summary>
        private static HashSet<string> SdkAssemblyNames()
        {
            string sdkRoot = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            if (!Directory.Exists(sdkRoot))
                Assert.Ignore($"SDK root not found at {sdkRoot}.");

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string asmdef in Directory.EnumerateFiles(sdkRoot, "*.asmdef", SearchOption.AllDirectories))
            {
                Match name = AsmdefName.Match(PackageFiles.ReadAllText(asmdef));
                if (name.Success) names.Add(name.Groups["name"].Value);
            }

            return names;
        }

        /// <summary>Every window a user can open: concrete <see cref="EditorWindow" /> subclasses.</summary>
        private static List<Type> ConcreteWindows()
        {
            List<Type> windows = ConvaiEditorTypes()
                .Where(t => typeof(EditorWindow).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition)
                .ToList();

            Assert.That(windows, Is.Not.Empty, "No Convai editor windows were found; the assembly scan is broken.");
            return windows;
        }

        private static bool IsFramed(Type type) => typeof(ConvaiEditorWindow).IsAssignableFrom(type);

        private static IEnumerable<string> WindowSourceFiles() =>
            Directory.EnumerateFiles(Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK"),
                "*.cs", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path).Contains("Window") && path.Replace('\\', '/').Contains("/Editor/") &&
                    !path.Replace('\\', '/').Contains("/SDK/Editor/UI/"));

        [Test]
        public void EveryPopupHost_DrawsInsideADrawPass()
        {
            string sdk = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            foreach (string path in Directory.EnumerateFiles(sdk, "*.cs", SearchOption.AllDirectories))
            {
                if (!path.Replace('\\', '/').Contains("/Editor/")) continue;
                string source = File.ReadAllText(path);
                if (!Regex.IsMatch(source, @"class\s+\w+\s*:\s*PopupWindowContent")) continue;
                Assert.That(Regex.Matches(source, @"ConvaiEditorDrawPass\.Begin\s*\(").Count,
                    Is.GreaterThanOrEqualTo(Regex.Matches(source, @"override\s+void\s+OnGUI\s*\(").Count), path);
            }
        }

        [Test]
        public void OneCharacterWindows_ChooseThroughTheKit()
        {
            var offenders = WindowSourceFiles().Where(path => File.ReadAllText(path).Contains("ConvaiEditorTargetSelection")).ToArray();
            Assert.That(offenders, Is.Empty, "Choose characters through ConvaiEditorCharacterChooser.");
        }

        [Test]
        public void OneCharacterWindows_SpellNoSelectionToggleOfTheirOwn()
        {
            var pattern = new Regex("\"(?:Follow Selection|Use Selection)\"");
            var offenders = WindowSourceFiles().Where(path => pattern.IsMatch(File.ReadAllText(path))).ToArray();
            Assert.That(offenders, Is.Empty, "The character chooser owns the selection toggle.");
        }

        [Test]
        public void EveryEditorWindow_DerivesFromTheFrame()
        {
            List<string> unframed = ConcreteWindows()
                .Where(t => !IsFramed(t))
                .Select(t => $"{t.Name}  ({t.Namespace})")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

            Assert.IsEmpty(
                unframed,
                "These windows derive from EditorWindow directly, so each decides for itself how its tab, " +
                "backdrop, hero, padding and repaints behave. Derive from ConvaiEditorWindow " +
                "(SDK/Editor/UI) instead:\n" + string.Join("\n", unframed));
        }

        [Test]
        public void NoFramedWindow_DeclaresItsOwnOnGUI()
        {
            List<Type> framed = ConvaiEditorTypes()
                .Where(t => IsFramed(t) && t != typeof(ConvaiEditorWindow))
                .ToList();

            Assert.That(framed, Is.Not.Empty, "No window derives from ConvaiEditorWindow; the scan is broken.");

            List<string> offenders = framed
                .Where(t => t.GetMethod(
                    "OnGUI",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.DeclaredOnly) != null)
                .Select(t => t.Name)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

            Assert.IsEmpty(
                offenders,
                "These windows declare OnGUI, which takes the pass away from ConvaiEditorWindow and with " +
                "it the draw scope, backdrop, hero and repaint rules. Draw in DrawBody, DrawHeroRow " +
                "and DrawFooter instead:\n" + string.Join("\n", offenders));
        }
    }
}
