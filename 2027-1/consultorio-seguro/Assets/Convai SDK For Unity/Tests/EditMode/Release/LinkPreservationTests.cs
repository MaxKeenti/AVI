using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Convai.Tests.EditMode.Architecture;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Scripting;

namespace Convai.Tests.EditMode.Release
{
    /// <summary>
    ///     IL2CPP code stripping keeps only code it can see being called. These guards cover the SDK code that
    ///     is reached another way: start-up methods in assemblies nothing references, types named in
    ///     <c>link.xml</c>, and data types Newtonsoft.Json fills through reflection. A stripped player is still
    ///     the only proof; see the IL2CPP section of <c>Documentation/platforms.md</c>.
    /// </summary>
    [Category("Release")]
    public sealed class LinkPreservationTests
    {
        private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic |
                                                 BindingFlags.Instance | BindingFlags.Static |
                                                 BindingFlags.DeclaredOnly;

        // Attributes that mark a type as read or written by Newtonsoft.Json. Matched by name so this
        // assembly needs no Newtonsoft reference.
        private static readonly HashSet<string> _jsonAttributes = new(StringComparer.Ordinal)
        {
            "Newtonsoft.Json.JsonPropertyAttribute",
            "Newtonsoft.Json.JsonObjectAttribute",
            "Newtonsoft.Json.JsonConstructorAttribute",
            "Newtonsoft.Json.JsonExtensionDataAttribute",
            "Newtonsoft.Json.JsonRequiredAttribute",
            "System.Runtime.Serialization.DataContractAttribute",
            "System.Runtime.Serialization.DataMemberAttribute"
        };

        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        /// <summary>
        ///     Unity runs a <c>RuntimeInitializeOnLoadMethod</c> only if its assembly is in the player, and an
        ///     assembly that no included assembly references is left out. Optional modules register themselves
        ///     with Convai.Runtime from such a method, so they must carry <c>[assembly: AlwaysLinkAssembly]</c>
        ///     or be referenced by Convai.Runtime or by an always-linked assembly.
        /// </summary>
        [Test]
        public void EveryPlayerAssemblyWithAStartupMethod_IsLinkedIntoEveryPlayer()
        {
            Dictionary<string, Assembly> loaded = LoadedPlayerAssemblies();
            Assembly runtime = loaded["Convai.Runtime"];

            var linked = new HashSet<string>(StringComparer.Ordinal);
            foreach (Assembly root in loaded.Values
                         .Where(assembly => assembly.IsDefined(typeof(AlwaysLinkAssemblyAttribute), false))
                         .Append(runtime))
            {
                linked.Add(root.GetName().Name);
                linked.UnionWith(root.GetReferencedAssemblies().Select(reference => reference.Name));
            }

            string[] withStartupMethod = loaded
                .Where(pair => TypesOf(pair.Value).Any(type => type.GetMethods(AllDeclared)
                    .Any(IsStartupMethod)))
                .Select(pair => pair.Key)
                .ToArray();

            Assert.That(withStartupMethod, Is.SupersetOf(new[] { "Convai.Modules.ConversationFlow", "Convai.Modules.Gaze", "Convai.Modules.LipSync" }),
                "The scan no longer finds the modules' start-up methods, so it proves nothing.");
            Assert.That(withStartupMethod.Where(name => !linked.Contains(name)), Is.Empty,
                "These assemblies have a RuntimeInitializeOnLoadMethod, but nothing makes IL2CPP keep them. " +
                "Add [assembly: AlwaysLinkAssembly] to their AssemblyInfo.cs.");
        }

        // SubsystemRegistration methods only reset static state for Enter Play Mode without a domain
        // reload, so an assembly that has only those does nothing when it is left out of a player.
        private static bool IsStartupMethod(MethodInfo method)
        {
            var attribute = method.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>(false);
            return attribute != null && attribute.loadType != RuntimeInitializeLoadType.SubsystemRegistration;
        }

        /// <summary>
        ///     The linker reports an entry that matches nothing only as a build warning, so a renamed type or
        ///     namespace silently loses its preservation. Every entry must still name a loaded assembly, every
        ///     wildcard must match a type, and every listed member must exist.
        /// </summary>
        [Test]
        public void EveryLinkXmlEntry_MatchesALoadedType()
        {
            HashSet<string> packageAssemblies = PackageAssemblyNames();
            Dictionary<string, Assembly> loaded = AppDomain.CurrentDomain.GetAssemblies()
                .GroupBy(assembly => assembly.GetName().Name)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            var problems = new List<string>();
            int typeEntries = 0;
            foreach (XElement assemblyEntry in LinkXmlAssemblies())
            {
                string assemblyName = (string)assemblyEntry.Attribute("fullname");
                if (!loaded.TryGetValue(assemblyName, out Assembly assembly))
                {
                    // An optional package the project does not have; the entry is skipped in its builds too.
                    if (IsIgnoredIfMissing(assemblyEntry) && !packageAssemblies.Contains(assemblyName)) continue;
                    problems.Add($"{assemblyName}: assembly not loaded");
                    continue;
                }

                Type[] types = TypesOf(assembly).ToArray();
                foreach (XElement typeEntry in assemblyEntry.Elements("type"))
                {
                    typeEntries++;
                    Regex pattern = TypePattern((string)typeEntry.Attribute("fullname"));
                    Type[] matches = types.Where(type => pattern.IsMatch(LinkerName(type))).ToArray();
                    if (matches.Length == 0)
                    {
                        problems.Add($"{assemblyName}: {typeEntry.Attribute("fullname")?.Value} matches no type");
                        continue;
                    }

                    foreach (XElement member in typeEntry.Elements())
                    {
                        string name = (string)member.Attribute("name");
                        if (!matches.Any(type => HasMember(type, member.Name.LocalName, name)))
                            problems.Add($"{assemblyName}: {typeEntry.Attribute("fullname")?.Value} has no " +
                                         $"{member.Name.LocalName} named {name}");
                    }
                }
            }

            Assert.That(typeEntries, Is.GreaterThan(0), "No link.xml type entries were read, so this proves nothing.");
            Assert.That(problems, Is.Empty, "These link.xml entries no longer preserve anything.");
        }

        /// <summary>
        ///     Newtonsoft creates data types and sets their properties through reflection, which stripping
        ///     cannot see; a stripped setter or constructor drops the field or fails the message on device.
        ///     Every such type in a Convai assembly must be preserved whole by a link.xml entry.
        /// </summary>
        [Test]
        public void EveryNewtonsoftDataTypeInAConvaiAssembly_IsPreservedWhole()
        {
            XElement[] entries = LinkXmlAssemblies().ToArray();
            Type[] dataTypes = LoadedPlayerAssemblies()
                .Where(pair => pair.Key.StartsWith("Convai.", StringComparison.Ordinal))
                .SelectMany(pair => TypesOf(pair.Value))
                .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false) && IsJsonDataType(type))
                .ToArray();

            Assert.That(dataTypes.Select(type => type.FullName), Is.SupersetOf(new[]
            {
                "Convai.Runtime.Protocol.Messages.SpeechLifecyclePayload",
                "Convai.CoreApi.RoomDetails",
                "Convai.CharacterApi.Contracts.Model.CharacterResponse",
                "Convai.Shared.Actions.ConvaiActionConfig"
            }), "The scan no longer finds known Newtonsoft data types, so it proves nothing.");

            string[] unpreserved = dataTypes
                .Where(type => !IsPreservedWhole(type, entries))
                .Select(type => $"{type.Assembly.GetName().Name}: {type.FullName}")
                .ToArray();
            Assert.That(unpreserved, Is.Empty,
                "These Newtonsoft data types are not preserved by SDK/link.xml. Add their namespace with " +
                "preserve=\"all\".");
        }

        private static bool IsJsonDataType(Type type) =>
            HasJsonAttribute(type) || type.GetMembers(AllDeclared).Any(HasJsonAttribute);

        private static bool HasJsonAttribute(MemberInfo member) =>
            member.GetCustomAttributesData().Any(data => _jsonAttributes.Contains(data.AttributeType.FullName));

        private static bool IsPreservedWhole(Type type, IEnumerable<XElement> entries)
        {
            foreach (XElement assemblyEntry in entries)
            {
                if ((string)assemblyEntry.Attribute("fullname") != type.Assembly.GetName().Name) continue;
                if ((string)assemblyEntry.Attribute("preserve") == "all") return true;

                foreach (XElement typeEntry in assemblyEntry.Elements("type"))
                {
                    // A type entry with no preserve attribute and no member list preserves the whole type.
                    string preserve = (string)typeEntry.Attribute("preserve");
                    bool whole = preserve == "all" || (preserve == null && !typeEntry.HasElements);
                    if (!whole) continue;

                    // Preserving a type whole also keeps its nested types.
                    Regex pattern = TypePattern((string)typeEntry.Attribute("fullname"));
                    for (Type current = type; current != null; current = current.DeclaringType)
                        if (pattern.IsMatch(LinkerName(current))) return true;
                }
            }

            return false;
        }

        private static bool HasMember(Type type, string kind, string name) => kind switch
        {
            "property" => type.GetProperties(AllDeclared).Any(property => property.Name == name),
            _ => false
        };

        private static bool IsIgnoredIfMissing(XElement assemblyEntry)
        {
            string value = (string)assemblyEntry.Attribute("ignoreIfMissing");
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        // The linker writes nested types as Outer/Inner where reflection writes Outer+Inner.
        private static string LinkerName(Type type) => type.FullName?.Replace('+', '/') ?? string.Empty;

        private static Regex TypePattern(string fullname) =>
            new("^" + Regex.Escape(fullname ?? string.Empty).Replace(@"\*", ".*") + "$", RegexOptions.CultureInvariant);

        private static IEnumerable<XElement> LinkXmlAssemblies() =>
            Directory.EnumerateFiles(PackageRoot, "link.xml", SearchOption.AllDirectories)
                .SelectMany(path => XDocument.Parse(PackageFiles.ReadAllText(path)).Root?.Elements("assembly") ??
                                    Enumerable.Empty<XElement>());

        private static IEnumerable<Type> TypesOf(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                return exception.Types.Where(type => type != null);
            }
        }

        private static HashSet<string> PackageAssemblyNames() => new(
            AssemblyDefinitions().Select(definition => definition.name), StringComparer.Ordinal);

        /// <summary>Loaded assemblies built from this package's player (non-Editor, non-test) asmdefs.</summary>
        private static Dictionary<string, Assembly> LoadedPlayerAssemblies()
        {
            var playerNames = new HashSet<string>(AssemblyDefinitions()
                .Where(definition => !(definition.includePlatforms.Length == 1 && definition.includePlatforms[0] == "Editor") &&
                                     !definition.defineConstraints.Contains("UNITY_INCLUDE_TESTS"))
                .Select(definition => definition.name), StringComparer.Ordinal);

            return AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => playerNames.Contains(assembly.GetName().Name))
                .GroupBy(assembly => assembly.GetName().Name)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        }

        private static IEnumerable<AssemblyDefinition> AssemblyDefinitions() =>
            Directory.EnumerateFiles(PackageRoot, "*.asmdef", SearchOption.AllDirectories)
                .Select(path => JsonUtility.FromJson<AssemblyDefinition>(PackageFiles.ReadAllText(path)));

        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string name;
            public string[] includePlatforms = Array.Empty<string>();
            public string[] defineConstraints = Array.Empty<string>();
        }
    }
}
