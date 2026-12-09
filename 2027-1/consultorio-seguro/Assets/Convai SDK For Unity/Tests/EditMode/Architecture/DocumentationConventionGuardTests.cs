using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Holds the package's Markdown pages to the conventions a machine can check: file names, one
    ///     title heading, a language on every code block, no dashes outside code, relative links that
    ///     resolve with the exact case and stay inside the SDK root, an index that lists every page, and
    ///     Markdown only in the places that ship to customers.
    /// </summary>
    /// <remarks>
    ///     Links are compared by exact case because macOS and Windows resolve <c>GAZE.md</c> and
    ///     <c>gaze.md</c> to the same file, and the package also ships to case-sensitive file systems.
    ///     Vendored plugin pages, the agent skill, the changelog and legal notices keep their own formats.
    ///     Internal notes live under <c>docs/architecture/</c> in the repository and never ship, so a
    ///     shipped page may not link to them or anywhere else outside the SDK root.
    /// </remarks>
    public class DocumentationConventionGuardTests
    {
        private static readonly Regex KebabName = new(@"^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);
        private static readonly Regex FencedBlock = new(@"(?ms)^[ \t]*(```|~~~).*?^[ \t]*\1[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex InlineCode = new(@"`[^`]*`", RegexOptions.Compiled);
        private static readonly Regex Link = new(@"\]\(\s*<?([^)\s>]+)>?(?:\s+""[^""]*"")?\s*\)", RegexOptions.Compiled);
        private static readonly Regex Heading = new(@"(?m)^#{1,6}[ \t]+(.+?)[ \t]*#*[ \t]*$", RegexOptions.Compiled);

        private const string Index = "Documentation/README.md";

        /// <summary>
        ///     The only places Markdown may sit inside the package, besides <c>Documentation/</c> and the sample
        ///     guides. Each entry is a file, or a folder prefix ending in a slash.
        /// </summary>
        private static readonly string[] MarkdownExceptions =
        {
            "README.md",
            "CHANGELOG.md",
            "Third Party Notices.md",
            // The canonical agent skill that AI Coding Setup copies into a project.
            "AgentSkills/",
            // Vendored LiveKit fork: its README, licence, contributor notes, Documentation~ and Tests~ pages.
            "Plugins/client-sdk-unity-livekit/",
            // Vendored web transport: its README, Documentation~ API pages and the Bridge~ build's node_modules.
            "Plugins/client-sdk-unity-web/",
            // Notices that ship with the vendored Scene Auto Tagger Core library.
            "Plugins/SceneAutoTaggerCore/THIRD_PARTY_NOTICES.md"
        };

        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        private static string Relative(string fullPath) =>
            Path.GetRelativePath(PackageRoot, fullPath).Replace('\\', '/');

        private static IEnumerable<string> Pages() =>
            Directory.EnumerateFiles(PackageRoot, "*.md", SearchOption.AllDirectories)
                .Select(Relative)
                .Where(page => !page.Split('/').Any(part => part.StartsWith(".", StringComparison.Ordinal)) &&
                               !page.StartsWith("Plugins/client-sdk-unity-", StringComparison.Ordinal) &&
                               !page.StartsWith("AgentSkills/", StringComparison.Ordinal) &&
                               page != "CHANGELOG.md" &&
                               !page.EndsWith("Notices.md", StringComparison.OrdinalIgnoreCase) &&
                               !page.EndsWith("NOTICES.md", StringComparison.Ordinal) &&
                               !page.EndsWith("LICENSE.md", StringComparison.Ordinal))
                .OrderBy(page => page, StringComparer.Ordinal);

        private static string Read(string page) =>
            File.ReadAllText(Path.Combine(PackageRoot, page)).Replace("\r\n", "\n");

        private static string Prose(string text) => InlineCode.Replace(FencedBlock.Replace(text, string.Empty), string.Empty);

        private static bool IsSampleGuide(string page) =>
            (page.StartsWith("Samples/", StringComparison.Ordinal) || page.StartsWith("SamplesShared/", StringComparison.Ordinal)) &&
            page.EndsWith("/README.md", StringComparison.Ordinal);

        /// <summary>A page's relative link targets as package-relative paths with their anchors, URLs left out.</summary>
        private static IEnumerable<(string Path, string Anchor, string Target)> RelativeLinks(string page)
        {
            foreach (Match link in Link.Matches(Prose(Read(page))))
            {
                string target = link.Groups[1].Value;
                if (Regex.IsMatch(target, @"^[a-z][a-z0-9+.-]*:")) continue;

                string[] split = target.Split(new[] { '#' }, 2);
                string path = split[0].Length == 0
                    ? page
                    : Relative(Path.GetFullPath(Path.Combine(
                        PackageRoot, Path.GetDirectoryName(page) ?? string.Empty, Uri.UnescapeDataString(split[0])))).TrimEnd('/');
                yield return (path, split.Length < 2 ? null : split[1], target);
            }
        }

        [Test]
        public void PageAndFolderNames_AreLowercaseWordsJoinedByHyphens()
        {
            var offenders = new List<string>();
            foreach (string page in Pages())
            {
                string[] parts = page.Split('/');
                string name = Path.GetFileNameWithoutExtension(parts[^1]);
                if (name != "README" && !KebabName.IsMatch(name)) offenders.Add(page);

                int docs = Array.IndexOf(parts, "Documentation");
                if (docs < 0) continue;
                offenders.AddRange(parts.Skip(docs + 1).Take(parts.Length - docs - 2)
                    .Where(folder => !KebabName.IsMatch(folder))
                    .Select(folder => $"{page} (folder '{folder}')"));
            }

            Assert.That(offenders, Is.Empty, "Name pages and Documentation folders like 'body-animation'.");
        }

        [Test]
        public void EveryPage_StartsWithItsOnlyTitleHeading()
        {
            var offenders = new List<string>();
            foreach (string page in Pages())
            {
                string text = Read(page);
                int titles = FencedBlock.Replace(text, string.Empty).Split('\n').Count(line => line.StartsWith("# "));
                if (!text.StartsWith("# ", StringComparison.Ordinal) || titles != 1) offenders.Add(page);
            }

            Assert.That(offenders, Is.Empty, "The first line is the page's one level 1 heading.");
        }

        [Test]
        public void EveryCodeBlock_DeclaresALanguage()
        {
            var offenders = new List<string>();
            foreach (string page in Pages())
                offenders.AddRange(FencedBlock.Matches(Read(page))
                    .Select(block => block.Value.Split('\n')[0].Trim())
                    .Where(opening => opening.TrimStart('`', '~').Length == 0)
                    .Select(_ => page));

            Assert.That(offenders, Is.Empty, "Open a code block with a language, for example ```csharp or ```text.");
        }

        [Test]
        public void NoPage_UsesADashOutsideCode()
        {
            string[] offenders = Pages()
                .Where(page => Prose(Read(page)).IndexOfAny(new[] { '—', '–' }) >= 0)
                .ToArray();

            Assert.That(offenders, Is.Empty, "Use a period, comma, colon or parentheses. A quoted message goes in code font.");
        }

        [Test]
        public void RelativeLinks_ResolveWithTheExactCase()
        {
            var files = new HashSet<string>(
                Directory.EnumerateFileSystemEntries(PackageRoot, "*", SearchOption.AllDirectories).Select(Relative),
                StringComparer.Ordinal);
            var anchors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var broken = new List<string>();

            foreach (string page in Pages())
            foreach ((string path, string anchor, string target) in RelativeLinks(page))
            {
                // Links that leave the SDK root fail LinksInShippedPages_StayInsideTheSdkRoot.
                if (path.StartsWith("..", StringComparison.Ordinal)) continue;

                if (!files.Contains(path))
                {
                    broken.Add($"{page}: {target} (no such file)");
                    continue;
                }

                if (anchor == null || !path.EndsWith(".md", StringComparison.Ordinal)) continue;
                if (!anchors.TryGetValue(path, out HashSet<string> known)) anchors[path] = known = Anchors(Read(path));
                if (!known.Contains(Uri.UnescapeDataString(anchor))) broken.Add($"{page}: {target} (no such heading)");
            }

            Assert.That(broken, Is.Empty, "Fix the link, or the heading it points to.");
        }

        [Test]
        public void LinksInShippedPages_StayInsideTheSdkRoot()
        {
            string[] offenders = Pages()
                .SelectMany(page => RelativeLinks(page)
                    .Where(link => link.Path.StartsWith("..", StringComparison.Ordinal))
                    .Select(link => $"{page}: {link.Target}"))
                .ToArray();

            Assert.That(offenders, Is.Empty,
                "A shipped page links only inside the SDK root. Internal notes under docs/ do not ship; move the fact onto the page or drop the link.");
        }

        [Test]
        public void DocumentationIndex_ListsEveryPageExactlyOnce()
        {
            // An entry is a link to a whole page; a link to a section of a page is a cross-reference.
            string[] entries = RelativeLinks(Index).Where(link => link.Anchor == null).Select(link => link.Path).ToArray();
            string[] listed = Pages()
                // Samples/ becomes Samples~ in the UPM package, so only SamplesShared guides have one path in both layouts.
                .Where(page => (page.StartsWith("Documentation/", StringComparison.Ordinal) && page != Index) ||
                               (IsSampleGuide(page) && page.StartsWith("SamplesShared/", StringComparison.Ordinal)))
                .ToArray();
            var problems = new List<string>();
            problems.AddRange(listed
                .Select(page => (page, count: entries.Count(entry => entry == page)))
                .Where(item => item.count != 1)
                .Select(item => $"{item.page} is listed {item.count} times"));
            problems.AddRange(RelativeLinks(Index).Select(link => link.Path).Distinct()
                .Where(path => !listed.Contains(path))
                .Select(path => $"{path} is not a Documentation page or sample guide"));

            Assert.That(problems, Is.Empty,
                $"List every Documentation page and sample guide once in {Index}, as '[Title](page.md): what you find there', and nothing else.");
        }

        [Test]
        public void PackageMarkdown_LivesOnlyInShippedLocations()
        {
            string[] offenders = Directory.EnumerateFiles(PackageRoot, "*.md", SearchOption.AllDirectories)
                .Select(Relative)
                .Where(page => !page.StartsWith("Documentation/", StringComparison.Ordinal) &&
                               !IsSampleGuide(page) &&
                               !MarkdownExceptions.Any(allowed => allowed.EndsWith("/", StringComparison.Ordinal)
                                   ? page.StartsWith(allowed, StringComparison.Ordinal)
                                   : page == allowed))
                .OrderBy(page => page, StringComparer.Ordinal)
                .ToArray();

            Assert.That(offenders, Is.Empty,
                "Internal Markdown belongs under docs/architecture/ in the repository, not in the package. " +
                "Shipped guides go in Documentation/; see docs/documentation-style-guide.md.");
        }

        /// <summary>The anchors GitHub gives a page's headings, including the -1, -2 suffixes of repeats.</summary>
        private static HashSet<string> Anchors(string text)
        {
            var anchors = new HashSet<string>(StringComparer.Ordinal);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Match heading in Heading.Matches(FencedBlock.Replace(text, string.Empty)))
            {
                string title = Regex.Replace(heading.Groups[1].Value, @"\[([^\]]*)\]\([^)]*\)", "$1");
                string slug = Regex.Replace(title.ToLowerInvariant(), @"[^\w\- ]", string.Empty).Replace(' ', '-');
                seen.TryGetValue(slug, out int repeats);
                seen[slug] = repeats + 1;
                anchors.Add(repeats == 0 ? slug : $"{slug}-{repeats}");
            }

            return anchors;
        }
    }
}
