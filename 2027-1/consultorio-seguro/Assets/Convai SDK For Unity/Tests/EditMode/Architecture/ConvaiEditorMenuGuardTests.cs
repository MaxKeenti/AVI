using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Guards the shape of the <c>Convai</c> menu, the first thing a user sees of this SDK and
    ///     the one surface every module can extend without asking anyone.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Why.</b> The menu used to be a shared resource with no owner. Each module added its
    ///         own entry in its own file, every addition looked reasonable on its own, and the result
    ///         was seventeen top-level rows of which seven opened the same window at different pages
    ///         of its sidebar and two opened the same troubleshooter. <see cref="ConvaiEditorMenu" />
    ///         now owns every row; these guards keep a module from spelling its own.
    ///     </para>
    ///     <para>
    ///         <b>Scope.</b> The rows come from the <c>MenuItem</c> methods in the assemblies whose
    ///         asmdef is under <c>SDK/</c>, and the source checks read <c>SDK/</c>. <c>Plugins/</c> is
    ///         third-party and may declare no <c>Convai/</c> row at all, a sample adds its own rows
    ///         under <c>Convai/Samples/</c>, and the tools for people working on the SDK live under
    ///         <c>Convai Internal</c> in <c>Assets/</c>.
    ///     </para>
    /// </remarks>
    public sealed class ConvaiEditorMenuGuardTests
    {
        /// <summary>
        ///     The top-level rows the <see cref="ConvaiEditorMenu" /> remarks lay out: Home and Settings,
        ///     six editors, the Troubleshooter and Documentation. The Platform Support submenu holds the
        ///     other four. A new row is a decision about what a user reads on first open; make it in
        ///     <see cref="ConvaiEditorMenu" /> and here together.
        /// </summary>
        private const int DocumentedTopLevelRows = 10;

        private const string MenuPrefix = "Convai/";
        private static readonly string[] MenuRoots = { MenuPrefix, "GameObject/Convai/" };
        private static bool IsSdkMenuPath(string path) =>
            path != null && MenuRoots.Any(root => path.StartsWith(root, StringComparison.Ordinal));

        /// <summary>The label a window shows instead of its row's label, by row.</summary>
        private static readonly Dictionary<string, string> TitleExceptions = new(StringComparer.Ordinal)
        {
            [ConvaiEditorMenu.Home] = "Convai Home"
        };

        private static readonly string[] ForbiddenPrefixes =
        {
            "Convai Internal/",
            "Convai/Developer/",
            "Convai/Tutorials/"
        };

        private static readonly Regex MenuItemAttribute = new(
            @"\[MenuItem\((?<args>[^\]]*)\)\]", RegexOptions.CultureInvariant);

        private static readonly Regex ConstantRow = new(
            @"^\s*ConvaiEditorMenu\.(?<name>\w+)\s*,\s*false\s*,\s*ConvaiEditorMenu\.(?<priority>\w+)\s*$",
            RegexOptions.CultureInvariant);

        private static readonly Regex FirstArgument = new(
            @"^\s*(""(?<literal>[^""]*)""|ConvaiEditorMenu\.(?<constant>\w+))", RegexOptions.CultureInvariant);

        private static readonly Regex AsmdefName = new(
            @"""name""\s*:\s*""(?<name>[^""]+)""", RegexOptions.CultureInvariant);

        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        private static string SdkRoot => Path.Combine(PackageRoot, "SDK");

        private readonly struct Row
        {
            internal Row(string path, int priority, MethodInfo method)
            {
                Path = path;
                Priority = priority;
                Method = method;
            }

            internal string Path { get; }
            internal int Priority { get; }
            internal MethodInfo Method { get; }
            internal string Where => $"{Method.DeclaringType?.FullName}.{Method.Name}";
        }

        [Test]
        [Category("Architecture")]
        public void EverySdkRow_TakesItsPathAndPriorityFromConvaiEditorMenu()
        {
            Dictionary<string, string> paths = MenuPathConstants();
            var violations = new List<string>();

            foreach ((string file, string args) in SdkMenuItemAttributes())
            {
                Match first = FirstArgument.Match(args);
                if (!first.Success) continue;

                string path = first.Groups["literal"].Success
                    ? first.Groups["literal"].Value
                    : paths.TryGetValue(first.Groups["constant"].Value, out string value) ? value : null;
                if (!IsSdkMenuPath(path)) continue;

                Match row = ConstantRow.Match(args);
                if (row.Success && row.Groups["priority"].Value == row.Groups["name"].Value + "Priority") continue;

                violations.Add($"{file}: [MenuItem({args.Trim()})]");
            }

            // The source scan reads only a literal or a bare ConvaiEditorMenu name, so a path behind a
            // local constant gets past it. Every row Unity sees must also carry a constant's path and
            // that constant's priority.
            Dictionary<string, int> priorities = MenuPriorityConstants();
            foreach (Row row in ConvaiRows())
            {
                string name = paths.FirstOrDefault(entry => entry.Value == row.Path).Key;
                if (name != null && priorities.TryGetValue(name + "Priority", out int priority) &&
                    priority == row.Priority) continue;

                violations.Add($"{row.Where}: {row.Path} at priority {row.Priority}");
            }

            Assert.IsEmpty(violations,
                "These rows spell their own path or priority. Name both from ConvaiEditorMenu " +
                "(SDK/Editor/UI), for example [MenuItem(ConvaiEditorMenu.GazeEditor, false, " +
                "ConvaiEditorMenu.GazeEditorPriority)]:\n" + string.Join("\n", violations));
        }

        [Test]
        [Category("Architecture")]
        public void NoPluginRow_IsUnderTheConvaiMenu()
        {
            string pluginsRoot = Path.Combine(PackageRoot, "Plugins");
            if (!Directory.Exists(pluginsRoot)) return;

            string[] written = Directory.EnumerateFiles(pluginsRoot, "*.cs", SearchOption.AllDirectories)
                .SelectMany(file => MenuItemAttribute.Matches(PackageFiles.ReadAllText(file))
                    .Cast<Match>()
                    .Where(match => MenuRoots.Any(root => match.Groups["args"].Value.Contains("\"" + root)))
                    .Select(match => $"{Path.GetRelativePath(PackageRoot, file).Replace('\\', '/')}: " +
                                     $"[MenuItem({match.Groups["args"].Value.Trim()})]"))
                .ToArray();

            // The source scan reads only [MenuItem("Convai/..., so a qualified attribute name or a path
            // behind a constant gets past it. Every row Unity sees from a plugin assembly counts too.
            string[] reflected = MenuItemsIn(AssemblyNamesUnder(pluginsRoot))
                .Where(entry => IsSdkMenuPath(entry.Item.menuItem))
                .Select(entry => $"{entry.Method.DeclaringType?.FullName}.{entry.Method.Name}: {entry.Item.menuItem}")
                .ToArray();

            Assert.IsEmpty(written.Concat(reflected),
                "A vendored plugin declares a Convai menu row. The SDK owns every Convai row, the Platform " +
                "Support rows included, through ConvaiEditorMenu:\n" +
                string.Join("\n", written.Concat(reflected)));
        }

        [Test]
        [Category("Architecture")]
        public void EveryRow_HasItsOwnPriority()
        {
            string[] collisions = ConvaiRows()
                .GroupBy(row => (Root: MenuRoots.First(root => row.Path.StartsWith(root, StringComparison.Ordinal)), row.Priority))
                .Where(group => group.Select(row => row.Path).Distinct(StringComparer.Ordinal).Count() > 1)
                .Select(group => $"{group.Key}: " + string.Join(", ", group.Select(row => $"{row.Path} ({row.Where})")))
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();

            Assert.IsEmpty(collisions,
                "Two rows share a priority, so the order Unity draws them in is whichever assembly " +
                "loaded first. Give each row its own constant in ConvaiEditorMenu:\n" +
                string.Join("\n", collisions));
        }

        [Test]
        [Category("Architecture")]
        public void NoTwoRows_ReachTheSameCommand()
        {
            string[] duplicates = ConvaiRows()
                .GroupBy(row => row.Method)
                .Where(group => group.Select(row => row.Path).Distinct(StringComparer.Ordinal).Count() > 1)
                .Select(group => $"{group.First().Where} <- " + string.Join(" + ", group.Select(row => row.Path)))
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();

            string[] sharedPaths = ConvaiRows()
                .GroupBy(row => row.Path, StringComparer.Ordinal)
                .Where(group => group.Select(row => row.Method).Distinct().Count() > 1)
                .Select(group => $"{group.Key} -> " + string.Join(" + ", group.Select(row => row.Where)))
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();

            Assert.IsEmpty(duplicates.Concat(sharedPaths),
                "A command is offered under two rows, or a row is claimed by two commands. An alias " +
                "makes a user choose between two rows that do the same thing:\n" +
                string.Join("\n", duplicates.Concat(sharedPaths)));
        }

        [Test]
        [Category("Architecture")]
        public void TopLevelRows_MatchTheLayoutConvaiEditorMenuDocuments()
        {
            // A constant ending in "/" names a submenu, not a row.
            string[] documented = MenuPathConstants().Values
                .Where(path => !path.EndsWith("/", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            string[] topLevel = documented.Where(path => path.StartsWith(MenuPrefix, StringComparison.Ordinal) && path.IndexOf('/', MenuPrefix.Length) < 0).ToArray();
            Assert.AreEqual(DocumentedTopLevelRows, topLevel.Length,
                "ConvaiEditorMenu declares a different number of top-level rows than its remarks lay out:\n" +
                string.Join("\n", topLevel));

            string[] shipped = ConvaiRows()
                .Select(row => row.Path)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();

            CollectionAssert.AreEqual(documented, shipped,
                "The Convai rows the SDK ships differ from the rows ConvaiEditorMenu declares.");
        }

        [Test]
        [Category("Architecture")]
        public void NoSdkRow_IsUnderAnInternalOrRetiredMenu()
        {
            string[] reflected = AllSdkMenuPaths()
                .Where(path => ForbiddenPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)))
                .ToArray();

            string[] written = SdkMenuItemAttributes()
                .Where(entry => ForbiddenPrefixes.Any(prefix => entry.Args.Contains("\"" + prefix)))
                .Select(entry => $"{entry.File}: [MenuItem({entry.Args.Trim()})]")
                .ToArray();

            Assert.IsEmpty(reflected.Concat(written),
                "Convai Internal tools live in Assets/ and never ship, and the Developer and Tutorials " +
                "rows were retired:\n" + string.Join("\n", reflected.Concat(written)));
        }

        [Test]
        [Category("Architecture")]
        public void EveryWindowWithARow_ShowsThatRowsLabelAsItsTitle()
        {
            var mismatches = new List<string>();
            foreach (IGrouping<Type, Row> window in ConvaiRows()
                         .Where(row => typeof(ConvaiEditorWindow).IsAssignableFrom(row.Method.DeclaringType))
                         .GroupBy(row => row.Method.DeclaringType))
            {
                string title = WindowTitleOf(window.Key);
                string[] expected = window
                    .Select(row => TitleExceptions.TryGetValue(row.Path, out string exception)
                        ? exception
                        : row.Path.Substring(MenuPrefix.Length))
                    .ToArray();

                if (!expected.Contains(title))
                    mismatches.Add($"{window.Key.Name}: title \"{title}\", row {string.Join(" / ", expected)}");
            }

            Assert.IsEmpty(mismatches,
                "A window's tab and hero name it the way its menu row does, so the user finds what they " +
                "clicked:\n" + string.Join("\n", mismatches));
        }

        /// <summary>Every <c>Convai/</c> command row (validators excluded) in the SDK's assemblies.</summary>
        private static List<Row> ConvaiRows()
        {
            var rows = new List<Row>();
            foreach ((MenuItem item, MethodInfo method) in SdkMenuItems())
            {
                if (item.validate || !IsSdkMenuPath(item.menuItem)) continue;
                rows.Add(new Row(item.menuItem, item.priority, method));
            }

            Assert.That(rows, Is.Not.Empty, "No Convai menu rows were found; the assembly scan is broken.");
            return rows;
        }

        private static IEnumerable<string> AllSdkMenuPaths() =>
            SdkMenuItems().Select(entry => entry.Item.menuItem);

        private static IEnumerable<(MenuItem Item, MethodInfo Method)> SdkMenuItems() =>
            MenuItemsIn(AssemblyNamesUnder(SdkRoot));

        /// <summary>Every <c>MenuItem</c> attribute in the loaded assemblies named in <paramref name="names" />.</summary>
        private static IEnumerable<(MenuItem Item, MethodInfo Method)> MenuItemsIn(HashSet<string> names)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.DeclaredOnly;

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!names.Contains(assembly.GetName().Name)) continue;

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
                foreach (MethodInfo method in type.GetMethods(flags))
                foreach (MenuItem item in method.GetCustomAttributes<MenuItem>(false))
                    yield return (item, method);
            }
        }

        /// <summary>The assemblies whose asmdef is under <paramref name="root" />.</summary>
        private static HashSet<string> AssemblyNamesUnder(string root)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string asmdef in Directory.EnumerateFiles(root, "*.asmdef", SearchOption.AllDirectories))
            {
                Match name = AsmdefName.Match(PackageFiles.ReadAllText(asmdef));
                if (name.Success) names.Add(name.Groups["name"].Value);
            }

            return names;
        }

        /// <summary>The argument list of every <c>[MenuItem(...)]</c> written under <c>SDK/</c>.</summary>
        private static IEnumerable<(string File, string Args)> SdkMenuItemAttributes()
        {
            foreach (string file in Directory.EnumerateFiles(SdkRoot, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(PackageRoot, file).Replace('\\', '/');
                foreach (Match match in MenuItemAttribute.Matches(PackageFiles.ReadAllText(file)))
                    yield return (relative, match.Groups["args"].Value);
            }
        }

        /// <summary>The row paths <see cref="ConvaiEditorMenu" /> declares, by constant name.</summary>
        private static Dictionary<string, string> MenuPathConstants() =>
            typeof(ConvaiEditorMenu)
                .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (field.Name, Path: (string)field.GetRawConstantValue()))
                .Where(entry => IsSdkMenuPath(entry.Path) &&
                                entry.Path.Length > MenuPrefix.Length)
                .ToDictionary(entry => entry.Name, entry => entry.Path, StringComparer.Ordinal);

        /// <summary>The row priorities <see cref="ConvaiEditorMenu" /> declares, by constant name.</summary>
        private static Dictionary<string, int> MenuPriorityConstants() =>
            typeof(ConvaiEditorMenu)
                .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.IsLiteral && field.FieldType == typeof(int))
                .ToDictionary(field => field.Name, field => (int)field.GetRawConstantValue(), StringComparer.Ordinal);

        /// <summary>
        ///     The window's <c>WindowTitle</c>, read from an instance Unity never initialised: the
        ///     title of a window with a menu row is a constant, and a real window would open.
        /// </summary>
        private static string WindowTitleOf(Type window)
        {
            PropertyInfo property = window.GetProperty(
                "WindowTitle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(property, $"{window.Name} has no WindowTitle.");
            return (string)property.GetValue(FormatterServices.GetUninitializedObject(window));
        }
    }
}
