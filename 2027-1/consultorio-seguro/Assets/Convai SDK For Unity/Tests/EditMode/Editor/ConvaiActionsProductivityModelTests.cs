using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Covers the pure logic behind the Actions Editor window's productivity pack
    ///     (<see cref="ConvaiActionsProductivityModel" /> and <see cref="ConvaiActionsClipboard" />):
    ///     detached copy/paste snapshots, collision-safe naming, the list scope filter predicate, and multi-selection persistence keys. No GUI/EditorWindow
    ///     dependency.
    /// </summary>
    [TestFixture]
    public class ConvaiActionsProductivityModelTests
    {
        private const string ObjectPrefix = "ConvaiActionsProductivityModelTests_";

        [OneTimeTearDown]
        public void OneTimeTearDown() => ConvaiLogger.ClearSinks();

        [TearDown]
        public void TearDown()
        {
            ConvaiActionsClipboard.Clear();
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (gameObject != null && gameObject.name.StartsWith(ObjectPrefix, System.StringComparison.Ordinal))
                    Object.DestroyImmediate(gameObject);
            }
        }

        // ── Clipboard snapshot round-trip ──────────────────────────────────────

        [Test]
        public void Clipboard_CopyWithBoundExecutor_CarriesBehaviorTypeNotSceneReference()
        {
            GameObject go = new(ObjectPrefix + "clipboard");
            var executor = go.AddComponent<RecordingExecutor>();
            var original = new ConvaiActionDefinition
            {
                ActionName = "Wave",
                Description = "Waves at the player.",
                Executor = executor,
                Parameters = new List<ConvaiActionParameterDefinition>
                {
                    new() { Name = "speed", Description = "How fast." }
                }
            };

            ConvaiActionsClipboard.Copy(original);
            ConvaiActionDefinition pasted = ConvaiActionsClipboard.CreatePasteClone();

            Assert.IsTrue(ConvaiActionsClipboard.HasContent);
            Assert.IsNotNull(pasted);
            Assert.IsNull(pasted.Executor, "A paste clone must never alias a scene component.");
            Assert.AreEqual(typeof(RecordingExecutor), ConvaiActionsClipboard.BehaviorType);
            Assert.AreSame(executor, original.Executor, "Copying must not detach the original.");
            Assert.AreEqual("Wave", pasted.ActionName);
            Assert.AreEqual(1, pasted.Parameters.Count);
            Assert.AreEqual("speed", pasted.Parameters[0].Name);
        }

        [Test]
        public void Clipboard_PastingTwice_YieldsIndependentInstances()
        {
            ConvaiActionsClipboard.Copy(new ConvaiActionDefinition
            {
                ActionName = "Wave",
                Parameters = new List<ConvaiActionParameterDefinition> { new() { Name = "speed" } }
            });

            ConvaiActionDefinition first = ConvaiActionsClipboard.CreatePasteClone();
            ConvaiActionDefinition second = ConvaiActionsClipboard.CreatePasteClone();

            Assert.AreNotSame(first, second);
            first.ActionName = "Renamed";
            first.Parameters[0].Name = "changed";
            Assert.AreEqual("Wave", second.ActionName);
            Assert.AreEqual("speed", second.Parameters[0].Name);
        }

        [Test]
        public void Clipboard_CopyWithoutExecutor_HasNoBehaviorType_AndClearEmpties()
        {
            ConvaiActionsClipboard.Copy(new ConvaiActionDefinition { ActionName = "Nod" });
            Assert.AreEqual("Nod", ConvaiActionsClipboard.CreatePasteClone().ActionName);
            Assert.IsNull(ConvaiActionsClipboard.BehaviorType);

            ConvaiActionsClipboard.Clear();
            Assert.IsFalse(ConvaiActionsClipboard.HasContent);
            Assert.IsNull(ConvaiActionsClipboard.CreatePasteClone());
        }

        // ── Collision-safe naming ──────────────────────────────────────────────

        [Test]
        public void MakeUniqueActionName_FreeName_ReturnsUnchanged()
        {
            string result = ConvaiActionsProductivityModel.MakeUniqueActionName(
                "Wave", new List<string> { "Nod" });
            Assert.AreEqual("Wave", result);
        }

        [Test]
        public void MakeUniqueActionName_Collision_AppendsCopySuffixThenCounter()
        {
            var names = new List<string> { "Wave", "Wave Copy" };
            Assert.AreEqual("Wave Copy 2", ConvaiActionsProductivityModel.MakeUniqueActionName("Wave", names));

            names.Add("Wave Copy 2");
            Assert.AreEqual("Wave Copy 3", ConvaiActionsProductivityModel.MakeUniqueActionName("Wave", names));
        }

        [Test]
        public void MakeUniqueActionName_CollisionIsCaseInsensitive()
        {
            string result = ConvaiActionsProductivityModel.MakeUniqueActionName(
                "wave", new List<string> { "WAVE" });
            Assert.AreEqual("wave Copy", result);
        }

        [Test]
        public void MakeUniqueActionName_BlankName_FallsBackToNewAction()
        {
            Assert.AreEqual("New Action",
                ConvaiActionsProductivityModel.MakeUniqueActionName("   ", new List<string>()));
            Assert.AreEqual("New Action Copy",
                ConvaiActionsProductivityModel.MakeUniqueActionName(null, new List<string> { "New Action" }));
        }

        [Test]
        public void MakeDuplicateActionName_AlwaysCarriesCopySuffix()
        {
            Assert.AreEqual("Wave Copy",
                ConvaiActionsProductivityModel.MakeDuplicateActionName("Wave", new List<string> { "Nod" }));
            Assert.AreEqual("Wave Copy 2",
                ConvaiActionsProductivityModel.MakeDuplicateActionName("Wave", new List<string> { "Wave", "Wave Copy" }));
        }

        // ── Collision domains ──────────────────────────────────────────────────

        [Test]
        public void CollectEffectiveActionNames_TrimsNamesAndSkipsBlanks()
        {
            ConvaiActionConfigSource source = CreateSource("names");
            source.SetDefinitions(new List<ConvaiActionDefinition>
            {
                new() { ActionName = "  Wave  " },
                null,
                new() { ActionName = "" },
                new() { ActionName = "Nod" }
            });

            List<string> names = ConvaiActionsProductivityModel.CollectEffectiveActionNames(source);

            CollectionAssert.AreEqual(new[] { "Wave", "Nod" }, names);
        }

        // ── Scope filter predicate ─────────────────────────────────────────────

        [Test]
        public void MatchesListFilter_All_PassesEverything()
        {
            Assert.IsTrue(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.All, ConvaiActionRowStatus.Broken, false));
            Assert.IsTrue(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.All, ConvaiActionRowStatus.Ready, true));
        }

        [Test]
        public void MatchesListFilter_NeedsAttention_PassesOnlyNonReady()
        {
            Assert.IsFalse(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.NeedsAttention, ConvaiActionRowStatus.Ready, true));
            Assert.IsTrue(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.NeedsAttention, ConvaiActionRowStatus.NeedsAttention, true));
            Assert.IsTrue(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.NeedsAttention, ConvaiActionRowStatus.Broken, true));
        }

        [Test]
        public void MatchesListFilter_NotOffered_PassesOnlyDisabledRows()
        {
            Assert.IsTrue(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.NotOffered, ConvaiActionRowStatus.Ready, false));
            Assert.IsFalse(ConvaiActionsProductivityModel.MatchesListFilter(
                ConvaiActionsListFilter.NotOffered, ConvaiActionRowStatus.Ready, true));
        }

        [Test]
        public void BuildGroups_ScopeFilter_CombinesWithTextSearch()
        {
            ConvaiActionConfigSource source = CreateSource("filter");
            var offered = new ConvaiActionDefinition { ActionName = "Wave" };
            var withheld = new ConvaiActionDefinition { ActionName = "Wave Slowly" };
            withheld.Enabled = false;
            source.SetDefinitions(new List<ConvaiActionDefinition> { offered, withheld });

            List<ConvaiActionGroup> groups = ConvaiActionsEditorModel.BuildGroups(
                source, null, "wave", ConvaiActionsListFilter.NotOffered);

            Assert.AreEqual(1, groups[0].Rows.Count);
            Assert.AreSame(withheld, groups[0].Rows[0].Definition);
        }

        // ── Multi-selection persistence helpers ────────────────────────────────

        [Test]
        public void CollectDefinitionsByContextKey_MapsRowsToTheirValidatorKeys()
        {
            ConvaiActionConfigSource source = CreateSource("contextkeys");
            var first = new ConvaiActionDefinition { ActionName = "Wave" };
            var second = new ConvaiActionDefinition { ActionName = "Nod" };
            source.SetDefinitions(new List<ConvaiActionDefinition> { first, second });

            var map = new Dictionary<string, ConvaiActionDefinition>();
            ConvaiActionsProductivityModel.CollectDefinitionsByContextKey(source, map);

            Assert.AreEqual(2, map.Count);
            Assert.AreSame(first, map["Action definition #1"]);
            Assert.AreSame(second, map["Action definition #2"]);
        }

        [Test]
        public void IsDefinitionAuthored_FindsAuthoredRows_RejectsForeign()
        {
            ConvaiActionConfigSource source = CreateSource("authored");
            var inline = new ConvaiActionDefinition { ActionName = "Wave" };
            source.SetDefinitions(new List<ConvaiActionDefinition> { inline });

            Assert.IsTrue(ConvaiActionsProductivityModel.IsDefinitionAuthored(source, inline));
            Assert.IsFalse(ConvaiActionsProductivityModel.IsDefinitionAuthored(
                source, new ConvaiActionDefinition { ActionName = "Wave" }));
            Assert.IsFalse(ConvaiActionsProductivityModel.IsDefinitionAuthored(source, null));
        }

        // ── Fixture helpers ────────────────────────────────────────────────────

        private static ConvaiActionConfigSource CreateSource(string suffix)
        {
            GameObject go = new(ObjectPrefix + suffix);
            return go.AddComponent<ConvaiActionConfigSource>();
        }

        private sealed class RecordingExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation,
                CancellationToken cancellationToken) =>
                Task.FromResult(ConvaiActionExecutionResult.Succeeded());
        }
    }
}
