using System;
using System.Linq;
using System.Reflection;
using Convai.Editor.Diagnostics;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Positive public-surface guard for Setup Health (mirrors
    ///     <c>ActionsPublicSurfaceGuardTests</c> and <c>EmbodimentPublicSurfaceGuardTests</c>).
    /// </summary>
    /// <remarks>
    ///     Setup Health is the one part of <c>Convai.Editor.Diagnostics</c> that is deliberately
    ///     customer API: a studio writing its own character checks implements
    ///     <see cref="IConvaiSetupHealthProvider" /> and its findings appear in the Troubleshooter
    ///     beside Convai's own. Everything else in the namespace draws that report and is internal.
    ///     Adding a public type here is therefore a deliberate review gate — extend the approved list
    ///     in the same change, with XML docs and a CHANGELOG entry.
    /// </remarks>
    public sealed class SetupHealthPublicSurfaceGuardTests
    {
        private static readonly string[] ApprovedDiagnosticsTypes =
        {
            "Convai.Editor.Diagnostics.ConvaiSetupFinding",
            "Convai.Editor.Diagnostics.ConvaiSetupHealthRegistry",
            "Convai.Editor.Diagnostics.ConvaiSetupHealthResult",
            "Convai.Editor.Diagnostics.ConvaiSetupHealthSnapshot",
            "Convai.Editor.Diagnostics.ConvaiSetupTone",
            "Convai.Editor.Diagnostics.IConvaiSetupHealthProvider"
        };

        /// <summary>
        ///     The severity and readiness words every finding carries. They keep their
        ///     <c>Convai.Editor.AI</c> namespace but live in the core editor assembly beside the
        ///     registry; nothing else from that namespace belongs there.
        /// </summary>
        private static readonly string[] ApprovedSharedVocabularyTypes =
        {
            "Convai.Editor.AI.ConvaiCapabilityReadiness",
            "Convai.Editor.AI.ConvaiModuleFindingSeverity"
        };

        [Test]
        [Category("Architecture")]
        public void DiagnosticsNamespace_PublicTypes_MatchApprovedList()
        {
            Assembly editor = typeof(ConvaiSetupHealthRegistry).Assembly;

            string[] actual = editor
                .GetTypes()
                .Where(type => type.IsPublic)
                .Where(type => type.Namespace == "Convai.Editor.Diagnostics")
                .Select(type => type.FullName)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            string[] approved = ApprovedDiagnosticsTypes
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            CollectionAssert.AreEqual(
                approved, actual,
                "The public Setup Health surface changed. Everything public in a shipped package " +
                "assembly is customer API: add the type to the approved list here, document it, and " +
                "record it in CHANGELOG.md — or make it internal.");
        }

        [Test]
        [Category("Architecture")]
        public void SharedVocabulary_PublicTypes_MatchApprovedList()
        {
            Assembly editor = typeof(ConvaiSetupHealthRegistry).Assembly;

            string[] actual = editor
                .GetTypes()
                .Where(type => type.IsPublic)
                .Where(type => type.Namespace == "Convai.Editor.AI")
                .Select(type => type.FullName)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            CollectionAssert.AreEqual(
                ApprovedSharedVocabularyTypes, actual,
                "Modules report through IConvaiSetupHealthProvider and ConvaiSetupHealthRegistry. The " +
                "core editor assembly carries only the severity and readiness words in Convai.Editor.AI.");
        }
    }
}
