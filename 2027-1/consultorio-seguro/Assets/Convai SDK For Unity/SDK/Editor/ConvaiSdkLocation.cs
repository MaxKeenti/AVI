using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.Compilation;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Convai.Editor
{
    /// <summary>
    ///     Finds the Unity project root and the Convai SDK root in both supported layouts: the Asset
    ///     Store layout, a folder under <c>Assets/</c> (<c>Assets/Convai SDK For Unity/</c> unless the
    ///     user moved or renamed it), and the UPM layout, <c>Packages/com.convai.convai-sdk-for-unity/</c>
    ///     embedded or in the package cache.
    /// </summary>
    /// <remarks>
    ///     The root is found from where this assembly's own asmdef sits, so it follows the folder
    ///     wherever it lives. Package Manager knows nothing about the Asset Store layout, so
    ///     <see cref="PackageInfo" /> is used only for a root under <c>Packages/</c>. Registry, Git,
    ///     and tarball installs resolve through Unity's <see cref="PackageInfo.resolvedPath" />; the
    ///     cache suffix is never constructed by hand.
    /// </remarks>
    internal static class ConvaiSdkLocation
    {
        internal const string PackageName = "com.convai.convai-sdk-for-unity";

        /// <summary>Folder name of the Asset Store layout, as the store import and the internal converter write it.</summary>
        internal const string AssetsSdkFolderName = "Convai SDK For Unity";

        private const string PackageAssetRoot = "Packages/" + PackageName + "/";
        private const string PackageCacheSegment = "PackageCache";

        private static string s_assetRoot;

        /// <summary>
        ///     The SDK's project-relative root as the AssetDatabase reports it, with forward slashes and
        ///     a trailing <c>/</c>: <c>Assets/Convai SDK For Unity/</c> (or wherever the folder was
        ///     moved) in the Asset Store layout, <c>Packages/com.convai.convai-sdk-for-unity/</c> in
        ///     the UPM layout. Use <see cref="SdkRoot" /> for file-system paths.
        /// </summary>
        /// <remarks>
        ///     Computed once per domain. A moved folder recompiles the assembly, and the domain reload
        ///     that follows resets the cache. Only a real answer is cached, so a lookup that Unity could
        ///     not serve yet is tried again on the next read.
        /// </remarks>
        internal static string AssetRoot
        {
            get
            {
                if (s_assetRoot != null) return s_assetRoot;

                string asmdefPath = SafeOwnAsmdefPath();
                string root = RootFromAsmdefPath(asmdefPath);
                if (!string.IsNullOrEmpty(asmdefPath)) s_assetRoot = root;
                return root;
            }
        }

        /// <summary>The folder that holds <c>Assets</c>, or null when Unity cannot report it.</summary>
        internal static string ProjectRoot
        {
            get
            {
                try
                {
                    string dataPath = UnityEngine.Application.dataPath;
                    return Directory.GetParent(dataPath)?.FullName ?? dataPath;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        /// <summary>
        ///     The absolute file-system path of <see cref="AssetRoot" />, without a trailing separator,
        ///     or null when no supported layout exists on disk.
        /// </summary>
        internal static string SdkRoot =>
            EnumerateCandidates().Select(candidate => candidate.SdkRoot).FirstOrDefault(Directory.Exists);

        /// <summary>Whether a project-relative asset path lies inside <see cref="AssetRoot" />.</summary>
        internal static bool Contains(string assetPath) => Contains(assetPath, AssetRoot);

        /// <summary>
        ///     Whether a project-relative asset path lies inside <paramref name="assetRoot" />, a root in
        ///     the <see cref="AssetRoot" /> form. Ordinal and case-insensitive, like asset paths.
        /// </summary>
        internal static bool Contains(string assetPath, string assetRoot)
        {
            if (string.IsNullOrEmpty(assetPath) || string.IsNullOrEmpty(assetRoot)) return false;
            string path = assetPath.Replace('\\', '/');
            return path.StartsWith(assetRoot, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(path, assetRoot.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     The SDK root for this assembly's asmdef asset path, which sits at
        ///     <c>&lt;root&gt;/SDK/Editor/Convai.Editor.asmdef</c>. Returns the UPM root when the path
        ///     is missing or too short to hold that layout.
        /// </summary>
        internal static string RootFromAsmdefPath(string asmdefAssetPath)
        {
            if (string.IsNullOrWhiteSpace(asmdefAssetPath)) return PackageAssetRoot;

            string root = asmdefAssetPath.Replace('\\', '/');
            for (int level = 0; level < 3; level++)
            {
                int slash = root.LastIndexOf('/');
                if (slash <= 0) return PackageAssetRoot;
                root = root.Substring(0, slash);
            }

            return root + "/";
        }

        /// <summary>
        ///     Every place the SDK could live, this assembly's own root first. Nothing is validated here.
        /// </summary>
        internal static IReadOnlyList<ConvaiSkillSourceCandidate> EnumerateCandidates()
        {
            var candidates = new List<ConvaiSkillSourceCandidate>(2);
            AddDistinct(candidates, OwnRoot());

            foreach (PackageInfo package in SafeGetAllRegisteredPackages())
                if (string.Equals(package?.name, PackageName, StringComparison.Ordinal))
                    AddDistinct(candidates, FromPackage(package));

            return candidates;
        }

        /// <summary>Appends a candidate unless the same physical root is already present.</summary>
        internal static void AddDistinct(
            ICollection<ConvaiSkillSourceCandidate> candidates,
            ConvaiSkillSourceCandidate candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate.SdkRoot)) return;
            string full = CanonicalRoot(candidate.SdkRoot);
            // Same reason as the containment test: on a case-sensitive filesystem two roots that
            // differ only in case are different directories, and folding them would silently drop
            // a real candidate.
            if (candidates.Any(existing => string.Equals(
                    CanonicalRoot(existing.SdkRoot), full, ConvaiSkillSourceResolver.PathComparison)))
                return;
            candidates.Add(candidate);
        }

        /// <summary>Detects the layout from the resolved path so a relocated cache is still labelled correctly.</summary>
        internal static ConvaiSkillSourceLayout ClassifyPackagePath(string resolvedPath)
        {
            if (string.IsNullOrWhiteSpace(resolvedPath)) return ConvaiSkillSourceLayout.EmbeddedPackage;
            string[] segments = ConvaiSkillSourceResolver.Normalize(Path.GetFullPath(resolvedPath)).Split('/');
            return segments.Any(segment => string.Equals(segment, PackageCacheSegment, StringComparison.OrdinalIgnoreCase))
                ? ConvaiSkillSourceLayout.PackageCache
                : ConvaiSkillSourceLayout.EmbeddedPackage;
        }

        /// <summary>
        ///     One spelling per directory. <see cref="Path.GetFullPath(string)" /> keeps a trailing
        ///     separator, so without this the same root compares unequal to itself.
        /// </summary>
        private static string CanonicalRoot(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>
        ///     <see cref="AssetRoot" /> as a candidate. A root under <c>Assets/</c> sits inside the
        ///     project folder; a root under <c>Packages/</c> may live in the package cache, so only
        ///     Package Manager can say where it is.
        /// </summary>
        private static ConvaiSkillSourceCandidate OwnRoot()
        {
            string root = AssetRoot;
            if (!Contains(root, "Assets/")) return FromPackage(SafeFindForAssembly());

            string projectRoot = ProjectRoot;
            if (string.IsNullOrEmpty(projectRoot)) return default;
            return new ConvaiSkillSourceCandidate(
                Path.GetFullPath(Path.Combine(projectRoot, root.TrimEnd('/'))),
                ConvaiSkillSourceLayout.Assets,
                null);
        }

        private static ConvaiSkillSourceCandidate FromPackage(PackageInfo package)
        {
            if (package == null || !string.Equals(package.name, PackageName, StringComparison.Ordinal)) return default;
            if (string.IsNullOrWhiteSpace(package.resolvedPath)) return default;
            return new ConvaiSkillSourceCandidate(
                package.resolvedPath,
                ClassifyPackagePath(package.resolvedPath),
                package.version);
        }

        private static string SafeOwnAsmdefPath()
        {
            try
            {
                return CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(
                    typeof(ConvaiSdkLocation).Assembly.GetName().Name);
            }
            catch (Exception) { return null; }
        }

        private static PackageInfo SafeFindForAssembly()
        {
            try { return PackageInfo.FindForAssembly(typeof(ConvaiSdkLocation).Assembly); }
            catch (Exception) { return null; }
        }

        private static IEnumerable<PackageInfo> SafeGetAllRegisteredPackages()
        {
            try { return PackageInfo.GetAllRegisteredPackages() ?? Array.Empty<PackageInfo>(); }
            catch (Exception) { return Array.Empty<PackageInfo>(); }
        }
    }
}
