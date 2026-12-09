using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Newtonsoft.Json.Linq;

namespace Convai.Tests.EditMode.Architecture
{
    public sealed class ArchitectureGuardTests
    {
        private static readonly Dictionary<string, string> ArchitecturePrefixes = new(StringComparer.Ordinal)
        {
            ["Domain"] = "Convai.Domain",
            ["Runtime"] = "Convai.Runtime",
            ["Transport"] = "Convai.Transport",
            ["Modules"] = "Convai.Modules",
            ["Editor"] = "Convai.Editor"
        };

        // An assembly family is the named assembly plus every assembly whose name extends it with a dot.
        private static readonly (string Assemblies, string[] Forbidden)[] InwardReferenceRules =
        {
            ("Convai.Domain", new[] { "Convai.Runtime", "Convai.Modules", "Convai.Transport", "Convai.Editor" }),
            ("Convai.Runtime", new[] { "Convai.Modules", "Convai.Transport", "Convai.Editor" }),
            ("Convai.Transport", new[] { "Convai.Modules", "Convai.Editor" }),
            ("Convai.Modules", new[] { "Convai.Transport" })
        };

        private static readonly Regex MetaGuidPattern = new(
            @"^guid:\s*([0-9a-f]{32})\s*$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private static readonly Regex ReferenceGuidPattern = new(
            @"guid:\s*([0-9a-f]{32})",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private static readonly string[] SerializedAssetExtensions =
        {
            ".unity", ".prefab", ".asset", ".mat", ".controller", ".anim", ".overrideController"
        };

        // Grants to assemblies that exist only in this repository's Assets/ folder. The repo validation
        // runner and ModelRotation automation use them; adding another is a review decision.
        private static readonly HashSet<string> RepositoryOnlyInternalsGrants = new(StringComparer.Ordinal)
        {
            "Convai.Domain -> Convai.Tests.PlayMode.Local",
            "Convai.Domain -> Convai.Tests.PlayMode.ModelRotation",
            "Convai.Domain -> Convai.Tutorials.CustomTranscriptUI.Tests.EditMode",
            "Convai.Editor -> Convai.Tests.EditMode.Local",
            "Convai.Editor.AI -> Convai.Tests.EditMode.Local",
            "Convai.Runtime -> Convai.Tests.EditMode.Local",
            "Convai.Runtime -> Convai.Tests.PlayMode.Local",
            "Convai.Runtime -> Convai.Tests.PlayMode.ModelRotation",
            "Convai.Runtime -> Convai.Tests.Shared",
            "Convai.Tests.EditMode -> Convai.Tests.EditMode.Local",
            "Convai.Transport.Native -> Convai.Tests.PlayMode.Local",
            "Convai.Transport.Native -> Convai.Tests.PlayMode.ModelRotation",
            "Convai.Modules.BodyAnimation -> Convai.InternalTools.Editor"
        };

        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        private static string SdkRoot => Path.Combine(PackageRoot, "SDK");

        [Test]
        [Category("Architecture")]
        public void Namespaces_FollowOwnedArchitectureRoots()
        {
            var violations = new List<string>();
            var namespacePattern = new Regex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline);

            foreach (string filePath in Directory.EnumerateFiles(SdkRoot, "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(filePath) == "AssemblyInfo.cs") continue;

                string relativePath = Path.GetRelativePath(SdkRoot, filePath).Replace('\\', '/');
                string[] segments = relativePath.Split('/');
                string[] expected = segments
                    .Take(segments.Length - 1)
                    .Where(ArchitecturePrefixes.ContainsKey)
                    .Select(segment => ArchitecturePrefixes[segment])
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (expected.Length == 0) continue;

                Match match = namespacePattern.Match(PackageFiles.ReadAllText(filePath));
                if (!match.Success) continue;

                string declared = match.Groups[1].Value;
                bool valid = expected.Any(prefix => declared == prefix || declared.StartsWith(prefix + "."));
                if (!valid && segments[0] == "Editor")
                    valid = declared == "Convai.Editor" || declared.Contains(".Editor.") || declared.EndsWith(".Editor");
                if (!valid) violations.Add($"{relativePath}: {declared}");
            }

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void Namespaces_StartWithTheirAssemblyName()
        {
            // Convai.Shared.Unity is the one assembly that owns the Convai.Shared.* namespaces.
            const string sharedAssembly = "Convai.Shared.Unity";
            Dictionary<string, string> assemblyByFolder = Directory
                .EnumerateFiles(SdkRoot, "*.asmdef", SearchOption.AllDirectories)
                .ToDictionary(
                    path => Path.GetDirectoryName(path),
                    path => (string)JObject.Parse(PackageFiles.ReadAllText(path))["name"],
                    StringComparer.Ordinal);
            Assert.That(assemblyByFolder.Values, Does.Contain(sharedAssembly));

            var namespacePattern = new Regex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline);
            var violations = new List<string>();

            foreach (string filePath in Directory.EnumerateFiles(SdkRoot, "*.cs", SearchOption.AllDirectories))
            {
                string folder = Path.GetDirectoryName(filePath);
                while (folder != null && folder.Length >= SdkRoot.Length && !assemblyByFolder.ContainsKey(folder))
                    folder = Path.GetDirectoryName(folder);
                if (folder == null || !assemblyByFolder.TryGetValue(folder, out string assembly))
                {
                    violations.Add($"{ToRelativePath(filePath)}: no assembly definition");
                    continue;
                }

                string prefix = assembly == sharedAssembly ? "Convai.Shared" : assembly;
                foreach (Match match in namespacePattern.Matches(PackageFiles.ReadAllText(filePath)))
                {
                    string declared = match.Groups[1].Value;
                    if (declared != prefix && !declared.StartsWith(prefix + ".", StringComparison.Ordinal))
                        violations.Add($"{ToRelativePath(filePath)}: {declared} in {assembly}");
                }
            }

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void AssemblyDefinitions_ReferenceInward()
        {
            Dictionary<string, JObject> definitions = Directory
                .EnumerateFiles(SdkRoot, "*.asmdef", SearchOption.AllDirectories)
                .Select(path => JObject.Parse(PackageFiles.ReadAllText(path)))
                .ToDictionary(definition => (string)definition["name"], StringComparer.Ordinal);
            HashSet<string> editorOnly = definitions
                .Where(entry => entry.Value["includePlatforms"] is JArray platforms && platforms.Count == 1 &&
                                (string)platforms[0] == "Editor")
                .Select(entry => entry.Key)
                .ToHashSet(StringComparer.Ordinal);
            var violations = new List<string>();

            foreach (string family in InwardReferenceRules
                         .SelectMany(rule => rule.Forbidden.Append(rule.Assemblies))
                         .Distinct(StringComparer.Ordinal))
                if (!definitions.Keys.Any(name => InFamily(name, family)))
                    violations.Add($"{family}: no assembly definition under SDK/");

            foreach (KeyValuePair<string, JObject> entry in definitions)
            {
                string[] references = entry.Value["references"]?.Values<string>().ToArray() ?? Array.Empty<string>();
                foreach ((string assemblies, string[] forbidden) in InwardReferenceRules)
                    if (InFamily(entry.Key, assemblies))
                        violations.AddRange(references
                            .Where(reference => forbidden.Any(family => InFamily(reference, family)))
                            .Select(reference => $"{entry.Key} -> {reference}"));
                // Modules meet through interfaces on the embodiment service registry, never through
                // each other's assemblies, so each one builds and runs with every peer absent.
                string module = ModuleFamily(entry.Key);
                if (module != null)
                    violations.AddRange(references
                        .Where(reference => ModuleFamily(reference) is string other && other != module)
                        .Select(reference => $"{entry.Key} -> {reference} (another module)"));
                if (!editorOnly.Contains(entry.Key))
                    violations.AddRange(references
                        .Where(editorOnly.Contains)
                        .Select(reference => $"{entry.Key} -> {reference} (Editor-only)"));
            }

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void Domain_HasNoUnityEngineReferences()
        {
            Assembly domain = FindOrLoadAssembly("Convai.Domain");
            Assert.That(domain, Is.Not.Null);

            Assert.That(domain.GetReferencedAssemblies()
                .Select(assembly => assembly.Name)
                .Where(name => name.StartsWith("UnityEngine", StringComparison.Ordinal)), Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void Transport_DoesNotRedeclareCanonicalSessionErrorCodes()
        {
            string transportRoot = Path.Combine(SdkRoot, "Transport");
            var codePattern = new Regex(
                @"const\s+string\s+\w+\s*=\s*""([a-z][a-z0-9_]*\.[a-z0-9_.]+)""",
                RegexOptions.Multiline);
            var violations = Directory
                .EnumerateFiles(transportRoot, "*.cs", SearchOption.AllDirectories)
                .SelectMany(path => codePattern.Matches(PackageFiles.ReadAllText(path))
                    .Select(match => $"{ToRelativePath(path)}: {match.Groups[1].Value}"))
                .ToArray();

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void InternalRuntimeSeams_RemainInternal()
        {
            string[] typeNames =
            {
                "Convai.Runtime.Networking.Media.AudioTrackManager",
                "Convai.Runtime.Vision.Transport.VideoTrackManager",
                "Convai.Runtime.Room.PlayerSessionAdapter",
                "Convai.Runtime.Permissions.ConvaiPermissionService"
            };

            Type[] types = typeNames.Select(FindType).ToArray();
            Assert.That(types.All(type => type != null), Is.True);
            Assert.That(types.Where(type => type != null && type.IsPublic), Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void InternalsVisibleTo_TargetsPackageAssembliesOrReviewedRepositoryGrants()
        {
            HashSet<string> packageAssemblies = Directory
                .EnumerateFiles(PackageRoot, "*.asmdef", SearchOption.AllDirectories)
                .Select(path => (string)JObject.Parse(PackageFiles.ReadAllText(path))["name"])
                .ToHashSet(StringComparer.Ordinal);
            var violations = new List<string>();

            // Vendored LiveKit assemblies keep their upstream grants, so only Convai assemblies are checked.
            foreach (string name in packageAssemblies.Where(name => InFamily(name, "Convai")))
            {
                Assembly assembly = FindOrLoadAssembly(name);
                if (assembly == null) continue;

                foreach (InternalsVisibleToAttribute grant in assembly.GetCustomAttributes<InternalsVisibleToAttribute>())
                {
                    string grantee = grant.AssemblyName.Split(',')[0].Trim();
                    string entry = $"{name} -> {grantee}";
                    if (!packageAssemblies.Contains(grantee) && !RepositoryOnlyInternalsGrants.Contains(entry))
                        violations.Add(entry);
                }
            }

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void Samples_DoNotCrossReferenceEachOther()
        {
            string basicRoot = Path.Combine(PackageRoot, "Samples", "BasicSample");
            string lipSyncRoot = Path.Combine(PackageRoot, "Samples", "LipSyncSample");
            IReadOnlyDictionary<string, string> pathsByGuid = PathsByGuid;
            var violations = new List<string>();

            CollectCrossSampleReferences(basicRoot, "Samples/LipSyncSample/", pathsByGuid, violations);
            CollectCrossSampleReferences(lipSyncRoot, "Samples/BasicSample/", pathsByGuid, violations);

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void AssetsSharedBySampleScenes_LiveOutsideIndividualSamples()
        {
            string basicScene = Path.Combine(PackageRoot, "Samples", "BasicSample", "Scenes", "Basic Sample.unity");
            string lipSyncScene = Path.Combine(PackageRoot, "Samples", "LipSyncSample", "Scenes", "LipSync Sample.unity");
            IReadOnlyDictionary<string, string> pathsByGuid = PathsByGuid;

            string[] misplaced = GetResolvedAssetReferences(basicScene, pathsByGuid)
                .Intersect(GetResolvedAssetReferences(lipSyncScene, pathsByGuid), StringComparer.Ordinal)
                .Where(path => path.StartsWith("Samples/") && !path.StartsWith("SamplesShared/"))
                .ToArray();

            Assert.That(misplaced, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void SampleAssets_DoNotReferenceEditorContent()
        {
            string[] roots =
            {
                Path.Combine(PackageRoot, "Defaults"),
                Path.Combine(PackageRoot, "SamplesShared"),
                Path.Combine(PackageRoot, "Samples", "BasicSample"),
                Path.Combine(PackageRoot, "Samples", "LipSyncSample")
            };
            IReadOnlyDictionary<string, string> pathsByGuid = PathsByGuid;
            var violations = new List<string>();

            foreach (string root in roots)
            foreach (string asset in EnumerateSerializedAssetFiles(root))
            foreach (string reference in GetResolvedAssetReferences(asset, pathsByGuid))
                if (reference.StartsWith("SDK/Editor/") &&
                    !reference.StartsWith("SDK/Editor/Art/UI/Branding"))
                    violations.Add($"{ToRelativePath(asset)} -> {reference}");

            Assert.That(violations, Is.Empty);
        }

        [Test]
        [Category("Architecture")]
        public void NonSamplePackageContent_DoesNotOwnRenderPipelineDependencies()
        {
            string[] roots =
            {
                Path.Combine(PackageRoot, "SDK"), Path.Combine(PackageRoot, "Prefabs"),
                Path.Combine(PackageRoot, "Art"), Path.Combine(PackageRoot, "Resources"),
                Path.Combine(PackageRoot, "Defaults"), Path.Combine(PackageRoot, "Tests")
            };
            string[] extensions = { ".cs", ".asmdef", ".unity", ".prefab", ".asset", ".mat", ".controller" };
            string[] forbidden = { "Unity.RenderPipelines.", "com.unity.render-pipelines." };
            var violations = new List<string>();

            foreach (string root in roots)
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == nameof(ArchitectureGuardTests) + ".cs" ||
                    !extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    continue;
                string content = PackageFiles.ReadAllText(file);
                string relative = ToRelativePath(file);
                if (relative == "SDK/Editor/SceneTagging/URP/Convai.SceneTagging.Editor.URP.asmdef" || relative == "SDK/Editor/SceneTagging/HDRP/Convai.SceneTagging.Editor.HDRP.asmdef")
                {
                    // The optional capture adapters are the only approved SDK pipeline dependencies.
                    try
                    {
                        JObject definition = JObject.Parse(content);
                        string pipeline = relative.Contains("/URP/") ? "universal" : "high-definition";
                        string symbol = relative.Contains("/URP/") ? "CONVAI_SCENE_TAGGER_URP" : "CONVAI_SCENE_TAGGER_HDRP";
                        if (definition["includePlatforms"] is not JArray platforms || platforms.Count != 1 ||
                            !JToken.DeepEquals(platforms[0], new JValue("Editor")))
                            violations.Add($"{relative}: capture adapters must be Editor-only.");
                        if (definition["versionDefines"] is not JArray versions || versions.Count != 1 ||
                            versions[0] is not JObject version ||
                            !JToken.DeepEquals(version["name"], new JValue("com.unity.render-pipelines." + pipeline)) ||
                            !JToken.DeepEquals(version["define"], new JValue(symbol)) ||
                            !JToken.DeepEquals(version["expression"], new JValue("[17.0.0,18.0.0)")))
                            violations.Add($"{relative}: expected one verified pipeline 17.x version define.");
                        if (definition["defineConstraints"] is not JArray constraints || constraints.Count != 1 ||
                            !JToken.DeepEquals(constraints[0], new JValue(symbol)))
                            violations.Add($"{relative}: adapter must require its pipeline version define.");
                    }
                    catch (Newtonsoft.Json.JsonException)
                    {
                        violations.Add($"{relative}: invalid assembly definition JSON.");
                    }
                    continue;
                }
                if (forbidden.Any(token => content.Contains(token, StringComparison.Ordinal)))
                    violations.Add(ToRelativePath(file));
            }

            Assert.That(violations, Is.Empty);
        }

        private static void CollectCrossSampleReferences(
            string root,
            string forbiddenPrefix,
            IReadOnlyDictionary<string, string> pathsByGuid,
            ICollection<string> violations)
        {
            foreach (string asset in EnumerateSerializedAssetFiles(root))
            foreach (string reference in GetResolvedAssetReferences(asset, pathsByGuid))
                if (reference.StartsWith(forbiddenPrefix))
                    violations.Add($"{ToRelativePath(asset)} -> {reference}");
        }

        // Every .meta in the package, read once per fixture run: the three sample guards share it.
        private IReadOnlyDictionary<string, string> _pathsByGuid;

        private IReadOnlyDictionary<string, string> PathsByGuid => _pathsByGuid ??= BuildGuidPathMap();

        private static Dictionary<string, string> BuildGuidPathMap() => Directory
            .EnumerateFiles(PackageRoot, "*.meta", SearchOption.AllDirectories)
            .Select(path => new { Path = path, Match = MetaGuidPattern.Match(PackageFiles.ReadAllText(path)) })
            .Where(entry => entry.Match.Success)
            .ToDictionary(
                entry => entry.Match.Groups[1].Value,
                entry => Path.ChangeExtension(entry.Path, null),
                StringComparer.Ordinal);

        private static IEnumerable<string> EnumerateSerializedAssetFiles(string root) => Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => SerializedAssetExtensions.Contains(
                Path.GetExtension(path),
                StringComparer.OrdinalIgnoreCase));

        private static IEnumerable<string> GetResolvedAssetReferences(
            string asset,
            IReadOnlyDictionary<string, string> pathsByGuid) => ReferenceGuidPattern
            .Matches(PackageFiles.ReadAllText(asset))
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .Select(guid => pathsByGuid.TryGetValue(guid, out string path) ? ToRelativePath(path) : null)
            .Where(path => !string.IsNullOrEmpty(path));

        private static string ToRelativePath(string path) =>
            Path.GetRelativePath(PackageRoot, path).Replace('\\', '/');

        private static bool InFamily(string assembly, string family) =>
            assembly == family || assembly.StartsWith(family + ".", StringComparison.Ordinal);

        // "Convai.Modules.Gaze.Editor.AI" belongs to the "Convai.Modules.Gaze" module; non-module names give null.
        private static string ModuleFamily(string assembly)
        {
            const string prefix = "Convai.Modules.";
            if (!assembly.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int end = assembly.IndexOf('.', prefix.Length);
            return end < 0 ? assembly : assembly.Substring(0, end);
        }

        private static Assembly FindOrLoadAssembly(string name)
        {
            Assembly loaded = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => assembly.GetName().Name == name);
            if (loaded != null) return loaded;

            try
            {
                return Assembly.Load(name);
            }
            catch
            {
                return null;
            }
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(fullName, false);
                if (type != null) return type;
            }

            return null;
        }
    }
}
