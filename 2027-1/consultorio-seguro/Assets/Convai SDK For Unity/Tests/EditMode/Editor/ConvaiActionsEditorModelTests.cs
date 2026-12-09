using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Covers the pure, scene-free logic backing <see cref="ConvaiActionsEditorWindow" />:
    ///     <see cref="ConvaiActionsEditorModel" />'s status computation, grouping/filtering, and
    ///     diagnostic summarizing. No GUI/EditorWindow dependency.
    /// </summary>
    [TestFixture]
    public class ConvaiActionsEditorModelTests
    {
        [OneTimeTearDown]
        public void OneTimeTearDown() => ConvaiLogger.ClearSinks();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (gameObject != null && gameObject.name.StartsWith("ConvaiActionsEditorModelTests_", System.StringComparison.Ordinal))
                    Object.DestroyImmediate(gameObject);
            }
        }

        // ── MatchesFilter ──────────────────────────────────────────────────────

        [Test]
        public void MatchesFilter_EmptyFilter_MatchesEverything()
        {
            var definition = new ConvaiActionDefinition { ActionName = "Move To" };
            Assert.IsTrue(ConvaiActionsEditorModel.MatchesFilter(definition, string.Empty));
            Assert.IsTrue(ConvaiActionsEditorModel.MatchesFilter(definition, null));
        }

        [Test]
        public void MatchesFilter_MatchesActionNameCaseInsensitive()
        {
            var definition = new ConvaiActionDefinition { ActionName = "Move To" };
            Assert.IsTrue(ConvaiActionsEditorModel.MatchesFilter(definition, "move"));
            Assert.IsFalse(ConvaiActionsEditorModel.MatchesFilter(definition, "pick up"));
        }

        [Test]
        public void MatchesFilter_MatchesDescription()
        {
            var definition = new ConvaiActionDefinition { ActionName = "Move To", Description = "Walks to a target." };
            Assert.IsTrue(ConvaiActionsEditorModel.MatchesFilter(definition, "walks"));
        }

        // ── ComputeStatus ──────────────────────────────────────────────────────

        [Test]
        public void ComputeStatus_ExecutableNoDiagnostics_IsReady()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_ready");
            try
            {
                var executor = go.AddComponent<RecordingExecutor>();
                var definition = new ConvaiActionDefinition { ActionName = "Move To", Executor = executor };

                ConvaiActionRowStatus status = ConvaiActionsEditorModel.ComputeStatus(
                    definition, new List<ConvaiActionConfigDiagnostic>(), "Action definition #1");

                Assert.AreEqual(ConvaiActionRowStatus.Ready, status);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ComputeStatus_ExecutableWithMatchingWarning_IsNeedsAttention()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_warning");
            try
            {
                var executor = go.AddComponent<RecordingExecutor>();
                var definition = new ConvaiActionDefinition { ActionName = "Move To", Executor = executor };
                var diagnostics = new List<ConvaiActionConfigDiagnostic>
                {
                    new(ConvaiActionConfigDiagnosticCodes.DefinitionNoDescription, ConvaiActionConfigDiagnosticSeverity.Warning, "Move To", "Action 'Move To' has no description.")
                };

                ConvaiActionRowStatus status = ConvaiActionsEditorModel.ComputeStatus(definition, diagnostics, "Action definition #1");

                Assert.AreEqual(ConvaiActionRowStatus.NeedsAttention, status);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ComputeStatus_Unbound_IsBroken()
        {
            var definition = new ConvaiActionDefinition { ActionName = "Move To" };

            ConvaiActionRowStatus status = ConvaiActionsEditorModel.ComputeStatus(
                definition, new List<ConvaiActionConfigDiagnostic>(), "Action definition #1");

            Assert.AreEqual(ConvaiActionRowStatus.Broken, status);
        }

        [Test]
        public void ComputeStatus_MatchingError_IsBrokenEvenWhenExecutable()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_error");
            try
            {
                var executor = go.AddComponent<RecordingExecutor>();
                var definition = new ConvaiActionDefinition { ActionName = "Move To", Executor = executor };
                var diagnostics = new List<ConvaiActionConfigDiagnostic>
                {
                    new(ConvaiActionConfigDiagnosticCodes.DefinitionDuplicate, ConvaiActionConfigDiagnosticSeverity.Error, "move to", "Duplicate action definition 'move to'.", "Action definition #1")
                };

                ConvaiActionRowStatus status = ConvaiActionsEditorModel.ComputeStatus(definition, diagnostics, "Action definition #1");

                Assert.AreEqual(ConvaiActionRowStatus.Broken, status);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ComputeStatus_UnrelatedDiagnostic_IsIgnored()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_unrelated");
            try
            {
                var executor = go.AddComponent<RecordingExecutor>();
                var definition = new ConvaiActionDefinition { ActionName = "Move To", Executor = executor };
                var diagnostics = new List<ConvaiActionConfigDiagnostic>
                {
                    new(ConvaiActionConfigDiagnosticCodes.DefinitionUnbound, ConvaiActionConfigDiagnosticSeverity.Error, "Pick Up", "Action 'Pick Up' is missing a valid executor.", "Action definition #2")
                };

                ConvaiActionRowStatus status = ConvaiActionsEditorModel.ComputeStatus(definition, diagnostics, "Action definition #1");

                Assert.AreEqual(ConvaiActionRowStatus.Ready, status);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // ── Summarize ──────────────────────────────────────────────────────────

        [Test]
        public void Summarize_CountsErrorsAndWarningsSeparately()
        {
            var diagnostics = new List<ConvaiActionConfigDiagnostic>
            {
                new(ConvaiActionConfigDiagnosticCodes.AllDisabled, ConvaiActionConfigDiagnosticSeverity.Error, null, "e1"),
                new(ConvaiActionConfigDiagnosticCodes.AllDisabled, ConvaiActionConfigDiagnosticSeverity.Error, null, "e2"),
                new(ConvaiActionConfigDiagnosticCodes.AllDisabled, ConvaiActionConfigDiagnosticSeverity.Warning, null, "w1"),
                new(ConvaiActionConfigDiagnosticCodes.AllDisabled, ConvaiActionConfigDiagnosticSeverity.Info, null, "i1")
            };

            (int errors, int warnings) = ConvaiActionsEditorModel.Summarize(diagnostics);

            Assert.AreEqual(2, errors);
            Assert.AreEqual(1, warnings);
        }

        [Test]
        public void Summarize_NullOrEmpty_ReturnsZeroes()
        {
            (int errors, int warnings) = ConvaiActionsEditorModel.Summarize(null);
            Assert.AreEqual(0, errors);
            Assert.AreEqual(0, warnings);
        }

        // ── BuildGroups / HasAuthoredContent ───────────────────────────────────

        [Test]
        public void BuildGroups_InlineOnly_ProducesThisCharacterGroupInOrder()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_inline");
            try
            {
                ConvaiActionConfigSource source = go.AddComponent<ConvaiActionConfigSource>();
                var executor = go.AddComponent<RecordingExecutor>();
                source.SetDefinitions(new List<ConvaiActionDefinition>
                {
                    new() { ActionName = "Move To", Executor = executor },
                    new() { ActionName = "Pick Up" }
                });

                List<ConvaiActionGroup> groups = ConvaiActionsEditorModel.BuildGroups(source, new List<ConvaiActionConfigDiagnostic>(), null);

                Assert.AreEqual(1, groups.Count);
                Assert.AreEqual("This Character", groups[0].Title);
                Assert.AreEqual(2, groups[0].Rows.Count);
                Assert.AreEqual("Move To", groups[0].Rows[0].DisplayName);
                Assert.AreEqual(0, groups[0].Rows[0].OwnerIndex);
                Assert.AreEqual(1, groups[0].Rows[1].OwnerIndex);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void BuildGroups_SearchFilter_ExcludesNonMatchingRows()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_filter");
            try
            {
                ConvaiActionConfigSource source = go.AddComponent<ConvaiActionConfigSource>();
                source.SetDefinitions(new List<ConvaiActionDefinition>
                {
                    new() { ActionName = "Move To" },
                    new() { ActionName = "Pick Up" }
                });

                List<ConvaiActionGroup> groups = ConvaiActionsEditorModel.BuildGroups(source, new List<ConvaiActionConfigDiagnostic>(), "pick");

                Assert.AreEqual(1, groups[0].Rows.Count);
                Assert.AreEqual("Pick Up", groups[0].Rows[0].DisplayName);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void BuildGroups_BlankActionName_UsesUnnamedFallbackDisplayName()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_unnamed");
            try
            {
                ConvaiActionConfigSource source = go.AddComponent<ConvaiActionConfigSource>();
                source.SetDefinitions(new List<ConvaiActionDefinition> { new() { ActionName = string.Empty } });

                List<ConvaiActionGroup> groups = ConvaiActionsEditorModel.BuildGroups(source, new List<ConvaiActionConfigDiagnostic>(), null);

                Assert.AreEqual("(unnamed action)", groups[0].Rows[0].DisplayName);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HasAuthoredContent_NoDefinitions_IsFalse()
        {
            GameObject go = new("ConvaiActionsEditorModelTests_empty");
            try
            {
                ConvaiActionConfigSource source = go.AddComponent<ConvaiActionConfigSource>();
                Assert.IsFalse(ConvaiActionsEditorModel.HasAuthoredContent(source));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        private sealed class RecordingExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation,
                CancellationToken cancellationToken) =>
                Task.FromResult(ConvaiActionExecutionResult.Succeeded());
        }
    }
}
